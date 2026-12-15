using System.Text.RegularExpressions;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;

namespace EsCode.Application.Services.Agent;

/// <summary>
/// Inspects a model answer that contains no tool call and decides whether the model must be pushed back
/// to work: code dumped into chat, approved plan narrated instead of built, premature pause, missing
/// plan deliverables.
/// </summary>
public sealed class SelfCorrectionPolicy
{
    private static readonly Regex PrematurePauseRegex = new(
        @"(?is)(Remaining\s+tasks\s+include|Please\s+let\s+me\s+know\s+when\s+you\s+would\s+like\s+me\s+to\s+continue|Shall\s+I\s+(?:proceed|continue)|Would\s+you\s+like\s+me\s+to\s+(?:continue|proceed)|Please\s+approve\s+to\s+(?:begin|continue|proceed)|Başlamak\s+için\s+onay\s+vermeniz|Devam\s+etmemi\s+ister\s+misiniz|onay\s+verirseniz\s+devam|sonraki\s+faza\s+geçmek\s+için\s+onay)",
        RegexOptions.Compiled);

    private readonly IToolCallParser _toolCallParser;

    public SelfCorrectionPolicy(IToolCallParser toolCallParser) => _toolCallParser = toolCallParser;

    /// <summary>
    /// Returns the loop action and, for <see cref="TurnLoopAction.Stop"/>, a notice to show the user.
    /// On <see cref="TurnLoopAction.Retry"/> the corrective messages are already appended to the conversation.
    /// </summary>
    public (TurnLoopAction Action, string? Notice) Apply(AgentTurnState state, string turnText, int iteration)
    {
        bool belowCeiling = iteration + 1 < state.HardMaxIterations;

        // Self-correction 1: Model dumped raw code fence in Agent/Debug mode instead of calling write_file
        if (!state.RetriedMissingWriteTool &&
            !string.IsNullOrWhiteSpace(state.Workspace) &&
            state.CanWriteFiles &&
            state.CreatedDiffs.Count == 0 &&
            _toolCallParser.ContainsSubstantialCodeFence(turnText))
        {
            state.RetriedMissingWriteTool = true;
            state.RetractLastTurnText = true;
            return Retry(state, turnText,
                "SYSTEM ENFORCEMENT: You outputted code inside chat markdown instead of writing it to the project workspace! Call `batch_write_files`, `write_file`, or `edit_file` RIGHT NOW to save the complete working file(s) in the workspace, then reply with a 2-sentence confirmation.");
        }

        // Self-correction 2: In Approved Plan Execution, model narrated or re-asked approval without writing any project code files yet!
        if (state.IsApprovedPlanExecution && state.CreatedDiffs.Count == 0 && state.CanWriteFiles)
        {
            if (state.PlanNoCodeWriteAttempts < 2 && belowCeiling)
            {
                state.PlanNoCodeWriteAttempts++;
                state.ExtendIterationsIfAtLimit(iteration, 10);

                // Clear any mistaken "Please approve..." narration from chat buffer before continuing
                state.FullAssistantText.Clear();
                return Retry(state, " ",
                    "EXECUTION ENFORCEMENT: THE USER HAS ALREADY APPROVED THE PLAN. Do NOT summarize the plan, do NOT ask for approval, and do NOT write to `plans/`. Immediately call `batch_write_files`, `write_file`, or `edit_file` RIGHT NOW to create the actual project source code files!");
            }

            state.BudgetExhausted = true;
            state.StopReason = TurnStopReasons.PlanNotExecuted;
            return (TurnLoopAction.Stop,
                "\n\n> ⚠️ **Plan duraklatıldı:** Model onaylanan plan için kaynak kod dosyası yazma aracı (`write_file` / `batch_write_files`) çağırmadı.");
        }

        // Self-correction 3: Model wrote Phase 1 files and paused mid-project saying "Remaining tasks include... Please let me know when to continue"
        if (state.CanWriteFiles &&
            state.CreatedDiffs.Count > state.DiffsCountAtLastContinuation &&
            state.PrematurePauseContinuations < 4 &&
            !state.LoopGuard.IsStuck &&
            !turnText.Contains(AgentText.PlanCompleteMarker, StringComparison.Ordinal) &&
            PrematurePauseRegex.IsMatch(turnText) &&
            belowCeiling)
        {
            state.PrematurePauseContinuations++;
            state.DiffsCountAtLastContinuation = state.CreatedDiffs.Count;
            state.ExtendIterationsIfAtLimit(iteration, 20);
            return Retry(state, turnText,
                "AUTONOMOUS CONTINUATION: Do NOT stop mid-project or ask the user for permission to continue! Immediately implement all remaining phases, modules, and files right now using `batch_write_files`, `write_file`, and `edit_file` until every deliverable is complete.");
        }

        // Self-correction 4: In Approved Plan Execution, verify all explicit deliverable file paths in unchecked `- [ ]` tasks exist before finishing
        if (state.IsApprovedPlanExecution &&
            !string.IsNullOrWhiteSpace(state.ApprovedPlanContent) &&
            state.CanWriteFiles &&
            state.MissingPlanDeliverableReminders < 2 &&
            !state.LoopGuard.IsStuck &&
            belowCeiling)
        {
            var missingPlannedFiles = PlanExecutionService.FindMissingPlannedDeliverables(
                state.Workspace, state.ApprovedPlanContent, state.CreatedDiffs);
            if (missingPlannedFiles.Count > 0)
            {
                state.MissingPlanDeliverableReminders++;
                state.ExtendIterationsIfAtLimit(iteration, 15);

                var missingList = string.Join(", ", missingPlannedFiles.Take(12).Select(f => $"`{f}`"));
                return Retry(state, turnText,
                    $"INCOMPLETE PLAN DELIVERABLES: The approved plan explicitly lists deliverable file(s) that have NOT been created yet: {missingList}. Immediately create all missing planned files (plus any required root manifests like `package.json` / `tsconfig.json`) using `batch_write_files` or `write_file` before finishing!");
            }
        }

        return (TurnLoopAction.Proceed, null);
    }

    private static (TurnLoopAction Action, string? Notice) Retry(AgentTurnState state, string assistantText, string correction)
    {
        state.LlmMessages.Add(new LlmChatMessage("assistant", assistantText));
        state.LlmMessages.Add(new LlmChatMessage("user", correction));
        return (TurnLoopAction.Retry, null);
    }
}
