using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services;
using EsCode.Application.Services.Agent;
using EsCode.Application.Services.Agent.Compaction;
using EsCode.Application.Services.BackgroundJobs;
using EsCode.Application.Services.CodeIndex.Ask;
using EsCode.Application.Services.Commands;
using EsCode.Application.Services.Completion;
using EsCode.Application.Services.Diagnostics;
using EsCode.Application.Services.Hooks;
using EsCode.Application.Services.Observability;
using EsCode.Application.Services.Rules;
using EsCode.Application.Services.Sessions;
using EsCode.Infrastructure.Checkpoints;
using EsCode.Infrastructure.CodeIndex;
using EsCode.Infrastructure.Diff;
using EsCode.Infrastructure.Git;
using EsCode.Infrastructure.Hooks;
using EsCode.Infrastructure.LanguageServers;
using EsCode.Infrastructure.Llm;
using EsCode.Infrastructure.Mcp;
using EsCode.Infrastructure.Observability;
using EsCode.Infrastructure.Persistence;
using EsCode.Infrastructure.Security;
using EsCode.Infrastructure.Terminal;
using EsCode.Infrastructure.Tools;
using EsCode.Infrastructure.Verification;
using EsCode.Infrastructure.Web;
using EsCode.Infrastructure.Web.Search;
using EsCode.Infrastructure.Workspace;
using EsCode.Infrastructure.Worktrees;
using Microsoft.Extensions.DependencyInjection;

