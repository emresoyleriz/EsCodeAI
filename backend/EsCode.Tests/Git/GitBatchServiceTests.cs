using System.Text;
using EsCode.Application.Interfaces;
using EsCode.Infrastructure.Git;
using EsCode.Tests.Agent;

namespace EsCode.Tests.Git;

/// <summary>
/// The Git panel's bulk actions against real temporary repositories: stage/unstage/discard/stash several files at once
/// and stash management by reference.
/// </summary>
public sealed class GitBatchServiceTests : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly GitTestRepos _repos = new();
    private readonly AgentTestHost _host = new();
    private readonly IGitBatchService _batch;
    private readonly IGitService _git;

    public GitBatchServiceTests()
    {
        _batch = _host.Get<IGitBatchService>();
        _git = _host.Get<IGitService>();
    }

    public void Dispose()
    {
        SafeGitInvocation.UserWriteEnvironmentForTests.Value = null;
        _host.Dispose();
        _repos.Dispose();
    }

    private string Repo => _repos.ApiPath;

    /// <summary>Panel writes use the user's global config; tests use an empty one so the machine's settings do not matter.</summary>
    private void IsolateUserConfig()
    {
        var emptyGlobal = Path.Combine(_repos.BaseDir, "empty-global");
        File.WriteAllText(emptyGlobal, string.Empty, Utf8);
        SafeGitInvocation.UserWriteEnvironmentForTests.Value =
            new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = emptyGlobal, ["GIT_CONFIG_NOSYSTEM"] = "1" };
    }

    private void Write(string relativePath, string content)
    {
        var full = Path.Combine(Repo, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, Utf8);
    }

    private string Read(string relativePath) => File.ReadAllText(Path.Combine(Repo, relativePath), Utf8);

    private async Task<Dictionary<string, string>> StatusAsync()
    {
        var status = await _git.GetStatusAsync(Repo);
        return status.Changes.ToDictionary(c => c.RelativePath, c => c.IndexStatus + c.WorkTreeStatus);
    }

    [Fact]
    public async Task StagePaths_StagesOnlyTheListedFiles_IncludingNamesWithSpacesQuotesAndTurkishLetters()
    {
        IsolateUserConfig();
        // Windows does not allow '"' in file names; there the name keeps the other special characters.
        var special = OperatingSystem.IsWindows() ? "çalışma 'notu' (1).md" : "çalışma \"notu\".md";
        Write("a b.txt", "1\n");
        Write(special, "2\n");
        Write("other.txt", "3\n");

        var result = await _batch.StagePathsAsync(Repo, ["a b.txt", special]);

        Assert.True(result.Success, result.Output);
        var status = await StatusAsync();
        Assert.Equal("A ", status["a b.txt"]);
        Assert.Equal("??", status["other.txt"]);
        Assert.Contains(status, kv => kv.Value == "A " && kv.Key.Contains("çalışma", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StagePaths_TreatsGlobAndPathspecMagicAsPlainFileNames()
    {
        IsolateUserConfig();
        Write("x1.txt", "1\n");
        Write("x2.txt", "2\n");

        var glob = await _batch.StagePathsAsync(Repo, ["x*.txt"]);
        var magic = await _batch.StagePathsAsync(Repo, [":(top)x1.txt"]);

        Assert.False(glob.Success);
        Assert.False(magic.Success);
        var status = await StatusAsync();
        Assert.Equal("??", status["x1.txt"]);
        Assert.Equal("??", status["x2.txt"]);
    }

    [Fact]
    public async Task Paths_OutsideTheRepository_AreRejected()
    {
        IsolateUserConfig();
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.StagePathsAsync(Repo, ["../mobil/mobil.txt"]));
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.DiscardPathsAsync(Repo, [_repos.MobilPath + "/mobil.txt"], true));
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.StashPathsAsync(Repo, [], "x"));
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.UnstagePathsAsync(Repo, ["."]));
    }

    [Fact]
    public async Task UnstagePaths_AndUnstageAll_KeepTheWorkingTreeChanges()
    {
        IsolateUserConfig();
        Write("api.txt", "api v2\n");
        Write("new.txt", "new\n");
        Write("third.txt", "3\n");
        GitTestRepos.Git(Repo, "add", "-A");

        var one = await _batch.UnstagePathsAsync(Repo, ["api.txt", "new.txt"]);
        Assert.True(one.Success, one.Output);
        var status = await StatusAsync();
        Assert.Equal(" M", status["api.txt"]);
        Assert.Equal("??", status["new.txt"]);
        Assert.Equal("A ", status["third.txt"]);

        var all = await _batch.UnstageAllAsync(Repo);
        Assert.True(all.Success, all.Output);
        Assert.Equal("??", (await StatusAsync())["third.txt"]);
        Assert.Equal("api v2\n", Read("api.txt"));
    }

    [Fact]
    public async Task Unstage_WorksBeforeTheFirstCommit()
    {
        IsolateUserConfig();
        var fresh = Path.Combine(_repos.BaseDir, "fresh");
        Directory.CreateDirectory(fresh);
        GitTestRepos.Git(fresh, "init");
        File.WriteAllText(Path.Combine(fresh, "a.txt"), "a\n", Utf8);
        File.WriteAllText(Path.Combine(fresh, "b.txt"), "b\n", Utf8);
        GitTestRepos.Git(fresh, "add", "-A");

        Assert.True((await _batch.UnstagePathsAsync(fresh, ["a.txt"])).Success);
        Assert.Equal("?? a.txt", GitTestRepos.Git(fresh, "status", "--porcelain", "--", "a.txt"));
        Assert.True((await _batch.UnstageAllAsync(fresh)).Success);
        Assert.Equal("?? b.txt", GitTestRepos.Git(fresh, "status", "--porcelain", "--", "b.txt"));
    }

    [Fact]
    public async Task DiscardPaths_RestoresTrackedFiles_AndDeletesUntrackedOnlyWhenConfirmed()
    {
        IsolateUserConfig();
        Write("api.txt", "api v2\n");
        Write("scratch.txt", "temp\n");
        Write("newdir/inner.txt", "temp\n");
        Write("keep.txt", "untouched\n");

        var unconfirmed = await _batch.DiscardPathsAsync(Repo, ["api.txt", "scratch.txt", "newdir/"], deleteUntracked: false);
        Assert.True(unconfirmed.Success, unconfirmed.Output);
        Assert.Equal("api v1\n", Read("api.txt"));
        Assert.True(File.Exists(Path.Combine(Repo, "scratch.txt")));
        Assert.Contains("2 untracked", unconfirmed.Output, StringComparison.Ordinal);

        var onlyUntracked = await _batch.DiscardPathsAsync(Repo, ["scratch.txt"], deleteUntracked: false);
        Assert.False(onlyUntracked.Success);

        var confirmed = await _batch.DiscardPathsAsync(Repo, ["scratch.txt", "newdir/"], deleteUntracked: true);
        Assert.True(confirmed.Success, confirmed.Output);
        Assert.False(File.Exists(Path.Combine(Repo, "scratch.txt")));
        Assert.False(Directory.Exists(Path.Combine(Repo, "newdir")));
        Assert.True(File.Exists(Path.Combine(Repo, "keep.txt")));
    }

    [Fact]
    public async Task DiscardPaths_GoesBackToTheStagedVersion_AndRestoresADeletedFile()
    {
        IsolateUserConfig();
        Write("second.txt", "s\n");
        GitTestRepos.Git(Repo, "add", "second.txt");
        GitTestRepos.Git(Repo, "commit", "-m", "second");
        File.Delete(Path.Combine(Repo, "second.txt"));
        Write("api.txt", "staged\n");
        GitTestRepos.Git(Repo, "add", "api.txt");
        Write("api.txt", "staged + more\n");

        var result = await _batch.DiscardPathsAsync(Repo, ["api.txt", "second.txt"], deleteUntracked: false);

        Assert.True(result.Success, result.Output);
        Assert.Equal("staged\n", Read("api.txt"));
        Assert.Equal("s\n", Read("second.txt"));
        Assert.Equal("M ", (await StatusAsync())["api.txt"]);
    }

    [Fact]
    public async Task StashPaths_StashesOnlyTheSelectedFiles_UntrackedIncluded_UnderTheGivenName()
    {
        IsolateUserConfig();
        Write("api.txt", "api v2\n");
        Write("untracked new.txt", "u\n");
        Write("stays.txt", "stays\n");

        var result = await _batch.StashPathsAsync(Repo, ["api.txt", "untracked new.txt"], "seçilenler");

        Assert.True(result.Success, result.Output);
        Assert.Equal("api v1\n", Read("api.txt"));
        Assert.False(File.Exists(Path.Combine(Repo, "untracked new.txt")));
        Assert.True(File.Exists(Path.Combine(Repo, "stays.txt")));

        var stash = Assert.Single(await _batch.ListStashesAsync(Repo));
        Assert.Equal("stash@{0}", stash.Ref);
        Assert.Equal(0, stash.Index);
        Assert.Equal("main", stash.Branch);
        Assert.Equal("seçilenler", stash.Message);
        Assert.False(string.IsNullOrWhiteSpace(stash.RelativeDate));
    }

    [Fact]
    public async Task Stashes_CanBeAppliedPoppedAndDroppedByReference()
    {
        IsolateUserConfig();
        Write("api.txt", "first\n");
        GitTestRepos.Git(Repo, "stash", "push", "-m", "one");
        Write("api.txt", "second\n");
        GitTestRepos.Git(Repo, "stash", "push", "-m", "two");

        var list = await _batch.ListStashesAsync(Repo);
        Assert.Equal(new[] { "two", "one" }, list.Select(s => s.Message).ToArray());

        // Apply the older one: the stash stays in the list.
        var applied = await _batch.ApplyStashAsync(Repo, "stash@{1}");
        Assert.True(applied.Success, applied.Output);
        Assert.Equal("first\n", Read("api.txt"));
        Assert.Equal(2, (await _batch.ListStashesAsync(Repo)).Count);

        GitTestRepos.Git(Repo, "checkout", "--", "api.txt");
        var popped = await _batch.PopStashAsync(Repo, "stash@{0}");
        Assert.True(popped.Success, popped.Output);
        Assert.Equal("second\n", Read("api.txt"));
        Assert.Equal("one", Assert.Single(await _batch.ListStashesAsync(Repo)).Message);

        var dropped = await _batch.DropStashAsync(Repo, "stash@{0}");
        Assert.True(dropped.Success, dropped.Output);
        Assert.Empty(await _batch.ListStashesAsync(Repo));

        var missing = await _batch.DropStashAsync(Repo, "stash@{5}");
        Assert.False(missing.Success);
    }

    [Theory]
    [InlineData("stash@{-1}")]
    [InlineData("stash@{01}")]
    [InlineData("--all")]
    [InlineData("stash@{0}; rm -rf /")]
    [InlineData("HEAD")]
    [InlineData("")]
    public async Task StashCommands_RejectAnythingButStashAtN(string stashRef)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.DropStashAsync(Repo, stashRef));
        await Assert.ThrowsAsync<ArgumentException>(() => _batch.ApplyStashAsync(Repo, stashRef));
    }

    [Fact]
    public void StashListParser_ReadsBranchMessageAndDate()
    {
        var entries = GitStashListParser.Parse(
            "stash@{0}\u001fOn feature/x: my work\u001f2 minutes ago\r\n" +
            "stash@{1}\u001fWIP on main: 1a2b3c4 initial\u001f3 days ago\n" +
            "garbage line\n");

        Assert.Equal(2, entries.Count);
        Assert.Equal(("feature/x", "my work", "2 minutes ago"), (entries[0].Branch, entries[0].Message, entries[0].RelativeDate));
        Assert.Equal(("main", "1a2b3c4 initial", 1), (entries[1].Branch, entries[1].Message, entries[1].Index));
    }
}
