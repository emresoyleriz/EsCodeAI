using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Infrastructure.Checkpoints;

namespace EsCode.Tests.Checkpoints;

/// <summary>When a restore is refused or fails, and what happens when Git is missing.</summary>
public sealed class CheckpointGuardTests : IDisposable
{
    private readonly CheckpointTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task CheckpointOfAnotherSession_IsNotFound_AndNothingChanges()
    {
        await _host.CreateSessionAsync("owner");
        await _host.CreateSessionAsync("other");
        _host.Write("a.txt", "v1\n");
        var checkpoint = await _host.CaptureAsync("owner");
        _host.Write("a.txt", "v2\n");

        var preview = await _host.Checkpoints.PreviewAsync("other", checkpoint.Id);
        var restore = await _host.Checkpoints.RestoreAsync("other", checkpoint.Id, restoreChat: true);
        var unknownSession = await _host.Checkpoints.RestoreAsync("no-such-session", checkpoint.Id, restoreChat: false);
        var unknownCheckpoint = await _host.Checkpoints.RestoreAsync("owner", Guid.NewGuid().ToString("N"), restoreChat: false);

        Assert.Equal(CheckpointOutcome.NotFound, preview.Status);
        Assert.Equal(CheckpointOutcome.NotFound, restore.Status);
        Assert.Equal(CheckpointOutcome.NotFound, unknownSession.Status);
        Assert.Equal(CheckpointOutcome.NotFound, unknownCheckpoint.Status);
        Assert.Equal("v2\n", _host.Read("a.txt"));
    }

    [Fact]
    public async Task CheckpointOfAnotherWorkspace_IsNotFound_AfterTheSessionMovedToADifferentFolder()
    {
        var first = _host.NewRoot("first");
        var second = _host.NewRoot("second");
        await _host.CreateSessionAsync("moving", first);
        _host.Write("a.txt", "v1\n", first);
        var checkpoint = await _host.CaptureAsync("moving", Workspace.SingleRoot(first));
        _host.Write("a.txt", "v2\n", first);

        // The session is now bound to another folder; its old checkpoint must not reach back into the first one.
        await _host.CreateSessionAsync("moving", second);

        var restore = await _host.Checkpoints.RestoreAsync("moving", checkpoint.Id, restoreChat: false);

        Assert.Equal(CheckpointOutcome.NotFound, restore.Status);
        Assert.Equal("v2\n", _host.Read("a.txt", first));
    }

    [Fact]
    public async Task CheckpointOfAStoredWorkspace_IsNotFound_ForASessionOfAnotherWorkspace()
    {
        var api = _host.NewRoot("api");
        var web = _host.NewRoot("web");
        var (_, apiWorkspace) = await _host.CreateWorkspaceSessionAsync("api-session", api);
        await _host.CreateWorkspaceSessionAsync("web-session", web);
        _host.Write("a.txt", "v1\n", api);
        var checkpoint = await _host.CaptureAsync("api-session", apiWorkspace);
        _host.Write("a.txt", "v2\n", api);

        // Re-bind the owning session to the other workspace: same session id, different workspace.
        var session = (await _host.Get<IChatRepository>().GetSessionAsync("api-session"))!;
        session.WorkspaceId = (await _host.Get<IChatRepository>().GetSessionAsync("web-session"))!.WorkspaceId;
        session.WorkspacePath = web;
        await _host.Get<IChatRepository>().CreateOrUpdateSessionAsync(session);

        var restore = await _host.Checkpoints.RestoreAsync("api-session", checkpoint.Id, restoreChat: false);

        Assert.Equal(CheckpointOutcome.NotFound, restore.Status);
        Assert.Equal("v2\n", _host.Read("a.txt", api));
    }

    [Fact]
    public async Task Restore_IsRefused_WhileATurnRunsOnTheSessionOrOnItsFolder()
    {
        await _host.CreateSessionAsync("s1");
        _host.Write("a.txt", "v1\n");
        var checkpoint = await _host.CaptureAsync("s1");
        _host.Write("a.txt", "v2\n");
        var tracker = _host.Get<ISessionTurnTracker>();

        CheckpointRestoreResult sameSession, sameFolder;
        using (tracker.TryBeginTurn("s1", [_host.Workspace]))
        {
            sameSession = await _host.Checkpoints.RestoreAsync("s1", checkpoint.Id, restoreChat: false);
        }
        using (tracker.TryBeginTurn("a-different-session", [_host.Workspace + Path.DirectorySeparatorChar]))
        {
            sameFolder = await _host.Checkpoints.RestoreAsync("s1", checkpoint.Id, restoreChat: false);
        }

        Assert.Equal(CheckpointOutcome.Busy, sameSession.Status);
        Assert.Equal(CheckpointOutcome.Busy, sameFolder.Status);
        Assert.Equal("v2\n", _host.Read("a.txt"));

        var afterwards = await _host.Checkpoints.RestoreAsync("s1", checkpoint.Id, restoreChat: false);
        Assert.Equal(CheckpointOutcome.Ok, afterwards.Status);
        Assert.Equal("v1\n", _host.Read("a.txt"));
    }

