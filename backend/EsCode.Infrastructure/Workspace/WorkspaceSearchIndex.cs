using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EsCode.Application.Interfaces;
using EsCode.Domain.Models;

namespace EsCode.Infrastructure.Workspace;

/// <summary>Short-lived in-memory line index of a workspace's text files, used for lexical code search.</summary>
internal sealed class WorkspaceSearchIndex
{
    private readonly ISettingsService _settingsService;

    private sealed record IndexedFileEntry(string RelativePath, string FileNameNoExt, DateTime LastWriteUtc, string[] Lines);
    private sealed record WorkspaceIndexSnapshot(DateTime BuiltAtUtc, List<IndexedFileEntry> Files);
    private readonly ConcurrentDictionary<string, WorkspaceIndexSnapshot> _indexCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".ico", ".webp", ".pdf", ".zip", ".dll", ".exe", ".pdb", ".db", ".sqlite", ".woff", ".woff2", ".ttf", ".pack", ".idx"
    };

    private static readonly Regex SymbolDeclRegex = new(
        @"\b(class|interface|record|struct|enum|function|def|const|let|var|export|public|private|protected|internal|async|Task)\b",
        RegexOptions.Compiled);

    private static readonly char[] QueryTokenSeparators = [' ', '\t', '/', '\\', '.', ',', ';', '(', ')'];

    public WorkspaceSearchIndex(ISettingsService settingsService)
    {
        _settingsService = settingsService;
    }

    public void Invalidate(string canonicalRoot) => _indexCache.TryRemove(canonicalRoot, out _);

    public async Task<List<CodeSearchHit>> SearchAsync(
        string fullRoot,
        string[] cleanQueries,
        int maxResults,
        CancellationToken ct)
    {
        var snapshot = await GetOrBuildWorkspaceIndexAsync(fullRoot, ct);

        var querySpecs = cleanQueries.Select(q =>
        {
            var tokens = q
                .Split(QueryTokenSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return (Raw: q, Tokens: tokens.Length > 0 ? tokens : new[] { q });
        }).ToArray();

        var scoredHits = new List<(int Score, CodeSearchHit Hit)>();

        // Single pass across the indexed workspace files for ALL queries simultaneously!
        foreach (var entry in snapshot.Files)
        {
            ct.ThrowIfCancellationRequested();

            int maxPathBonus = 0;
            foreach (var spec in querySpecs)
            {
                int pb = 0;
                if (string.Equals(entry.FileNameNoExt, spec.Raw, StringComparison.OrdinalIgnoreCase))
                    pb += 60;
                else if (entry.RelativePath.Contains(spec.Raw, StringComparison.OrdinalIgnoreCase))
                    pb += 25;
                else
                    pb += spec.Tokens.Count(t => entry.RelativePath.Contains(t, StringComparison.OrdinalIgnoreCase)) * 10;

                if (pb > maxPathBonus) maxPathBonus = pb;
            }

            int perFileCount = 0;
            for (int i = 0; i < entry.Lines.Length; i++)
            {
                var line = entry.Lines[i];
                int bestLineScore = 0;
                string? matchedRaw = null;

                foreach (var spec in querySpecs)
                {
                    int ls = 0;
                    if (line.Contains(spec.Raw, StringComparison.Ordinal))
                        ls += 45;
                    else if (line.Contains(spec.Raw, StringComparison.OrdinalIgnoreCase))
                        ls += 30;
                    else if (spec.Tokens.Length > 1)
                    {
                        int matchedTokens = spec.Tokens.Count(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
                        if (matchedTokens >= Math.Max(2, (spec.Tokens.Length + 1) / 2))
                            ls += matchedTokens * 9;
                    }

                    if (ls > bestLineScore)
                    {
                        bestLineScore = ls;
                        matchedRaw = spec.Raw;
                    }
                }

                if (bestLineScore == 0) continue;

                if (SymbolDeclRegex.IsMatch(line))
                    bestLineScore += 35;

                if (matchedRaw is not null && ContainsWholeIdentifier(line, matchedRaw))
                    bestLineScore += 18;

                var preview = line.Trim();
                if (preview.Length > 180) preview = preview[..180] + "...";

                scoredHits.Add((
                    bestLineScore + maxPathBonus,
                    new CodeSearchHit
                    {
                        RelativePath = entry.RelativePath,
                        LineNumber = i + 1,
                        LinePreview = preview
                    }));

                perFileCount++;
                if (perFileCount >= 12) break;
            }

            if (perFileCount == 0 && maxPathBonus >= 25)
            {
                var firstLine = entry.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? "(file match)";
                if (firstLine.Length > 180) firstLine = firstLine[..180] + "...";
                scoredHits.Add((
                    maxPathBonus,
                    new CodeSearchHit
                    {
                        RelativePath = entry.RelativePath,
                        LineNumber = 1,
                        LinePreview = firstLine
                    }));
            }
        }

        return scoredHits
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Hit.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Hit.LineNumber)
            .Take(maxResults)
            .Select(x => x.Hit)
            .ToList();
    }

    private async Task<WorkspaceIndexSnapshot> GetOrBuildWorkspaceIndexAsync(string fullRoot, CancellationToken ct)
    {
        var settings = await _settingsService.GetSettingsAsync(ct);
        var ignoreMatcher = GitIgnoreMatcher.Load(fullRoot, settings.IgnoredDirectories);

        if (_indexCache.TryGetValue(fullRoot, out var cached) &&
            (DateTime.UtcNow - cached.BuiltAtUtc) < TimeSpan.FromSeconds(4))
        {
            return cached;
        }

        // Reuse unchanged file line arrays from previous cache entry by LastWriteTimeUtc!
        var previousByPath = cached?.Files.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
        var entries = new List<IndexedFileEntry>();

        foreach (var file in EnumerateWorkspaceTextFiles(fullRoot, ignoreMatcher))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var relPath = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                var lastWrite = File.GetLastWriteTimeUtc(file);

                if (previousByPath is not null &&
                    previousByPath.TryGetValue(relPath, out var prevEntry) &&
                    prevEntry.LastWriteUtc == lastWrite)
                {
                    entries.Add(prevEntry);
                    continue;
                }

                var lines = await File.ReadAllLinesAsync(file, ct);
                entries.Add(new IndexedFileEntry(
                    relPath,
                    Path.GetFileNameWithoutExtension(relPath),
                    lastWrite,
                    lines));
            }
            catch
            {
                // Skip unreadable file
            }
        }

        var snapshot = new WorkspaceIndexSnapshot(DateTime.UtcNow, entries);
        _indexCache[fullRoot] = snapshot;
        return snapshot;
    }

    private static bool ContainsWholeIdentifier(string line, string query)
    {
        int idx = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        bool leftOk = idx == 0 || !char.IsLetterOrDigit(line[idx - 1]);
        int rightIdx = idx + query.Length;
        bool rightOk = rightIdx >= line.Length || !char.IsLetterOrDigit(line[rightIdx]);
        return leftOk && rightOk;
    }

    private static IEnumerable<string> EnumerateWorkspaceTextFiles(string rootDir, GitIgnoreMatcher ignoreMatcher)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var d in subDirs)
            {
                var relDir = Path.GetRelativePath(rootDir, d).Replace('\\', '/');
                if (!ignoreMatcher.IsIgnored(relDir, isDirectory: true))
                {
                    stack.Push(d);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var f in files)
            {
                var fileName = Path.GetFileName(f);
                if (fileName.StartsWith(".env", StringComparison.OrdinalIgnoreCase)) continue;
                var ext = Path.GetExtension(f);
                if (BinaryExtensions.Contains(ext)) continue;
                var relFile = Path.GetRelativePath(rootDir, f).Replace('\\', '/');
                if (ignoreMatcher.IsIgnored(relFile, isDirectory: false)) continue;

                var fi = new FileInfo(f);
                if (fi.Length <= 512 * 1024)
                {
                    yield return f;
                }
            }
        }
    }
}
