using EsCode.Application.Models;

namespace EsCode.Tests.Checkpoints;

/// <summary>
/// A turn's snapshot must not read files that did not change since the last one. Every turn used to hand the whole
/// file list to git, which opened every file of every root again; on OneDrive (files on demand) that downloaded the
/// workspace each turn and a multi-root turn sat on "thinking" for minutes.
/// </summary>
public sealed class CheckpointIncrementalSnapshotTests : IDisposable
{
    private readonly CheckpointTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task SecondSnapshot_DoesNotOpenUnchangedFiles()
    {
        if (OperatingSystem.IsWindows()) return; // file modes are how the test notices a read
        await _host.CreateSessionAsync("s1");
        _host.Write("unchanged.txt", "same content\n");
        _host.Write("edited.txt", "v1\n");
        await Task.Delay(1100); // older than the shadow index, so not "racily clean" (git would re-read it)
        var first = await _host.CaptureAsync("s1");

        // A read of this file now fails: the snapshot below succeeds only if it does not open it. (chmod changes the
        // file's change time, as sync clients do; snapshots ignore change times.)
        var unchanged = CheckpointTestHost.PathIn(_host.Workspace, "unchanged.txt");
        var mtime = File.GetLastWriteTimeUtc(unchanged);
        File.SetUnixFileMode(unchanged, UnixFileMode.None);
        File.SetLastWriteTimeUtc(unchanged, mtime);
        try
        {
            await Task.Delay(1100); // the edit below must not be racily clean
            _host.Write("edited.txt", "v2 changed\n");
            _host.Write("new.txt", "new\n");

            var second = await _host.CaptureAsync("s1");

            Assert.NotEqual(first.CommitHash, second.CommitHash);
            Assert.Equal(3, second.FileCount);
            Assert.Equal("v2 changed", _host.ShadowGit(null, "show", second.CommitHash + ":edited.txt"));
            Assert.Equal("new", _host.ShadowGit(null, "show", second.CommitHash + ":new.txt"));
            Assert.Equal("same content", _host.ShadowGit(null, "show", second.CommitHash + ":unchanged.txt"));
        }
        finally
        {
            File.SetUnixFileMode(unchanged, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public async Task Snapshot_StillPicksUpEditsDeletionsAndNewFiles()
    {
        await _host.CreateSessionAsync("s1");
        _host.Write("a.txt", "a1\n");
        _host.Write("b.txt", "b1\n");
        await _host.CaptureAsync("s1");

        await Task.Delay(1100);
        _host.Write("a.txt", "a2 longer\n");
        _host.Delete("b.txt");
        _host.Write("c.txt", "c1\n");
        var second = await _host.CaptureAsync("s1");

        Assert.Equal("a2 longer", _host.ShadowGit(null, "show", second.CommitHash + ":a.txt"));
        Assert.Equal("c1", _host.ShadowGit(null, "show", second.CommitHash + ":c.txt"));
        Assert.Throws<InvalidOperationException>(() => _host.ShadowGit(null, "cat-file", "-e", second.CommitHash + ":b.txt"));

        // Restoring the second checkpoint after more edits gives exactly its state back.
        _host.Write("a.txt", "a3\n");
        Assert.Equal(CheckpointOutcome.Ok, (await _host.Checkpoints.RestoreAsync("s1", second.Id, false)).Status);
        Assert.Equal("a2 longer\n", _host.Read("a.txt"));
        Assert.False(_host.Exists("b.txt"));
    }
}
