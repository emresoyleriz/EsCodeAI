using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace EsCode.Tests.Agent;

/// <summary>
/// Characterization tests: they pin the exact SSE event sequence, persisted message roles and final job
/// status that <see cref="IAgentOrchestrator.RunChatTurnAsync"/> produces for representative scenarios.
/// They were recorded against the monolithic orchestrator and must keep passing unchanged after it is split.
/// </summary>
public sealed class AgentOrchestratorCharacterizationTests : IDisposable
{
    private readonly string _tempDir;

    public AgentOrchestratorCharacterizationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "EsCodeCharacterization_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task SingleFileEdit_AgentMode()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"settings.json\",\"content\":\"{\\\"theme\\\": \\\"dark\\\"}\"}"));
        llm.EnqueueText("Created settings.json with the default theme.");

        var actual = await RunAsync("single", llm, "Create settings.json", "agent");

        AssertSequence(
            "session subagent:Running checkpoint tool_start:write_file tool_result:write_file:ok diff_created " +
            "delta tool_start:verify_changes tool_result:verify_changes:ok delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=2",
            actual);
    }

    [Fact]
    public async Task MultiToolTurn_ParallelReadsThenWrite_AgentMode()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(
            ("list_directory", "{\"path\":\".\"}"),
            ("read_file", "{\"path\":\"notes.txt\"}"),
            ("write_file", "{\"path\":\"summary.json\",\"content\":\"{\\\"lines\\\": 1}\"}"));
        // Final text is shorter than 40 chars, so the orchestrator asks the model for a delivery summary (3rd LLM call).
        llm.EnqueueText("Summarised notes.txt into summary.json.");

        var actual = await RunAsync("multi", llm, "Summarise notes.txt", "agent",
            seed: ws => File.WriteAllText(Path.Combine(ws, "notes.txt"), "first note"));

        AssertSequence(
            "session subagent:Running checkpoint tool_start:list_directory tool_start:read_file " +
            "tool_result:list_directory:ok tool_result:read_file:ok " +
            "tool_start:write_file tool_result:write_file:ok diff_created " +
            "delta tool_start:verify_changes tool_result:verify_changes:ok delta delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=3",
            actual);
    }

    [Fact]
    public async Task PlanMode_SavesPlanMarkdown()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueText("# Todo App Plan\n\n## Phase 1\n- [ ] Create `index.html`\n- [ ] Create `app.js`\n\n## Phase 2\n- [ ] Add persistence with localStorage and verify manually in the browser.\n");

        var actual = await RunAsync("plan", llm, "Design a todo app", "plan");

        AssertSequence(
            "session subagent:Running delta checkpoint tool_start:save_plan tool_result:save_plan:ok delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=1",
            actual);
    }

    [Fact]
    public async Task TextProtocolToolCall_IsParsedAndExecuted()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueText("<tool_call>{\"name\": \"read_file\", \"arguments\": {\"path\": \"notes.txt\"}}</tool_call>");
        llm.EnqueueText("The file contains a single note.");

        var actual = await RunAsync("textproto", llm, "What is in notes.txt?", "ask",
            seed: ws => File.WriteAllText(Path.Combine(ws, "notes.txt"), "first note"));

        // Issue #1: the raw <tool_call> block is no longer streamed, so the first call produces no delta.
        AssertSequence(
            "session subagent:Running checkpoint tool_start:read_file tool_result:read_file:ok delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=2",
            actual);
    }

    [Fact]
    public async Task StreamError_AfterToolCall_PersistsPartialTurnAndEmitsError()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(("read_file", "{\"path\":\"notes.txt\"}"));
        llm.EnqueueFailure(new HttpRequestException("LLM API Error (503): overloaded"));

        var actual = await RunAsync("streamerr", llm, "Read notes.txt", "agent",
            seed: ws => File.WriteAllText(Path.Combine(ws, "notes.txt"), "first note"));

        AssertSequence(
            "session subagent:Running checkpoint tool_start:read_file tool_result:read_file:ok subagent:Failed error " +
            "| msgs=user,assistant | job=Failed | llmCalls=2",
            actual);
    }

    [Fact]
    public async Task StreamError_OnFirstCall_PersistsNothing()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueFailure(new HttpRequestException("Connection refused"));

        var actual = await RunAsync("streamerr0", llm, "Hello", "ask");

        AssertSequence(
            "session subagent:Running checkpoint subagent:Failed error | msgs= | job=Failed | llmCalls=1",
            actual);
    }

    [Fact]
    public async Task Cancellation_MidStream_MarksJobCancelled()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(("read_file", "{\"path\":\"notes.txt\"}"));
        llm.EnqueueFailure(new OperationCanceledException());

        var actual = await RunAsync("cancel", llm, "Read notes.txt", "agent",
            seed: ws => File.WriteAllText(Path.Combine(ws, "notes.txt"), "first note"));

        AssertSequence(
            "session subagent:Running checkpoint tool_start:read_file tool_result:read_file:ok subagent:Cancelled " +
            "| msgs=user,assistant | job=Cancelled | llmCalls=2",
            actual);
    }

    [Fact]
    public async Task VerificationFails_ThenAutoFixPasses()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"settings.json\",\"content\":\"{\\\"broken\\\": \"}"));
        llm.EnqueueText("Wrote initial settings.json.");
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"settings.json\",\"content\":\"{\\\"fixed\\\": true}\"}"));
        llm.EnqueueText("Fixed the JSON syntax error in settings.json.");

        var actual = await RunAsync("verifyfix", llm, "Create settings.json", "agent");

        AssertSequence(
            "session subagent:Running checkpoint tool_start:write_file tool_result:write_file:ok diff_created " +
            "delta tool_start:verify_changes tool_result:verify_changes:fail " +
            "tool_start:write_file tool_result:write_file:ok diff_created " +
            "delta tool_start:verify_changes tool_result:verify_changes:ok delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=4",
            actual);
    }

    [Fact]
    public async Task CodeFenceInChat_TriggersWriteToolEnforcement()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueText("Here is the file:\n```json\n{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3,\n  \"d\": 4,\n  \"e\": 5\n}\n```\n");
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"data.json\",\"content\":\"{\\\"a\\\": 1}\"}"));
        llm.EnqueueText("Saved data.json to the workspace.");

        var actual = await RunAsync("codefence", llm, "Create data.json", "agent");

        AssertSequence(
            // The pasted code is taken out of the chat again (text_replace) once the model is asked to write the file.
            "session subagent:Running delta text_replace notice checkpoint tool_start:write_file tool_result:write_file:ok diff_created " +
            "delta tool_start:verify_changes tool_result:verify_changes:ok delta delta subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=4",
            actual);
    }

    [Fact]
    public async Task PlainAnswer_AskMode()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueText("EsCode is a desktop AI coding IDE.");

        var actual = await RunAsync("ask", llm, "What is EsCode?", "ask");

        AssertSequence(
            "session subagent:Running delta checkpoint subagent:Completed usage done | msgs=user,assistant | job=Completed | llmCalls=1",
            actual);
    }

    [Fact]
    public async Task ApprovedPlanExecution_PlanGuard_PrematurePause_AndCompletion()
    {
        var llm = new ScriptedLlm();
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"plans/duplicate.md\",\"content\":\"# Duplicate plan\"}"));
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"api.json\",\"content\":\"{\\\"phase\\\": 1}\"}"));
        llm.EnqueueText("Phase 1 done.\nRemaining tasks include:\n1. Phase 2.\nPlease let me know when you would like me to continue!");
        llm.EnqueueToolCalls(("write_file", "{\"path\":\"web.json\",\"content\":\"{\\\"phase\\\": 2}\"}"));
        llm.EnqueueText("All phases of the plan are now completely implemented and verified.");

        var actual = await RunAsync("approvedplan", llm, "Build the approved plan", "agent",
            seed: ws =>
            {
                Directory.CreateDirectory(Path.Combine(ws, "plans"));
                File.WriteAllText(Path.Combine(ws, "plans", "plan-demo.md"),
                    "# Demo Plan\n\nStatus: Draft - awaiting approval\n\n## Tasks\n- [ ] Create `api.json`\n- [ ] Create `web.json`\n");
            },
            approvedPlanPath: "plans/plan-demo.md");

        AssertSequence(
            "session subagent:Running checkpoint tool_start:write_file tool_result:write_file:fail " +
            "tool_start:write_file tool_result:write_file:ok diff_created delta " +
            "tool_start:write_file tool_result:write_file:ok diff_created delta " +
            "tool_start:verify_changes tool_result:verify_changes:ok delta " +
            "tool_start:update_plan tool_result:update_plan:ok subagent:Completed usage done " +
            "| msgs=user,assistant | job=Completed | llmCalls=5",
            actual);
    }

    [Fact]
    public async Task RepeatedIdenticalToolCalls_AreStoppedByLoopGuard()
    {
        var llm = new ScriptedLlm();
        for (int i = 0; i < 12; i++)
        {
            llm.EnqueueToolCalls(("read_file", "{\"path\":\"notes.txt\"}"));
        }

        var actual = await RunAsync("loop", llm, "Read notes.txt", "agent",
            seed: ws => File.WriteAllText(Path.Combine(ws, "notes.txt"), "first note"));

        AssertSequence(
            "session subagent:Running checkpoint tool_start:read_file tool_result:read_file:ok tool_start:read_file tool_result:read_file:ok " +
            "tool_start:read_file tool_result:read_file:ok delta subagent:Paused usage done " +
            "| msgs=user,assistant | job=Paused | llmCalls=3",
            actual);
    }

    [Fact]
    public async Task MultitaskMode_SpawnsSubAgentsBeforeMainLoop()
    {
        var llm = new ScriptedLlm();

        var actual = await RunAsync("multitask", llm,
            "Refactor the backend api, add database migration and unit test coverage, also update frontend.",
            "multitask",
            seed: ws =>
            {
                File.WriteAllText(Path.Combine(ws, "a.txt"), "a");
                File.WriteAllText(Path.Combine(ws, "b.txt"), "b");
            });

        AssertSequence(
            "session subagent:Running checkpoint subagent:Running subagent:Running subagent:Completed subagent:Completed " +
            "delta subagent:Completed usage done | msgs=user,assistant | job=Completed | llmCalls=3",
            actual);
    }

    private static void AssertSequence(string expected, string actual) =>
        Assert.True(expected == actual, $"\nEXPECTED: {expected}\nACTUAL:   {actual}");

    private async Task<string> RunAsync(
        string name,
        ScriptedLlm llm,
        string prompt,
        string modeId,
        Action<string>? seed = null,
        string? approvedPlanPath = null)
    {
        var workspace = Path.Combine(_tempDir, "ws_" + name);
        Directory.CreateDirectory(workspace);
        seed?.Invoke(workspace);

        var services = new ServiceCollection();
        services.AddEsCodeCore(Path.Combine(_tempDir, name + ".db"));
        services.AddSingleton(EsCode.Infrastructure.LanguageServers.LanguageServerOptions.Disabled);
        services.AddSingleton<ILlmClient>(llm);
        services.AddSingleton<ILlmClientFactory>(new SingleClientFactory(llm));

        using var sp = services.BuildServiceProvider();
        var orchestrator = sp.GetRequiredService<IAgentOrchestrator>();
        var sessionId = "sess-" + name;

        var parts = new List<string>();
        await foreach (var evt in orchestrator.RunChatTurnAsync(new ChatTurnRequest(
            sessionId, prompt, modeId, "local-lmstudio", "mock-model", workspace, ApprovedPlanPath: approvedPlanPath)))
        {
            // A hint that depends on how fast the snapshot is on this machine, not part of the turn's sequence.
            if (evt.Type == "checkpoint_wait") continue;
            parts.Add(Describe(evt));
        }

        var session = await sp.GetRequiredService<IChatRepository>().GetSessionAsync(sessionId);
        var roles = string.Join(",", session?.Messages.Select(m => m.Role) ?? []);
        var job = sp.GetRequiredService<IMultiAgentManager>().GetJobs()
            .First(j => j.SessionId == sessionId && j.ParentJobId is null);

        return $"{string.Join(" ", parts)} | msgs={roles} | job={job.Status} | llmCalls={llm.Requests.Count}";
    }

    private static string Describe(AgentStreamEvent evt) => evt.Type switch
    {
        "tool_start" => $"tool_start:{evt.Tool!.ToolName}",
        "tool_result" => $"tool_result:{evt.Tool!.ToolName}:{(evt.Tool.Success ? "ok" : "fail")}",
        "subagent" => $"subagent:{evt.SubAgent!.Status}",
        _ => evt.Type
    };

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup lock
        }
    }

    private sealed class SingleClientFactory(ILlmClient client) : ILlmClientFactory
    {
        public ILlmClient CreateClient(LlmProviderKind kind) => client;
    }

    /// <summary>Each scripted response is either a list of chunks (one LLM call) or an exception to throw.</summary>
    private sealed class ScriptedLlm : ILlmClient
    {
        private readonly Queue<object> _script = new();
        private int _callCounter;

        public List<LlmCompletionRequest> Requests { get; } = new();
        public LlmProviderKind SupportedKind => LlmProviderKind.OpenAiCompatible;

        public void EnqueueText(string text) =>
            _script.Enqueue(new List<LlmStreamChunk> { new(ContentDelta: text, PromptTokens: 50, CompletionTokens: 15) });

        public void EnqueueToolCalls(params (string Name, string ArgsJson)[] calls) =>
            _script.Enqueue(calls
                .Select(c => new LlmStreamChunk(
                    CompletedToolCall: new LlmToolCall($"call{Interlocked.Increment(ref _callCounter)}", c.Name, c.ArgsJson),
                    PromptTokens: 50,
                    CompletionTokens: 25))
                .ToList());

        public void EnqueueFailure(Exception ex) => _script.Enqueue(ex);

        public async IAsyncEnumerable<LlmStreamChunk> StreamChatAsync(
            LlmCompletionRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            object? next;
            lock (_script)
            {
                Requests.Add(request);
                _script.TryDequeue(out next);
            }

            await Task.Yield();

            if (next is Exception ex)
            {
                throw ex;
            }

            if (next is List<LlmStreamChunk> chunks)
            {
                foreach (var chunk in chunks)
                {
                    yield return chunk;
                }
            }
            else
            {
                yield return new LlmStreamChunk(ContentDelta: "Done.", PromptTokens: 10, CompletionTokens: 5);
            }
        }

        public Task<List<LlmModelInfo>> DiscoverModelsAsync(LlmProviderConfig provider, string apiKey, CancellationToken ct = default) =>
            Task.FromResult(new List<LlmModelInfo>());

        public Task<(bool Success, string Message, long LatencyMs)> TestConnectionAsync(LlmProviderConfig provider, string apiKey, string? modelId, CancellationToken ct = default) =>
            Task.FromResult((true, "Mock OK", 1L));
    }
}
