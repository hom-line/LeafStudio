using System.Globalization;
using System.Text;
using Leaf.Registry;

namespace Leaf.Search;

/// <summary>A piece of text. <see cref="Page"/> is the PDF page it is on (0: not a PDF).</summary>
public sealed record TextPart(int Page, string Text);

/// <summary>Where a word is in the text with the hash <see cref="Sha256"/>: the first piece that has it.</summary>
public sealed record TextMatch(string Sha256, long Part);

/// <summary>S6.33 (F3 A): the words inside the artifacts and sources, in an SQLite database of its own, by the SHA-256 of the
/// content. It is only a cache and knows no project, name or permission: the caller looks up the content it may show.
/// One connection writes and another reads, so a search never waits for a long write. Everything that goes wrong is an
/// <see cref="InvalidOperationException"/>.</summary>
public sealed class TextCache : IDisposable
{
    public const string Done = "done", Partial = "partial", Skipped = "skipped";
    /// <summary>The pieces overlap by the longest query, so that a word on an edge is whole in one of them.</summary>
    public const int PartLength = 8000, Overlap = 200;
    private const string Version = "1";

    private readonly object _writing = new(), _reading = new();
    private Sqlite? _write, _read;

    private TextCache() { }

    /// <summary>Opens or makes the database at <paramref name="path"/> (its folder must be there).</summary>
    public static TextCache Open(string path)
    {
        var cache = new TextCache();
        try
        {
            cache._write = Connect(path, true);
            // what is taken out is overwritten, not only let go
            cache._write.Script("PRAGMA secure_delete = ON;");
            cache._write.Script("PRAGMA journal_mode = WAL;");
            cache._write.Transaction(() =>
            {
                cache._write.Script("""
                    CREATE TABLE IF NOT EXISTS meta (version TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS texts (id INTEGER PRIMARY KEY, sha256 TEXT NOT NULL UNIQUE, state TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS parts (id INTEGER PRIMARY KEY, text_id INTEGER NOT NULL, page INTEGER NOT NULL, text TEXT NOT NULL, norm TEXT NOT NULL);
                    CREATE INDEX IF NOT EXISTS ix_parts_text ON parts(text_id);
                    CREATE VIRTUAL TABLE IF NOT EXISTS words USING fts4(tokens, tokenize=simple);
                    INSERT INTO meta (version) SELECT '1' WHERE NOT EXISTS (SELECT 1 FROM meta);
                    """);
                return 0;
            });
            if (cache._write.Scalar("SELECT version FROM meta") != Version) throw new InvalidOperationException("text cache version");
            cache._read = Connect(path, false);
            return cache;
        }
        catch (SqliteError e)
        {
            cache.Dispose();
            throw new InvalidOperationException(e.Message, e);
        }
        catch
        {
            cache.Dispose();
            throw;
        }
    }

    private static Sqlite Connect(string path, bool create)
    {
        var db = new Sqlite(path, create);
        try { db.BusyTimeout(5000); }
        catch
        {
            db.Dispose();
            throw;
        }
        return db;
    }

    private static T On<T>(object gate, Func<Sqlite?> db, Func<Sqlite, T> body)
    {
        lock (gate)
        {
            if (db() is not { } open) throw new ObjectDisposedException(nameof(TextCache));
            try { return body(open); }
            catch (SqliteError e) { throw new InvalidOperationException(e.Message, e); }
        }
    }

    private T Writing<T>(Func<Sqlite, T> body) => On(_writing, () => _write, body);
    private T Reading<T>(Func<Sqlite, T> body) => On(_reading, () => _read, body);

