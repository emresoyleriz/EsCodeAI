using System.Diagnostics;
using System.Text.Json;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Domain.Models;

using WorkspaceModel = EsCode.Domain.Entities.Workspace;

namespace EsCode.Infrastructure.Tools;

public sealed class DefaultDenyToolBroker : IToolBroker
{
    /// <summary>A structured result larger than this is dropped; the text result is kept.</summary>
    private const int MaxDisplayJsonChars = 400_000;

    private readonly Dictionary<string, IToolHandler> _handlers;
    private readonly IModePolicyService _modePolicyService;
    private readonly IAuditRepository _auditRepository;
    private readonly IEditDiagnosticsFeedback? _diagnosticsFeedback;
    private readonly IMcpClientManager? _mcp;
    private readonly IDiffReviewService? _diffs;

    public DefaultDenyToolBroker(
        IEnumerable<IToolHandler> handlers,
        IModePolicyService modePolicyService,
        IAuditRepository auditRepository,
        IEditDiagnosticsFeedback? diagnosticsFeedback = null,
        IMcpClientManager? mcp = null,
        IDiffReviewService? diffs = null)
    {
        _diffs = diffs;
        _handlers = handlers.ToDictionary(h => h.Name, StringComparer.OrdinalIgnoreCase);
        _modePolicyService = modePolicyService;
        _auditRepository = auditRepository;
        _diagnosticsFeedback = diagnosticsFeedback;
        _mcp = mcp;
    }

    public IReadOnlyList<LlmToolDefinition> GetPermittedTools(ModeProfile mode, AppSettings settings) =>
        Describe(_handlers.Values, mode, settings);

    /// <summary>
    /// Built-in tools first (registration order), then MCP tools in the manager's fixed order. Also makes sure the
    /// workspace's MCP servers are being started; servers that are not ready yet join on a later turn.
    /// </summary>
    public IReadOnlyList<LlmToolDefinition> GetPermittedTools(ModeProfile mode, AppSettings settings, WorkspaceModel? workspace)
    {
        if (_mcp is null) return GetPermittedTools(mode, settings);
        _mcp.EnsureStarted(workspace);
        return Describe(_handlers.Values.Concat(_mcp.GetToolHandlers(workspace)), mode, settings);
    }

    private List<LlmToolDefinition> Describe(IEnumerable<IToolHandler> handlers, ModeProfile mode, AppSettings settings) =>
        handlers
            .Where(h => IsPermitted(h, mode, settings))
            .Select(h => new LlmToolDefinition(h.Name, h.Description, h.ParametersSchema))
            .ToList();

    private bool IsPermitted(IToolHandler handler, ModeProfile mode, AppSettings settings) =>
        handler.IsAvailable &&
        (handler is not IModeGatedToolHandler gated || gated.IsAvailableIn(mode)) &&
        _modePolicyService.IsPermissionGranted(mode, handler.RequiredPermissions, settings);

    public bool IsToolConcurrencySafe(string toolName)
    {
        return _handlers.TryGetValue(toolName, out var handler) && handler.IsConcurrencySafe;
    }

