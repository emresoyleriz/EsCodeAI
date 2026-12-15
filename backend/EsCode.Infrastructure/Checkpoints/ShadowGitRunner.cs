using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace EsCode.Infrastructure.Checkpoints;

/// <summary>
/// Runs Git for the checkpoint store, isolated from everything a project or the user's machine could use to
/// influence it: the repository, work tree and index are explicit, inherited <c>GIT_*</c> variables are dropped,
/// user and system configuration are replaced by an empty file, hooks point at an empty directory, and file
/// system monitors, signing, automatic maintenance and prompts are off. Arguments are passed as an array (no shell).
/// </summary>
public sealed class ShadowGitRunner
{
    private readonly CheckpointStoreOptions _options;
    private readonly string _emptyFile;
    private readonly string _emptyHooks;
    private readonly object _probeSync = new();
    private string? _unavailableReason;
    private DateTime _probedAtUtc = DateTime.MinValue;

    public ShadowGitRunner(CheckpointStoreOptions options)
    {
        _options = options;
        var support = Path.Combine(options.RootDirectory, "git-support");
        _emptyFile = Path.Combine(support, "empty");
        _emptyHooks = Path.Combine(support, "hooks");
    }

    /// <summary>Null when Git can be used; otherwise why not. A negative answer is re-checked after a minute.</summary>
    public async Task<string?> GetUnavailableReasonAsync(CancellationToken ct = default)
    {
        if (!_options.Enabled) return "Geri dönüş noktaları kapalı.";

        lock (_probeSync)
        {
            if (_probedAtUtc != DateTime.MinValue &&
                (_unavailableReason is null || DateTime.UtcNow - _probedAtUtc < TimeSpan.FromMinutes(1)))
            {
                return _unavailableReason;
            }
        }

        string? reason;
        try
        {
            var result = await RunAsync(new ShadowGitTarget(Path.Combine(_options.RootDirectory, "git-support", "none")), ["--version"], null, ct);
            reason = result.ExitCode == 0 ? null : "Git çalıştırılamadı.";
        }
        catch (ShadowGitException)
        {
            reason = "Git kurulu değil; geri dönüş noktaları kullanılamıyor.";
        }

        lock (_probeSync)
        {
            _unavailableReason = reason;
            _probedAtUtc = DateTime.UtcNow;
        }
        return reason;
    }

    public Task<ShadowGitResult> RunAsync(
        ShadowGitTarget target,
        IReadOnlyList<string> arguments,
        byte[]? standardInput = null,
        CancellationToken ct = default) =>
        RunAsync(target, arguments, standardInput, null, ct);

    /// <summary>Same as the other overload, with a time limit other than <see cref="CheckpointStoreOptions.GitTimeout"/>.</summary>
    public async Task<ShadowGitResult> RunAsync(
        ShadowGitTarget target,
        IReadOnlyList<string> arguments,
        byte[]? standardInput,
        TimeSpan? timeoutOverride,
        CancellationToken ct)
    {
        EnsureSupportFiles();

        var psi = new ProcessStartInfo
        {
            FileName = _options.GitExecutable,
            // Never the project folder: Git must not discover anything from where it is started.
            WorkingDirectory = Path.GetDirectoryName(_emptyFile)!,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8
        };

        ApplyEnvironment(psi, target);
        foreach (var argument in FixedConfiguration()) psi.ArgumentList.Add(argument);
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);

        var command = arguments.Count > 0 ? arguments[0] : string.Empty;
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new ShadowGitException($"Git could not be started: {ex.Message}", ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var limit = timeoutOverride ?? _options.GitTimeout;
        timeout.CancelAfter(limit);
        try
        {
            using var stdout = new MemoryStream();
            var outTask = process.StandardOutput.BaseStream.CopyToAsync(stdout, timeout.Token);
            var errTask = process.StandardError.ReadToEndAsync(timeout.Token);
            var inTask = WriteInputAsync(process, standardInput, timeout.Token);

            await Task.WhenAll(outTask, errTask, inTask);
            await process.WaitForExitAsync(timeout.Token);
            return new ShadowGitResult(process.ExitCode, stdout.ToArray(), await errTask, command);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            ct.ThrowIfCancellationRequested();
            throw new ShadowGitException($"git {command} timed out after {limit.TotalSeconds:0}s.");
        }
        catch (IOException ex)
        {
            Kill(process);
            throw new ShadowGitException($"git {command} failed: {ex.Message}", ex);
        }
    }

    private static async Task WriteInputAsync(Process process, byte[]? input, CancellationToken ct)
    {
        try
        {
            if (input is { Length: > 0 })
            {
                await process.StandardInput.BaseStream.WriteAsync(input, ct);
                await process.StandardInput.BaseStream.FlushAsync(ct);
            }
        }
        catch (IOException)
        {
            // Git exited without reading everything; its exit code tells the story.
        }
        finally
        {
            process.StandardInput.Close();
        }
    }

    private void ApplyEnvironment(ProcessStartInfo psi, ShadowGitTarget target)
    {
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            psi.Environment.Remove(key);
        }

        psi.Environment["GIT_DIR"] = target.GitDir;
        if (target.WorkTree is not null) psi.Environment["GIT_WORK_TREE"] = target.WorkTree;
        psi.Environment["GIT_INDEX_FILE"] = target.IndexFile ?? Path.Combine(target.GitDir, "index");
        psi.Environment["GIT_CONFIG_GLOBAL"] = _emptyFile;
        psi.Environment["GIT_CONFIG_SYSTEM"] = _emptyFile;
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_AUTHOR_NAME"] = "EsCode Checkpoint";
        psi.Environment["GIT_AUTHOR_EMAIL"] = "checkpoint@escode.invalid";
        psi.Environment["GIT_COMMITTER_NAME"] = "EsCode Checkpoint";
        psi.Environment["GIT_COMMITTER_EMAIL"] = "checkpoint@escode.invalid";
        psi.Environment["LC_ALL"] = "C";
    }

    /// <summary>Command-line configuration wins over every config file, including the shadow repository's own.</summary>
    private IEnumerable<string> FixedConfiguration()
    {
        string[] settings =
        [
            $"core.hooksPath={_emptyHooks}",
            "core.fsmonitor=false",
            "core.untrackedCache=false",
            "core.autocrlf=false",
            "core.safecrlf=false",
            "core.precomposeUnicode=false",
            "core.quotePath=false",
            "core.longpaths=true",
            // Git for Windows normally enables its file-system cache in the system config, which is ignored here;
            // without it, listing and hashing thousands of files is many times slower. Other platforms ignore the key.
            "core.fscache=true",
            "core.preloadIndex=true",
            // Whether a file changed since the last snapshot is judged by size and modification time only. Sync
            // clients (OneDrive) and virus scanners touch the change time and attributes of files they did not
            // change; trusting those made every snapshot re-read (and re-download) unchanged files.
            "core.trustctime=false",
            "core.checkStat=minimal",
            $"core.attributesFile={_emptyFile}",
            $"core.excludesFile={_emptyFile}",
            "commit.gpgsign=false",
            "tag.gpgsign=false",
            "gc.auto=0",
            "maintenance.auto=false",
            "submodule.recurse=false",
            "credential.helper=",
            "advice.addEmbeddedRepo=false"
        ];
        foreach (var setting in settings)
        {
            yield return "-c";
            yield return setting;
        }
    }

    private void EnsureSupportFiles()
    {
        if (!Directory.Exists(_emptyHooks)) Directory.CreateDirectory(_emptyHooks);
        if (!File.Exists(_emptyFile)) File.WriteAllBytes(_emptyFile, []);
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone.
        }
    }
}