    /// <summary>Text that can be normalised and kept: no half characters, no U+FFFE or U+FFFF, and no NUL (SQLite ends a text there).</summary>
    private static string Clean(string text) =>
        Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)).Replace('\0', ' ').Replace('\uFFFE', ' ').Replace('\uFFFF', ' ');

    /// <summary>Text as the words are compared.</summary>
    public static string Norm(string text) => SearchText.Normalize(Clean(text));

    private static long Number(string? text) => long.Parse(text ?? "0", CultureInfo.InvariantCulture);

    /// <summary>What is known of each content: <see cref="Done"/>, <see cref="Partial"/> or <see cref="Skipped"/>.</summary>
    public IReadOnlyDictionary<string, string> States() =>
        Reading(db => db.Query("SELECT sha256, state FROM texts").ToDictionary(r => r[0]!, r => r[1]!, StringComparer.Ordinal));

    /// <summary>How many bytes the database takes.</summary>
    public long Size() => Writing(db => Number(db.Scalar("PRAGMA page_count")) * Number(db.Scalar("PRAGMA page_size")));

    /// <summary>Keeps the text of one content, all of it or nothing.</summary>
    public void Put(string sha256, string state, IReadOnlyList<TextPart> parts) => Writing(db => db.Transaction(() =>
    {
        Remove(db, sha256);
        db.Execute("INSERT INTO texts (sha256, state) VALUES (?, ?)", sha256, state);
        long id = Number(db.Scalar("SELECT last_insert_rowid()"));
        foreach (var part in parts)
            for (int at = 0; at < part.Text.Length; at += PartLength)
            {
                string text = Clean(part.Text.Substring(at, Math.Min(PartLength + Overlap, part.Text.Length - at)));
                string norm = SearchText.Normalize(text);
                if (norm.Length == 0) continue;
                db.Execute("INSERT INTO parts (text_id, page, text, norm) VALUES (?, ?, ?, ?)", id, part.Page, text, norm);
                long row = Number(db.Scalar("SELECT last_insert_rowid()"));
                db.Execute("INSERT INTO words (docid, tokens) VALUES (?, ?)", row, string.Join(" ", SearchText.Tokens(norm)));
            }
        return 0;
    }));

    /// <summary>Takes out every content that is not in <paramref name="wanted"/>.</summary>
    public int Keep(IReadOnlySet<string> wanted) => Writing(db =>
    {
        var gone = db.Query("SELECT sha256 FROM texts").Select(r => r[0]!).Where(s => !wanted.Contains(s)).ToList();
        if (gone.Count == 0) return 0;
        db.Transaction(() =>
        {
            foreach (string sha in gone) Remove(db, sha);
            // the words of what was taken out stay in the index until it is merged
            db.Execute("INSERT INTO words (words) VALUES ('optimize')");
            return 0;
        });
        db.Query("PRAGMA wal_checkpoint(TRUNCATE)");
        return gone.Count;
    });

    private static void Remove(Sqlite db, string sha256)
    {
        if (db.Scalar("SELECT id FROM texts WHERE sha256 = ?", sha256) is not { } found) return;
        long id = Number(found);
        db.Execute("DELETE FROM words WHERE docid IN (SELECT id FROM parts WHERE text_id = ?)", id);
        db.Execute("DELETE FROM parts WHERE text_id = ?", id);
        db.Execute("DELETE FROM texts WHERE id = ?", id);
    }

    /// <summary>The contents that have <paramref name="term"/> (already normalised). A word is found by how it begins, Chinese,
    /// Japanese and Korean anywhere. Null: one such character alone, and too much text to look through.</summary>
    public IReadOnlyList<TextMatch>? Find(string term) => Reading<IReadOnlyList<TextMatch>?>(db =>
    {
        var tokens = SearchText.Tokens(term, loneCjk: false);
        const string cols = "SELECT t.sha256, min(p.id) FROM parts p JOIN texts t ON t.id = p.text_id WHERE ", by = " GROUP BY t.sha256";
        List<string?[]> rows;
        if (tokens.Count > 0)
        {
            // each token by itself: the exact check says whether they are next to each other
            string last = tokens[^1];
            string match = string.Join(" ", tokens.Distinct().Select(t => t == last && !SearchText.IsCjk(t[0]) ? t + "*" : t));
            rows = db.Query(cols + "p.id IN (SELECT docid FROM words WHERE words MATCH ?) AND instr(p.norm, ?) > 0" + by, match, term);
        }
        else
        {
            if (Number(db.Scalar("SELECT count(*) FROM (SELECT 1 FROM parts LIMIT " + (SearchIndex.ScanLimit + 1).ToString(CultureInfo.InvariantCulture) + ")")) > SearchIndex.ScanLimit) return null;
            rows = db.Query(cols + "instr(p.norm, ?) > 0" + by, term);
        }
        return rows.Select(r => new TextMatch(r[0]!, Number(r[1]))).ToList();
    });

    /// <summary>A piece found for the knowledge base, with the content it is in.</summary>
    public sealed record Found(string Sha256, long Part, int Page, string Text);

    /// <summary>S6.46 (K3 A): at most <paramref name="limit"/> pieces of the contents <paramref name="sha256s"/> that have at least one of the
    /// tokens in <paramref name="match"/> (an FTS4 query: quoted tokens joined by OR).</summary>
    public IReadOnlyList<Found> Candidates(string match, IReadOnlyList<string> sha256s, int limit) => Reading<IReadOnlyList<Found>>(db =>
    {
        var found = new List<Found>();
        foreach (var chunk in sha256s.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(400))
        {
            if (found.Count >= limit) break;
            var args = new List<object?> { match };
            args.AddRange(chunk);
            foreach (var r in db.Query("SELECT t.sha256, p.id, p.page, p.text FROM parts p JOIN texts t ON t.id = p.text_id WHERE p.id IN (SELECT docid FROM words WHERE words MATCH ?) " +
                                       "AND t.sha256 IN (" + string.Join(",", chunk.Select(_ => "?")) + ") ORDER BY p.id LIMIT " + (limit - found.Count).ToString(CultureInfo.InvariantCulture), [.. args]))
                found.Add(new Found(r[0]!, Number(r[1]), (int)Number(r[2]), r[3]!));
        }
        return found;
    });

    /// <summary>One piece, as it was written (null: taken out since).</summary>
    public TextPart? Part(long id) => Reading(db =>
        db.Query("SELECT page, text FROM parts WHERE id = ?", id) is [var row] ? new TextPart((int)Number(row[0]), row[1]!) : null);

    public void Dispose()
    {
        lock (_reading)
        {
            _read?.Dispose();
            _read = null;
        }
        lock (_writing)
        {
            _write?.Dispose();
            _write = null;
        }
    }
}