    public async Task<ToolExecutionRecord> ExecuteToolAsync(
        LlmToolCall call,
        ToolExecutionContext context,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        if (!_handlers.TryGetValue(call.Name, out var handler) &&
            _mcp?.GetToolHandlers(context.Workspace).FirstOrDefault(h => string.Equals(h.Name, call.Name, StringComparison.OrdinalIgnoreCase)) is { } mcpHandler)
        {
            handler = mcpHandler;
        }

        if (handler is null)
        {
            sw.Stop();
            await LogAuditAsync(call.Name, context.ActiveMode.Id, false, "Unknown tool rejected by Default-Deny Broker.", ct);
            return new ToolExecutionRecord
            {
                CallId = call.Id,
                ToolName = call.Name,
                ArgumentsJson = call.ArgumentsJson,
                Allowed = false,
                Success = false,
                DurationMs = sw.ElapsedMilliseconds,
                ResultContent = $"ToolBroker Denied: Unknown tool '{call.Name}'."
            };
        }

        if (!IsPermitted(handler, context.ActiveMode, context.Settings))
        {
            sw.Stop();
            var reason = handler is IModeGatedToolHandler
                ? $"MCP tool '{handler.Name}' is not available in '{context.ActiveMode.Name}' mode (read-only modes only get MCP tools the user marked read-only)."
                : $"Permission '{handler.RequiredPermissions}' is NOT granted in '{context.ActiveMode.Name}' mode (or disabled in Settings).";
            await LogAuditAsync(handler.Name, context.ActiveMode.Id, false, reason, ct);
            return new ToolExecutionRecord
            {
                CallId = call.Id,
                ToolName = handler.Name,
                ArgumentsJson = call.ArgumentsJson,
                Allowed = false,
                Success = false,
                DurationMs = Math.Max(1, sw.ElapsedMilliseconds),
                ResultContent = $"ToolBroker Permission Denied: {reason}"
            };
        }

        // Every call gets its own permission scope (issue #55), so its decisions land on this call in the trace.
        var callContext = context.Permissions is null ? context : context with { Permissions = context.Permissions.ForCall() };
        try
        {
            var result = await handler.ExecuteAsync(call.ArgumentsJson, callContext, ct);
            result = await KeepEditsAsync(handler, result, callContext, ct);
            var diagnosticsNote = await DescribeDiagnosticsAsync(handler, result, callContext, ct);
            sw.Stop();

            await LogAuditAsync(
                handler.Name,
                context.ActiveMode.Id,
                result.Allowed,
                $"{(result.Success ? "OK" : "ERR")} ({sw.ElapsedMilliseconds}ms)",
                ct);

            string payload = CapToolOutput(result.Output, maxChars: 22000);
            // Diagnostics are added after the cap: the note has its own limits and must stay whole.
            var message = CapToolOutput(result.Output, maxChars: 4000) + diagnosticsNote;
            if (result.CreatedDiffs is { Count: > 0 })
            {
                payload = JsonSerializer.Serialize(new
                {
                    message,
                    __diffs = result.CreatedDiffs
                });
            }
            else if (result.CreatedDiff is not null)
            {
                payload = JsonSerializer.Serialize(new
                {
                    message,
                    __diff = result.CreatedDiff
                });
            }

            return new ToolExecutionRecord
            {
                CallId = call.Id,
                ToolName = handler.Name,
                ArgumentsJson = call.ArgumentsJson,
                Allowed = result.Allowed,
                Success = result.Success,
                DurationMs = Math.Max(1, sw.ElapsedMilliseconds),
                ResultContent = payload,
                DisplayJson = result.DisplayJson is { Length: <= MaxDisplayJsonChars } display ? display : null,
                PermissionDecisions = DecisionsOf(callContext)
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            await LogAuditAsync(handler.Name, context.ActiveMode.Id, false, ex.Message, ct);
            return new ToolExecutionRecord
            {
                CallId = call.Id,
                ToolName = handler.Name,
                ArgumentsJson = call.ArgumentsJson,
                Allowed = !(ex is UnauthorizedAccessException),
                Success = false,
                DurationMs = sw.ElapsedMilliseconds,
                ResultContent = $"Tool Error: {ex.Message}",
                PermissionDecisions = DecisionsOf(callContext)
            };
        }
    }

    private static List<PermissionDecisionInfo>? DecisionsOf(ToolExecutionContext context) =>
        context.Permissions?.Decisions is { Count: > 0 } decisions ? [.. decisions] : null;

    /// <summary>
    /// Accept-edits and Auto mode (issue #55): the agent's file changes are kept right away instead of waiting in review.
    /// A change that cannot be kept (e.g. the file changed on disk in between) stays in review as before.
    /// </summary>
    private async Task<ToolExecutionResult> KeepEditsAsync(IToolHandler handler, ToolExecutionResult result, ToolExecutionContext context, CancellationToken ct)
    {
        if (_diffs is null || context.Permissions is not { AutoAcceptEdits: true } || !result.Success ||
            !handler.RequiredPermissions.HasFlag(ToolPermissionFlags.WriteFiles))
        {
            return result;
        }

        async Task<PendingDiffChange> KeepAsync(PendingDiffChange diff)
        {
            try
            {
                return await _diffs.AcceptDiffAsync(diff.Id, ct);
            }
            catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException or IOException)
            {
                return diff;
            }
        }

        if (result.CreatedDiffs is { Count: > 0 } many)
        {
            var kept = new List<PendingDiffChange>();
            foreach (var diff in many) kept.Add(await KeepAsync(diff));
            return result with { CreatedDiffs = kept };
        }
        return result.CreatedDiff is { } single ? result with { CreatedDiff = await KeepAsync(single) } : result;
    }

    /// <summary>
    /// Language-server errors for the files a successful write just changed (issue #17), as text to append to the
    /// result; empty when there are none, no server answered in time, or the feedback itself failed.
    /// </summary>
    private async Task<string> DescribeDiagnosticsAsync(IToolHandler handler, ToolExecutionResult result, ToolExecutionContext context, CancellationToken ct)
    {
        if (_diagnosticsFeedback is null || !result.Success || !handler.RequiredPermissions.HasFlag(ToolPermissionFlags.WriteFiles)) return string.Empty;
        var changes = result.CreatedDiffs is { Count: > 0 } list ? list : result.CreatedDiff is { } single ? [single] : new List<PendingDiffChange>();
        if (changes.Count == 0) return string.Empty;
        try
        {
            var note = await _diagnosticsFeedback.DescribeAfterEditAsync(changes, context, ct);
            return string.IsNullOrEmpty(note) ? string.Empty : "\n\n" + note;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    private static string CapToolOutput(string output, int maxChars)
    {
        if (string.IsNullOrEmpty(output) || output.Length <= maxChars) return output ?? string.Empty;
        int head = (int)(maxChars * 0.75);
        int tail = maxChars - head;
        return $"{output[..head]}\n... [tool output capped: {output.Length - maxChars} chars omitted] ...\n{output[^tail..]}";
    }

    private Task LogAuditAsync(string toolName, string modeId, bool allowed, string details, CancellationToken ct)
    {
        return _auditRepository.LogAsync(new AuditLogEntry
        {
            Category = "ToolBroker",
            Action = toolName,
            ModeId = modeId,
            Allowed = allowed,
            Details = details
        }, ct);
    }
}
