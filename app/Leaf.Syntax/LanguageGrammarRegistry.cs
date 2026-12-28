// From Leaf Stem v5.4.0 (3cade0c), S6.61.

namespace LeafStem.UI.Controls;

/// <summary>
/// Declarative language grammar definition used by <see cref="LanguageGrammarRegistry"/>.
/// </summary>
public sealed record LanguageDefinition(
    string Id,
    string DisplayName,
    string PrimaryExtension,
    IReadOnlyList<string> Extensions,
    SyntaxLanguage Language,
    string BadgeText,
    string BadgeHex,
    IReadOnlySet<string> ControlKeywords,
    IReadOnlySet<string> Keywords,
    IReadOnlySet<string> BuiltInTypes,
    IReadOnlySet<string> BuiltInFunctions,
    bool CaseInsensitiveKeywords = false,
    string? LineCommentPrefix = "//",
    string? BlockCommentStart = "/*",
    string? BlockCommentEnd = "*/",
    bool SupportsHashPreprocessor = false,
    bool SupportsDecorators = false,
    bool SupportsDollarVariables = false,
    bool SupportsBacktickTemplate = false,
    bool SupportsCSharpInterpolation = false,
    bool SupportsPythonFString = false,
    bool SupportsRustMacros = false,
    bool TreatSingleQuoteAsString = true)
{
    internal GrammarTokenizerMode Mode { get; init; } = GrammarTokenizerMode.Standard;
}

