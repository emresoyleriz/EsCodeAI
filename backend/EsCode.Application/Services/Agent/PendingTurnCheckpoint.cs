using EsCode.Application.Models;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// The restore point of a turn, captured in parallel with the first model round (a first snapshot of large
/// folders can take a while). It is published once, before the first tool runs; while tools wait for a slow snapshot
/// the user is told why (<c>checkpoint_wait</c>) instead of seeing "thinking" with no explanation.
/// </summary>
public sealed class PendingTurnCheckpoint(Task<CheckpointCaptureResult> capture)
{
    private static readonly TimeSpan WaitNoticeAfter = TimeSpan.FromSeconds(3);

    public const string WaitNotice =
        "Geri dönüş noktası hazırlanıyor… Büyük klasörlerde ilk seferde biraz sürebilir; " +
        "araçlar o bitince çalışacak. Sonraki mesajlarda yalnızca değişen dosyalar okunur.";

    private Task<CheckpointCaptureResult>? _capture = capture;

    /// <summary>The checkpoint (or notice) event the first time; nothing after that.</summary>
    public async IAsyncEnumerable<AgentStreamEvent> PublishWhenReadyAsync()
    {
        if (_capture is null) yield break;
        var pending = _capture;
        _capture = null;

        if (!pending.IsCompleted && !await FinishesWithinAsync(pending, WaitNoticeAfter))
        {
            yield return new AgentStreamEvent("checkpoint_wait", Text: WaitNotice);
        }

        var result = await pending;
        if (result.Checkpoint is not null)
        {
            yield return new AgentStreamEvent("checkpoint", MessageId: result.Checkpoint.MessageId, Checkpoint: result.Checkpoint);
        }
        else if (result.Notice is not null)
        {
            yield return new AgentStreamEvent("notice", Text: result.Notice);
        }
    }

    /// <summary>
    /// For a stopped turn: the checkpoint event if the snapshot is done within a few seconds; otherwise nothing (the
    /// snapshot still finishes in the background and appears in the list), so stopping never waits for it.
    /// </summary>
    public async IAsyncEnumerable<AgentStreamEvent> PublishIfReadyAsync()
    {
        if (_capture is null || !await FinishesWithinAsync(_capture, StopWaitLimit)) yield break;
        await foreach (var evt in PublishWhenReadyAsync())
        {
            yield return evt;
        }
    }

    private static readonly TimeSpan StopWaitLimit = TimeSpan.FromSeconds(10);

    private static async Task<bool> FinishesWithinAsync(Task task, TimeSpan limit)
    {
        try
        {
            await task.WaitAsync(limit);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }
}
