using System.Text;
using System.Text.Json;

namespace DuplexScanPDF.Dsp;

/// <summary>GlyphSense V7.9 and phrase V7.97 files, with the Tk schema and JSON bytes.</summary>
internal sealed class HandwritingMemoryStore(string root)
{
    private readonly string _glyphDb = Path.Combine(root, "glyphsense_v79.sqlite3");
    private readonly string _phrasesDb = Path.Combine(root, "glyphsense_phrases_v797.sqlite3");
    private readonly string _settings = Path.Combine(root, "glyphsense_v79_settings.json");
    private readonly string _board = Path.Combine(root, "glyphsense_board_settings.json");
    private const string GlyphSchema = "CREATE TABLE IF NOT EXISTS examples (id INTEGER PRIMARY KEY, label TEXT NOT NULL, " +
        "strokes TEXT NOT NULL, created_at TEXT DEFAULT CURRENT_TIMESTAMP)";
    private const string PhraseSchema = "CREATE TABLE IF NOT EXISTS phrases(phrase TEXT PRIMARY KEY, uses INTEGER NOT NULL DEFAULT 1," +
        "updated TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP)";

    internal bool Enabled()
    {
        var data = ReadObject(_settings, strictObject: true);
        return !data.TryGetValue("local_memory", out object? value) || value is not false;
    }

