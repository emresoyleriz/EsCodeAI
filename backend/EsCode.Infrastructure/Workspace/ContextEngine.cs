using System.Text;
using System.Text.RegularExpressions;
using EsCode.Application.Interfaces;

namespace EsCode.Infrastructure.Workspace;

public sealed class ContextEngine : IContextEngine
{
    private readonly IWorkspaceService _workspaceService;
    private readonly IGitService _gitService;
    private readonly ICodeIndexService? _codeIndex;

    private static readonly Regex MentionRegex = new(
        @"@(Git|Problems|Terminal|[A-Za-z0-9_\-./\\]+\.[A-Za-z0-9]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex KeywordTokenizer = new(
        @"[A-Za-z_][A-Za-z0-9_]{2,}",
        RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "this", "that", "from", "into", "create", "write", "make", "update", "fix",
        "add", "code", "file", "app", "application", "hello", "hey", "thanks", "thank", "please", "what", "how", "why",
        "bir", "için", "ile", "olan", "yaz", "yap", "ekle", "düzelt", "güncelle", "oluştur", "uygulama", "kod", "dosya",
        "projeye", "basit", "güzel", "daha", "gelişmiş", "merhaba", "selam", "nasılsın", "nasilsin", "teşekkürler",
        "tesekkurler", "tamam", "evet", "hayır", "hayir", "günaydın", "gunaydin", "iyi", "lütfen", "lutfen", "nedir",
        "nasıl", "nasil", "neden", "niye"
    };

    public ContextEngine(IWorkspaceService workspaceService, IGitService gitService, ICodeIndexService? codeIndex = null)
    {
        _workspaceService = workspaceService;
        _gitService = gitService;
        _codeIndex = codeIndex;
    }

    public async Task<(string EnrichedContextBlock, List<string> ResolvedRefs)> BuildContextAsync(
        string workspaceRoot,
        string userPrompt,
        string? activeFilePath,
        string? activeFileContent,
        string? selectedCode,
        List<string>? attachedFiles,
        int maxContextTokens = 12000,
        CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        var refs = new List<string>();
        int remainingBudgetTokens = Math.Max(1500, maxContextTokens);

        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return (string.Empty, refs);
        }

        var includedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Active Editor File: always include either the unsaved live editor buffer OR disk content!
        if (!string.IsNullOrWhiteSpace(activeFilePath))
        {
            refs.Add(activeFilePath);
            includedFiles.Add(activeFilePath);

            string? resolvedActiveBody = activeFileContent;
            bool isUnsavedBuffer = !string.IsNullOrEmpty(activeFileContent);
            if (resolvedActiveBody is null)
            {
                try
                {
                    resolvedActiveBody = await _workspaceService.ReadFileAsync(workspaceRoot, activeFilePath, ct);
                }
                catch
                {
                    resolvedActiveBody = null;
                }
            }

            sb.AppendLine($"Active Editor File: {activeFilePath}{(isUnsavedBuffer ? " (live editor buffer)" : "")}");
            if (!string.IsNullOrWhiteSpace(selectedCode))
            {
                var clippedSel = TruncateToTokenBudget(selectedCode, Math.Min(2500, remainingBudgetTokens / 2));
                sb.AppendLine("Selected Code in Active Editor:");
                sb.AppendLine("```");
                sb.AppendLine(clippedSel);
                sb.AppendLine("```");
                remainingBudgetTokens -= EstimateTokens(clippedSel);
            }

            if (!string.IsNullOrWhiteSpace(resolvedActiveBody) && remainingBudgetTokens > 400)
            {
                int activeFileBudget = Math.Min(4500, remainingBudgetTokens / 2);
                var clippedActive = TruncateToTokenBudget(resolvedActiveBody, activeFileBudget);
                sb.AppendLine($"--- Active File Content ({activeFilePath}) ---");
                sb.AppendLine(clippedActive);
                remainingBudgetTokens -= EstimateTokens(clippedActive);
            }
        }

        // 2. Explicit Attached Files & @Mentions
        var explicitFiles = new List<string>();
        if (attachedFiles is not null)
        {
            foreach (var f in attachedFiles.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                if (includedFiles.Add(f)) explicitFiles.Add(f);
            }
        }

        bool includeGit = false;
        foreach (Match match in MentionRegex.Matches(userPrompt ?? string.Empty))
        {
            var token = match.Groups[1].Value;
            if (string.Equals(token, "Git", StringComparison.OrdinalIgnoreCase))
            {
                includeGit = true;
                if (!refs.Contains("@Git")) refs.Add("@Git");
            }
            else if (token.Contains('.') && includedFiles.Add(token))
            {
                explicitFiles.Add(token);
            }
        }

        foreach (var relPath in explicitFiles.Take(8))
        {
            if (remainingBudgetTokens <= 300) break;
            try
            {
                var content = await _workspaceService.ReadFileAsync(workspaceRoot, relPath, ct);
                int perFileBudget = Math.Min(3000, Math.Max(400, remainingBudgetTokens / Math.Max(1, explicitFiles.Count)));
                var clipped = TruncateToTokenBudget(content, perFileBudget);
                sb.AppendLine($"\n--- Referenced File: {relPath} ---");
                sb.AppendLine(clipped);
                remainingBudgetTokens -= EstimateTokens(clipped);
                if (!refs.Contains(relPath)) refs.Add(relPath);
            }
            catch
            {
                // Ignore unresolved @mention
            }
        }

