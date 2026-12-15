using System.Text;
using System.Text.RegularExpressions;

namespace EsCode.Infrastructure.Checkpoints;

/// <summary>
/// The shadow Git repository of one workspace root. It lives in the checkpoint store, uses the root only as an
/// explicit work tree, and never reads or writes the project's own <c>.git</c>. Its <c>info/attributes</c>
/// switches off every content conversion (line endings, filters, ident), so blobs are the files byte for byte.
/// </summary>
public sealed partial class ShadowRepository
{
    private const string NoConversionAttributes =
        "# Written by EsCode: snapshots store files byte for byte and never run filter drivers.\n" +
        "* -text -eol -filter -ident -working-tree-encoding -diff -merge -export-subst\n";

    private readonly ShadowGitRunner _git;
    private readonly CheckpointStoreOptions _options;

    /// <summary>The root with every symbolic link resolved.</summary>
    public string RootPath { get; }
    public string StoreDirectory { get; }
    public string GitDir { get; }
    public string Key { get; }

    public ShadowRepository(ShadowGitRunner git, CheckpointStoreOptions options, string realRootPath, string key)
    {
        _git = git;
        _options = options;
        RootPath = realRootPath;
        Key = key;
        StoreDirectory = Path.Combine(options.RootDirectory, key);
        GitDir = Path.Combine(StoreDirectory, "repo.git");
    }

    [GeneratedRegex("^[0-9a-f]{40,64}$")]
    private static partial Regex ObjectName();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex CheckpointId();

    public static bool IsObjectName(string value) => ObjectName().IsMatch(value);

    private ShadowGitTarget WorkTreeTarget => new(GitDir, RootPath);
    private ShadowGitTarget ObjectsTarget => new(GitDir);

