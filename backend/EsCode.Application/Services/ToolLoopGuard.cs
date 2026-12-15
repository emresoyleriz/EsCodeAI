using System.Security.Cryptography;
using System.Text;
using EsCode.Application.Services.Agent;
using EsCode.Application.Services.Agent.Todos;

namespace EsCode.Application.Services;

/// <summary>
/// Distinguishes productive multi-step coding progress from genuine stuck/infinite tool loops.
/// Allows long multi-file builds to run to completion while breaking deadlocks immediately.
/// </summary>
public sealed class ToolLoopGuard
{
    private readonly Dictionary<string, int> _exactCallCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _sameFailureOutputCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _fileContentHashesSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _fileOscillationCount = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _perFileWriteCounts = new(StringComparer.OrdinalIgnoreCase);

    private readonly TurnLimits _limits;
    private int _workspaceRevision;
    private int _consecutiveFailures;
    private int _deniedCalls;
    private int _iterationsSinceLastDistinctAction;

    public ToolLoopGuard(TurnLimits? limits = null) => _limits = limits ?? TurnLimits.Default;

    public bool IsStuck { get; private set; }
    public string? StuckReason { get; private set; }
    /// <summary>Machine-readable counterpart of <see cref="StuckReason"/>: one of <see cref="TurnStopReasons"/>.</summary>
    public string? StuckKind { get; private set; }
    /// <summary>One-shot recovery hint injected before a repeated tool call hits the hard loop ceiling.</summary>
    public string? SoftRecoveryHint { get; private set; }
    public bool BatchWriteCircuitBroken { get; private set; }
    public bool HasRecentForwardProgress => !IsStuck && _iterationsSinceLastDistinctAction < 4;
    public int TotalDistinctActions { get; private set; }

    public string? ConsumeSoftRecoveryHint()
    {
        var hint = SoftRecoveryHint;
        SoftRecoveryHint = null;
        return hint;
    }

    public void RecordIterationCalls(
        IReadOnlyList<(string ToolName, string ArgumentsJson, bool Allowed, bool Success, string? ModifiedPath, string? ProposedSha256)> outcomes)
    {
        var adapted = outcomes
            .Select(o => (o.ToolName, o.ArgumentsJson, o.Allowed, o.Success, o.ModifiedPath, o.ProposedSha256, (string?)null))
            .ToList();
        RecordIterationCalls(adapted);
    }

    public void RecordIterationCalls(
        IReadOnlyList<(string ToolName, string ArgumentsJson, bool Allowed, bool Success, string? ModifiedPath, string? ProposedSha256, string? ResultContent)> outcomes)
    {
        if (outcomes.Count == 0)
        {
            _iterationsSinceLastDistinctAction++;
            return;
        }

        bool madeDistinctProgressThisIteration = false;

        foreach (var item in outcomes)
        {
            // The to-do list is bookkeeping: a successful update is neither progress nor a repeated action, so a
            // round of only list updates counts as a round without progress, and re-sending the same list between
            // real steps never trips the repeated-call rule. A rejected update still counts as a failed call.
            if (item.Allowed && item.Success && TodoTurnUpdate.IsTodoTool(item.ToolName))
            {
                continue;
            }

            // Advance workspace revision whenever a file is successfully created/modified so subsequent
            // build/test/read verification calls (e.g. edit -> npm run build -> fix -> npm run build) are
            // recognized as genuine forward progress rather than repeated identical calls!
            if (!string.IsNullOrWhiteSpace(item.ModifiedPath) && item.Success)
            {
                _workspaceRevision++;
            }

            string normalizedArgs = ToolCallSignature.NormalizeArguments(item.ArgumentsJson);
            string callSignature = $"{item.ToolName.ToLowerInvariant()}::{ComputeShortHash(normalizedArgs)}::{item.Success}::rev{_workspaceRevision}";

            _exactCallCounts.TryGetValue(callSignature, out int prevCount);
            int newCount = prevCount + 1;
            _exactCallCounts[callSignature] = newCount;

            if (newCount == 1 && item.Allowed && item.Success)
            {
                madeDistinctProgressThisIteration = true;
                TotalDistinctActions++;
            }

            // Rule 1: Exact same tool + identical arguments repeated >= 3 times WITHOUT any intervening file edits.
            // The count is per turn, not per streak, so A/B/A/B/A alternation trips it as well.
            if (newCount >= _limits.MaxRepeatedToolCalls)
            {
                TriggerStuck(TurnStopReasons.RepeatedToolCall, $"Sonsuz döngü koruması: '{item.ToolName}' aracı aynı parametrelerle art arda {newCount} kez tekrarlandı.");
                return;
            }
            if (newCount == _limits.MaxRepeatedToolCalls - 1)
            {
                if (item.ToolName.Equals("batch_write_files", StringComparison.OrdinalIgnoreCase))
                {
                    BatchWriteCircuitBroken = true;
                    SoftRecoveryHint =
                        "SYSTEM RECOVERY: You already called 'batch_write_files' twice with the same arguments. " +
                        "Do NOT call 'batch_write_files' again! Switch to calling 'write_file' for ONE file at a time (starting with the next uncreated file).";
                }
                else
                {
                    SoftRecoveryHint =
                        $"SYSTEM RECOVERY: You already called '{item.ToolName}' twice with identical arguments. " +
                        "Do NOT repeat the exact same call — change your parameters, try a different tool, or move on to the next step.";
                }
            }

            // Rule 1b: Even across file edits, if a failing command (e.g. npm run build) keeps producing the
            // EXACT same error output 3 times in a row, the model is failing to resolve the underlying error.
            if (!item.Success && !string.IsNullOrWhiteSpace(item.ResultContent))
            {
                var normalizedErr = NormalizeErrorOutputForComparison(item.ResultContent);
                var failKey = $"{item.ToolName.ToLowerInvariant()}::{ComputeShortHash(normalizedArgs)}::{ComputeShortHash(normalizedErr)}";
                _sameFailureOutputCounts.TryGetValue(failKey, out int sameFailCount);
                sameFailCount++;
                _sameFailureOutputCounts[failKey] = sameFailCount;

                if (sameFailCount >= 3)
                {
                    TriggerStuck(TurnStopReasons.RepeatedFailure, $"Kısır döngü koruması: '{item.ToolName}' aracı 3 kez birebir aynı hatayı üretti ve ilerleme sağlanamadı.");
                    return;
                }
            }
            else if (item.Success && item.ToolName.Equals("run_terminal", StringComparison.OrdinalIgnoreCase))
            {
                _sameFailureOutputCounts.Clear();
            }

            // Rule 2: Consecutive tool failures / permission denials (>= 4 in a row without a single success)
            if (!item.Allowed || !item.Success)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= 4)
                {
                    TriggerStuck(TurnStopReasons.ToolFailures, $"Kısır döngü koruması: Art arda {_consecutiveFailures} araç çağrısı başarısız oldu ('{item.ToolName}').");
                    return;
                }
            }
            else
            {
                _consecutiveFailures = 0;
            }