    internal bool SetEnabled(bool enabled)
    {
        try
        {
            WriteAtomic(_settings, PythonJson.Dumps(new Dictionary<string, object?>
            {
                ["local_memory"] = enabled, ["community_upload"] = false,
            }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new AlgoException("WORKER_ERROR"); }
        return Enabled();
    }

    internal int GlyphCount()
    {
        if (!File.Exists(_glyphDb)) return 0;
        using var db = new NativeSqlite(_glyphDb, GlyphSchema);
        return db.ScalarInt("SELECT COUNT(*) FROM examples");
    }

    internal bool RememberGlyph(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, string label)
    {
        if (!Enabled()) return false;
        label = label.Trim();
        if (label.EnumerateRunes().Count() is < 1 or > 32 || strokes.Count is < 1 or > 256)
            throw new AlgoException("BAD_ARGUMENT");
        var paths = new List<object?>();
        foreach (var stroke in strokes)
        {
            if (stroke.Count is < 1 or > 5000) throw new AlgoException("BAD_ARGUMENT");
            var points = new List<object?>();
            foreach (var (x, y) in stroke)
            {
                if (!(x >= 0 && x <= 1 && y >= 0 && y <= 1)) throw new AlgoException("BAD_ARGUMENT");
                points.Add(new object?[] { x, y });
            }
            paths.Add(points);
        }
        using var db = new NativeSqlite(_glyphDb, GlyphSchema);
        db.Transaction(() =>
        {
            db.Execute("INSERT INTO examples(label,strokes) VALUES (?,?)", label, PythonJson.Dumps(paths));
            db.Execute("DELETE FROM examples WHERE id NOT IN (SELECT id FROM examples ORDER BY id DESC LIMIT 1000)");
        });
        return true;
    }

    internal int ClearGlyphs()
    {
        int count = 0;
        if (File.Exists(_glyphDb))
        {
            using var db = new NativeSqlite(_glyphDb, GlyphSchema);
            db.Transaction(() =>
            {
                count = db.ScalarInt("SELECT COUNT(*) FROM examples");
                db.Execute("DELETE FROM examples");
            });
        }
        try { File.Delete(Path.Combine(root, "glyphsense_my_characters.json")); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { File.Delete(Path.Combine(root, "glyphsense_confirmed_templates.json")); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        return count;
    }

    internal bool ExtraFilesExist() => File.Exists(Path.Combine(root, "glyphsense_my_characters.json")) ||
        File.Exists(Path.Combine(root, "glyphsense_confirmed_templates.json"));

    /// <summary>GlyphMemory.examples(limit): (label, strokes) newest first; [] when the memory is off. An example
    /// whose strokes are not lists of [x, y, ...] numbers is left out (Python skips it when it fails to read it).</summary>
    internal List<(string Label, (double X, double Y)[][] Strokes)> Examples(int limit = 300)
    {
        if (!File.Exists(_glyphDb) || !Enabled()) return [];
        using var db = new NativeSqlite(_glyphDb, GlyphSchema);
        var rows = db.Query("SELECT label,strokes FROM examples ORDER BY id DESC LIMIT ?", Math.Max(1, Math.Min(1000, limit)));
        var output = new List<(string, (double X, double Y)[][])>();
        foreach (var row in rows)
        {
            try
            {
                using var doc = JsonDocument.Parse(row[1] ?? "");
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                var strokes = new List<(double X, double Y)[]>();
                bool ok = true;
                foreach (var s in doc.RootElement.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Array) { ok = false; break; }
                    var pts = new List<(double X, double Y)>();
                    foreach (var p in s.EnumerateArray())
                    {
                        if (p.ValueKind != JsonValueKind.Array || p.GetArrayLength() < 2 ||
                            p[0].ValueKind != JsonValueKind.Number || p[1].ValueKind != JsonValueKind.Number) { ok = false; break; }
                        pts.Add((p[0].GetDouble(), p[1].GetDouble()));
                    }
                    if (!ok) break;
                    strokes.Add(pts.ToArray());
                }
                if (ok) output.Add((row[0] ?? "", strokes.ToArray()));
            }
            catch (JsonException) { }
        }
        return output;
    }

    /// <summary>PhraseMemory.phrases(limit): most used first; [] when the memory is off.</summary>
    internal List<string> Phrases(int limit = 2000)
    {
        if (!Enabled() || !File.Exists(_phrasesDb)) return [];
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        return db.Query("SELECT phrase FROM phrases ORDER BY uses DESC,updated DESC LIMIT ?", Math.Max(1, Math.Min(5000, limit)))
            .Select(row => row[0] ?? "").ToList();
    }

    internal string Root => root;

    internal int PhraseCount()
    {
        if (!File.Exists(_phrasesDb)) return 0;
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        return db.ScalarInt("SELECT COUNT(*) FROM phrases");
    }

    internal bool RememberPhrase(string phrase)
    {
        if (!Enabled()) return false;
        phrase = phrase.Trim();
        if (phrase.EnumerateRunes().Count() is < 2 or > 300 || phrase.Contains('\0') || phrase.Any(c => c < 32 && c is not ('\n' or '\t')))
            throw new AlgoException("BAD_ARGUMENT");
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        db.Transaction(() =>
        {
            db.Execute("INSERT INTO phrases(phrase,uses) VALUES (?,1) " +
                "ON CONFLICT(phrase) DO UPDATE SET uses=uses+1, updated=CURRENT_TIMESTAMP", phrase);
            db.Execute("DELETE FROM phrases WHERE phrase IN (" +
                "SELECT phrase FROM phrases ORDER BY updated DESC,uses DESC LIMIT -1 OFFSET 2000)");
        });
        return true;
    }

    internal IReadOnlyList<string> Predict(string prefix)
    {
        if (!Enabled() || !File.Exists(_phrasesDb)) return [];
        prefix = prefix.Trim();
        if (prefix.EnumerateRunes().Count() is < 1 or > 100) return [];
        string escaped = prefix.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        return db.Query("SELECT phrase FROM phrases WHERE phrase LIKE ? ESCAPE '\\' " +
            "AND phrase<>? ORDER BY uses DESC,updated DESC LIMIT ?", escaped, prefix, 10)
            .Select(row => row[0] ?? "").ToList();
    }

    internal int ClearPhrases()
    {
        if (!File.Exists(_phrasesDb)) return 0;
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        int count = 0;
        db.Transaction(() =>
        {
            count = db.ScalarInt("SELECT COUNT(*) FROM phrases");
            db.Execute("DELETE FROM phrases");
        });
        return count;
    }

    // ------------------------------------------------------------------ S6.83v: the handwriting sync (H2 A: row by row, the Tk tables as they are)
    /// <summary>Every example as stored (label, strokes JSON, created_at), oldest first.</summary>
    internal List<(string Label, string Strokes, string Created)> GlyphRows()
    {
        if (!File.Exists(_glyphDb)) return [];
        using var db = new NativeSqlite(_glyphDb, GlyphSchema);
        return db.Query("SELECT label,strokes,created_at FROM examples ORDER BY id").Select(r => (r[0] ?? "", r[1] ?? "", r[2] ?? "")).ToList();
    }

    /// <summary>Adds the examples not here yet (the same label and strokes are one example), oldest first, then keeps the newest 1000 as
    /// <see cref="RememberGlyph"/> does. The number added.</summary>
    internal int AddGlyphRows(IEnumerable<(string Label, string Strokes, string Created)> rows)
    {
        var have = GlyphRows().Select(r => r.Label + "\n" + r.Strokes).ToHashSet(StringComparer.Ordinal);
        var fresh = rows.Where(r => r.Label.Length > 0 && r.Strokes.Length > 0 && have.Add(r.Label + "\n" + r.Strokes))
            .OrderBy(r => r.Created, StringComparer.Ordinal).ToList();
        if (fresh.Count == 0) return 0;
        using var db = new NativeSqlite(_glyphDb, GlyphSchema);
        db.Transaction(() =>
        {
            foreach (var (label, strokes, created) in fresh)
                if (created.Length > 0) db.Execute("INSERT INTO examples(label,strokes,created_at) VALUES (?,?,?)", label, strokes, created);
                else db.Execute("INSERT INTO examples(label,strokes) VALUES (?,?)", label, strokes);
            db.Execute("DELETE FROM examples WHERE id NOT IN (SELECT id FROM examples ORDER BY id DESC LIMIT 1000)");
        });
        return fresh.Count;
    }

    /// <summary>Every phrase as stored (phrase, uses, updated).</summary>
    internal List<(string Phrase, int Uses, string Updated)> PhraseRows()
    {
        if (!File.Exists(_phrasesDb)) return [];
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        return db.Query("SELECT phrase,uses,updated FROM phrases ORDER BY phrase")
            .Select(r => (r[0] ?? "", int.TryParse(r[1], System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : 1, r[2] ?? "")).ToList();
    }

    /// <summary>Puts the other side's phrases in: one phrase is one row, its uses the larger of the two, its time the newer (never added
    /// up, so syncing back and forth does not grow them), then the 2000 kept as <see cref="RememberPhrase"/> keeps them. The number new.</summary>
    internal int MergePhrases(IEnumerable<(string Phrase, int Uses, string Updated)> rows)
    {
        var mine = PhraseRows().ToDictionary(r => r.Phrase, StringComparer.Ordinal);
        var change = rows.Where(r => r.Phrase.Length > 0 && (!mine.TryGetValue(r.Phrase, out var m) || r.Uses > m.Uses ||
            string.CompareOrdinal(r.Updated, m.Updated) > 0)).ToList();
        if (change.Count == 0) return 0;
        int fresh = change.Count(r => !mine.ContainsKey(r.Phrase));
        using var db = new NativeSqlite(_phrasesDb, PhraseSchema);
        db.Transaction(() =>
        {
            foreach (var (phrase, uses, updated) in change)
                db.Execute("INSERT INTO phrases(phrase,uses,updated) VALUES (?,?,?) ON CONFLICT(phrase) DO UPDATE SET " +
                    "uses=MAX(uses,excluded.uses), updated=MAX(updated,excluded.updated)", phrase, Math.Max(1, uses),
                    updated.Length > 0 ? updated : DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            db.Execute("DELETE FROM phrases WHERE phrase IN (" +
                "SELECT phrase FROM phrases ORDER BY updated DESC,uses DESC LIMIT -1 OFFSET 2000)");
        });
        return fresh;
    }

    /// <summary>The memory files the sync may replace or clear (to back them up first).</summary>
    internal IEnumerable<string> MemoryFiles() =>
        new[] { _glyphDb, _phrasesDb, Path.Combine(root, "glyphsense_my_characters.json"), Path.Combine(root, "glyphsense_confirmed_templates.json") }
            .Where(File.Exists);

    internal bool BoardSetting(string key)
    {
        var data = ReadObject(_board);
        return data.TryGetValue(key, out object? value) && value is bool flag ? flag : true;
    }

    internal bool SaveBoardSetting(string key, bool value)
    {
        var data = ReadObject(_board);
        data[key] = value;
        try { WriteAtomic(_board, PythonJson.Dumps(data)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return BoardSetting(key);
    }

    private static Dictionary<string, object?> ReadObject(string path, bool strictObject = false)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return (Dictionary<string, object?>)PythonJson.FromElement(doc.RootElement)!;
            if (strictObject) throw new AlgoException("WORKER_ERROR");
            return [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>Attempts at replacing the file, and the wait between them (S5.1t126).</summary>
    internal const int ReplaceAttempts = 20;
    internal static readonly TimeSpan ReplaceWait = TimeSpan.FromMilliseconds(25);

    /// <summary>Writes a .tmp and moves it over the file. Windows refuses the move while another program has the file open
    /// (IOException / UnauthorizedAccessException), so the move is tried again for about half a second (S5.1t126: before,
    /// the one refusal lost the setting without a word). On the last refusal the .tmp is removed and the error is thrown.</summary>
    private static void WriteAtomic(string path, string data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = Path.ChangeExtension(path, ".tmp");
        File.WriteAllText(temporary, data, new UTF8Encoding(false));
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < ReplaceAttempts)
            {
                Thread.Sleep(ReplaceWait);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }
}
