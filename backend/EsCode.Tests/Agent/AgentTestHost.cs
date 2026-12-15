using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services.Agent;
using EsCode.Application.Services.Diagnostics;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Infrastructure;
using EsCode.Infrastructure.LanguageServers;
using Microsoft.Extensions.DependencyInjection;

namespace EsCode.Tests.Agent;

/// <summary>
/// Real DI container over a temp database and workspace, with a scripted LLM and (optionally) a scripted
/// verifier, so each collaborator of the agent pipeline can be exercised on its own.
/// </summary>
public sealed class AgentTestHost : IDisposable
{
    private readonly string _tempDir;
    private readonly ServiceProvider _provider;

    public string Workspace { get; }
    public ScriptedLlm Llm { get; } = new();
    public ScriptedVerifier Verifier { get; } = new();

    /// <param name="llmClient">Replaces the scripted LLM, e.g. a real HTTP client over a fake handler.</param>
    /// <param name="languageServers">Language-server options; off by default so no test starts a real server by accident.</param>
    /// <param name="checkpoints">Replaces the restore-point service (e.g. a slow one).</param>
    /// <param name="diagnosticsFeedback">Replaces how long a write tool waits for diagnostics (default 3 s).</param>
    public AgentTestHost(
        bool useScriptedVerifier = false,
        ILlmClient? llmClient = null,
        LanguageServerOptions? languageServers = null,
        DiagnosticsFeedbackOptions? diagnosticsFeedback = null,
        ICheckpointService? checkpoints = null)
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "EsCodeAgentUnit_" + Guid.NewGuid().ToString("N")[..10]);
        Workspace = Path.Combine(_tempDir, "ws");
        Directory.CreateDirectory(Workspace);

        var services = new ServiceCollection();
        services.AddEsCodeCore(Path.Combine(_tempDir, "state.db"));
        services.AddSingleton(languageServers ?? LanguageServerOptions.Disabled);
        if (diagnosticsFeedback is not null) services.AddSingleton(diagnosticsFeedback);
        services.AddSingleton<ILlmClient>(llmClient ?? Llm);
        services.AddSingleton<ILlmClientFactory>(new SingleClientFactory(llmClient ?? Llm));
        if (useScriptedVerifier)
        {
            services.AddSingleton<ICodeVerificationService>(Verifier);
        }
        if (checkpoints is not null) services.AddSingleton(checkpoints);
        _provider = services.BuildServiceProvider();
    }

    public T Get<T>() where T : notnull => _provider.GetRequiredService<T>();

    public void WriteFile(string relativePath, string content)
    {
        var full = Path.Combine(Workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public string ReadFile(string relativePath) =>
        File.ReadAllText(Path.Combine(Workspace, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Runs the real three-step turn setup and returns a state ready for the tool loop.</summary>
    public async Task<AgentTurnState> CreateStateAsync(
        string modeId = "agent",
        string prompt = "Do the task",
        string? approvedPlanPath = null,
        string? sessionId = null,
        string? thinkingLevel = null,
        string providerId = "local-lmstudio",
        string modelId = "mock-model")
    {
        var initializer = Get<TurnInitializer>();
        var state = await initializer.CreateStateAsync(new ChatTurnRequest(
            sessionId ?? "sess-" + Guid.NewGuid().ToString("N")[..8],
            prompt, modeId, providerId, modelId, Workspace, ApprovedPlanPath: approvedPlanPath,
            ThinkingLevel: thinkingLevel));
        await initializer.PrepareContextAndJobAsync(state);
        await initializer.PrepareConversationAsync(state, string.Empty);
        return state;
    }

    public static PendingDiffChange Diff(string relativePath) =>
        new() { RelativePath = relativePath, ProposedSha256 = "sha-" + relativePath, AddedLines = 1 };

    public static async Task<List<AgentStreamEvent>> CollectAsync(IAsyncEnumerable<AgentStreamEvent> events)
    {
        var list = new List<AgentStreamEvent>();
        await foreach (var evt in events)
        {
            list.Add(evt);
        }
        return list;
    }

    public static string Types(IEnumerable<AgentStreamEvent> events) =>
        string.Join(" ", events.Select(e => e.Tool is null ? e.Type : $"{e.Type}:{e.Tool.ToolName}"));

    public void Dispose()
    {
        _provider.Dispose();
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

    /// <summary>Each scripted response is one LLM call: a list of chunks, or an exception to throw.</summary>
    public sealed class ScriptedLlm : ILlmClient
    {
        private readonly Queue<object> _script = new();
        private int _callCounter;

        public List<LlmCompletionRequest> Requests { get; } = new();
        public LlmProviderKind SupportedKind => LlmProviderKind.OpenAiCompatible;

        public void EnqueueText(string text) => EnqueueChunks(new LlmStreamChunk(ContentDelta: text, PromptTokens: 50, CompletionTokens: 15));

        public void EnqueueChunks(params LlmStreamChunk[] chunks) => _script.Enqueue(chunks.ToList());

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
        }

        public Task<List<LlmModelInfo>> DiscoverModelsAsync(LlmProviderConfig provider, string apiKey, CancellationToken ct = default) =>
            Task.FromResult(new List<LlmModelInfo>());

        public Task<(bool Success, string Message, long LatencyMs)> TestConnectionAsync(LlmProviderConfig provider, string apiKey, string? modelId, CancellationToken ct = default) =>
            Task.FromResult((true, "Mock OK", 1L));
    }

    public sealed class ScriptedVerifier : ICodeVerificationService
    {
        private readonly Queue<VerificationResult> _results = new();
        public int Calls { get; private set; }

        public void Enqueue(bool executed, bool passed, string summary = "checked") =>
            _results.Enqueue(new VerificationResult(executed, passed, "fake-checker", summary, 5));

        public Task<VerificationResult> VerifyChangesAsync(
            string workspaceRoot,
            IReadOnlyList<PendingDiffChange> changes,
            AppSettings settings,
            string? sessionId = null,
            CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_results.TryDequeue(out var next)
                ? next
                : new VerificationResult(true, true, "fake-checker", "checked", 5));
        }
    }
}