            // Rule 2b: Denied calls add up over the whole turn. A successful read next to every denied write
            // resets the streak above, so without this a model could keep asking for a forbidden tool forever.
            if (!item.Allowed)
            {
                _deniedCalls++;
                if (_deniedCalls >= _limits.MaxDeniedToolCalls)
                {
                    TriggerStuck(
                        TurnStopReasons.DeniedTools,
                        $"Kısır döngü koruması: Bu turda {_deniedCalls} araç çağrısı izin verilmediği için reddedildi ('{item.ToolName}').");
                    return;
                }
            }

            // Rule 3: File edit oscillation (A -> B -> A -> B) or excessive single-file thrashing
            if (!string.IsNullOrWhiteSpace(item.ModifiedPath) && item.Success)
            {
                _perFileWriteCounts.TryGetValue(item.ModifiedPath, out int writes);
                writes++;
                _perFileWriteCounts[item.ModifiedPath] = writes;

                if (!string.IsNullOrWhiteSpace(item.ProposedSha256))
                {
                    if (!_fileContentHashesSeen.TryGetValue(item.ModifiedPath, out var seenHashes))
                    {
                        seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        _fileContentHashesSeen[item.ModifiedPath] = seenHashes;
                    }

                    if (!seenHashes.Add(item.ProposedSha256))
                    {
                        // Re-wrote the exact same content hash seen earlier in this turn!
                        _fileOscillationCount.TryGetValue(item.ModifiedPath, out int osc);
                        osc++;
                        _fileOscillationCount[item.ModifiedPath] = osc;
                        if (osc >= 2)
                        {
                            TriggerStuck(TurnStopReasons.FileOscillation, $"Salınımlı döngü koruması: '{item.ModifiedPath}' dosyası daha önce denenen aynı içeriğe tekrar geri döndürüldü.");
                            return;
                        }
                    }
                    else
                    {
                        madeDistinctProgressThisIteration = true;
                    }
                }

                if (writes >= 8 && _perFileWriteCounts.Count == 1)
                {
                    TriggerStuck(TurnStopReasons.FileOscillation, $"Tek dosya döngü koruması: '{item.ModifiedPath}' tek turda {writes} kez yeniden yazıldı.");
                    return;
                }
            }
        }

        if (madeDistinctProgressThisIteration)
        {
            _iterationsSinceLastDistinctAction = 0;
        }
        else
        {
            _iterationsSinceLastDistinctAction++;
            if (_iterationsSinceLastDistinctAction >= _limits.MaxNoProgressRounds)
            {
                TriggerStuck(TurnStopReasons.NoProgress, $"İlerleme durdu: Son {_limits.MaxNoProgressRounds} araç turunda yeni bir dosya veya farklı bir okuma/yazma ilerlemesi üretilemedi.");
            }
        }
    }

    private static string NormalizeErrorOutputForComparison(string output)
    {
        // Strip millisecond timings like "(1635ms)" so identical compiler errors hash identically
        var cleaned = System.Text.RegularExpressions.Regex.Replace(output, @"\(\d+ms\)", "(0ms)");
        return cleaned.Trim();
    }

    private void TriggerStuck(string kind, string reason)
    {
        IsStuck = true;
        StuckKind = kind;
        StuckReason = reason;
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16];
    }
}