/// <summary>
/// Central declarative registry of 20+ mainstream programming &amp; markup languages.
/// Powers syntax highlighting, the editor language dropdown, Explorer badges, and File Pills.
/// </summary>
public static class LanguageGrammarRegistry
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.Ordinal);

    private static HashSet<string> Set(params string[] items) => new(items, StringComparer.Ordinal);
    private static HashSet<string> SetIgnoreCase(params string[] items) => new(items, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<LanguageDefinition> AllLanguages { get; } = BuildLanguages();

    private static readonly Dictionary<string, LanguageDefinition> ByExtension = BuildExtensionLookup(AllLanguages);
    private static readonly Dictionary<SyntaxLanguage, LanguageDefinition> ByLanguage = AllLanguages.ToDictionary(l => l.Language);

    public static LanguageDefinition PlainDefinition => ByLanguage[SyntaxLanguage.Plain];

    public static LanguageDefinition Resolve(string? filePathOrExt)
    {
        if (string.IsNullOrWhiteSpace(filePathOrExt)) return PlainDefinition;
        string ext = filePathOrExt.StartsWith('.') ? filePathOrExt : Path.GetExtension(filePathOrExt);
        if (!string.IsNullOrWhiteSpace(ext) && ByExtension.TryGetValue(ext, out var def))
        {
            return def;
        }

        return PlainDefinition;
    }

    public static (string BadgeText, string BadgeHex) GetFileBadge(string? filePathOrExt)
    {
        if (!string.IsNullOrWhiteSpace(filePathOrExt))
        {
            string ext = (filePathOrExt.StartsWith('.') ? filePathOrExt : Path.GetExtension(filePathOrExt)).ToLowerInvariant();
            switch (ext)
            {
                case ".mat": return ("MAT", "#E16737");
                case ".fig": return ("FIG", "#D97706");
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".bmp":
                case ".webp":
                case ".gif":
                case ".ico":
                case ".svg": return ("IMG", "#0D9488");
                case ".docx": return ("DOCX", "#2563EB");
                case ".xlsx": return ("XLSX", "#16A34A");
                case ".pptx": return ("PPTX", "#EA580C");
                case ".vsdx":
                case ".vsd": return ("VSDX", "#2B579A");
                case ".csv": return ("CSV", "#059669");
                case ".tsv": return ("TSV", "#059669");
                case ".mp4":
                case ".mkv":
                case ".webm":
                case ".mov":
                case ".avi":
                case ".wmv": return ("MP4", "#7C3AED");
                case ".mp3":
                case ".wav":
                case ".flac":
                case ".m4a":
                case ".ogg": return ("AUD", "#DB2777");
                case ".pdf": return ("PDF", "#DC2626");
                case ".zip": return ("ZIP", "#0284C7");
                case ".gguf": return ("GGUF", "#475569");          // S6.80 manual check: these were "TXT"
                case ".docm": return ("DOCX", "#2563EB");
                case ".xlsm": return ("XLSX", "#16A34A");
                case ".pptm": return ("PPTX", "#EA580C");
                case ".bin":
                case ".exe":
                case ".dll":
                case ".dat":
                case ".onnx":
                case ".safetensors": return ("BIN", "#475569");
            }
        }

        var def = Resolve(filePathOrExt);
        return (def.BadgeText, def.BadgeHex);
    }

    private static Dictionary<string, LanguageDefinition> BuildExtensionLookup(IReadOnlyList<LanguageDefinition> languages)
    {
        var map = new Dictionary<string, LanguageDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in languages)
        {
            foreach (string ext in lang.Extensions)
            {
                map[ext] = lang;
            }
        }

        return map;
    }

    private static List<LanguageDefinition> BuildLanguages() =>
    [
        new LanguageDefinition(
            Id: "python", DisplayName: "Python (.py)", PrimaryExtension: ".py", Extensions: [".py", ".pyw"],
            Language: SyntaxLanguage.Python, BadgeText: "PY", BadgeHex: "#3776AB",
            ControlKeywords: Set("if", "elif", "else", "for", "while", "try", "except", "finally", "with", "as", "return", "yield", "import", "from", "break", "continue", "raise", "pass", "assert", "del", "async", "await", "match", "case"),
            Keywords: Set("def", "class", "lambda", "True", "False", "None", "self", "cls", "and", "or", "not", "in", "is", "global", "nonlocal"),
            BuiltInTypes: Set("str", "int", "float", "bool", "bytes", "bytearray", "complex", "list", "dict", "set", "frozenset", "tuple", "object", "type", "Exception", "ValueError", "TypeError", "KeyError", "RuntimeError", "Any", "Optional", "Union", "Callable"),
            BuiltInFunctions: Set("print", "len", "range", "input", "open", "enumerate", "zip", "map", "filter", "sum", "min", "max", "abs", "round", "sorted", "reversed", "isinstance", "issubclass", "super", "any", "all", "id", "dir", "vars", "getattr", "setattr", "hasattr", "repr", "format", "chr", "ord", "hex", "bin"),
            LineCommentPrefix: "#", BlockCommentStart: null, BlockCommentEnd: null,
            SupportsDecorators: true, SupportsPythonFString: true),

        new LanguageDefinition(
            Id: "matlab", DisplayName: "MATLAB (.m)", PrimaryExtension: ".m", Extensions: [".m"],
            Language: SyntaxLanguage.Matlab, BadgeText: "MAT", BadgeHex: "#E16737",
            ControlKeywords: Set("if", "elseif", "else", "for", "parfor", "while", "switch", "case", "otherwise", "try", "catch", "return", "break", "continue"),
            Keywords: Set("function", "end", "classdef", "properties", "methods", "events", "global", "persistent", "true", "false"),
            BuiltInTypes: Set("double", "single", "int8", "int16", "int32", "int64", "uint8", "uint16", "uint32", "uint64", "logical", "char", "string", "cell", "struct", "table"),
            BuiltInFunctions: Set("input", "disp", "fprintf", "sprintf", "plot", "figure", "subplot", "xlabel", "ylabel", "title", "legend", "grid", "hold", "zeros", "ones", "eye", "linspace", "logspace", "size", "length", "numel", "reshape", "abs", "sqrt", "sin", "cos", "tan", "exp", "log", "log10", "fft", "ifft", "svd", "eig", "inv", "det", "mean", "median", "std", "sum", "max", "min", "find", "load", "save", "clc", "clear"),
            LineCommentPrefix: "%", BlockCommentStart: "%{", BlockCommentEnd: "%}") { Mode = GrammarTokenizerMode.Matlab },

        new LanguageDefinition(
            Id: "csharp", DisplayName: "C# (.cs)", PrimaryExtension: ".cs", Extensions: [".cs"],
            Language: SyntaxLanguage.CSharp, BadgeText: "CS", BadgeHex: "#4D7C0F",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "foreach", "while", "do", "break", "continue", "return", "yield", "try", "catch", "finally", "throw", "using", "await", "goto", "when", "from", "where", "select", "orderby", "group", "join", "into", "let"),
            Keywords: Set("abstract", "as", "async", "base", "checked", "class", "const", "delegate", "enum", "event", "explicit", "extern", "false", "fixed", "implicit", "in", "interface", "internal", "is", "lock", "nameof", "namespace", "new", "null", "operator", "out", "override", "params", "partial", "private", "protected", "public", "readonly", "record", "ref", "required", "sealed", "sizeof", "stackalloc", "static", "struct", "this", "true", "typeof", "unchecked", "unsafe", "var", "virtual", "volatile", "with", "get", "set", "init", "file"),
            BuiltInTypes: Set("bool", "byte", "sbyte", "char", "decimal", "double", "float", "int", "uint", "nint", "nuint", "long", "ulong", "short", "ushort", "object", "string", "void", "dynamic", "Task", "ValueTask", "List", "Dictionary", "HashSet", "Span", "ReadOnlySpan", "IReadOnlyList", "IEnumerable"),
            BuiltInFunctions: EmptySet,
            SupportsHashPreprocessor: true, SupportsCSharpInterpolation: true),

        new LanguageDefinition(
            Id: "cpp", DisplayName: "C / C++ (.cpp)", PrimaryExtension: ".cpp", Extensions: [".cpp", ".cc", ".cxx", ".c", ".h", ".hpp", ".hh"],
            Language: SyntaxLanguage.Cpp, BadgeText: "C++", BadgeHex: "#00599C",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "while", "do", "break", "continue", "return", "goto", "try", "catch", "throw", "co_await", "co_return", "co_yield"),
            Keywords: Set("auto", "class", "const", "constexpr", "consteval", "decltype", "delete", "enum", "explicit", "extern", "false", "friend", "inline", "mutable", "namespace", "new", "noexcept", "nullptr", "operator", "override", "private", "protected", "public", "register", "sizeof", "static", "static_cast", "dynamic_cast", "reinterpret_cast", "struct", "template", "this", "true", "typedef", "typename", "union", "using", "virtual", "volatile", "final"),
            BuiltInTypes: Set("void", "bool", "char", "wchar_t", "short", "int", "long", "float", "double", "signed", "unsigned", "size_t", "ptrdiff_t", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t", "string", "vector", "map", "unordered_map", "set", "unique_ptr", "shared_ptr", "optional", "span", "std"),
            BuiltInFunctions: Set("printf", "scanf", "malloc", "free", "memcpy", "memset", "strlen", "cout", "cin", "cerr", "endl", "make_unique", "make_shared", "move", "forward"),
            SupportsHashPreprocessor: true),

        new LanguageDefinition(
            Id: "typescript", DisplayName: "TypeScript (.ts)", PrimaryExtension: ".ts", Extensions: [".ts", ".tsx"],
            Language: SyntaxLanguage.TypeScript, BadgeText: "TS", BadgeHex: "#3178C6",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "while", "do", "break", "continue", "return", "try", "catch", "finally", "throw", "import", "export", "from", "as", "await", "yield", "of", "in"),
            Keywords: Set("const", "let", "var", "function", "class", "extends", "implements", "interface", "type", "enum", "namespace", "declare", "abstract", "readonly", "public", "private", "protected", "static", "async", "new", "this", "super", "typeof", "keyof", "infer", "instanceof", "true", "false", "null", "undefined"),
            BuiltInTypes: Set("string", "number", "boolean", "void", "any", "unknown", "never", "object", "symbol", "bigint", "Array", "Promise", "Record", "Partial", "Required", "Pick", "Omit", "Map", "Set", "Date", "RegExp"),
            BuiltInFunctions: Set("console", "setTimeout", "setInterval", "fetch", "parseInt", "parseFloat", "isNaN", "JSON", "Math"),
            SupportsDecorators: true, SupportsBacktickTemplate: true),

        new LanguageDefinition(
            Id: "javascript", DisplayName: "JavaScript (.js)", PrimaryExtension: ".js", Extensions: [".js", ".mjs", ".cjs", ".jsx"],
            Language: SyntaxLanguage.JavaScript, BadgeText: "JS", BadgeHex: "#D4A017",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "while", "do", "break", "continue", "return", "try", "catch", "finally", "throw", "import", "export", "from", "as", "await", "yield", "of", "in"),
            Keywords: Set("const", "let", "var", "function", "class", "extends", "static", "async", "new", "this", "super", "typeof", "instanceof", "delete", "void", "true", "false", "null", "undefined"),
            BuiltInTypes: Set("Array", "Object", "String", "Number", "Boolean", "Promise", "Map", "Set", "Date", "RegExp", "Error", "Symbol", "BigInt"),
            BuiltInFunctions: Set("console", "setTimeout", "setInterval", "fetch", "require", "parseInt", "parseFloat", "JSON", "Math"),
            SupportsBacktickTemplate: true),

        new LanguageDefinition(
            Id: "java", DisplayName: "Java (.java)", PrimaryExtension: ".java", Extensions: [".java"],
            Language: SyntaxLanguage.Java, BadgeText: "JAVA", BadgeHex: "#E76F00",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "while", "do", "break", "continue", "return", "try", "catch", "finally", "throw", "throws", "import", "package"),
            Keywords: Set("public", "private", "protected", "static", "final", "abstract", "class", "interface", "enum", "record", "extends", "implements", "new", "this", "super", "synchronized", "volatile", "transient", "native", "instanceof", "sealed", "permits", "var", "true", "false", "null"),
            BuiltInTypes: Set("void", "boolean", "byte", "short", "int", "long", "float", "double", "char", "String", "Object", "Integer", "Long", "Double", "Boolean", "List", "Map", "Set", "Optional", "Stream", "System"),
            BuiltInFunctions: EmptySet,
            SupportsDecorators: true),

        new LanguageDefinition(
            Id: "kotlin", DisplayName: "Kotlin (.kt)", PrimaryExtension: ".kt", Extensions: [".kt", ".kts"],
            Language: SyntaxLanguage.Kotlin, BadgeText: "KT", BadgeHex: "#7F52FF",
            ControlKeywords: Set("if", "else", "when", "for", "while", "do", "break", "continue", "return", "try", "catch", "finally", "throw", "import", "package", "in", "is", "as"),
            Keywords: Set("fun", "val", "var", "class", "interface", "object", "data", "sealed", "enum", "open", "abstract", "override", "private", "protected", "public", "internal", "companion", "suspend", "inline", "lateinit", "by", "this", "super", "true", "false", "null"),
            BuiltInTypes: Set("Unit", "Any", "Nothing", "Boolean", "Byte", "Short", "Int", "Long", "Float", "Double", "Char", "String", "List", "MutableList", "Map", "Set", "Pair", "Triple"),
            BuiltInFunctions: Set("println", "print", "listOf", "mutableListOf", "mapOf", "setOf", "let", "apply", "also", "run", "with"),
            SupportsDecorators: true),

        new LanguageDefinition(
            Id: "go", DisplayName: "Go (.go)", PrimaryExtension: ".go", Extensions: [".go"],
            Language: SyntaxLanguage.Go, BadgeText: "GO", BadgeHex: "#00ADD8",
            ControlKeywords: Set("if", "else", "switch", "case", "default", "for", "range", "break", "continue", "return", "goto", "defer", "go", "select", "fallthrough", "import", "package"),
            Keywords: Set("func", "var", "const", "type", "struct", "interface", "map", "chan", "true", "false", "nil", "iota"),
            BuiltInTypes: Set("bool", "byte", "rune", "string", "error", "any", "int", "int8", "int16", "int32", "int64", "uint", "uint8", "uint16", "uint32", "uint64", "uintptr", "float32", "float64", "complex64", "complex128"),
            BuiltInFunctions: Set("make", "new", "len", "cap", "append", "copy", "delete", "close", "panic", "recover", "print", "println"),
            SupportsBacktickTemplate: false),

        new LanguageDefinition(
            Id: "rust", DisplayName: "Rust (.rs)", PrimaryExtension: ".rs", Extensions: [".rs"],
            Language: SyntaxLanguage.Rust, BadgeText: "RS", BadgeHex: "#CE422B",
            ControlKeywords: Set("if", "else", "match", "for", "while", "loop", "break", "continue", "return", "in", "use", "async", "await", "where", "as"),
            Keywords: Set("fn", "let", "mut", "const", "static", "pub", "mod", "crate", "super", "self", "Self", "struct", "enum", "trait", "impl", "type", "unsafe", "extern", "move", "ref", "dyn", "true", "false"),
            BuiltInTypes: Set("bool", "char", "str", "i8", "i16", "i32", "i64", "i128", "isize", "u8", "u16", "u32", "u64", "u128", "usize", "f32", "f64", "String", "Vec", "Option", "Result", "Box", "Rc", "Arc", "HashMap", "HashSet", "Some", "None", "Ok", "Err"),
            BuiltInFunctions: EmptySet,
            SupportsRustMacros: true, TreatSingleQuoteAsString: false),

        new LanguageDefinition(
            Id: "html", DisplayName: "HTML (.html)", PrimaryExtension: ".html", Extensions: [".html", ".htm"],
            Language: SyntaxLanguage.Html, BadgeText: "HTML", BadgeHex: "#E34F26",
            ControlKeywords: EmptySet, Keywords: EmptySet, BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet) { Mode = GrammarTokenizerMode.XmlHtml },

        new LanguageDefinition(
            Id: "css", DisplayName: "CSS / SCSS (.css)", PrimaryExtension: ".css", Extensions: [".css", ".scss"],
            Language: SyntaxLanguage.Css, BadgeText: "CSS", BadgeHex: "#264DE4",
            ControlKeywords: EmptySet, Keywords: Set("important", "inherit", "initial", "auto", "none", "flex", "grid", "block", "inline", "solid", "transparent"),
            BuiltInTypes: EmptySet, BuiltInFunctions: Set("rgb", "rgba", "hsl", "calc", "var", "url", "linear-gradient")) { Mode = GrammarTokenizerMode.Css },

        new LanguageDefinition(
            Id: "xml", DisplayName: "XML / AXAML (.axaml)", PrimaryExtension: ".axaml", Extensions: [".axaml", ".xaml", ".xml", ".csproj", ".props", ".targets"],
            Language: SyntaxLanguage.XmlAxaml, BadgeText: "XML", BadgeHex: "#7C3AED",
            ControlKeywords: EmptySet, Keywords: EmptySet, BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet) { Mode = GrammarTokenizerMode.XmlHtml },

        new LanguageDefinition(
            Id: "sql", DisplayName: "SQL (.sql)", PrimaryExtension: ".sql", Extensions: [".sql"],
            Language: SyntaxLanguage.Sql, BadgeText: "SQL", BadgeHex: "#6366F1",
            ControlKeywords: SetIgnoreCase("SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "OUTER", "FULL", "ON", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC", "LIMIT", "OFFSET", "UNION", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CASE", "WHEN", "THEN", "ELSE", "END"),
            Keywords: SetIgnoreCase("CREATE", "ALTER", "DROP", "TABLE", "VIEW", "INDEX", "PRIMARY", "KEY", "FOREIGN", "REFERENCES", "NOT", "NULL", "AND", "OR", "IN", "IS", "LIKE", "BETWEEN", "EXISTS", "DISTINCT", "AS", "DEFAULT", "CONSTRAINT", "UNIQUE", "BEGIN", "COMMIT", "ROLLBACK"),
            BuiltInTypes: SetIgnoreCase("INT", "INTEGER", "BIGINT", "SMALLINT", "DECIMAL", "NUMERIC", "FLOAT", "REAL", "VARCHAR", "NVARCHAR", "CHAR", "TEXT", "BOOLEAN", "BOOL", "DATE", "DATETIME", "TIMESTAMP", "BLOB", "UUID", "JSON"),
            BuiltInFunctions: SetIgnoreCase("COUNT", "SUM", "AVG", "MIN", "MAX", "COALESCE", "IFNULL", "CAST", "CONVERT", "NOW", "UPPER", "LOWER", "SUBSTRING", "TRIM", "LENGTH"),
            CaseInsensitiveKeywords: true, LineCommentPrefix: "--"),

        new LanguageDefinition(
            Id: "powershell", DisplayName: "PowerShell (.ps1)", PrimaryExtension: ".ps1", Extensions: [".ps1", ".psm1", ".psd1"],
            Language: SyntaxLanguage.PowerShell, BadgeText: "PS1", BadgeHex: "#012456",
            ControlKeywords: SetIgnoreCase("if", "elseif", "else", "switch", "for", "foreach", "while", "do", "until", "break", "continue", "return", "try", "catch", "finally", "throw", "trap"),
            Keywords: SetIgnoreCase("function", "filter", "param", "begin", "process", "end", "class", "enum", "using", "in", "true", "false"),
            BuiltInTypes: SetIgnoreCase("string", "int", "bool", "double", "array", "hashtable", "pscustomobject", "datetime"),
            BuiltInFunctions: SetIgnoreCase("Write-Host", "Write-Output", "Get-ChildItem", "Get-Content", "Set-Content", "Select-Object", "Where-Object", "ForEach-Object", "Test-Path", "New-Item", "Remove-Item", "Join-Path"),
            CaseInsensitiveKeywords: true, LineCommentPrefix: "#", BlockCommentStart: "<#", BlockCommentEnd: "#>", SupportsDollarVariables: true),

        new LanguageDefinition(
            Id: "bash", DisplayName: "Bash / Shell (.sh)", PrimaryExtension: ".sh", Extensions: [".sh", ".bash", ".zsh"],
            Language: SyntaxLanguage.Bash, BadgeText: "SH", BadgeHex: "#4EAA25",
            ControlKeywords: Set("if", "then", "elif", "else", "fi", "for", "in", "do", "done", "while", "until", "case", "esac", "break", "continue", "return", "exit"),
            Keywords: Set("function", "export", "local", "readonly", "declare", "typeset", "unset", "source", "true", "false"),
            BuiltInTypes: EmptySet,
            BuiltInFunctions: Set("echo", "printf", "read", "cd", "pwd", "ls", "grep", "sed", "awk", "find", "cat", "chmod", "mkdir", "rm", "cp", "mv", "curl", "test"),
            LineCommentPrefix: "#", BlockCommentStart: null, BlockCommentEnd: null, SupportsDollarVariables: true),

        new LanguageDefinition(
            Id: "yaml", DisplayName: "YAML (.yml)", PrimaryExtension: ".yml", Extensions: [".yml", ".yaml"],
            Language: SyntaxLanguage.Yaml, BadgeText: "YML", BadgeHex: "#78716C",
            ControlKeywords: EmptySet, Keywords: Set("true", "false", "null", "yes", "no"), BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet,
            LineCommentPrefix: "#") { Mode = GrammarTokenizerMode.Yaml },

        new LanguageDefinition(
            Id: "toml", DisplayName: "TOML (.toml)", PrimaryExtension: ".toml", Extensions: [".toml"],
            Language: SyntaxLanguage.Toml, BadgeText: "TML", BadgeHex: "#9C4221",
            ControlKeywords: EmptySet, Keywords: Set("true", "false"), BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet,
            LineCommentPrefix: "#") { Mode = GrammarTokenizerMode.Toml },

        new LanguageDefinition(
            Id: "json", DisplayName: "JSON (.json)", PrimaryExtension: ".json", Extensions: [".json", ".jsonl"],
            Language: SyntaxLanguage.Json, BadgeText: "JSN", BadgeHex: "#D97706",
            ControlKeywords: EmptySet, Keywords: EmptySet, BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet) { Mode = GrammarTokenizerMode.Json },

        new LanguageDefinition(
            Id: "markdown", DisplayName: "Markdown (.md)", PrimaryExtension: ".md", Extensions: [".md"],
            Language: SyntaxLanguage.Markdown, BadgeText: "MD", BadgeHex: "#0284C7",
            ControlKeywords: EmptySet, Keywords: EmptySet, BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet) { Mode = GrammarTokenizerMode.Markdown },

        new LanguageDefinition(
            Id: "plain", DisplayName: "純文字 (.txt)", PrimaryExtension: ".txt", Extensions: [".txt"],
            Language: SyntaxLanguage.Plain, BadgeText: "TXT", BadgeHex: "#64748B",
            ControlKeywords: EmptySet, Keywords: EmptySet, BuiltInTypes: EmptySet, BuiltInFunctions: EmptySet) { Mode = GrammarTokenizerMode.Plain }
    ];
}
