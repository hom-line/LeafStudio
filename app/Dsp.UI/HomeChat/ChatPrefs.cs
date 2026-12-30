using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.43 (LC6 A): how long the model may think. Off: no thinking (the template's enable_thinking false); the others: a
/// budget in tokens (thinking_budget_tokens, which this llama.cpp honours; tried 2026-12-10).</summary>
public enum ChatThinking { Off, Low, Medium, High }

/// <summary>S6.43: a role with its own words for the model, temperature and thinking (V10's Presets). S6.44: with V10's tag.</summary>
public sealed record ChatPreset(string Id, string Name, string Prompt, double Temperature, ChatThinking Thinking, bool BuiltIn = false, string Tag = "")
{
    /// <summary>S6.59 (M4 A): a built-in preset's name in the interface language (<c>chat.preset.&lt;id&gt;</c>); a person's own as typed.</summary>
    public string ShownName(Func<string, string> t) => BuiltIn ? t("chat.preset." + Id) : Name;

    /// <summary>S6.59 (M4 A): the tag, like <see cref="ShownName"/>.</summary>
    public string ShownTag(Func<string, string> t) => BuiltIn && Tag.Length > 0 ? t("chat.preset." + Id + ".tag") : Tag;
}

/// <summary>S6.43: a prompt with {{name}} or {{name:default}} blanks, called with /command (V10's templates).</summary>
public sealed record ChatTemplate(string Command, string Name, string Text, bool BuiltIn = false)
{
    private static readonly Regex Blank = new(@"\{\{\s*([^{}:]+?)\s*(?::([^{}]*))?\}\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>The blanks in order, each once: (name, default).</summary>
    public IReadOnlyList<(string Name, string Default)> Blanks() =>
        [.. Blank.Matches(Text).Select(m => (m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : "")).DistinctBy(b => b.Item1)];

    public string Fill(IReadOnlyDictionary<string, string> values) =>
        Blank.Replace(Text, m => values.TryGetValue(m.Groups[1].Value.Trim(), out var v) ? v : m.Groups[2].Success ? m.Groups[2].Value : "");
}

/// <summary>S6.44 (spec 3, V10's 技能): words added to what the model is told while it is on.</summary>
public sealed record ChatSkill(string Id, string Name, string Description, string Prompt, bool BuiltIn = false);

/// <summary>S6.43 (LC3, LC6 A), S6.44 (V4-V6 A): Leaf Chat's settings, in the chat folder's config\leaf-chat.json (this Windows
/// user's own; the test kit's in tests). Read and written whole; a file that cannot be read gives the defaults; /1 is read.</summary>
public sealed class ChatPrefs
{
    public const string Schema = "leaf.chat-settings/2", SchemaV1 = "leaf.chat-settings/1";
    public static readonly int[] Contexts = [4096, 8192, 16384];
    public static readonly int[] ThreadChoices = [0, 4, 8, 16];
    /// <summary>The hardware facts that may be shown (V10's 自訂硬體詳情顯示欄位).</summary>
    public static readonly string[] HardwareFields = ["os", "cpu", "ram", "gpu", "disk"];
    public const int MaxMaxTokens = 8192, MaxHistoryTurns = 50, MaxSystem = 4000, MaxAdded = 20;
    public const double MinRepeat = 1.0, MaxRepeat = 1.5;

    public static readonly IReadOnlyList<ChatPreset> BuiltInPresets =
    [
        new("general", "一般", "", 0.6, ChatThinking.Low, true, "平衡"),
        new("translate", "翻譯", "你是專業的學術與技術翻譯。只輸出譯文；保留數字、公式、變數名稱、引用編號與網址；用台灣用語（例如：資料、取得、局部放電）。", 0.1, ChatThinking.Off, true, "翻譯"),
        new("polish", "潤稿", "你是中文寫作編輯。幫使用者把文字改得通順、精確，保留原意；先給修改後全文，再用條列說明改了哪些地方。", 0.4, ChatThinking.Low, true, "潤稿"),
        new("code", "程式", "你是程式助手。回答要有可以直接用的程式碼（用程式碼區塊），並簡短說明。", 0.2, ChatThinking.Medium, true, "程式"),
        new("study", "讀書摘要", "你幫使用者整理學術內容。先寫三到五句重點，再用條列列出關鍵名詞和它們的意思。", 0.4, ChatThinking.Low, true, "讀書"),
    ];

    public static readonly IReadOnlyList<ChatTemplate> BuiltInTemplates =
    [
        new("translate", "翻譯", "請把下面的文字翻成{{語言:台灣繁體中文}}，只輸出譯文：\n\n{{文字}}", true),
        new("summary", "摘要", "請用{{句數:三}}句話摘要下面的內容，再列出重點：\n\n{{內容}}", true),
        new("review", "檢查", "請檢查下面的{{種類:文字}}有沒有錯誤或不清楚的地方，逐點說明並給修改建議：\n\n{{內容}}", true),
        new("explain", "解釋", "請用{{程度:大學生}}聽得懂的方式解釋：{{主題}}", true),
        new("table", "做表格", "請把下面的內容整理成表格，欄位是：{{欄位:名稱、說明、備註}}。\n\n{{內容}}", true),
        new("ocr", "文字辨識（只填提示詞；要真的做請用工具 /ocr）", "請把附加的圖片做文字辨識（OCR），輸出辨識出的文字。", true),
        new("bg", "去背（只填提示詞；要真的做請用工具 /bg）", "請把附加的圖片去背。", true),
        new("code", "撰寫程式", "請用{{語言:Python}}寫一段程式：{{需求}}\n\n請附上簡短說明。", true),
        new("idea", "靈感發想", "請針對「{{主題}}」提出{{數量:五}}個不同方向的想法，每個用一兩句話說明。", true),
    ];

    public static readonly IReadOnlyList<ChatSkill> BuiltInSkills =
    [
        new("taiwan", "台灣用語", "用台灣常用的說法和繁體字", "請一律使用台灣常用的詞彙和繁體中文，不要用中國大陸的用語。", true),
        new("honest", "不確定就說", "不知道或不確定時照實說", "不知道或不確定的事情要照實說明，不要編造數字、出處或檔案內容。", true),
    ];

    public ChatThinking Thinking { get; set; } = ChatThinking.Low;
    public string Preset { get; set; } = "general";
    /// <summary>A registered model's file name, or the whole path of a model the person added (<see cref="ModelFolders"/>, <see cref="ModelFiles"/>).</summary>
    public string Model { get; set; } = ChatRuntimePins.Default.ModelFile;
    /// <summary>S6.65: the settings file names a model that can be used (the person's choice stays).</summary>
    public bool ModelChosen { get; private set; }

    /// <summary>S6.65 (spec 4.5): no model chosen yet: the recommended one; when only the model of before is in
    /// <paramref name="models"/>, that one.</summary>
    public ChatPrefs WithModelsIn(string models)
    {
        if (!ModelChosen && Model == ChatRuntimePins.Default.ModelFile) Model = ChatModels.FirstOf(models);
        return this;
    }
    public int Context { get; set; } = 8192;
    /// <summary>0 = llama.cpp decides.</summary>
    public int Threads { get; set; }
    /// <summary>S6.44: llama.cpp's -ngl; -1 = not given (it decides), 0 = the processor only, 1-99.</summary>
    public int GpuLayers { get; set; } = -1;
    /// <summary>S6.44: at most this many tokens in an answer; 0 = no limit.</summary>
    public int MaxTokens { get; set; }
    /// <summary>S6.44: 1.0 = not sent.</summary>
    public double RepeatPenalty { get; set; } = MinRepeat;
    /// <summary>S6.44: null = the preset's.</summary>
    public double? Temperature { get; set; }
    /// <summary>S6.44: how many earlier questions (with their answers) go with a question; 0 = only the question.</summary>
    public int HistoryTurns { get; set; } = 20;
    /// <summary>S6.LH2 (C9 A): a conversation about to be longer than its context is written short first (local models; on by default).</summary>
    public bool AutoCompact { get; set; } = true;
    /// <summary>S6.LH3 (D13 A): after an answer of a local model, the next question it suggests is shown grey in the empty input (on by default).</summary>
    public bool Ghost { get; set; } = true;
    /// <summary>S6.LH5 (G13 A): Leaf Chat may read the 工作台's folder and propose changes of its files (off until the person turns it on).</summary>
    public bool WorkbenchFiles { get; set; }
    /// <summary>S6.44: the person's own words for the model (V10's System Message).</summary>
    public string SystemMessage { get; set; } = "";
    /// <summary>V1.0.0 (the user 2026-12-28): the graphics card shown, by its name; empty = 自動, the one with the most memory.</summary>
    public string GpuChoice { get; set; } = "";
    /// <summary>S6.44 (V5 A): null = not asked yet.</summary>
    public bool? HardwareConsent { get; set; }
    public HashSet<string> HardwareShown { get; } = [.. HardwareFields];
    public List<string> ModelFolders { get; } = [];
    public List<string> ModelFiles { get; } = [];
    public List<ChatPreset> CustomPresets { get; } = [];
    public List<ChatTemplate> CustomTemplates { get; } = [];
    public List<ChatSkill> CustomSkills { get; } = [];
    /// <summary>The skills that are on (none at first: what the model is told stays the preset's until the person turns one on).</summary>
    public HashSet<string> SkillsOn { get; } = [];
    public List<Guid> Pinned { get; } = [];
    public bool SideFolded { get; set; }
    /// <summary>S6.45 (U3 A): 讓 Leaf Chat 使用工具; on unless the person turned it off (still only for the projects chosen for Leaf Chat).</summary>
    public bool Tools { get; set; } = true;
    /// <summary>S6.46 (K7 A): 📖 知識庫, off until the person turns it on; (K8 A) the kinds that count.</summary>
    public bool Knowledge { get; set; }
    public bool KnowledgeNotes { get; set; } = true;
    public bool KnowledgeArtifacts { get; set; } = true;
    public bool KnowledgeSources { get; set; } = true;

    public IReadOnlyList<ChatPreset> Presets => [.. BuiltInPresets, .. CustomPresets];
    public IReadOnlyList<ChatTemplate> Templates => [.. BuiltInTemplates, .. CustomTemplates];
    public IReadOnlyList<ChatSkill> Skills => [.. BuiltInSkills, .. CustomSkills];
    public ChatPreset CurrentPreset => Presets.FirstOrDefault(p => p.Id == Preset) ?? BuiltInPresets[0];

    /// <summary>The temperature a question goes with.</summary>
    public double TemperatureNow => Temperature ?? CurrentPreset.Temperature;

    /// <summary>What goes after Leaf Chat's own words: the preset's, the person's system message and the skills that are on.</summary>
    public string Extra()
    {
        var parts = new List<string>();
        if (CurrentPreset.Prompt.Trim().Length > 0) parts.Add(CurrentPreset.Prompt.Trim());
        if (SystemMessage.Trim().Length > 0) parts.Add(SystemMessage.Trim());
        parts.AddRange(Skills.Where(s => SkillsOn.Contains(s.Id) && s.Prompt.Trim().Length > 0).Select(s => s.Prompt.Trim()));
        // agy S6.44 #3: at most MaxExtra characters in all (what comes later is left out)
        string all = string.Join("\n\n", parts);
        return all.Length <= MaxExtra ? all : all[..MaxExtra];
    }

    /// <summary>agy S6.44 #3: the preset, the system message and the skills together.</summary>
    public const int MaxExtra = 12_000;

    /// <summary>A skill's words; a skill file at most <see cref="MaxSkillFile"/> bytes.</summary>
    public const int MaxSkillPrompt = 4000, MaxSkillFile = 64 * 1024;

    public static string PathIn(string chat) => Path.Combine(chat, "config", "leaf-chat.json");

    /// <summary>agy S6.43 #6: reading and writing the file one at a time (the runtime reads it while 設定 writes it).</summary>
    private static readonly object Gate = new();
    private const int MaxFileBytes = 1 << 20;

    /// <summary>Not a link, a junction or a file kept only in a cloud (each of the chat folder, config and the file, when there).</summary>
    private static bool Plain(string chat)
    {
        foreach (string path in new[] { chat, Path.Combine(chat, "config"), PathIn(chat) })
        {
            var info = new FileInfo(path);
            if (info.Exists || Directory.Exists(path))
                if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
        }
        return true;
    }

    /// <summary>S6.44 (V4 A, agy #1): a whole path on a drive letter, written plainly: "X:\\" then names split by "\\" only. No
    /// network or device path (\\, \\?\, \\.\, "\\/"), no "/", no stream (":" after the drive), no wildcard, no "." or ".." or empty
    /// part, no part ending in a dot or a space, no reserved device name (CON, NUL, COM1…).</summary>
    public static bool LocalPath(string? path)
    {
        if (path is not { Length: > 3 and < 260 } p || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\') return false;
        if (p.IndexOf('/') >= 0 || p.IndexOf(':', 2) >= 0 || p.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0 || p.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        foreach (string part in p[3..].Split('\\'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.StartsWith(' ')) return false;
            string stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3])))
                return false;
        }
        return true;
    }

    /// <summary>A model the person added: a .gguf path in <see cref="ModelFiles"/> or right inside one of <see cref="ModelFolders"/>.</summary>
    public bool Added(string path) =>
        LocalPath(path) && path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && (ModelFiles.Contains(path, StringComparer.OrdinalIgnoreCase)
            || ModelFolders.Any(f => string.Equals(Path.GetDirectoryName(path)?.TrimEnd('\\'), f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)));

    public static ChatPrefs Load(string? chat)
    {
        var prefs = new ChatPrefs();
        if (chat is null) return prefs;
        try
        {
            string json;
            lock (Gate)
            {
                if (!Plain(chat) || !File.Exists(PathIn(chat))) return prefs;
                // S6.48: reading never stops a new copy from replacing the file (FileShare.Delete)
                using var file = new FileStream(PathIn(chat), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[MaxFileBytes + 1];
                int read = 0;
                for (int n; read < bytes.Length && (n = file.Read(bytes, read, bytes.Length - read)) > 0;) read += n;
                if (read > MaxFileBytes) return prefs;
                json = new UTF8Encoding(false).GetString(bytes, 0, read);
            }
            return Parse(json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return prefs;
    }

    /// <summary>The settings in a file's text (what is not right is left at its default).</summary>
    public static ChatPrefs Parse(string json)
    {
        var prefs = new ChatPrefs();
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || Str(o["schema"]) is not (Schema or SchemaV1)) return prefs;
            // agy S6.44 #4: a value of the wrong kind or out of range is left out by itself; the rest is still read
            static int? Int(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double d) && double.IsFinite(d) && d == Math.Floor(d)
                ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : null;
            static double? Dbl(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
            if (Enum.TryParse<ChatThinking>(Str(o["thinking"]), out var thinking) && Enum.IsDefined(thinking)) prefs.Thinking = thinking;
            if (Str(o["preset"]) is { Length: > 0 and <= 40 } preset) prefs.Preset = preset;
            if (Int(o["context"]) is { } context && Contexts.Contains(context)) prefs.Context = context;
            if (Int(o["threads"]) is { } threads && ThreadChoices.Contains(threads)) prefs.Threads = threads;
            if (Int(o["gpuLayers"]) is { } gpu) prefs.GpuLayers = Math.Clamp(gpu, -1, 99);
            if (Int(o["maxTokens"]) is { } max) prefs.MaxTokens = Math.Clamp(max, 0, MaxMaxTokens);
            if (Dbl(o["repeatPenalty"]) is { } repeat) prefs.RepeatPenalty = Math.Clamp(repeat, MinRepeat, MaxRepeat);
            if (Dbl(o["temperature"]) is { } temperature) prefs.Temperature = Math.Clamp(temperature, 0, 2);
            if (Int(o["historyTurns"]) is { } turns) prefs.HistoryTurns = Math.Clamp(turns, 0, MaxHistoryTurns);
            if (o["autoCompact"]?.GetValueKind() is JsonValueKind.False) prefs.AutoCompact = false;
            if (o["ghost"]?.GetValueKind() is JsonValueKind.False) prefs.Ghost = false;          // S6.LH3
            if (o["workbenchFiles"]?.GetValueKind() is JsonValueKind.True) prefs.WorkbenchFiles = true;          // S6.LH5
            prefs.SystemMessage = Cut(Str(o["systemMessage"]), MaxSystem);
            prefs.GpuChoice = Cut(Str(o["gpuChoice"]), 200);          // V1.0.0
            if (o["hardwareConsent"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False) prefs.HardwareConsent = (bool)o["hardwareConsent"]!;
            if (o["hardwareShown"] is JsonArray)
            {
                prefs.HardwareShown.Clear();
                foreach (var f in Strings(o["hardwareShown"]).Take(20)) if (HardwareFields.Contains(f)) prefs.HardwareShown.Add(f);
            }
            foreach (var f in Strings(o["modelFolders"]).Where(LocalPath).Take(MaxAdded)) if (!prefs.ModelFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) prefs.ModelFolders.Add(f);
            foreach (var f in Strings(o["modelFiles"]).Where(p => LocalPath(p) && p.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)).Take(MaxAdded))
                if (!prefs.ModelFiles.Contains(f, StringComparer.OrdinalIgnoreCase)) prefs.ModelFiles.Add(f);
            if (Str(o["model"]) is { } model && (ChatRuntimePins.Registered.Any(p => p.ModelFile == model) || prefs.Added(model))) (prefs.Model, prefs.ModelChosen) = (model, true);
            foreach (var p in (o["presets"] as JsonArray ?? []).OfType<JsonObject>().Take(50))
                if (Str(p["id"]) is { Length: > 0 and <= 40 } id && !BuiltInPresets.Any(b => b.Id == id) && prefs.CustomPresets.All(c => c.Id != id)
                    && Enum.TryParse<ChatThinking>(Str(p["thinking"]), out var t) && Enum.IsDefined(t))
                    prefs.CustomPresets.Add(new ChatPreset(id, Cut(Str(p["name"]), 40), Cut(Str(p["prompt"]), 4000),
                        Math.Clamp(Dbl(p["temperature"]) ?? 0.6, 0, 2), t, false, Cut(Str(p["tag"]), 12)));
            foreach (var p in (o["templates"] as JsonArray ?? []).OfType<JsonObject>().Take(100))
                if (Command(Str(p["command"])) is { } command && !BuiltInTemplates.Any(b => b.Command == command) && prefs.CustomTemplates.All(c => c.Command != command))
                    prefs.CustomTemplates.Add(new ChatTemplate(command, Cut(Str(p["name"]), 40), Cut(Str(p["text"]), 8000)));
            foreach (var p in (o["skills"] as JsonArray ?? []).OfType<JsonObject>().Take(50))
                if (Str(p["id"]) is { Length: > 0 and <= 40 } id && !BuiltInSkills.Any(b => b.Id == id) && prefs.CustomSkills.All(c => c.Id != id))
                    prefs.CustomSkills.Add(new ChatSkill(id, Cut(Str(p["name"]), 40), Cut(Str(p["description"]), 200), Cut(Str(p["prompt"]), 4000)));
            if (o["skillsOn"] is JsonArray)
            {
                prefs.SkillsOn.Clear();
                var known = prefs.Skills.Select(s => s.Id).ToHashSet();
                foreach (var id in Strings(o["skillsOn"]).Take(200)) if (known.Contains(id)) prefs.SkillsOn.Add(id);
            }
            foreach (var id in Strings(o["pinned"]).Take(200)) if (Guid.TryParse(id, out var g) && !prefs.Pinned.Contains(g)) prefs.Pinned.Add(g);
            if (o["sideFolded"]?.GetValueKind() is JsonValueKind.True) prefs.SideFolded = true;
            if (o["tools"]?.GetValueKind() is JsonValueKind.False) prefs.Tools = false;
            if (o["knowledge"]?.GetValueKind() is JsonValueKind.True) prefs.Knowledge = true;
            if (o["knowledgeKinds"] is JsonObject kinds)
            {
                if (kinds["notes"]?.GetValueKind() is JsonValueKind.False) prefs.KnowledgeNotes = false;
                if (kinds["artifacts"]?.GetValueKind() is JsonValueKind.False) prefs.KnowledgeArtifacts = false;
                if (kinds["sources"]?.GetValueKind() is JsonValueKind.False) prefs.KnowledgeSources = false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        return prefs;
    }

    /// <summary>A string, or null when it is anything else.</summary>
    private static string? Str(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static IEnumerable<string> Strings(JsonNode? node) =>
        [.. (node as JsonArray ?? []).Where(n => n?.GetValueKind() == JsonValueKind.String).Select(n => (string)n!)];

    /// <summary>S6.47 (P6 A): every setting taken from <paramref name="o"/> (備份's 也用備份裡的設定).</summary>
    public void CopyFrom(ChatPrefs o)
    {
        (Thinking, Preset, Model, Context, Threads, GpuLayers, MaxTokens, RepeatPenalty, Temperature, HistoryTurns, SystemMessage, HardwareConsent) =
            (o.Thinking, o.Preset, o.Model, o.Context, o.Threads, o.GpuLayers, o.MaxTokens, o.RepeatPenalty, o.Temperature, o.HistoryTurns, o.SystemMessage, o.HardwareConsent);
        AutoCompact = o.AutoCompact;    // S6.LH2
        Ghost = o.Ghost;                // S6.LH3
        WorkbenchFiles = o.WorkbenchFiles;          // S6.LH5
        GpuChoice = o.GpuChoice;        // V1.0.0
        (SideFolded, Tools, Knowledge, KnowledgeNotes, KnowledgeArtifacts, KnowledgeSources) = (o.SideFolded, o.Tools, o.Knowledge, o.KnowledgeNotes, o.KnowledgeArtifacts, o.KnowledgeSources);
        static void Same<T>(ICollection<T> to, IEnumerable<T> from)
        {
            var items = from.ToList();
            to.Clear();
            foreach (var x in items) to.Add(x);
        }
        Same(HardwareShown, o.HardwareShown);
        Same(ModelFolders, o.ModelFolders);
        Same(ModelFiles, o.ModelFiles);
        Same(CustomPresets, o.CustomPresets);
        Same(CustomTemplates, o.CustomTemplates);
        Same(CustomSkills, o.CustomSkills);
        Same(SkillsOn, o.SkillsOn);
        Same(Pinned, o.Pinned);
    }

    /// <summary>False when it could not be written.</summary>
    public bool Save(string? chat) => Write(chat, ToJson());

    /// <summary>The settings as the file's text (made on the window's thread; <see cref="Write"/> may run on another).</summary>
    public string ToJson()
    {
        static JsonArray Array(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode)JsonValue.Create(i))]);
        var o = new JsonObject
        {
            ["schema"] = Schema, ["thinking"] = Thinking.ToString(), ["preset"] = Preset, ["model"] = Model, ["context"] = Context, ["threads"] = Threads,
            ["gpuLayers"] = GpuLayers, ["maxTokens"] = MaxTokens, ["repeatPenalty"] = RepeatPenalty, ["temperature"] = Temperature,
            ["historyTurns"] = HistoryTurns, ["autoCompact"] = AutoCompact, ["ghost"] = Ghost, ["workbenchFiles"] = WorkbenchFiles, ["systemMessage"] = SystemMessage, ["gpuChoice"] = GpuChoice, ["hardwareConsent"] = HardwareConsent,
            ["hardwareShown"] = Array(HardwareFields.Where(HardwareShown.Contains)),
            ["modelFolders"] = Array(ModelFolders), ["modelFiles"] = Array(ModelFiles),
            ["presets"] = new JsonArray([.. CustomPresets.Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p.Id, ["name"] = p.Name, ["prompt"] = p.Prompt, ["temperature"] = p.Temperature, ["thinking"] = p.Thinking.ToString(), ["tag"] = p.Tag,
            })]),
            ["templates"] = new JsonArray([.. CustomTemplates.Select(t => (JsonNode)new JsonObject { ["command"] = t.Command, ["name"] = t.Name, ["text"] = t.Text })]),
            ["skills"] = new JsonArray([.. CustomSkills.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["name"] = s.Name, ["description"] = s.Description, ["prompt"] = s.Prompt })]),
            ["skillsOn"] = Array(Skills.Select(s => s.Id).Where(SkillsOn.Contains)),
            ["pinned"] = Array(Pinned.Select(g => g.ToString())),
            ["sideFolded"] = SideFolded,
            ["tools"] = Tools,
            ["knowledge"] = Knowledge,
            ["knowledgeKinds"] = new JsonObject { ["notes"] = KnowledgeNotes, ["artifacts"] = KnowledgeArtifacts, ["sources"] = KnowledgeSources },
        };
        return o.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        });
    }

    /// <summary>Writes the file whole (a new temporary file, on the disk, then moved); false when it could not.</summary>
    public static bool Write(string? chat, string json)
    {
        if (chat is null) return false;
        string target = PathIn(chat), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!Plain(chat)) return false;
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(new UTF8Encoding(false).GetBytes(json));
                    file.Flush(flushToDisk: true);
                }
                // S6.48: the file may be open for reading for a moment (a reader, a virus scanner): tried a few times
                for (int i = 0; ; i++)
                {
                    try
                    {
                        File.Move(temp, target, overwrite: true);
                        return true;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < ChatHistory.MoveTries) { Thread.Sleep(ChatHistory.MoveWait(i)); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>A command name: letters, digits, - and _ only, 1-24 long; null otherwise.</summary>
    public static string? Command(string? text)
    {
        string c = (text ?? "").Trim().TrimStart('/').ToLowerInvariant();
        return c.Length is > 0 and <= 24 && c.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_') ? c : null;
    }

    private static string Cut(string? text, int max) => (text ?? "").Length <= max ? text ?? "" : text![..max];

    /// <summary>V10's budgets: 0 / 256 / 768 / 2048.</summary>
    public static int BudgetTokens(ChatThinking t) => t switch { ChatThinking.Low => 256, ChatThinking.Medium => 768, ChatThinking.High => 2048, _ => 0 };
}