namespace EsCode.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddEsCodeCore(
        this IServiceCollection services,
        string? customDatabasePath = null)
    {
        // With a custom database path (tests, portable setups) the secret key and the code indexes live next to
        // that database; with ESCODE_DATA_DIR everything lives in that directory.
        var customDataDirectory = string.IsNullOrWhiteSpace(customDatabasePath)
            ? null
            : Path.GetDirectoryName(Path.GetFullPath(customDatabasePath));
        services.AddSingleton<IAppDataPaths>(_ => customDataDirectory is null
            ? AppDataPaths.FromEnvironment()
            : new AppDataPaths(customDataDirectory, isOverridden: true));
        services.AddSingleton<ISecretProtector>(sp =>
        {
            var paths = sp.GetRequiredService<IAppDataPaths>();
            return LocalSecretProtector.CreateDefault(paths.IsOverridden ? paths.DataRoot : null);
        });
        services.AddSingleton(sp => SqliteConnectionFactory.CreateInitialized(
            customDatabasePath, sp.GetRequiredService<IAppDataPaths>()));
        services.AddSingleton<ISettingsService, SettingsRepository>();
        services.AddSingleton<IChatRepository, ChatSessionRepository>();
        services.AddSingleton<IWorkspaceRepository, WorkspaceRepository>();
        services.AddSingleton<IAuditRepository, AuditLogRepository>();
        services.AddSingleton<IRulesSkillsService, CustomizationRepository>();
        services.AddSingleton<IAgentJobRepository, AgentJobRepository>();
        services.AddSingleton<CustomModeRepository>();

        services.AddSingleton<IModePolicyService>(sp =>
        {
            var modes = sp.GetRequiredService<CustomModeRepository>();
            return new ModePolicyService(
                modes.LoadCustomModesAsync,
                modes.SaveCustomModeRowAsync,
                modes.DeleteCustomModeRowAsync);
        });

        services.AddSingleton<HttpClient>(_ => new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        });

        services.AddSingleton<ILlmClient, OpenAiCompatibleLlmClient>();
        services.AddSingleton<ILlmClient, AnthropicLlmClient>();
        services.AddSingleton<ILlmClient, LcwGptLlmClient>();
        services.AddSingleton<ILlmClientFactory, LlmClientFactory>();

        services.AddSingleton<ICodeIndexService, CodeIndexService>();
        services.AddSingleton<IWorkspaceService, WorkspaceService>();
        services.AddSingleton<IGitService, GitCliService>();
        services.AddSingleton<IGitBatchService, GitBatchCliService>();
        services.AddSingleton<IContextEngine, ContextEngine>();
        services.AddSingleton<IDiffReviewService, DiffReviewService>();
        services.AddSingleton<ITerminalService, ProcessTerminalService>();
        services.AddSingleton<ITerminalStreamService, ProcessTerminalStreamService>();
        services.AddSingleton<ITerminalApprovalService, TerminalApprovalService>();
        services.AddSingleton<ICodeVerificationService, WorkspaceCodeVerifier>();
        services.AddSingleton<IMultiAgentManager, MultiAgentManager>();

        // Web access (#20): SSRF-guarded page fetcher.
        services.AddSingleton<IWebHostResolver, DnsWebHostResolver>();
        services.AddSingleton<IWebConnector, SocketWebConnector>();
        services.AddSingleton(new WebFetchOptions());
        services.AddSingleton(sp => new WebAddressGuard(sp.GetRequiredService<IWebHostResolver>()));
        services.AddSingleton<WebPageFetcher>();
        services.AddSingleton<WebDomainApprovalGate>();
        services.AddSingleton<IWebDomainApprovals>(sp => sp.GetRequiredService<WebDomainApprovalGate>());
        // Web search (#20): off until the user picks a provider and saves its key.
        services.AddSingleton<IWebSearchSettingsStore, WebSearchSettingsRepository>();
        services.AddSingleton(_ => new WebSearchHttp());
        services.AddSingleton<IWebSearchProvider, BraveSearchProvider>();
        services.AddSingleton<IWebSearchProvider, TavilySearchProvider>();
        // Language-server diagnostics (issue #17); hosts and tests may replace the options.
        services.AddSingleton(new LanguageServerOptions());
        services.AddSingleton(new DiagnosticsFeedbackOptions());
        services.AddSingleton<ILanguageServerManager, LanguageServerManager>();
        services.AddSingleton<IEditDiagnosticsFeedback, EditDiagnosticsFeedback>();

        // Register SOLID Open/Closed IToolHandlers
        services.AddSingleton<IToolHandler, ListDirectoryTool>();
        services.AddSingleton<IToolHandler, ReadFileTool>();
        services.AddSingleton<IToolHandler, SearchCodeTool>();
        services.AddSingleton<EsCode.Infrastructure.Guards.AgentFileLedger>();
        services.AddSingleton<EsCode.Infrastructure.Guards.FileWriteGuard>();
        services.AddSingleton<EsCode.Infrastructure.Guards.TerminalCommandGate>();
        // Permission modes (issue #55): the optional model evaluator of Auto mode and the policies that use it.
        services.AddSingleton<IPermissionEvaluator, EsCode.Application.Services.Permissions.ModelPermissionEvaluator>();
        services.AddSingleton<EsCode.Application.Services.Permissions.AutoModeApprover>();
        services.AddSingleton<EsCode.Application.Services.Permissions.TurnWrittenFiles>();
        services.AddSingleton<EsCode.Application.Services.Permissions.TerminalPermissionPolicy>();
        services.AddSingleton<IToolHandler, WriteFileTool>();
        services.AddSingleton<IToolHandler, BatchWriteFilesTool>();
        services.AddSingleton<IToolHandler, EditFileTool>();
        services.AddSingleton<IToolHandler, RunTerminalTool>();
        services.AddSingleton<IToolHandler, GitStatusTool>();
        services.AddSingleton<IToolHandler, GitDiffTool>();
        services.AddSingleton<IToolHandler, WebFetchTool>();
        services.AddSingleton<IToolHandler, WebSearchTool>();
        services.AddSingleton<IToolHandler, CodeSearchSymbolsTool>();
        services.AddSingleton<IToolHandler, CodeDefinitionTool>();
        services.AddSingleton<IToolHandler, CodeReferencesTool>();
        services.AddSingleton<IToolHandler, CodeFileOutlineTool>();
        services.AddSingleton<IToolHandler, CodeDependentsTool>();
        services.AddSingleton<IToolHandler, CodeGraphTool>();
        services.AddSingleton<IToolHandler, UpdateTodosTool>();
        services.AddSingleton<IToolHandler, AskUserQuestionTool>();
        services.AddSingleton<IToolHandler, SavePlanTool>();
        services.AddSingleton<IToolHandler, GetDiagnosticsTool>();
        // IDE customisations (skills, slash commands, rules, hooks): the same write path and approvals as write_file.
        services.AddSingleton<EsCode.Infrastructure.Tools.Customization.CustomizationFileWriter>();
        services.AddSingleton<IToolHandler, EsCode.Infrastructure.Tools.Customization.ListCustomizationsTool>();
        services.AddSingleton<IToolHandler, EsCode.Infrastructure.Tools.Customization.SaveSkillTool>();
        services.AddSingleton<IToolHandler, EsCode.Infrastructure.Tools.Customization.SaveSlashCommandTool>();
        services.AddSingleton<IToolHandler, EsCode.Infrastructure.Tools.Customization.SaveProjectRuleTool>();
        services.AddSingleton<IToolHandler, EsCode.Infrastructure.Tools.Customization.SaveHookTool>();

        // MCP client (issue #15): servers' tools join the broker as mcp__<server>__<tool>
        services.AddSingleton(new McpRuntimeOptions());
        services.AddSingleton<IMcpTransportFactory, McpTransportFactory>();
        services.AddSingleton<McpUserServerStore>();
        services.AddSingleton<IMcpServerConfigService>(sp => sp.GetRequiredService<McpUserServerStore>());
        services.AddSingleton<McpWorkspaceApprovalRepository>();
        services.AddSingleton<McpApprovalGate>();
        services.AddSingleton<IMcpClientManager, McpClientManager>();

        services.AddSingleton<DefaultDenyToolBroker>();
        // User-defined hooks (issue #16) wrap the broker: PreToolUse / PostToolUse around every permitted call.
        services.AddSingleton(HookOptions.Default);
        services.AddSingleton<IHookStateStore, JsonHookStateStore>();
        services.AddSingleton<IHookCatalogService, HookCatalogService>();
        services.AddSingleton<IHookConfigEditor, HookConfigEditor>();
        services.AddSingleton<IHookProcessRunner, HookProcessRunner>();
        services.AddSingleton<IHookDispatcher, HookDispatcher>();
        services.AddSingleton<HookTurnStep>();
        services.AddSingleton<IToolBroker, HookingToolBroker>();
        // Agent turn pipeline (collaborators of AgentOrchestrator)
        services.AddSingleton<IProviderModelResolver, ProviderModelResolver>();
        services.AddSingleton<IToolCallParser, ToolCallParser>();
        services.AddSingleton<IConversationHistoryBuilder, ConversationHistoryBuilder>();
        services.AddSingleton<IProjectRulesLoader, ProjectRulesLoader>();
        services.AddSingleton<ISlashCommandService, SlashCommandService>();
        services.AddSingleton<IContextAssembler, ContextAssembler>();
        services.AddSingleton<IToolLoopRunner, ToolLoopRunner>();
        services.AddSingleton<IVerificationCoordinator, VerificationCoordinator>();
        services.AddSingleton<LlmTurnStreamer>();
        services.AddSingleton<SelfCorrectionPolicy>();
        services.AddSingleton<PlanTurnHandler>();
        services.AddSingleton<TurnRecorder>();
        services.AddSingleton<MultitaskCoordinator>();
        services.AddSingleton<QuickActionService>();
        services.AddSingleton<TurnInitializer>();
        services.AddSingleton<ConversationSummarizer>();
        services.AddSingleton<IChatCompactor, ChatCompactor>();
        services.AddSingleton<ChatSessionForker>();
        services.AddSingleton<TurnCompactionStep>();

        // Workspace checkpoints (shadow Git repositories next to the state database)
        services.AddSingleton(sp => CheckpointStoreOptions.NextToDatabase(sp.GetRequiredService<SqliteConnectionFactory>().DatabasePath));
        services.AddSingleton<ShadowGitRunner>();
        services.AddSingleton<ShadowRepositoryFactory>();
        services.AddSingleton<CheckpointRepository>();
        services.AddSingleton<CheckpointCleaner>();
        services.AddSingleton<CheckpointRestorer>();
        services.AddSingleton<IPendingDiffCanceller, PendingDiffCanceller>();
        services.AddSingleton<ISessionTurnTracker, SessionTurnTracker>();
        services.AddSingleton<ICheckpointService, CheckpointService>();

        // Inline (ghost text) completion in the editor
        services.AddSingleton(new InlineCompletionOptions());
        services.AddSingleton(_ => new InlineCompletionBackoff(TimeProvider.System));
        services.AddSingleton<InlineCompletionUsageTracker>();
        services.AddSingleton<IInlineCompletionService, InlineCompletionService>();

        // "Ask the graph" in the code graph view: read-only, one model call per question
        services.AddSingleton<CodeGraphAskContextBuilder>();
        services.AddSingleton<ICodeGraphAskService, CodeGraphAskService>();

        // Observability (issue #59): turn traces written in the background, redacted session exports
        services.AddSingleton<ITurnTraceRepository, TurnTraceRepository>();
        services.AddSingleton<ITurnTraceSink, TurnTraceSink>();
        services.AddSingleton<IKnownSecretSource, AppSecretSource>();
        services.AddSingleton<ISessionExportService, SessionExportService>();

        services.AddSingleton<IAgentOrchestrator, AgentOrchestrator>();

        // Background jobs in Git worktrees of their own (issue #18)
        services.AddSingleton(new WorktreeOptions());
        services.AddSingleton<WorktreeGitRunner>();
        services.AddSingleton<IWorktreeService, GitWorktreeService>();
        services.AddSingleton(new BackgroundJobOptions());
        services.AddSingleton<BackgroundApprovalRelay>();
        services.AddSingleton<BackgroundJobRunner>();
        services.AddSingleton<BackgroundJobScheduler>();
        services.AddSingleton<BackgroundJobCleaner>();
        services.AddSingleton<IBackgroundJobService, BackgroundJobService>();

        return services;
    }
}