        // 3. @Git Context
        if (includeGit && remainingBudgetTokens > 300)
        {
            try
            {
                var gitStatus = await _gitService.GetStatusAsync(workspaceRoot, ct);
                var gitDiff = await _gitService.GetDiffAsync(workspaceRoot, null, staged: false, ct);
                var gitBlock = new StringBuilder();
                gitBlock.AppendLine($"\n--- @Git Context (Branch: {gitStatus.CurrentBranch}) ---");
                foreach (var ch in gitStatus.Changes.Take(30))
                {
                    gitBlock.AppendLine($"{ch.DisplayStatus} {ch.RelativePath}");
                }
                if (!string.IsNullOrWhiteSpace(gitDiff))
                {
                    gitBlock.AppendLine(TruncateToTokenBudget(gitDiff, Math.Min(2200, remainingBudgetTokens)));
                }
                var renderedGit = gitBlock.ToString();
                sb.AppendLine(renderedGit);
                remainingBudgetTokens -= EstimateTokens(renderedGit);
            }
            catch
            {
                // Non-git folder
            }
        }

        // 4. Automatic Relevance-Ranked Codebase Snippet Selection (when prompt references identifiers/symbols)
        if (remainingBudgetTokens > 500 && !string.IsNullOrWhiteSpace(userPrompt))
        {
            var candidateKeywords = KeywordTokenizer.Matches(userPrompt)
                .Select(m => m.Value)
                .Where(w => !StopWords.Contains(w))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(w => char.IsUpper(w[0]) || w.Contains('_')) // Prefer PascalCase/snake_case symbols
                .ThenByDescending(w => w.Length)
                .Take(3)
                .ToList();

            if (candidateKeywords.Count > 0)
            {
                List<string> autoHits;
                if (_codeIndex is not null && _codeIndex.HasIndex(workspaceRoot))
                {
                    var symbolHits = new List<string>();
                    foreach (var kw in candidateKeywords)
                    {
                        var syms = _codeIndex.SearchSymbols(workspaceRoot, kw, 6);
                        foreach (var s in syms)
                        {
                            if (!includedFiles.Contains(s.Path))
                                symbolHits.Add($"{s.Path}:{s.StartLine}: [{s.Kind}] {s.Name}");
                        }
                    }
                    autoHits = symbolHits.Distinct().Take(12).ToList();
                }
                else
                {
                    // Single-pass indexed search across all candidate keywords simultaneously!
                    var hits = await _workspaceService.SearchManyInWorkspaceAsync(workspaceRoot, candidateKeywords, maxResults: 16, ct);
                    autoHits = hits
                        .Where(h => !includedFiles.Contains(h.RelativePath))
                        .Select(h => $"{h.RelativePath}:{h.LineNumber}: {h.LinePreview}")
                        .Distinct()
                        .Take(12)
                        .ToList();
                }

                if (autoHits.Count > 0)
                {
                    var autoBlock = TruncateToTokenBudget(string.Join("\n", autoHits), Math.Min(1200, remainingBudgetTokens));
                    sb.AppendLine("\n--- Relevant Workspace Symbols & Locations ---");
                    sb.AppendLine(autoBlock);
                }
            }
        }

        return (sb.ToString().Trim(), refs);
    }

    public int EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;

        // Distinguish code/JSON punctuation density vs natural language prose for sharper token budgeting
        int punctuation = 0;
        int nonAscii = 0;
        int sampleLen = Math.Min(text.Length, 4096);
        for (int i = 0; i < sampleLen; i++)
        {
            char c = text[i];
            if (c is '{' or '}' or '(' or ')' or '[' or ']' or ';' or '<' or '>' or '=' or ':' or '"')
                punctuation++;
            else if (c > 127)
                nonAscii++;
        }

        double punctRatio = (double)punctuation / sampleLen;
        double nonAsciiRatio = (double)nonAscii / sampleLen;

        // Code & Turkish/non-ASCII UTF-8 tokens average fewer chars per token (~3.0-3.3) than plain English prose (~3.9)
        double charsPerToken = 3.85 - Math.Min(0.85, punctRatio * 3.2) - Math.Min(0.45, nonAsciiRatio * 1.5);
        charsPerToken = Math.Clamp(charsPerToken, 2.4, 4.0);

        return Math.Max(1, (int)Math.Ceiling(text.Length / charsPerToken));
    }

    public string TruncateToTokenBudget(string text, int maxTokens)
    {
        if (string.IsNullOrEmpty(text) || maxTokens <= 0) return string.Empty;
        int currentTokens = EstimateTokens(text);
        if (currentTokens <= maxTokens) return text;

        double ratio = (double)maxTokens / currentTokens;
        int targetChars = Math.Max(64, (int)(text.Length * ratio * 0.94));
        if (targetChars >= text.Length) return text;

        // Keep head (75%) + tail (20%) so imports/signatures AND closing exports/methods remain visible!
        int headChars = (int)(targetChars * 0.78);
        int tailChars = Math.Max(0, targetChars - headChars);
        if (tailChars < 120)
        {
            return text[..targetChars] + "\n... (truncated to fit model token budget)";
        }

        return $"{text[..headChars]}\n... [truncated {currentTokens - maxTokens} tokens to fit context budget] ...\n{text[^tailChars..]}";
    }
}
