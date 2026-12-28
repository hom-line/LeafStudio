// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using LeafStem.Core.Security;

namespace LeafStem.Orchestrator.Search;

/// <summary>
/// A contiguous line-numbered chunk extracted from a read-only local file.
/// </summary>
public sealed record DocumentChunk(
    string FilePath,
    string RelativePath,
    int StartLine,
    int EndLine,
    string Content);

/// <summary>
/// A ranked BM25 retrieval match returned for transparent citation display.
/// </summary>
public sealed record RetrievalCitation(
    DocumentChunk Chunk,
    double Score)
{
    public string PillLabel => $"📄 {Path.GetFileName(Chunk.RelativePath)}:L{Chunk.StartLine}-{Chunk.EndLine}";
}

/// <summary>
/// Pure C# zero-database local folder BM25 retriever with mixed English word + CJK bigram tokenization.
/// Scans files strictly read-only and registers every indexed file with <see cref="ReadOnlySourceGuard"/>.
/// </summary>
public sealed class LocalFolderBm25Index
{
    private const long MaxFileSizeBytes = 2L * 1024 * 1024; // 2 MiB
    private const int LinesPerChunk = 25;
    private const int OverlapLines = 5;
    private const double K1 = 1.5;
    private const double B = 0.75;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".cs", ".json", ".axaml", ".py", ".ts"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", "node_modules", ".vs", ".idea", ".quarantine"
    };

    private readonly ReadOnlySourceGuard _sourceGuard;
    private readonly List<IndexedChunk> _indexedChunks = new();
    private readonly Dictionary<string, int> _documentFrequencies = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _indexedFiles = new();
    private double _averageDocLength;

    public LocalFolderBm25Index(ReadOnlySourceGuard sourceGuard)
    {
        _sourceGuard = sourceGuard ?? throw new ArgumentNullException(nameof(sourceGuard));
    }

    public string? RootFolderPath { get; private set; }
    public int IndexedFileCount => _indexedFiles.Count;
    public int IndexedChunkCount => _indexedChunks.Count;
    public IReadOnlyList<string> IndexedFiles => _indexedFiles.AsReadOnly();
    public bool IsLoaded => _indexedChunks.Count > 0;

    /// <summary>
    /// Clears all in-memory chunks and resets the index.
    /// </summary>
    public void Clear()
    {
        RootFolderPath = null;
        _indexedChunks.Clear();
        _documentFrequencies.Clear();
        _indexedFiles.Clear();
        _averageDocLength = 0;
    }

    /// <summary>
    /// Recursively indexes supported text/code files in <paramref name="folderPath"/> in strictly read-only mode.
    /// </summary>
    public (int FileCount, int ChunkCount) IndexFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            throw new DirectoryNotFoundException($"Folder not found: '{folderPath}'.");
        }

        Clear();
        string fullRoot = Path.GetFullPath(folderPath);
        RootFolderPath = fullRoot;

        long totalTerms = 0;

        foreach (string filePath in EnumerateEligibleFiles(fullRoot))
        {
            var info = new FileInfo(filePath);
            if (info.Length == 0 || info.Length > MaxFileSizeBytes)
            {
                continue;
            }

            string content;
            try
            {
                content = File.ReadAllText(filePath, Encoding.UTF8);
            }
            catch
            {
                continue;
            }

            // Lock every indexed file in ReadOnlySourceGuard so it can never be overwritten.
            string normalizedPath = _sourceGuard.RegisterProtectedSource(filePath);
            _indexedFiles.Add(normalizedPath);

            string relativePath = Path.GetRelativePath(fullRoot, normalizedPath);
            string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal)
                                    .Replace('\r', '\n')
                                    .Split('\n');

            int step = Math.Max(1, LinesPerChunk - OverlapLines);
            for (int start = 0; start < lines.Length; start += step)
            {
                int count = Math.Min(LinesPerChunk, lines.Length - start);
                string chunkText = string.Join('\n', lines, start, count);
                if (string.IsNullOrWhiteSpace(chunkText))
                {
                    if (start + count >= lines.Length) break;
                    continue;
                }

                var chunk = new DocumentChunk(
                    FilePath: normalizedPath,
                    RelativePath: relativePath,
                    StartLine: start + 1,
                    EndLine: start + count,
                    Content: chunkText);

                var tokens = Tokenize(chunkText);
                var tf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string token in tokens)
                {
                    tf[token] = tf.TryGetValue(token, out int existing) ? existing + 1 : 1;
                }

                foreach (string uniqueTerm in tf.Keys)
                {
                    _documentFrequencies[uniqueTerm] = _documentFrequencies.TryGetValue(uniqueTerm, out int df) ? df + 1 : 1;
                }

                _indexedChunks.Add(new IndexedChunk(chunk, tf, tokens.Count));
                totalTerms += tokens.Count;

                if (start + count >= lines.Length)
                {
                    break;
                }
            }
        }

        _averageDocLength = _indexedChunks.Count > 0 ? (double)totalTerms / _indexedChunks.Count : 0;
        return (_indexedFiles.Count, _indexedChunks.Count);
    }

    /// <summary>
    /// Queries the in-memory BM25 index and returns the Top-K most relevant chunks.
    /// </summary>
    public IReadOnlyList<RetrievalCitation> Query(string question, int topK = 4)
    {
        if (string.IsNullOrWhiteSpace(question) || _indexedChunks.Count == 0 || topK <= 0)
        {
            return Array.Empty<RetrievalCitation>();
        }

        var queryTerms = Tokenize(question).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (queryTerms.Count == 0)
        {
            return Array.Empty<RetrievalCitation>();
        }

        int n = _indexedChunks.Count;
        var scored = new List<RetrievalCitation>();

        foreach (var doc in _indexedChunks)
        {
            double score = 0;
            foreach (string term in queryTerms)
            {
                if (!doc.TermFrequencies.TryGetValue(term, out int freq) || freq <= 0)
                {
                    continue;
                }

                int df = _documentFrequencies.TryGetValue(term, out int d) ? d : 0;
                double idf = Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));
                double denom = freq + K1 * (1.0 - B + B * (doc.Length / Math.Max(_averageDocLength, 1.0)));
                score += idf * (freq * (K1 + 1.0) / denom);
            }

            if (score > 0)
            {
                scored.Add(new RetrievalCitation(doc.Chunk, Math.Round(score, 4)));
            }
        }

        return scored
            .OrderByDescending(c => c.Score)
            .Take(topK)
            .ToList();
    }

    /// <summary>
    /// Mixed English word + CJK character bigram tokenizer.
    /// </summary>
    public static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return tokens;
        }

        var wordBuf = new StringBuilder();
        var cjkBuf = new StringBuilder();

        void FlushWord()
        {
            if (wordBuf.Length > 0)
            {
                tokens.Add(wordBuf.ToString().ToLowerInvariant());
                wordBuf.Clear();
            }
        }

        void FlushCjk()
        {
            if (cjkBuf.Length == 0) return;
            string s = cjkBuf.ToString();
            if (s.Length == 1)
            {
                tokens.Add(s);
            }
            else
            {
                for (int i = 0; i < s.Length - 1; i++)
                {
                    tokens.Add(s.Substring(i, 2));
                }
            }

            cjkBuf.Clear();
        }

        foreach (char ch in text)
        {
            if (IsCjk(ch))
            {
                FlushWord();
                cjkBuf.Append(ch);
            }
            else if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                FlushCjk();
                wordBuf.Append(ch);
            }
            else
            {
                FlushWord();
                FlushCjk();
            }
        }

        FlushWord();
        FlushCjk();
        return tokens;
    }

    private static bool IsCjk(char ch) =>
        (ch >= '\u4E00' && ch <= '\u9FFF') ||
        (ch >= '\u3400' && ch <= '\u4DBF');

    private static IEnumerable<string> EnumerateEligibleFiles(string rootDir)
    {
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            string current = stack.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                if (AllowedExtensions.Contains(Path.GetExtension(file)))
                {
                    yield return file;
                }
            }

            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (string subDir in dirs)
            {
                string dirName = Path.GetFileName(subDir);
                if (!IgnoredDirectories.Contains(dirName))
                {
                    stack.Push(subDir);
                }
            }
        }
    }

    private sealed record IndexedChunk(
        DocumentChunk Chunk,
        Dictionary<string, int> TermFrequencies,
        int Length);
}