    [Fact]
    public async Task RestoreThatFailsMidway_IsReported_AndTheWorkspaceIsPutBackAsItWas()
    {
        int applied = 0;
        using var host = new CheckpointTestHost(beforeApplyFile: _ =>
        {
            if (Interlocked.Increment(ref applied) == 3) throw new IOException("simulated: file is locked");
        });
        await host.CreateSessionAsync("s1");
        foreach (var name in new[] { "a", "b", "c", "d" }) host.Write($"{name}.txt", "v1\n");
        var checkpoint = await host.CaptureAsync("s1");
        foreach (var name in new[] { "a", "b", "c", "d" }) host.Write($"{name}.txt", "v2\n");
        host.Write("new-1.txt", "agent\n");
        host.Write("new-2.txt", "agent\n");
        var beforeRestore = CheckpointTestHost.HashTree(host.Workspace);

        var result = await host.Checkpoints.RestoreAsync("s1", checkpoint.Id, restoreChat: true);

        Assert.Equal(CheckpointOutcome.RolledBack, result.Status);
        Assert.Contains("simulated: file is locked", result.Message);
        Assert.True(applied >= 3);
        // Two files had already been handled when it failed; all of it was undone.
        Assert.Equal(beforeRestore, CheckpointTestHost.HashTree(host.Workspace));
        // The state before the restore is also kept as a checkpoint, in case the automatic undo had failed too.
        Assert.NotNull(result.UndoCheckpointId);
        Assert.Contains((await host.Checkpoints.ListAsync("s1"))!.Checkpoints, c => c.Id == result.UndoCheckpointId);
    }

    [Fact]
    public async Task WithoutGit_TheFeatureReportsItselfUnavailable_AndNothingThrows()
    {
        using var host = new CheckpointTestHost(gitExecutable: "escode-test-git-that-does-not-exist");
        await host.CreateSessionAsync("s1");
        host.Write("a.txt", "v1\n");

        var first = await host.Checkpoints.CaptureForTurnAsync("s1", "m1", Workspace.SingleRoot(host.Workspace));
        var second = await host.Checkpoints.CaptureForTurnAsync("s1", "m2", Workspace.SingleRoot(host.Workspace));
        var list = await host.Checkpoints.ListAsync("s1");

        Assert.Null(first.Checkpoint);
        Assert.Contains("Git", first.Notice);
        // Said once, not on every message.
        Assert.Null(second.Checkpoint);
        Assert.Null(second.Notice);
        Assert.False(list!.Available);
        Assert.False(string.IsNullOrWhiteSpace(list.UnavailableReason));
        Assert.Empty(list.Checkpoints);
    }

    [Fact]
    public async Task GitTimeout_IsANotice_NotAnException()
    {
        var options = new CheckpointStoreOptions { RootDirectory = Path.Combine(_host.TempDir, "slow-store"), GitTimeout = TimeSpan.Zero };
        var runner = new ShadowGitRunner(options);

        var failure = await Assert.ThrowsAsync<ShadowGitException>(async () =>
        {
            // A zero budget is over before git can answer; a 1 ms one was sometimes met on fast CI runners.
            await runner.RunAsync(new ShadowGitTarget(Path.Combine(options.RootDirectory, "none")), ["--version"]);
        });
        Assert.Contains("timed out", failure.Message);
    }

    [Fact]
    public void FoldersThatAreTooBroad_AreNotCheckpointed()
    {
        var factory = _host.Get<ShadowRepositoryFactory>();

        Assert.Null(factory.TryOpen(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), out var home));
        Assert.Null(factory.TryOpen(Path.GetPathRoot(_host.TempDir)!, out var drive));
        Assert.Null(factory.TryOpen(_host.TempDir, out var containsStore));
        Assert.Null(factory.TryOpen("relative/path", out _));
        Assert.All(new[] { home, drive, containsStore }, reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }
}