    public async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(GitDir, "objects")))
        {
            Directory.CreateDirectory(StoreDirectory);
            // An empty template: no sample hooks or anything else is copied into the shadow repository.
            (await _git.RunAsync(ObjectsTarget, ["init", "--quiet", "--bare", "--template=", GitDir], null, ct)).EnsureSuccess();
            await File.WriteAllTextAsync(Path.Combine(StoreDirectory, "workspace.txt"), RootPath + "\n", ct);
        }

        var info = Path.Combine(GitDir, "info");
        Directory.CreateDirectory(info);
        await WriteIfDifferentAsync(Path.Combine(info, "exclude"), CheckpointPathRules.ExcludeFileContent, ct);
        await WriteIfDifferentAsync(Path.Combine(info, "attributes"), NoConversionAttributes, ct);
    }

    /// <summary>
    /// Records the current state of the root as a parentless commit. Git applies the project's <c>.gitignore</c>
    /// files; nested repositories, protected paths and files over the size cap are left out here.
    /// </summary>
    public async Task<ShadowSnapshot> SnapshotAsync(CancellationToken ct)
    {
        await EnsureInitializedAsync(ct);

        var listed = (await _git.RunAsync(WorkTreeTarget, ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], null, _options.SnapshotGitTimeout, ct))
            .EnsureSuccess().Entries;
        var ignoredTracked = (await _git.RunAsync(WorkTreeTarget, ["ls-files", "-z", "--cached", "--ignored", "--exclude-standard"], null, _options.SnapshotGitTimeout, ct))
            .EnsureSuccess().Entries.ToHashSet(StringComparer.Ordinal);

        // update-index --add opens and hashes every file it is given, changed or not. With the whole workspace listed,
        // each turn read every file of every root again; on OneDrive (files on demand) that downloaded the workspace
        // and a multi-root turn sat on "thinking" for minutes. Only paths that are new to the shadow index or whose
        // stat no longer matches it are handed over: --refresh compares stat data only (racily clean entries are
        // checked by content, as git always does).
        await _git.RunAsync(WorkTreeTarget, ["update-index", "-q", "--refresh"], null, _options.SnapshotGitTimeout, ct);
        var changed = (await _git.RunAsync(WorkTreeTarget, ["diff-files", "-z", "--name-only"], null, _options.SnapshotGitTimeout, ct))
            .EnsureSuccess().Entries.ToHashSet(StringComparer.Ordinal);
        var indexed = (await _git.RunAsync(WorkTreeTarget, ["ls-files", "-z", "--cached"], null, _options.SnapshotGitTimeout, ct))
            .EnsureSuccess().Entries.ToHashSet(StringComparer.Ordinal);

        var keep = new List<string>();
        var drop = new List<string>();
        int fileCount = 0;
        var beyondLink = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var path in listed.Distinct(StringComparer.Ordinal))
        {
            // A trailing slash is a nested repository: never snapshotted.
            if (path.EndsWith('/')) continue;

            if (ignoredTracked.Contains(path) || !CheckpointPathRules.IsSafeRelativePath(path) || CheckpointPathRules.IsProtected(path))
            {
                drop.Add(path);
                continue;
            }

            // Below a folder that is now a symbolic link: the file itself is gone, whatever the link shows there.
            if (IsBeyondLink(path, beyondLink))
            {
                drop.Add(path);
                continue;
            }

            var info = new FileInfo(Path.Combine(RootPath, path.Replace('/', Path.DirectorySeparatorChar)));
            if (info.LinkTarget is not null)
            {
                keep.Add(path);
                fileCount++;
            }
            else if (!info.Exists)
            {
                // Deleted since the last snapshot (or replaced by a folder): update-index --remove drops it.
                keep.Add(path);
            }
            else if (info.Length > _options.MaxFileBytes)
            {
                drop.Add(path);
            }
            else
            {
                // Unchanged since the last snapshot: already in the shadow index as it is now.
                if (!indexed.Contains(path) || changed.Contains(path)) keep.Add(path);
                fileCount++;
            }
        }

        if (keep.Count > 0)
        {
            (await _git.RunAsync(WorkTreeTarget, ["update-index", "-z", "--add", "--remove", "--replace", "--stdin"], NulList(keep), _options.SnapshotGitTimeout, ct))
                .EnsureSuccess();
        }
        if (drop.Count > 0)
        {
            (await _git.RunAsync(WorkTreeTarget, ["update-index", "-z", "--force-remove", "--stdin"], NulList(drop), _options.SnapshotGitTimeout, ct))
                .EnsureSuccess();
        }

        var tree = (await _git.RunAsync(ObjectsTarget, ["write-tree"], null, ct)).EnsureSuccess().Text;
        var commit = (await _git.RunAsync(ObjectsTarget, ["commit-tree", tree, "-m", "EsCode checkpoint"], null, ct)).EnsureSuccess().Text;
        if (!IsObjectName(commit)) throw new ShadowGitException("git commit-tree returned no commit.");
        return new ShadowSnapshot(commit, fileCount);
    }

    /// <summary>True when a parent folder of the path is a symbolic link; answers are cached per folder.</summary>
    private bool IsBeyondLink(string path, Dictionary<string, bool> cache)
    {
        int slash = path.LastIndexOf('/');
        if (slash < 0) return false;
        var directory = path[..slash];
        if (cache.TryGetValue(directory, out var known)) return known;

        bool result = IsBeyondLink(directory, cache)
            || RestorePlanner.IsLink(Path.Combine(RootPath, directory.Replace('/', Path.DirectorySeparatorChar)));
        cache[directory] = result;
        return result;
    }

    /// <summary>What turns the tree of <paramref name="fromCommit"/> into the tree of <paramref name="toCommit"/>.</summary>
    public async Task<List<ShadowRawChange>> DiffAsync(string fromCommit, string toCommit, CancellationToken ct)
    {
        RequireObjectName(fromCommit);
        RequireObjectName(toCommit);
        var entries = (await _git.RunAsync(
            ObjectsTarget, ["diff-tree", "-r", "-z", "--raw", "--no-renames", "--no-abbrev", fromCommit, toCommit], null, ct))
            .EnsureSuccess().Entries;

        var changes = new List<ShadowRawChange>();
        for (int i = 0; i + 1 < entries.Count; i += 2)
        {
            // ":<old mode> <new mode> <old sha> <new sha> <status>" followed by the path.
            var fields = entries[i].TrimStart(':').Split(' ');
            if (fields.Length < 5 || fields[4].Length == 0) throw new ShadowGitException("Unexpected git diff-tree output.");
            changes.Add(new ShadowRawChange(fields[4][0], fields[0], fields[1], fields[3], entries[i + 1]));
        }
        return changes;
    }

    /// <summary>
    /// Writes the given files of <paramref name="commit"/> below <paramref name="filesDirectory"/> (a staging
    /// folder inside the checkpoint store, never the workspace), using a throwaway index.
    /// </summary>
    public async Task StageAsync(string commit, IReadOnlyCollection<string> paths, string stagingDirectory, string filesDirectory, CancellationToken ct)
    {
        RequireObjectName(commit);
        Directory.CreateDirectory(filesDirectory);
        if (paths.Count == 0) return;

        var target = new ShadowGitTarget(GitDir, filesDirectory, Path.Combine(stagingDirectory, "index-" + Guid.NewGuid().ToString("N")));
        (await _git.RunAsync(target, ["read-tree", commit], null, ct)).EnsureSuccess();
        (await _git.RunAsync(target, ["checkout-index", "-z", "--force", "--stdin"], NulList(paths), ct)).EnsureSuccess();
    }

    /// <summary>
    /// Of <paramref name="candidates"/>, the paths that the <c>.gitignore</c> files stored in
    /// <paramref name="commit"/> ignore. Those rules are evaluated in a scratch folder, not in the workspace.
    /// </summary>
    public async Task<HashSet<string>> IgnoredByRulesOfAsync(string commit, IReadOnlyCollection<string> candidates, string stagingDirectory, CancellationToken ct)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        if (candidates.Count == 0) return ignored;
        RequireObjectName(commit);

        var ignoreFiles = new List<string>();
        foreach (var entry in (await _git.RunAsync(ObjectsTarget, ["ls-tree", "-r", "-z", commit], null, ct)).EnsureSuccess().Entries)
        {
            // "<mode> <type> <sha>\t<path>"; only regular files, never a symbolic link named .gitignore.
            int tab = entry.IndexOf('\t');
            if (tab < 0 || !entry.StartsWith("100", StringComparison.Ordinal)) continue;
            var path = entry[(tab + 1)..];
            if (path == ".gitignore" || path.EndsWith("/.gitignore", StringComparison.Ordinal)) ignoreFiles.Add(path);
        }
        if (ignoreFiles.Count == 0) return ignored;

        var rulesDirectory = Path.Combine(stagingDirectory, "rules-" + Guid.NewGuid().ToString("N"));
        await StageAsync(commit, ignoreFiles, stagingDirectory, rulesDirectory, ct);
        var result = await _git.RunAsync(
            new ShadowGitTarget(GitDir, rulesDirectory), ["check-ignore", "-z", "--stdin", "--no-index"], NulList(candidates), ct);
        if (result.ExitCode is not (0 or 1)) result.EnsureSuccess();

        ignored.UnionWith(result.Entries);
        return ignored;
    }

    public async Task<byte[]> ReadBlobAsync(string sha, CancellationToken ct)
    {
        RequireObjectName(sha);
        return (await _git.RunAsync(ObjectsTarget, ["cat-file", "blob", sha], null, ct)).EnsureSuccess().StdOut;
    }

    public async Task<bool> CommitExistsAsync(string commit, CancellationToken ct)
    {
        if (!IsObjectName(commit) || !Directory.Exists(Path.Combine(GitDir, "objects"))) return false;
        return (await _git.RunAsync(ObjectsTarget, ["cat-file", "-e", commit + "^{commit}"], null, ct)).ExitCode == 0;
    }

    /// <summary>Keeps the snapshot alive: only commits reachable from a checkpoint ref survive garbage collection.</summary>
    public async Task SetRefAsync(string checkpointId, string commit, CancellationToken ct)
    {
        RequireObjectName(commit);
        (await _git.RunAsync(ObjectsTarget, ["update-ref", RefName(checkpointId), commit], null, ct)).EnsureSuccess();
    }

    public async Task DeleteRefAsync(string checkpointId, CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(GitDir, "objects"))) return;
        await _git.RunAsync(ObjectsTarget, ["update-ref", "-d", RefName(checkpointId)], null, ct);
    }

    /// <summary>Drops every object no checkpoint refers to any more.</summary>
    public async Task CollectGarbageAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(GitDir, "objects"))) return;
        await _git.RunAsync(ObjectsTarget, ["gc", "--quiet", "--prune=now"], null, ct);
    }

    private static string RefName(string checkpointId)
    {
        if (!CheckpointId().IsMatch(checkpointId)) throw new ShadowGitException("Invalid checkpoint id.");
        return "refs/checkpoints/" + checkpointId;
    }

    private static void RequireObjectName(string value)
    {
        if (!IsObjectName(value)) throw new ShadowGitException("Invalid Git object name.");
    }

    private static byte[] NulList(IEnumerable<string> paths) => Encoding.UTF8.GetBytes(string.Join('\0', paths) + "\0");

    private static async Task WriteIfDifferentAsync(string path, string content, CancellationToken ct)
    {
        if (File.Exists(path) && await File.ReadAllTextAsync(path, ct) == content) return;
        await File.WriteAllTextAsync(path, content, ct);
    }
}
