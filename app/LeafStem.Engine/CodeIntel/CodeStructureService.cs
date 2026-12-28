// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;

namespace LeafStem.Engine.CodeIntel;

/// <summary>
/// PyCharm-grade local code intelligence engine providing:
/// 1. Real Python stdlib <c>ast</c> + <c>tokenize</c> bridge over stdin/stdout UTF-8 JSON (3s timeout, zero file locks, 100% offline).
/// 2. Automatic graceful fallback to pure-C# structure &amp; lexical parsers when no Python interpreter is configured.
/// 3. Multi-language pure-C# structure outline, Go-to-Definition (F12), and comment/string-safe Rename Symbol (Shift+F6) scanning
///    for Python (.py), C# (.cs), MATLAB (.m), JS/TS (.js/.ts/.tsx), Go (.go), Rust (.rs), and Java (.java).
/// </summary>
public sealed class CodeStructureService
{
    private static readonly TimeSpan PythonAstTimeout = TimeSpan.FromSeconds(3);

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", "__pycache__", ".venv", "venv", ".idea", ".vs", "dist", "build", "target"
    };

    private static readonly HashSet<string> PythonKeywords = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break",
        "class", "continue", "def", "del", "elif", "else", "except", "finally",
        "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal",
        "not", "or", "pass", "raise", "return", "try", "while", "with", "yield"
    };

    private static readonly HashSet<string> CommonLanguageKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch",
        "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do",
        "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed",
        "float", "for", "foreach", "func", "function", "goto", "if", "impl", "import", "in",
        "int", "interface", "internal", "is", "let", "lock", "long", "match", "mod", "mut",
        "namespace", "new", "null", "object", "operator", "out", "override", "package", "params",
        "private", "protected", "pub", "public", "readonly", "record", "ref", "return", "sbyte",
        "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "super", "switch",
        "this", "throw", "trait", "true", "try", "type", "typeof", "uint", "ulong", "unchecked",
        "unsafe", "use", "ushort", "using", "var", "virtual", "void", "volatile", "where", "while",
        "end", "elseif", "otherwise", "switch", "classdef", "properties", "methods"
    };

    private const string EmbeddedPythonAstScript = """
import ast
import io
import json
import keyword
import sys
import tokenize

def byte_to_char_col(lines, lineno, byte_col):
    if lineno < 1 or lineno > len(lines) or byte_col is None or byte_col <= 0:
        return max(1, (byte_col or 0) + 1)
    raw = lines[lineno - 1].encode("utf-8")
    prefix = raw[:byte_col].decode("utf-8", errors="ignore")
    return len(prefix) + 1

def find_name_col(lines, lineno, name, fallback_byte_col):
    if 1 <= lineno <= len(lines):
        line_text = lines[lineno - 1]
        idx = line_text.find(name)
        if idx >= 0:
            return idx + 1
    return byte_to_char_col(lines, lineno, fallback_byte_col)

def unparse_expr(node):
    if node is None:
        return ""
    unparse_fn = getattr(ast, "unparse", None)
    if unparse_fn is not None:
        try:
            return unparse_fn(node)
        except Exception:
            pass
    if isinstance(node, ast.Name):
        return node.id
    if isinstance(node, ast.Attribute):
        return f"{unparse_expr(node.value)}.{node.attr}"
    if isinstance(node, ast.Constant):
        return repr(node.value)
    return "..."

def format_args(args_node):
    parts = []
    posonly = getattr(args_node, "posonlyargs", [])
    regular = list(posonly) + list(args_node.args)
    defaults = list(args_node.defaults)
    default_offset = len(regular) - len(defaults)
    for idx, a in enumerate(regular):
        seg = a.arg
        if a.annotation is not None:
            seg += f": {unparse_expr(a.annotation)}"
        if idx >= default_offset:
            seg += f"={unparse_expr(defaults[idx - default_offset])}"
        parts.append(seg)
        if posonly and idx == len(posonly) - 1:
            parts.append("/")
    if args_node.vararg is not None:
        v = f"*{args_node.vararg.arg}"
        if args_node.vararg.annotation is not None:
            v += f": {unparse_expr(args_node.vararg.annotation)}"
        parts.append(v)
    elif args_node.kwonlyargs:
        parts.append("*")
    for idx, ka in enumerate(args_node.kwonlyargs):
        seg = ka.arg
        if ka.annotation is not None:
            seg += f": {unparse_expr(ka.annotation)}"
        kd = args_node.kw_defaults[idx] if idx < len(args_node.kw_defaults) else None
        if kd is not None:
            seg += f"={unparse_expr(kd)}"
        parts.append(seg)
    if args_node.kwarg is not None:
        kw = f"**{args_node.kwarg.arg}"
        if args_node.kwarg.annotation is not None:
            kw += f": {unparse_expr(args_node.kwarg.annotation)}"
        parts.append(kw)
    return "(" + ", ".join(parts) + ")"

def format_decorators(dec_list):
    if not dec_list:
        return ""
    items = [f"@{unparse_expr(d)}" for d in dec_list[:3]]
    return " ".join(items)

def collect_init_self_fields(class_stmt, existing_names, lines, file_path):
    fields = []
    for sub in class_stmt.body:
        if isinstance(sub, (ast.FunctionDef, ast.AsyncFunctionDef)) and sub.name == "__init__":
            for st in ast.walk(sub):
                if isinstance(st, ast.Assign):
                    for t in st.targets:
                        if isinstance(t, ast.Attribute) and isinstance(t.value, ast.Name) and t.value.id == "self":
                            if t.attr not in existing_names:
                                existing_names.add(t.attr)
                                fields.append({
                                    "name": t.attr,
                                    "kind": "Field",
                                    "detail": "self",
                                    "filePath": file_path,
                                    "line": st.lineno,
                                    "column": find_name_col(lines, st.lineno, t.attr, st.col_offset),
                                    "endLine": getattr(st, "end_lineno", st.lineno) or st.lineno,
                                    "children": []
                                })
                elif isinstance(st, ast.AnnAssign):
                    t = st.target
                    if isinstance(t, ast.Attribute) and isinstance(t.value, ast.Name) and t.value.id == "self":
                        if t.attr not in existing_names:
                            existing_names.add(t.attr)
                            ann = unparse_expr(st.annotation)
                            fields.append({
                                "name": t.attr,
                                "kind": "Field",
                                "detail": f": {ann}" if ann else "self",
                                "filePath": file_path,
                                "line": st.lineno,
                                "column": find_name_col(lines, st.lineno, t.attr, st.col_offset),
                                "endLine": getattr(st, "end_lineno", st.lineno) or st.lineno,
                                "children": []
                            })
    return fields

def build_structure(stmts, lines, file_path, in_class=False, in_func=False):
    out = []
    declared_names = set()
    for st in stmts:
        end_ln = getattr(st, "end_lineno", None) or getattr(st, "lineno", 1)
        if isinstance(st, ast.ClassDef):
            bases = "(" + ", ".join(unparse_expr(b) for b in st.bases) + ")" if st.bases else ""
            decs = format_decorators(st.decorator_list)
            detail = (bases + ("  " + decs if decs else "")).strip()
            children = build_structure(st.body, lines, file_path, in_class=True, in_func=False)
            child_names = {c["name"] for c in children}
            init_fields = collect_init_self_fields(st, child_names, lines, file_path)
            children = init_fields + children
            out.append({
                "name": st.name,
                "kind": "Class",
                "detail": detail,
                "filePath": file_path,
                "line": st.lineno,
                "column": find_name_col(lines, st.lineno, st.name, st.col_offset),
                "endLine": end_ln,
                "children": children
            })
        elif isinstance(st, (ast.FunctionDef, ast.AsyncFunctionDef)):
            is_async = isinstance(st, ast.AsyncFunctionDef)
            kind = "AsyncFunction" if is_async else ("Method" if in_class else "Function")
            sig = format_args(st.args)
            if st.returns is not None:
                sig += f" -> {unparse_expr(st.returns)}"
            decs = format_decorators(st.decorator_list)
            if decs:
                sig += f"  {decs}"
            children = build_structure(st.body, lines, file_path, in_class=False, in_func=True)
            out.append({
                "name": st.name,
                "kind": kind,
                "detail": sig,
                "filePath": file_path,
                "line": st.lineno,
                "column": find_name_col(lines, st.lineno, st.name, st.col_offset),
                "endLine": end_ln,
                "children": children
            })
        elif not in_func and isinstance(st, ast.AnnAssign) and isinstance(st.target, ast.Name):
            vname = st.target.id
            if vname not in declared_names:
                declared_names.add(vname)
                ann = unparse_expr(st.annotation)
                out.append({
                    "name": vname,
                    "kind": "Field" if in_class else "Variable",
                    "detail": f": {ann}" if ann else "",
                    "filePath": file_path,
                    "line": st.lineno,
                    "column": byte_to_char_col(lines, st.lineno, st.target.col_offset),
                    "endLine": end_ln,
                    "children": []
                })
        elif not in_func and isinstance(st, ast.Assign):
            val_preview = unparse_expr(st.value)
            if len(val_preview) > 28:
                val_preview = val_preview[:25] + "..."
            targets = []
            for t in st.targets:
                if isinstance(t, ast.Name):
                    targets.append(t)
                elif isinstance(t, ast.Tuple):
                    targets.extend([elt for elt in t.elts if isinstance(elt, ast.Name)])
            for t in targets:
                if t.id not in declared_names:
                    declared_names.add(t.id)
                    out.append({
                        "name": t.id,
                        "kind": "Field" if in_class else "Variable",
                        "detail": f"= {val_preview}" if val_preview else "",
                        "filePath": file_path,
                        "line": t.lineno,
                        "column": byte_to_char_col(lines, t.lineno, t.col_offset),
                        "endLine": end_ln,
                        "children": []
                    })
        elif not in_func and isinstance(st, ast.Import):
            for al in st.names:
                shown = al.asname or al.name
                det = f"import {al.name}" + (f" as {al.asname}" if al.asname else "")
                out.append({
                    "name": shown,
                    "kind": "Import",
                    "detail": det,
                    "filePath": file_path,
                    "line": st.lineno,
                    "column": find_name_col(lines, st.lineno, shown, st.col_offset),
                    "endLine": end_ln,
                    "children": []
                })
        elif not in_func and isinstance(st, ast.ImportFrom):
            mod = ("." * (st.level or 0)) + (st.module or "")
            for al in st.names:
                shown = al.asname or al.name
                det = f"from {mod} import {al.name}" + (f" as {al.asname}" if al.asname else "")
                out.append({
                    "name": shown,
                    "kind": "Import",
                    "detail": det,
                    "filePath": file_path,
                    "line": st.lineno,
                    "column": find_name_col(lines, st.lineno, shown, st.col_offset),
                    "endLine": end_ln,
                    "children": []
                })
    return out

def find_occurrences(source, tree, lines, file_path, symbol):
    if not symbol or keyword.iskeyword(symbol):
        return []
    def_positions = set()
    for node in ast.walk(tree):
        if isinstance(node, (ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)) and node.name == symbol:
            def_positions.add((node.lineno, find_name_col(lines, node.lineno, symbol, node.col_offset)))
        elif isinstance(node, ast.arg) and node.arg == symbol:
            def_positions.add((node.lineno, byte_to_char_col(lines, node.lineno, node.col_offset)))
        elif isinstance(node, ast.Name) and node.id == symbol and isinstance(node.ctx, ast.Store):
            def_positions.add((node.lineno, byte_to_char_col(lines, node.lineno, node.col_offset)))
        elif isinstance(node, ast.Attribute) and node.attr == symbol and isinstance(node.ctx, ast.Store):
            def_positions.add((node.lineno, find_name_col(lines, node.lineno, symbol, node.col_offset)))
        elif isinstance(node, ast.ExceptHandler) and node.name == symbol:
            def_positions.add((node.lineno, find_name_col(lines, node.lineno, symbol, node.col_offset)))
        elif isinstance(node, (ast.Import, ast.ImportFrom)):
            for al in node.names:
                if al.asname == symbol or (al.asname is None and al.name == symbol):
                    ln = getattr(al, "lineno", node.lineno) or node.lineno
                    def_positions.add((ln, find_name_col(lines, ln, symbol, getattr(al, "col_offset", node.col_offset))))

    seen = set()
    results = []
    reader = io.StringIO(source).readline
    try:
        for tok_type, tok_str, (sline, scol), _, _ in tokenize.generate_tokens(reader):
            if tok_type == tokenize.NAME and tok_str == symbol:
                col1 = scol + 1
                key = (sline, col1)
                if key not in seen:
                    seen.add(key)
                    preview = lines[sline - 1] if 1 <= sline <= len(lines) else ""
                    results.append({
                        "filePath": file_path,
                        "line": sline,
                        "startColumn": col1,
                        "length": len(symbol),
                        "linePreview": preview,
                        "isDefinition": key in def_positions
                    })
    except tokenize.TokenError:
        pass
    results.sort(key=lambda r: (r["line"], r["startColumn"]))
    return results

def collect_scope_chain(tree, target_line):
    chain = [tree]
    cur = tree
    while True:
        next_scope = None
        for child in ast.iter_child_nodes(cur):
            if isinstance(child, (ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)):
                start_ln = child.lineno
                if getattr(child, "decorator_list", None):
                    start_ln = min([start_ln] + [d.lineno for d in child.decorator_list])
                end_ln = getattr(child, "end_lineno", child.lineno) or child.lineno
                if start_ln <= target_line <= end_ln:
                    next_scope = child
                    break
        if next_scope is None:
            break
        chain.append(next_scope)
        cur = next_scope
    return chain

def resolve_definition(tree, lines, file_path, symbol, target_line, target_col):
    if not symbol:
        return {"definitions": [], "imports": []}
    chain = collect_scope_chain(tree, target_line)
    is_self_attr = False
    if 1 <= target_line <= len(lines):
        lt = lines[target_line - 1]
        idx0 = max(0, target_col - 1)
        before = lt[:idx0].rstrip()
        if before.endswith("self.") or before.endswith("cls."):
            is_self_attr = True

    if is_self_attr:
        for scope in reversed(chain):
            if isinstance(scope, ast.ClassDef):
                cls_nodes = build_structure([scope], lines, file_path)
                if cls_nodes:
                    matches = [c for c in cls_nodes[0]["children"] if c["name"] == symbol]
                    if matches:
                        return {"definitions": matches, "imports": []}

    imports_found = []
    for scope in reversed(chain):
        defs = []
        if isinstance(scope, (ast.FunctionDef, ast.AsyncFunctionDef)):
            all_args = (
                list(getattr(scope.args, "posonlyargs", []))
                + list(scope.args.args)
                + list(scope.args.kwonlyargs)
                + ([scope.args.vararg] if scope.args.vararg else [])
                + ([scope.args.kwarg] if scope.args.kwarg else [])
            )
            for a in all_args:
                if a.arg == symbol:
                    ann = f": {unparse_expr(a.annotation)}" if a.annotation else "parameter"
                    defs.append({
                        "name": symbol,
                        "kind": "Variable",
                        "detail": ann,
                        "filePath": file_path,
                        "line": a.lineno,
                        "column": byte_to_char_col(lines, a.lineno, a.col_offset),
                        "endLine": a.lineno,
                        "children": []
                    })

        body = getattr(scope, "body", [])
        for st in body:
            if isinstance(st, ast.ClassDef) and st.name == symbol:
                defs.extend(build_structure([st], lines, file_path))
            elif isinstance(st, (ast.FunctionDef, ast.AsyncFunctionDef)) and st.name == symbol:
                defs.extend(build_structure([st], lines, file_path, in_class=isinstance(scope, ast.ClassDef)))
            elif isinstance(st, ast.Import):
                for al in st.names:
                    bound = al.asname or al.name.split(".")[0]
                    if bound == symbol or al.name == symbol:
                        imports_found.append({
                            "module": al.name,
                            "origName": "",
                            "level": 0,
                            "line": st.lineno,
                            "column": find_name_col(lines, st.lineno, symbol, st.col_offset)
                        })
            elif isinstance(st, ast.ImportFrom):
                for al in st.names:
                    bound = al.asname or al.name
                    if bound == symbol:
                        imports_found.append({
                            "module": st.module or "",
                            "origName": al.name,
                            "level": st.level or 0,
                            "line": st.lineno,
                            "column": find_name_col(lines, st.lineno, symbol, st.col_offset)
                        })

        if not defs:
            earliest_store = None
            for st in body:
                if isinstance(st, (ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)):
                    continue
                for sub in ast.walk(st):
                    if isinstance(sub, ast.Name) and sub.id == symbol and isinstance(sub.ctx, ast.Store):
                        if earliest_store is None or sub.lineno < earliest_store.lineno:
                            earliest_store = sub
            if earliest_store is not None:
                defs.append({
                    "name": symbol,
                    "kind": "Field" if isinstance(scope, ast.ClassDef) else "Variable",
                    "detail": "",
                    "filePath": file_path,
                    "line": earliest_store.lineno,
                    "column": byte_to_char_col(lines, earliest_store.lineno, earliest_store.col_offset),
                    "endLine": earliest_store.lineno,
                    "children": []
                })

        if defs:
            return {"definitions": defs, "imports": imports_found}

    return {"definitions": [], "imports": imports_found}

def main():
    raw_in = sys.stdin.buffer.read().decode("utf-8", errors="replace")
    req = json.loads(raw_in)
    mode = req.get("mode", "structure")
    source = req.get("source", "").replace("\r\n", "\n")
    file_path = req.get("filePath", "")
    lines = source.split("\n")
    try:
        tree = ast.parse(source, filename=file_path or "<stdin>")
    except SyntaxError as exc:
        resp = {"ok": False, "syntaxError": f"Line {exc.lineno}: {exc.msg}"}
        sys.stdout.buffer.write(json.dumps(resp, ensure_ascii=False).encode("utf-8"))
        return

    if mode == "structure":
        nodes = build_structure(tree.body, lines, file_path)
        resp = {"ok": True, "symbols": nodes}
    elif mode == "occurrences":
        sym = req.get("symbol", "")
        occs = find_occurrences(source, tree, lines, file_path, sym)
        resp = {"ok": True, "occurrences": occs}
    elif mode == "definition":
        sym = req.get("symbol", "")
        ln = int(req.get("line", 1))
        col = int(req.get("column", 1))
        resolved = resolve_definition(tree, lines, file_path, sym, ln, col)
        resp = {"ok": True, "definitions": resolved["definitions"], "imports": resolved["imports"]}
    else:
        resp = {"ok": False, "syntaxError": f"Unknown mode: {mode}"}

    sys.stdout.buffer.write(json.dumps(resp, ensure_ascii=False).encode("utf-8"))

if __name__ == "__main__":
    main()
""";

    private readonly ReadOnlySourceGuard? _sourceGuard;

    public CodeStructureService(ReadOnlySourceGuard? sourceGuard = null)
    {
        _sourceGuard = sourceGuard;
    }

    public static bool IsValidIdentifier(string? candidate, string? languageExtension = null)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        string s = candidate.Trim();
        if (s.Length == 0) return false;

        if (!(char.IsLetter(s[0]) || s[0] == '_' || (s[0] == '$' && IsJsOrTs(languageExtension))))
        {
            return false;
        }

        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!(char.IsLetterOrDigit(c) || c == '_' || (c == '$' && IsJsOrTs(languageExtension))))
            {
                return false;
            }
        }

        if (IsPythonExtension(languageExtension))
        {
            return !PythonKeywords.Contains(s);
        }

        return !CommonLanguageKeywords.Contains(s);
    }

    /// <summary>
    /// Extracts the identifier at or immediately adjacent to the 1-based (line, column) position.
    /// </summary>
    public static (string Symbol, int Line, int StartColumn) ExtractIdentifierAt(string content, int line, int column)
    {
        if (string.IsNullOrEmpty(content)) return (string.Empty, 1, 1);
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        int lineIdx = Math.Clamp(line - 1, 0, lines.Length - 1);
        string lineText = lines[lineIdx];
        if (lineText.Length == 0) return (string.Empty, lineIdx + 1, 1);

        int idx = Math.Clamp(column - 1, 0, lineText.Length);
        if (idx == lineText.Length || !IsIdentChar(lineText[idx]))
        {
            if (idx > 0 && IsIdentChar(lineText[idx - 1]))
            {
                idx--;
            }
            else
            {
                return (string.Empty, lineIdx + 1, Math.Max(1, column));
            }
        }

        int start = idx;
        while (start > 0 && IsIdentChar(lineText[start - 1])) start--;
        int end = idx;
        while (end + 1 < lineText.Length && IsIdentChar(lineText[end + 1])) end++;

        string word = lineText.Substring(start, end - start + 1);
        if (char.IsDigit(word[0]))
        {
            return (string.Empty, lineIdx + 1, start + 1);
        }

        return (word, lineIdx + 1, start + 1);
    }

    public static (int Line, int Column) OffsetToLineColumn(string content, int caretOffset)
    {
        if (string.IsNullOrEmpty(content) || caretOffset <= 0) return (1, 1);
        int clamped = Math.Clamp(caretOffset, 0, content.Length);
        int line = 1;
        int lastNl = -1;
        for (int i = 0; i < clamped; i++)
        {
            if (content[i] == '\n')
            {
                line++;
                lastNl = i;
            }
        }

        int col = clamped - lastNl;
        if (clamped > 0 && clamped - 1 > lastNl && content[clamped - 1] == '\r')
        {
            col = Math.Max(1, col - 1);
        }

        return (line, col);
    }

    /// <summary>
    /// Analyzes document symbol hierarchy. Uses real local Python stdlib <c>ast</c> bridge for Python files
    /// when <paramref name="pythonEnv"/> is available; gracefully falls back to pure C# parsers with zero errors.
    /// </summary>
    public async Task<CodeStructureAnalysisResult> AnalyzeDocumentAsync(
        string filePath,
        string sourceCode,
        PythonEnvironmentInfo? pythonEnv = null,
        string? languageExtensionOverride = null,
        CancellationToken cancellationToken = default)
    {
        string safeSource = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string ext = ResolveExtension(filePath, languageExtensionOverride);

        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase) && File.Exists(filePath))
        {
            _sourceGuard?.RegisterProtectedSource(filePath);
        }

        if (IsPythonExtension(ext))
        {
            if (pythonEnv is { IsValid: true } && File.Exists(pythonEnv.PythonExecutablePath))
            {
                var astRes = await TryRunPythonAstStructureAsync(filePath, safeSource, pythonEnv, cancellationToken).ConfigureAwait(false);
                if (astRes is not null)
                {
                    return astRes;
                }
            }

            var fallbackNodes = ParsePythonStructurePureCSharp(filePath, safeSource);
            return new CodeStructureAnalysisResult(
                fallbackNodes,
                UsedPythonAstBridge: false,
                EngineLabel: "Pure C# Python Parser (Fallback)");
        }

        var multiLangNodes = ParseMultiLanguageStructurePureCSharp(filePath, safeSource, ext);
        return new CodeStructureAnalysisResult(
            multiLangNodes,
            UsedPythonAstBridge: false,
            EngineLabel: $"Pure C# Structure Parser ({ext})");
    }

    /// <summary>
    /// Finds all identifier occurrences of <paramref name="symbolName"/> (strictly excluding string literals and comments)
    /// across either the active file or the entire workspace. Never modifies any file.
    /// </summary>
    public async Task<IReadOnlyList<SymbolOccurrence>> FindSymbolOccurrencesAsync(
        string symbolName,
        string activeFilePath,
        string activeContent,
        RenameSearchScope scope,
        string? workspaceRoot = null,
        PythonEnvironmentInfo? pythonEnv = null,
        IReadOnlyDictionary<string, string>? unsavedOpenBuffers = null,
        string? languageExtensionOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbolName))
        {
            return Array.Empty<SymbolOccurrence>();
        }

        string ext = ResolveExtension(activeFilePath, languageExtensionOverride);
        var results = new List<SymbolOccurrence>();

        var activeOccs = await FindSymbolOccurrencesInSingleFileAsync(
            symbolName,
            activeFilePath,
            activeContent,
            ext,
            pythonEnv,
            cancellationToken).ConfigureAwait(false);
        results.AddRange(activeOccs);

        if (scope == RenameSearchScope.EntireWorkspace &&
            !string.IsNullOrWhiteSpace(workspaceRoot) &&
            Directory.Exists(workspaceRoot))
        {
            string normalizedActive = !string.IsNullOrWhiteSpace(activeFilePath) && !activeFilePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(activeFilePath)
                : activeFilePath;

            foreach (string candidateFile in EnumerateWorkspaceLanguageFiles(workspaceRoot, ext))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(candidateFile, normalizedActive, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _sourceGuard?.RegisterProtectedSource(candidateFile);

                string fileText;
                if (unsavedOpenBuffers is not null && unsavedOpenBuffers.TryGetValue(candidateFile, out string? bufferText))
                {
                    fileText = bufferText;
                }
                else
                {
                    try
                    {
                        fileText = await File.ReadAllTextAsync(candidateFile, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        continue;
                    }
                }

                // Quick pre-filter before spawning AST or lexer
                if (!fileText.Contains(symbolName, StringComparison.Ordinal))
                {
                    continue;
                }

                var occs = await FindSymbolOccurrencesInSingleFileAsync(
                    symbolName,
                    candidateFile,
                    fileText,
                    Path.GetExtension(candidateFile),
                    pythonEnv,
                    cancellationToken).ConfigureAwait(false);
                results.AddRange(occs);
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<SymbolOccurrence>> FindSymbolOccurrencesInSingleFileAsync(
        string symbolName,
        string filePath,
        string sourceCode,
        string? languageExtension = null,
        PythonEnvironmentInfo? pythonEnv = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbolName))
        {
            return Array.Empty<SymbolOccurrence>();
        }

        string safeSource = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        string ext = ResolveExtension(filePath, languageExtension);

        if (IsPythonExtension(ext) &&
            pythonEnv is { IsValid: true } &&
            File.Exists(pythonEnv.PythonExecutablePath))
        {
            var astOccs = await TryRunPythonAstOccurrencesAsync(filePath, safeSource, symbolName, pythonEnv, cancellationToken).ConfigureAwait(false);
            if (astOccs is not null)
            {
                return astOccs;
            }
        }

        return ScanIdentifierOccurrencesPureCSharp(filePath, safeSource, symbolName, ext);
    }

    /// <summary>
    /// Resolves Go-to-Definition (F12 / Ctrl+Click) at 1-based (line, column):
    /// prioritizes lexical/AST definitions in the active file, follows Python imports across modules,
    /// and scans same-language files in the workspace.
    /// </summary>
    public async Task<DefinitionLookupResult> FindDefinitionsAsync(
        string activeFilePath,
        string activeContent,
        int line,
        int column,
        string? workspaceRoot = null,
        PythonEnvironmentInfo? pythonEnv = null,
        IReadOnlyDictionary<string, string>? unsavedOpenBuffers = null,
        string? languageExtensionOverride = null,
        CancellationToken cancellationToken = default)
    {
        var (symbol, resolvedLine, resolvedCol) = ExtractIdentifierAt(activeContent, line, column);
        string ext = ResolveExtension(activeFilePath, languageExtensionOverride);

        if (string.IsNullOrWhiteSpace(symbol))
        {
            return new DefinitionLookupResult(string.Empty, Array.Empty<CodeSymbolNode>(), "游標位置未偵測到有效符號識別字");
        }

        string safeSource = (activeContent ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);

        // 1. Python AST scope-aware definition + cross-module import resolution
        if (IsPythonExtension(ext) &&
            pythonEnv is { IsValid: true } &&
            File.Exists(pythonEnv.PythonExecutablePath))
        {
            var pyDef = await TryRunPythonAstDefinitionAsync(
                activeFilePath,
                safeSource,
                symbol,
                resolvedLine,
                resolvedCol,
                pythonEnv,
                cancellationToken).ConfigureAwait(false);

            if (pyDef is not null)
            {
                // Follow explicit import targets first if the symbol was imported from another workspace module
                if (pyDef.Value.Imports.Count > 0 && !string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot))
                {
                    var importedCandidates = new List<CodeSymbolNode>();
                    foreach (var imp in pyDef.Value.Imports)
                    {
                        var resolvedFiles = ResolvePythonImportModulePaths(activeFilePath, workspaceRoot, imp.Module, imp.Level);
                        foreach (string targetPy in resolvedFiles)
                        {
                            _sourceGuard?.RegisterProtectedSource(targetPy);
                            string targetContent = ReadBufferOrDisk(targetPy, unsavedOpenBuffers);
                            if (string.IsNullOrWhiteSpace(imp.OrigName))
                            {
                                importedCandidates.Add(new CodeSymbolNode(
                                    Path.GetFileNameWithoutExtension(targetPy),
                                    CodeSymbolKind.Module,
                                    imp.Module,
                                    targetPy,
                                    1,
                                    1,
                                    1,
                                    Array.Empty<CodeSymbolNode>()));
                            }
                            else
                            {
                                var targetAnalysis = await AnalyzeDocumentAsync(targetPy, targetContent, pythonEnv, ".py", cancellationToken).ConfigureAwait(false);
                                importedCandidates.AddRange(FlattenMatchingDefinitions(targetAnalysis.Symbols, imp.OrigName, includeImports: false));
                            }
                        }
                    }

                    if (importedCandidates.Count > 0)
                    {
                        var distinctImp = DeduplicateCandidates(importedCandidates);
                        return new DefinitionLookupResult(symbol, distinctImp, $"已解析跨模組匯入定義：{symbol}");
                    }
                }

                if (pyDef.Value.Definitions.Count > 0)
                {
                    return new DefinitionLookupResult(symbol, pyDef.Value.Definitions, $"已定位同檔定義：{symbol}");
                }
            }
        }

        // 2. Same-file structure tree lookup (works for C#, MATLAB, JS/TS, Go, Rust, Java, and Python fallback)
        var inFileStructure = await AnalyzeDocumentAsync(activeFilePath, safeSource, pythonEnv, ext, cancellationToken).ConfigureAwait(false);
        var inFileMatches = FlattenMatchingDefinitions(inFileStructure.Symbols, symbol, includeImports: false);
        if (inFileMatches.Count > 0)
        {
            return new DefinitionLookupResult(symbol, DeduplicateCandidates(inFileMatches), $"已定位同檔定義：{symbol}");
        }

        // Check same-file parameter / local assignment fallback via occurrences
        var localOccs = await FindSymbolOccurrencesInSingleFileAsync(symbol, activeFilePath, safeSource, ext, pythonEnv, cancellationToken).ConfigureAwait(false);
        var firstLocalDef = localOccs.FirstOrDefault(o => o.IsDefinition);
        if (firstLocalDef is not null)
        {
            var localNode = new CodeSymbolNode(
                symbol,
                CodeSymbolKind.Variable,
                firstLocalDef.LinePreview.Trim(),
                activeFilePath,
                firstLocalDef.Line,
                firstLocalDef.StartColumn,
                firstLocalDef.Line,
                Array.Empty<CodeSymbolNode>());
            return new DefinitionLookupResult(symbol, [localNode], $"已定位區域定義：{symbol}");
        }

        // 3. Cross-file workspace scan across same-language files
        if (!string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot))
        {
            string normalizedActive = !string.IsNullOrWhiteSpace(activeFilePath) && !activeFilePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(activeFilePath)
                : activeFilePath;

            var workspaceMatches = new List<CodeSymbolNode>();
            foreach (string candidateFile in EnumerateWorkspaceLanguageFiles(workspaceRoot, ext))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(candidateFile, normalizedActive, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _sourceGuard?.RegisterProtectedSource(candidateFile);
                string text = ReadBufferOrDisk(candidateFile, unsavedOpenBuffers);
                if (!text.Contains(symbol, StringComparison.Ordinal))
                {
                    continue;
                }

                var analysis = await AnalyzeDocumentAsync(candidateFile, text, pythonEnv, Path.GetExtension(candidateFile), cancellationToken).ConfigureAwait(false);
                workspaceMatches.AddRange(FlattenMatchingDefinitions(analysis.Symbols, symbol, includeImports: false));
            }

            if (workspaceMatches.Count > 0)
            {
                var dedup = DeduplicateCandidates(workspaceMatches);
                return new DefinitionLookupResult(symbol, dedup, $"於工作區找到 {dedup.Count} 處「{symbol}」定義");
            }
        }

        // 4. Last fallback: if only an import statement in active file matched
        var importOnly = FlattenMatchingDefinitions(inFileStructure.Symbols, symbol, includeImports: true);
        if (importOnly.Count > 0)
        {
            return new DefinitionLookupResult(symbol, DeduplicateCandidates(importOnly), $"已定位匯入宣告：{symbol}");
        }

        return new DefinitionLookupResult(symbol, Array.Empty<CodeSymbolNode>(), $"找不到符號「{symbol}」的定義位置");
    }

    /// <summary>
    /// Computes the pure in-memory replacement text for selected <see cref="SymbolOccurrence"/> items in a single file.
    /// Does NOT write anything to disk (100% read-only preview safe).
    /// </summary>
    public static string ApplySelectedSymbolReplacementsInMemory(
        string originalContent,
        IReadOnlyList<SymbolOccurrence> selectedOccurrences,
        string newSymbolName)
    {
        ArgumentNullException.ThrowIfNull(selectedOccurrences);
        if (selectedOccurrences.Count == 0 || string.IsNullOrEmpty(originalContent))
        {
            return originalContent;
        }

        bool hadCrLf = originalContent.Contains("\r\n", StringComparison.Ordinal);
        string normalized = originalContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        var byLine = selectedOccurrences
            .GroupBy(o => o.Line)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.StartColumn).ToList());

        for (int lineNum = 1; lineNum <= lines.Length; lineNum++)
        {
            if (!byLine.TryGetValue(lineNum, out var lineOccs))
            {
                continue;
            }

            string currentLine = lines[lineNum - 1];
            foreach (var occ in lineOccs)
            {
                int idx = occ.StartColumn - 1;
                if (idx >= 0 && idx + occ.Length <= currentLine.Length)
                {
                    currentLine = string.Concat(
                        currentLine.AsSpan(0, idx),
                        newSymbolName,
                        currentLine.AsSpan(idx + occ.Length));
                }
            }

            lines[lineNum - 1] = currentLine;
        }

        return string.Join(hadCrLf ? "\r\n" : "\n", lines);
    }

    // =========================================================================
    // Real Local Python AST Subprocess Bridge (stdin -> stdout UTF-8 JSON, 3s)
    // =========================================================================

    private sealed record PythonImportRef(string Module, string OrigName, int Level, int Line, int Column);

    private static async Task<CodeStructureAnalysisResult?> TryRunPythonAstStructureAsync(
        string filePath,
        string sourceCode,
        PythonEnvironmentInfo pythonEnv,
        CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["mode"] = "structure",
            ["filePath"] = filePath,
            ["source"] = sourceCode
        };

        using var doc = await RunPythonAstJsonAsync(payload, pythonEnv, cancellationToken).ConfigureAwait(false);
        if (doc is null) return null;

        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            return null;
        }

        if (!root.TryGetProperty("symbols", out var symbolsEl) || symbolsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var nodes = ParseJsonSymbolNodes(symbolsEl, filePath);
        return new CodeStructureAnalysisResult(
            nodes,
            UsedPythonAstBridge: true,
            EngineLabel: $"Python AST ({pythonEnv.GetStatusBarLabel()})");
    }

    private static async Task<IReadOnlyList<SymbolOccurrence>?> TryRunPythonAstOccurrencesAsync(
        string filePath,
        string sourceCode,
        string symbolName,
        PythonEnvironmentInfo pythonEnv,
        CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["mode"] = "occurrences",
            ["filePath"] = filePath,
            ["source"] = sourceCode,
            ["symbol"] = symbolName
        };

        using var doc = await RunPythonAstJsonAsync(payload, pythonEnv, cancellationToken).ConfigureAwait(false);
        if (doc is null) return null;

        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            return null;
        }

        if (!root.TryGetProperty("occurrences", out var occsEl) || occsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var list = new List<SymbolOccurrence>();
        foreach (var item in occsEl.EnumerateArray())
        {
            list.Add(new SymbolOccurrence(
                FilePath: item.TryGetProperty("filePath", out var fp) ? (fp.GetString() ?? filePath) : filePath,
                Line: item.TryGetProperty("line", out var ln) ? ln.GetInt32() : 1,
                StartColumn: item.TryGetProperty("startColumn", out var sc) ? sc.GetInt32() : 1,
                Length: item.TryGetProperty("length", out var len) ? len.GetInt32() : symbolName.Length,
                LinePreview: item.TryGetProperty("linePreview", out var lp) ? (lp.GetString() ?? string.Empty) : string.Empty,
                IsDefinition: item.TryGetProperty("isDefinition", out var isDef) && isDef.GetBoolean()));
        }

        return list;
    }

    private static async Task<(IReadOnlyList<CodeSymbolNode> Definitions, IReadOnlyList<PythonImportRef> Imports)?> TryRunPythonAstDefinitionAsync(
        string filePath,
        string sourceCode,
        string symbolName,
        int line,
        int column,
        PythonEnvironmentInfo pythonEnv,
        CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["mode"] = "definition",
            ["filePath"] = filePath,
            ["source"] = sourceCode,
            ["symbol"] = symbolName,
            ["line"] = line,
            ["column"] = column
        };

        using var doc = await RunPythonAstJsonAsync(payload, pythonEnv, cancellationToken).ConfigureAwait(false);
        if (doc is null) return null;

        var root = doc.RootElement;
        if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
        {
            return null;
        }

        var defs = root.TryGetProperty("definitions", out var defsEl) && defsEl.ValueKind == JsonValueKind.Array
            ? ParseJsonSymbolNodes(defsEl, filePath)
            : Array.Empty<CodeSymbolNode>();

        var imports = new List<PythonImportRef>();
        if (root.TryGetProperty("imports", out var impEl) && impEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in impEl.EnumerateArray())
            {
                imports.Add(new PythonImportRef(
                    Module: el.TryGetProperty("module", out var m) ? (m.GetString() ?? string.Empty) : string.Empty,
                    OrigName: el.TryGetProperty("origName", out var o) ? (o.GetString() ?? string.Empty) : string.Empty,
                    Level: el.TryGetProperty("level", out var lv) ? lv.GetInt32() : 0,
                    Line: el.TryGetProperty("line", out var ln) ? ln.GetInt32() : 1,
                    Column: el.TryGetProperty("column", out var col) ? col.GetInt32() : 1));
            }
        }

        return (defs, imports);
    }

    private static async Task<JsonDocument?> RunPythonAstJsonAsync(
        Dictionary<string, object?> requestPayload,
        PythonEnvironmentInfo pythonEnv,
        CancellationToken externalToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            timeoutCts.CancelAfter(PythonAstTimeout);

            var psi = new ProcessStartInfo
            {
                FileName = pythonEnv.PythonExecutablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-B");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(EmbeddedPythonAstScript);

            var baseEnv = PythonEnvironmentActivator.CurrentEnvironment();
            var activatedEnv = PythonEnvironmentActivator.BuildActivatedEnvironmentVariables(pythonEnv, baseEnv);
            foreach (var kv in activatedEnv)
            {
                psi.Environment[kv.Key] = kv.Value;
            }

            using var held = StemProcess.Start(psi, chosenRoot: pythonEnv.RootDirectory);
            var proc = held.Process;

            string jsonInput = JsonSerializer.Serialize(requestPayload);
            await held.StandardInput!.WriteAsync(jsonInput.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await held.StandardInput!.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            held.StandardInput!.Close();

            Task<string> stdoutTask = held.ReadToEnd(held.StandardOutput!, timeoutCts.Token);
            Task<string> stderrTask = held.ReadToEnd(held.StandardError!, timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            string stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            return JsonDocument.Parse(stdout);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<CodeSymbolNode> ParseJsonSymbolNodes(JsonElement arrayElement, string fallbackFilePath)
    {
        var list = new List<CodeSymbolNode>();
        foreach (var el in arrayElement.EnumerateArray())
        {
            string name = el.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
            if (string.IsNullOrWhiteSpace(name)) continue;

            string kindStr = el.TryGetProperty("kind", out var k) ? (k.GetString() ?? "Variable") : "Variable";
            if (!Enum.TryParse<CodeSymbolKind>(kindStr, ignoreCase: true, out var kind))
            {
                kind = CodeSymbolKind.Variable;
            }

            string detail = el.TryGetProperty("detail", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
            string fp = el.TryGetProperty("filePath", out var f) ? (f.GetString() ?? fallbackFilePath) : fallbackFilePath;
            int line = el.TryGetProperty("line", out var ln) ? Math.Max(1, ln.GetInt32()) : 1;
            int col = el.TryGetProperty("column", out var c) ? Math.Max(1, c.GetInt32()) : 1;
            int endLine = el.TryGetProperty("endLine", out var eln) ? Math.Max(line, eln.GetInt32()) : line;

            IReadOnlyList<CodeSymbolNode> children =
                el.TryGetProperty("children", out var ch) && ch.ValueKind == JsonValueKind.Array
                    ? ParseJsonSymbolNodes(ch, fp)
                    : Array.Empty<CodeSymbolNode>();

            list.Add(new CodeSymbolNode(name, kind, detail, fp, line, col, endLine, children));
        }

        return list;
    }

    // =========================================================================
    // Pure-C# Python Indentation Fallback & Multi-Language Structure Parsers
    // =========================================================================

    private sealed class MutableSymbolBuilder
    {
        public required string Name { get; init; }
        public required CodeSymbolKind Kind { get; init; }
        public required string Detail { get; init; }
        public required string FilePath { get; init; }
        public required int Line { get; init; }
        public required int Column { get; init; }
        public int EndLine { get; set; }
        public int ScopeDepth { get; init; }
        public List<MutableSymbolBuilder> Children { get; } = new();

        public CodeSymbolNode Build(int depth = 0) => new(
            Name,
            Kind,
            Detail,
            FilePath,
            Line,
            Column,
            Math.Max(Line, EndLine),
            depth >= 200 ? [] : Children.Select(c => c.Build(depth + 1)).ToList());          // S6.63: deeper ones would use up the stack
    }

    public static IReadOnlyList<CodeSymbolNode> ParsePythonStructurePureCSharp(string filePath, string sourceCode)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        var stack = new List<MutableSymbolBuilder>();
        bool inTripleDouble = false;
        bool inTripleSingle = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;

            if (inTripleDouble || inTripleSingle)
            {
                string delim = inTripleDouble ? "\"\"\"" : "'''";
                if (raw.Contains(delim, StringComparison.Ordinal))
                {
                    inTripleDouble = false;
                    inTripleSingle = false;
                }
                continue;
            }

            string trimmed = raw.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith("\"\"\"", StringComparison.Ordinal) && CountOccurrences(trimmed, "\"\"\"") % 2 == 1)
            {
                inTripleDouble = true;
                continue;
            }

            if (trimmed.StartsWith("'''", StringComparison.Ordinal) && CountOccurrences(trimmed, "'''") % 2 == 1)
            {
                inTripleSingle = true;
                continue;
            }

            int indent = ComputeIndentColumns(raw);
            while (stack.Count > 0 && indent <= stack[^1].ScopeDepth)
            {
                stack[^1].EndLine = lineNum - 1;
                stack.RemoveAt(stack.Count - 1);
            }

            var parent = stack.Count > 0 ? stack[^1] : null;
            bool inClass = parent?.Kind == CodeSymbolKind.Class;
            bool inFunc = parent?.Kind is CodeSymbolKind.Function or CodeSymbolKind.Method or CodeSymbolKind.AsyncFunction;

            var classMatch = Regex.Match(trimmed, @"^class\s+([\p{L}_][\p{L}\p{Nd}_]*)\s*(\([^)]*\))?\s*:");
            if (classMatch.Success)
            {
                string cname = classMatch.Groups[1].Value;
                string bases = classMatch.Groups[2].Success ? classMatch.Groups[2].Value.Trim() : string.Empty;
                int col = raw.IndexOf(cname, StringComparison.Ordinal) + 1;
                var node = new MutableSymbolBuilder
                {
                    Name = cname,
                    Kind = CodeSymbolKind.Class,
                    Detail = bases,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, col),
                    EndLine = lines.Length,
                    ScopeDepth = indent
                };
                AddNode(roots, parent, node);
                stack.Add(node);
                continue;
            }

            var funcMatch = Regex.Match(trimmed, @"^(async\s+)?def\s+([\p{L}_][\p{L}\p{Nd}_]*)\s*(\([^)]*\))?(?:\s*->\s*([^:]+))?\s*:");
            if (funcMatch.Success)
            {
                bool isAsync = funcMatch.Groups[1].Success;
                string fname = funcMatch.Groups[2].Value;
                string sig = funcMatch.Groups[3].Success ? funcMatch.Groups[3].Value.Trim() : "(...)";
                if (funcMatch.Groups[4].Success)
                {
                    sig += $" -> {funcMatch.Groups[4].Value.Trim()}";
                }

                int col = raw.IndexOf(fname, StringComparison.Ordinal) + 1;
                var kind = isAsync
                    ? CodeSymbolKind.AsyncFunction
                    : (inClass ? CodeSymbolKind.Method : CodeSymbolKind.Function);

                var node = new MutableSymbolBuilder
                {
                    Name = fname,
                    Kind = kind,
                    Detail = sig,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, col),
                    EndLine = lines.Length,
                    ScopeDepth = indent
                };
                AddNode(roots, parent, node);
                stack.Add(node);
                continue;
            }

            if (!inFunc)
            {
                var importFromMatch = Regex.Match(trimmed, @"^from\s+([\p{L}\p{Nd}_\.]+)\s+import\s+(.+)$");
                if (importFromMatch.Success)
                {
                    string mod = importFromMatch.Groups[1].Value;
                    foreach (string part in importFromMatch.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        string clean = StripInlineComment(part, '#').Trim().Trim('(', ')');
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        string[] aliasParts = clean.Split(" as ", StringSplitOptions.TrimEntries);
                        string shown = aliasParts.Length > 1 ? aliasParts[1] : aliasParts[0];
                        if (!IsValidIdentifier(shown, ".py") && shown != "*") continue;
                        AddNode(roots, parent, new MutableSymbolBuilder
                        {
                            Name = shown,
                            Kind = CodeSymbolKind.Import,
                            Detail = $"from {mod} import {clean}",
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(shown, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = indent
                        });
                    }
                    continue;
                }

                var importMatch = Regex.Match(trimmed, @"^import\s+(.+)$");
                if (importMatch.Success)
                {
                    foreach (string part in importMatch.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        string clean = StripInlineComment(part, '#').Trim();
                        if (string.IsNullOrWhiteSpace(clean)) continue;
                        string[] aliasParts = clean.Split(" as ", StringSplitOptions.TrimEntries);
                        string shown = aliasParts.Length > 1 ? aliasParts[1] : aliasParts[0];
                        AddNode(roots, parent, new MutableSymbolBuilder
                        {
                            Name = shown,
                            Kind = CodeSymbolKind.Import,
                            Detail = $"import {clean}",
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(shown, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = indent
                        });
                    }
                    continue;
                }

                var assignMatch = Regex.Match(trimmed, @"^([\p{L}_][\p{L}\p{Nd}_]*)\s*(?::\s*([^=]+))?(?:=\s*(.+))?$");
                if (assignMatch.Success && (trimmed.Contains('=') || trimmed.Contains(':')) && !trimmed.StartsWith("return ", StringComparison.Ordinal))
                {
                    string vname = assignMatch.Groups[1].Value;
                    if (!PythonKeywords.Contains(vname))
                    {
                        string detail = assignMatch.Groups[2].Success
                            ? $": {StripInlineComment(assignMatch.Groups[2].Value, '#').Trim()}"
                            : (assignMatch.Groups[3].Success
                                ? $"= {TruncateDetail(StripInlineComment(assignMatch.Groups[3].Value, '#').Trim())}"
                                : string.Empty);
                        AddNode(roots, parent, new MutableSymbolBuilder
                        {
                            Name = vname,
                            Kind = inClass ? CodeSymbolKind.Field : CodeSymbolKind.Variable,
                            Detail = detail,
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(vname, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = indent
                        });
                    }
                }
            }
        }

        return roots.Select(r => r.Build()).ToList();
    }

    public static IReadOnlyList<CodeSymbolNode> ParseMultiLanguageStructurePureCSharp(
        string filePath,
        string sourceCode,
        string extension)
    {
        string ext = (extension ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".m" => ParseMatlabStructure(filePath, sourceCode),
            ".cs" => ParseCSharpOrJavaStructure(filePath, sourceCode, isCSharp: true),
            ".java" => ParseCSharpOrJavaStructure(filePath, sourceCode, isCSharp: false),
            ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs" => ParseJsTsStructure(filePath, sourceCode),
            ".go" => ParseGoStructure(filePath, sourceCode),
            ".rs" => ParseRustStructure(filePath, sourceCode),
            _ => ParseGenericBraceStructure(filePath, sourceCode)
        };
    }

    private static IReadOnlyList<CodeSymbolNode> ParseMatlabStructure(string filePath, string sourceCode)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        MutableSymbolBuilder? activeSection = null;
        MutableSymbolBuilder? activeClass = null;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.StartsWith("%%", StringComparison.Ordinal))
            {
                if (activeSection is not null)
                {
                    activeSection.EndLine = Math.Max(activeSection.Line, lineNum - 1);
                }

                string title = trimmed[2..].Trim();
                if (string.IsNullOrWhiteSpace(title)) title = $"Section L{lineNum}";
                activeSection = new MutableSymbolBuilder
                {
                    Name = title,
                    Kind = CodeSymbolKind.MatlabSection,
                    Detail = $"L{lineNum}",
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf("%%", StringComparison.Ordinal) + 1),
                    EndLine = lines.Length,
                    ScopeDepth = 0
                };
                roots.Add(activeSection);
                continue;
            }

            if (trimmed.StartsWith('%')) continue;

            var classDef = Regex.Match(trimmed, @"^classdef\s+(?:\([^)]*\)\s*)?([\p{L}_][\p{L}\p{Nd}_]*)(?:\s*<\s*(.+))?");
            if (classDef.Success)
            {
                string cname = classDef.Groups[1].Value;
                string sup = classDef.Groups[2].Success ? $"< {StripInlineComment(classDef.Groups[2].Value, '%').Trim()}" : string.Empty;
                activeClass = new MutableSymbolBuilder
                {
                    Name = cname,
                    Kind = CodeSymbolKind.Class,
                    Detail = sup,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(cname, StringComparison.Ordinal) + 1),
                    EndLine = lines.Length,
                    ScopeDepth = 0
                };
                roots.Add(activeClass);
                continue;
            }

            var funcMatch = Regex.Match(trimmed, @"^function\s+(?:(?:\[[^\]]*\]|[\p{L}_][\p{L}\p{Nd}_]*)\s*=\s*)?([\p{L}_][\p{L}\p{Nd}_]*)\s*(\([^)]*\))?");
            if (funcMatch.Success)
            {
                string fname = funcMatch.Groups[1].Value;
                string sig = funcMatch.Groups[2].Success ? funcMatch.Groups[2].Value.Trim() : "()";
                var fnNode = new MutableSymbolBuilder
                {
                    Name = fname,
                    Kind = activeClass is not null ? CodeSymbolKind.Method : CodeSymbolKind.Function,
                    Detail = sig,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(fname, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = 1
                };
                AddNode(roots, activeClass ?? activeSection, fnNode);
            }
        }

        return roots.Select(r => r.Build()).ToList();
    }

    private static IReadOnlyList<CodeSymbolNode> ParseCSharpOrJavaStructure(string filePath, string sourceCode, bool isCSharp)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        var scopeStack = new List<MutableSymbolBuilder>();
        int braceDepth = 0;
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string codeOnly = StripCStyleLineCommentsAndStrings(raw, ref inBlockComment);
            string trimmed = codeOnly.Trim();
            if (trimmed.Length == 0) continue;

            if (isCSharp)
            {
                var usingMatch = Regex.Match(trimmed, @"^using\s+(?:static\s+)?([\p{L}_][\p{L}\p{Nd}_\.= ]*)\s*;");
                if (usingMatch.Success && !trimmed.StartsWith("using var ", StringComparison.Ordinal))
                {
                    string target = usingMatch.Groups[1].Value.Trim();
                    roots.Add(new MutableSymbolBuilder
                    {
                        Name = target,
                        Kind = CodeSymbolKind.Import,
                        Detail = "using",
                        FilePath = filePath,
                        Line = lineNum,
                        Column = Math.Max(1, raw.IndexOf(target, StringComparison.Ordinal) + 1),
                        EndLine = lineNum,
                        ScopeDepth = braceDepth
                    });
                }

                var nsMatch = Regex.Match(trimmed, @"^namespace\s+([\p{L}_][\p{L}\p{Nd}_\.]*)");
                if (nsMatch.Success)
                {
                    string nsName = nsMatch.Groups[1].Value;
                    roots.Add(new MutableSymbolBuilder
                    {
                        Name = nsName,
                        Kind = CodeSymbolKind.Module,
                        Detail = "namespace",
                        FilePath = filePath,
                        Line = lineNum,
                        Column = Math.Max(1, raw.IndexOf(nsName, StringComparison.Ordinal) + 1),
                        EndLine = lineNum,
                        ScopeDepth = braceDepth
                    });
                }
            }
            else
            {
                var pkgOrImp = Regex.Match(trimmed, @"^(package|import)\s+([\p{L}\p{Nd}_\.\*]+)\s*;");
                if (pkgOrImp.Success)
                {
                    bool isPkg = pkgOrImp.Groups[1].Value == "package";
                    string name = pkgOrImp.Groups[2].Value;
                    roots.Add(new MutableSymbolBuilder
                    {
                        Name = name,
                        Kind = isPkg ? CodeSymbolKind.Module : CodeSymbolKind.Import,
                        Detail = pkgOrImp.Groups[1].Value,
                        FilePath = filePath,
                        Line = lineNum,
                        Column = Math.Max(1, raw.IndexOf(name, StringComparison.Ordinal) + 1),
                        EndLine = lineNum,
                        ScopeDepth = braceDepth
                    });
                }
            }

            var parent = scopeStack.Count > 0 ? scopeStack[^1] : null;

            var typeMatch = Regex.Match(
                trimmed,
                @"\b(class|struct|interface|record|enum)\s+([\p{L}_][\p{L}\p{Nd}_]*)(?:<[^>]+>)?(?:\s*\(([^)]*)\))?(?:\s*:\s*([^{;]+))?");
            if (typeMatch.Success)
            {
                string keywordKind = typeMatch.Groups[1].Value;
                string typeName = typeMatch.Groups[2].Value;
                string detail = keywordKind;
                if (typeMatch.Groups[4].Success)
                {
                    detail += $" : {TruncateDetail(typeMatch.Groups[4].Value.Trim())}";
                }

                var node = new MutableSymbolBuilder
                {
                    Name = typeName,
                    Kind = CodeSymbolKind.Class,
                    Detail = detail,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(typeName, StringComparison.Ordinal) + 1),
                    EndLine = lines.Length,
                    ScopeDepth = braceDepth
                };
                AddNode(roots, parent, node);
                if (!trimmed.EndsWith(';'))
                {
                    scopeStack.Add(node);
                }
            }
            else if (parent?.Kind == CodeSymbolKind.Class)
            {
                var methodMatch = Regex.Match(
                    trimmed,
                    @"^(?:(?:public|private|protected|internal|static|virtual|override|abstract|sealed|async|partial|extern|unsafe|new|synchronized|final)\s+)*(?:([\p{L}_][\p{L}\p{Nd}_<>,\.\[\]\?\s]*?)\s+)?([\p{L}_][\p{L}\p{Nd}_]*)\s*(?:<[^>]+>)?\s*\(([^)]*)\)");
                if (methodMatch.Success)
                {
                    string mName = methodMatch.Groups[2].Value;
                    if (!CommonLanguageKeywords.Contains(mName))
                    {
                        bool isAsync = Regex.IsMatch(trimmed, @"\basync\b");
                        string retType = methodMatch.Groups[1].Success ? methodMatch.Groups[1].Value.Trim() : string.Empty;
                        string args = methodMatch.Groups[3].Value.Trim();
                        string detail = string.IsNullOrEmpty(retType) ? $"({TruncateDetail(args)})" : $"({TruncateDetail(args)}) : {retType}";
                        AddNode(roots, parent, new MutableSymbolBuilder
                        {
                            Name = mName,
                            Kind = isAsync ? CodeSymbolKind.AsyncFunction : CodeSymbolKind.Method,
                            Detail = detail,
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(mName, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = braceDepth
                        });
                    }
                }
                else
                {
                    var propOrFieldMatch = Regex.Match(
                        trimmed,
                        @"^(?:(?:public|private|protected|internal|static|readonly|const|volatile|required|virtual|override|final)\s+)+([\p{L}_][\p{L}\p{Nd}_<>,\.\[\]\?]*)\s+([\p{L}_][\p{L}\p{Nd}_]*)\s*(?:\{|=>|=|;)");
                    if (propOrFieldMatch.Success)
                    {
                        string fType = propOrFieldMatch.Groups[1].Value.Trim();
                        string fName = propOrFieldMatch.Groups[2].Value;
                        if (!CommonLanguageKeywords.Contains(fName))
                        {
                            AddNode(roots, parent, new MutableSymbolBuilder
                            {
                                Name = fName,
                                Kind = CodeSymbolKind.Field,
                                Detail = $": {fType}",
                                FilePath = filePath,
                                Line = lineNum,
                                Column = Math.Max(1, raw.IndexOf(fName, StringComparison.Ordinal) + 1),
                                EndLine = lineNum,
                                ScopeDepth = braceDepth
                            });
                        }
                    }
                }
            }

            UpdateBraceStack(codeOnly, lineNum, ref braceDepth, scopeStack);
        }

        return roots.Select(r => r.Build()).ToList();
    }

    private static IReadOnlyList<CodeSymbolNode> ParseJsTsStructure(string filePath, string sourceCode)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        var scopeStack = new List<MutableSymbolBuilder>();
        int braceDepth = 0;
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string codeOnly = StripCStyleLineCommentsAndStrings(raw, ref inBlockComment);
            string trimmed = codeOnly.Trim();
            if (trimmed.Length == 0) continue;

            var parent = scopeStack.Count > 0 ? scopeStack[^1] : null;

            var impMatch = Regex.Match(trimmed, @"^import\s+(.+)$");
            if (impMatch.Success)
            {
                roots.Add(new MutableSymbolBuilder
                {
                    Name = TruncateDetail(raw.Trim(), 36),
                    Kind = CodeSymbolKind.Import,
                    Detail = "import",
                    FilePath = filePath,
                    Line = lineNum,
                    Column = 1,
                    EndLine = lineNum,
                    ScopeDepth = braceDepth
                });
            }

            var typeMatch = Regex.Match(trimmed, @"^(?:export\s+)?(?:default\s+)?(?:abstract\s+)?(class|interface|enum|type)\s+([\p{L}_$][\p{L}\p{Nd}_$]*)");
            if (typeMatch.Success)
            {
                string kw = typeMatch.Groups[1].Value;
                string name = typeMatch.Groups[2].Value;
                var node = new MutableSymbolBuilder
                {
                    Name = name,
                    Kind = CodeSymbolKind.Class,
                    Detail = kw,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(name, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = braceDepth
                };
                AddNode(roots, parent, node);
                if (kw != "type" && codeOnly.Contains('{'))
                {
                    scopeStack.Add(node);
                }
            }
            else
            {
                var fnMatch = Regex.Match(trimmed, @"^(?:export\s+)?(?:default\s+)?(async\s+)?function\s*\*?\s*([\p{L}_$][\p{L}\p{Nd}_$]*)\s*\(([^)]*)\)");
                if (fnMatch.Success)
                {
                    bool isAsync = fnMatch.Groups[1].Success;
                    string fname = fnMatch.Groups[2].Value;
                    AddNode(roots, parent, new MutableSymbolBuilder
                    {
                        Name = fname,
                        Kind = isAsync ? CodeSymbolKind.AsyncFunction : CodeSymbolKind.Function,
                        Detail = $"({TruncateDetail(fnMatch.Groups[3].Value.Trim())})",
                        FilePath = filePath,
                        Line = lineNum,
                        Column = Math.Max(1, raw.IndexOf(fname, StringComparison.Ordinal) + 1),
                        EndLine = lineNum,
                        ScopeDepth = braceDepth
                    });
                }
                else
                {
                    var arrowOrVarMatch = Regex.Match(trimmed, @"^(?:export\s+)?(const|let|var)\s+([\p{L}_$][\p{L}\p{Nd}_$]*)\s*(?::[^=]+)?=\s*(async\s*)?(?:\(([^)]*)\)|([\p{L}_$][\p{L}\p{Nd}_$]*))\s*=>");
                    if (arrowOrVarMatch.Success)
                    {
                        string fname = arrowOrVarMatch.Groups[2].Value;
                        bool isAsync = arrowOrVarMatch.Groups[3].Success;
                        string args = arrowOrVarMatch.Groups[4].Success ? arrowOrVarMatch.Groups[4].Value : arrowOrVarMatch.Groups[5].Value;
                        AddNode(roots, parent, new MutableSymbolBuilder
                        {
                            Name = fname,
                            Kind = isAsync ? CodeSymbolKind.AsyncFunction : CodeSymbolKind.Function,
                            Detail = $"({TruncateDetail(args.Trim())}) =>",
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(fname, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = braceDepth
                        });
                    }
                    else if (parent?.Kind == CodeSymbolKind.Class)
                    {
                        var methodMatch = Regex.Match(trimmed, @"^(?:(?:public|private|protected|static|readonly|get|set)\s+)*(async\s+)?([\p{L}_$][\p{L}\p{Nd}_$]*)\s*\(([^)]*)\)");
                        if (methodMatch.Success && !CommonLanguageKeywords.Contains(methodMatch.Groups[2].Value))
                        {
                            string mname = methodMatch.Groups[2].Value;
                            AddNode(roots, parent, new MutableSymbolBuilder
                            {
                                Name = mname,
                                Kind = methodMatch.Groups[1].Success ? CodeSymbolKind.AsyncFunction : CodeSymbolKind.Method,
                                Detail = $"({TruncateDetail(methodMatch.Groups[3].Value.Trim())})",
                                FilePath = filePath,
                                Line = lineNum,
                                Column = Math.Max(1, raw.IndexOf(mname, StringComparison.Ordinal) + 1),
                                EndLine = lineNum,
                                ScopeDepth = braceDepth
                            });
                        }
                    }
                    else if (braceDepth == 0)
                    {
                        var topVar = Regex.Match(trimmed, @"^(?:export\s+)?(const|let|var)\s+([\p{L}_$][\p{L}\p{Nd}_$]*)");
                        if (topVar.Success)
                        {
                            string vname = topVar.Groups[2].Value;
                            roots.Add(new MutableSymbolBuilder
                            {
                                Name = vname,
                                Kind = CodeSymbolKind.Variable,
                                Detail = topVar.Groups[1].Value,
                                FilePath = filePath,
                                Line = lineNum,
                                Column = Math.Max(1, raw.IndexOf(vname, StringComparison.Ordinal) + 1),
                                EndLine = lineNum,
                                ScopeDepth = 0
                            });
                        }
                    }
                }
            }

            UpdateBraceStack(codeOnly, lineNum, ref braceDepth, scopeStack);
        }

        return roots.Select(r => r.Build()).ToList();
    }

    private static IReadOnlyList<CodeSymbolNode> ParseGoStructure(string filePath, string sourceCode)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string codeOnly = StripCStyleLineCommentsAndStrings(raw, ref inBlockComment);
            string trimmed = codeOnly.Trim();
            if (trimmed.Length == 0) continue;

            var pkg = Regex.Match(trimmed, @"^package\s+([\p{L}_][\p{L}\p{Nd}_]*)");
            if (pkg.Success)
            {
                string name = pkg.Groups[1].Value;
                roots.Add(new MutableSymbolBuilder
                {
                    Name = name,
                    Kind = CodeSymbolKind.Module,
                    Detail = "package",
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(name, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = 0
                });
                continue;
            }

            var typeMatch = Regex.Match(trimmed, @"^type\s+([\p{L}_][\p{L}\p{Nd}_]*)\s+(struct|interface|[\p{L}\p{Nd}_\*\[\]\.]+)");
            if (typeMatch.Success)
            {
                string tname = typeMatch.Groups[1].Value;
                roots.Add(new MutableSymbolBuilder
                {
                    Name = tname,
                    Kind = CodeSymbolKind.Class,
                    Detail = typeMatch.Groups[2].Value,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(tname, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = 0
                });
                continue;
            }

            var funcMatch = Regex.Match(trimmed, @"^func\s+(?:\(([^)]+)\)\s+)?([\p{L}_][\p{L}\p{Nd}_]*)\s*\(([^)]*)\)");
            if (funcMatch.Success)
            {
                bool hasRecv = funcMatch.Groups[1].Success;
                string fname = funcMatch.Groups[2].Value;
                string sig = $"({TruncateDetail(funcMatch.Groups[3].Value.Trim())})";
                if (hasRecv) sig = $"({funcMatch.Groups[1].Value.Trim()}) {sig}";
                roots.Add(new MutableSymbolBuilder
                {
                    Name = fname,
                    Kind = hasRecv ? CodeSymbolKind.Method : CodeSymbolKind.Function,
                    Detail = sig,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(fname, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = 0
                });
            }
        }

        return roots.Select(r => r.Build()).ToList();
    }

    private static IReadOnlyList<CodeSymbolNode> ParseRustStructure(string filePath, string sourceCode)
    {
        string[] lines = (sourceCode ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var roots = new List<MutableSymbolBuilder>();
        var scopeStack = new List<MutableSymbolBuilder>();
        int braceDepth = 0;
        bool inBlockComment = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;
            string codeOnly = StripCStyleLineCommentsAndStrings(raw, ref inBlockComment);
            string trimmed = codeOnly.Trim();
            if (trimmed.Length == 0) continue;

            var parent = scopeStack.Count > 0 ? scopeStack[^1] : null;

            var useMatch = Regex.Match(trimmed, @"^(?:pub\s+)?use\s+([^;]+);");
            if (useMatch.Success)
            {
                string target = useMatch.Groups[1].Value.Trim();
                roots.Add(new MutableSymbolBuilder
                {
                    Name = TruncateDetail(target, 36),
                    Kind = CodeSymbolKind.Import,
                    Detail = "use",
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf("use", StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = braceDepth
                });
            }

            var typeOrImpl = Regex.Match(trimmed, @"^(?:pub(?:\([^)]*\))?\s+)?(struct|enum|trait|impl)(?:<[^>]+>)?\s+([\p{L}_][\p{L}\p{Nd}_]*)");
            if (typeOrImpl.Success)
            {
                string kw = typeOrImpl.Groups[1].Value;
                string name = typeOrImpl.Groups[2].Value;
                var node = new MutableSymbolBuilder
                {
                    Name = name,
                    Kind = CodeSymbolKind.Class,
                    Detail = kw,
                    FilePath = filePath,
                    Line = lineNum,
                    Column = Math.Max(1, raw.IndexOf(name, StringComparison.Ordinal) + 1),
                    EndLine = lineNum,
                    ScopeDepth = braceDepth
                };
                AddNode(roots, parent, node);
                if (codeOnly.Contains('{'))
                {
                    scopeStack.Add(node);
                }
            }
            else
            {
                var fnMatch = Regex.Match(trimmed, @"^(?:pub(?:\([^)]*\))?\s+)?(?:const\s+)?(async\s+)?fn\s+([\p{L}_][\p{L}\p{Nd}_]*)(?:<[^>]+>)?\s*\(([^)]*)\)");
                if (fnMatch.Success)
                {
                    bool isAsync = fnMatch.Groups[1].Success;
                    string fname = fnMatch.Groups[2].Value;
                    AddNode(roots, parent, new MutableSymbolBuilder
                    {
                        Name = fname,
                        Kind = isAsync ? CodeSymbolKind.AsyncFunction : (parent?.Kind == CodeSymbolKind.Class ? CodeSymbolKind.Method : CodeSymbolKind.Function),
                        Detail = $"({TruncateDetail(fnMatch.Groups[3].Value.Trim())})",
                        FilePath = filePath,
                        Line = lineNum,
                        Column = Math.Max(1, raw.IndexOf(fname, StringComparison.Ordinal) + 1),
                        EndLine = lineNum,
                        ScopeDepth = braceDepth
                    });
                }
                else if (braceDepth == 0)
                {
                    var constMatch = Regex.Match(trimmed, @"^(?:pub\s+)?(const|static)\s+([\p{L}_][\p{L}\p{Nd}_]*)\s*:\s*([^=;]+)");
                    if (constMatch.Success)
                    {
                        string cname = constMatch.Groups[2].Value;
                        roots.Add(new MutableSymbolBuilder
                        {
                            Name = cname,
                            Kind = CodeSymbolKind.Variable,
                            Detail = $": {TruncateDetail(constMatch.Groups[3].Value.Trim())}",
                            FilePath = filePath,
                            Line = lineNum,
                            Column = Math.Max(1, raw.IndexOf(cname, StringComparison.Ordinal) + 1),
                            EndLine = lineNum,
                            ScopeDepth = 0
                        });
                    }
                }
            }

            UpdateBraceStack(codeOnly, lineNum, ref braceDepth, scopeStack);
        }

        return roots.Select(r => r.Build()).ToList();
    }

    private static IReadOnlyList<CodeSymbolNode> ParseGenericBraceStructure(string filePath, string sourceCode)
    {
        return ParseJsTsStructure(filePath, sourceCode);
    }

    // =========================================================================
    // Comment- & String-Safe Identifier Scanner (Pure C# Lexer)
    // =========================================================================

    public static IReadOnlyList<SymbolOccurrence> ScanIdentifierOccurrencesPureCSharp(
        string filePath,
        string sourceCode,
        string symbolName,
        string extension)
    {
        if (string.IsNullOrWhiteSpace(symbolName) || string.IsNullOrEmpty(sourceCode))
        {
            return Array.Empty<SymbolOccurrence>();
        }

        string normalized = sourceCode.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');
        var lineStartOffsets = new int[lines.Length];
        int running = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            lineStartOffsets[i] = running;
            running += lines[i].Length + 1;
        }

        bool isPython = IsPythonExtension(extension);
        bool isMatlab = string.Equals(extension, ".m", StringComparison.OrdinalIgnoreCase);
        bool isCSharp = string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);

        var occurrences = new List<SymbolOccurrence>();
        int n = normalized.Length;
        int pos = 0;
        int curLineIdx = 0;

        void AdvanceLineIdx(int offset)
        {
            while (curLineIdx + 1 < lineStartOffsets.Length && lineStartOffsets[curLineIdx + 1] <= offset)
            {
                curLineIdx++;
            }
        }

        while (pos < n)
        {
            char c = normalized[pos];

            // 1. Line comments
            if (isPython && c == '#')
            {
                while (pos < n && normalized[pos] != '\n') pos++;
                continue;
            }

            if (isMatlab && c == '%')
            {
                if (pos + 1 < n && normalized[pos + 1] == '{')
                {
                    pos += 2;
                    while (pos + 1 < n && !(normalized[pos] == '%' && normalized[pos + 1] == '}')) pos++;
                    pos += 2;
                    continue;
                }

                while (pos < n && normalized[pos] != '\n') pos++;
                continue;
            }

            if (!isPython && !isMatlab && c == '/' && pos + 1 < n)
            {
                if (normalized[pos + 1] == '/')
                {
                    while (pos < n && normalized[pos] != '\n') pos++;
                    continue;
                }

                if (normalized[pos + 1] == '*')
                {
                    pos += 2;
                    while (pos + 1 < n && !(normalized[pos] == '*' && normalized[pos + 1] == '/')) pos++;
                    pos += 2;
                    continue;
                }
            }

            // 2. String literals
            if (isPython && (c is '"' or '\''))
            {
                char q = c;
                bool isTriple = pos + 2 < n && normalized[pos + 1] == q && normalized[pos + 2] == q;
                if (isTriple)
                {
                    pos += 3;
                    while (pos + 2 < n && !(normalized[pos] == q && normalized[pos + 1] == q && normalized[pos + 2] == q))
                    {
                        if (normalized[pos] == '\\') pos += 2;
                        else pos++;
                    }
                    pos += 3;
                    continue;
                }

                pos++;
                while (pos < n && normalized[pos] != q && normalized[pos] != '\n')
                {
                    if (normalized[pos] == '\\') pos += 2;
                    else pos++;
                }
                if (pos < n && normalized[pos] == q) pos++;
                continue;
            }

            // Python string prefix (f"...", r"...", b"...", rf"...") — prevent treating prefix 'r'/'f'/'b' + quote as string content
            if (isPython && (c is 'r' or 'R' or 'b' or 'B' or 'f' or 'F' or 'u' or 'U'))
            {
                int pEnd = pos + 1;
                if (pEnd < n && (normalized[pEnd] is 'r' or 'R' or 'b' or 'B' or 'f' or 'F')) pEnd++;
                if (pEnd < n && (normalized[pEnd] is '"' or '\''))
                {
                    pos = pEnd; // jump to quote so next iteration consumes string literal
                    continue;
                }
            }

            if (isCSharp && c == '@' && pos + 1 < n && normalized[pos + 1] == '"')
            {
                pos += 2;
                while (pos < n)
                {
                    if (normalized[pos] == '"')
                    {
                        if (pos + 1 < n && normalized[pos + 1] == '"') { pos += 2; continue; }
                        pos++;
                        break;
                    }
                    pos++;
                }
                continue;
            }

            if (!isPython && (c == '"' || c == '\'' || c == '`'))
            {
                // In MATLAB, ' after an identifier/closing bracket is transpose, not string!
                if (isMatlab && c == '\'' && pos > 0 && (IsIdentChar(normalized[pos - 1]) || normalized[pos - 1] is ')' or ']' or '}'))
                {
                    pos++;
                    continue;
                }

                char q = c;
                pos++;
                while (pos < n && normalized[pos] != q && (q == '`' || normalized[pos] != '\n'))
                {
                    if (normalized[pos] == '\\') pos += 2;
                    else pos++;
                }
                if (pos < n && normalized[pos] == q) pos++;
                continue;
            }

            // 3. Identifiers
            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                int start = pos;
                pos++;
                while (pos < n && (IsIdentChar(normalized[pos]) || normalized[pos] == '$'))
                {
                    pos++;
                }

                int len = pos - start;
                if (len == symbolName.Length &&
                    string.CompareOrdinal(normalized, start, symbolName, 0, len) == 0)
                {
                    AdvanceLineIdx(start);
                    int lineNum = curLineIdx + 1;
                    int col1 = start - lineStartOffsets[curLineIdx] + 1;
                    string linePreview = lines[curLineIdx];
                    bool isDef = LooksLikeDefinitionOnLine(linePreview, col1 - 1, symbolName);
                    occurrences.Add(new SymbolOccurrence(
                        FilePath: filePath,
                        Line: lineNum,
                        StartColumn: col1,
                        Length: len,
                        LinePreview: linePreview,
                        IsDefinition: isDef));
                }

                continue;
            }

            pos++;
        }

        return occurrences;
    }

    private static bool LooksLikeDefinitionOnLine(string lineText, int col0, string symbol)
    {
        string before = col0 > 0 ? lineText[..col0].TrimEnd() : string.Empty;
        string after = col0 + symbol.Length < lineText.Length ? lineText[(col0 + symbol.Length)..].TrimStart() : string.Empty;

        if (Regex.IsMatch(before, @"\b(class|def|func|function|fn|struct|interface|record|enum|type|var|let|const|classdef)\s*$"))
        {
            return true;
        }

        if (after.StartsWith('=') && !after.StartsWith("==", StringComparison.Ordinal) && !after.StartsWith("=>", StringComparison.Ordinal))
        {
            return !before.EndsWith('!') && !before.EndsWith('<') && !before.EndsWith('>');
        }

        return false;
    }

    // =========================================================================
    // Helper Utilities
    // =========================================================================

    private static List<string> ResolvePythonImportModulePaths(
        string activeFilePath,
        string workspaceRoot,
        string moduleName,
        int relativeLevel)
    {
        var results = new List<string>();
        string baseDir = workspaceRoot;
        if (relativeLevel > 0 && !string.IsNullOrWhiteSpace(activeFilePath) && !activeFilePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(activeFilePath));
            for (int i = 1; i < relativeLevel && !string.IsNullOrWhiteSpace(dir); i++)
            {
                dir = Path.GetDirectoryName(dir);
            }
            if (!string.IsNullOrWhiteSpace(dir)) baseDir = dir;
        }

        string relModPath = (moduleName ?? string.Empty).Replace('.', Path.DirectorySeparatorChar);
        var searchRoots = new List<string> { baseDir };
        string srcSub = Path.Combine(workspaceRoot, "src");
        if (Directory.Exists(srcSub) && !string.Equals(baseDir, srcSub, StringComparison.OrdinalIgnoreCase))
        {
            searchRoots.Add(srcSub);
        }

        if (!string.IsNullOrWhiteSpace(activeFilePath) && !activeFilePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string? activeDir = Path.GetDirectoryName(Path.GetFullPath(activeFilePath));
            if (!string.IsNullOrWhiteSpace(activeDir) && !searchRoots.Contains(activeDir, StringComparer.OrdinalIgnoreCase))
            {
                searchRoots.Insert(0, activeDir);
            }
        }

        foreach (string root in searchRoots)
        {
            if (!string.IsNullOrWhiteSpace(relModPath))
            {
                string pyFile = Path.Combine(root, relModPath + ".py");
                if (File.Exists(pyFile)) results.Add(Path.GetFullPath(pyFile));

                string initFile = Path.Combine(root, relModPath, "__init__.py");
                if (File.Exists(initFile)) results.Add(Path.GetFullPath(initFile));
            }
            else
            {
                string initFile = Path.Combine(root, "__init__.py");
                if (File.Exists(initFile)) results.Add(Path.GetFullPath(initFile));
            }
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<CodeSymbolNode> FlattenMatchingDefinitions(
        IReadOnlyList<CodeSymbolNode> nodes,
        string symbolName,
        bool includeImports)
    {
        var matches = new List<CodeSymbolNode>();
        foreach (var node in nodes)
        {
            if ((includeImports || node.Kind != CodeSymbolKind.Import) &&
                node.Kind != CodeSymbolKind.MatlabSection &&
                string.Equals(node.Name, symbolName, StringComparison.Ordinal))
            {
                matches.Add(node);
            }

            if (node.Children.Count > 0)
            {
                matches.AddRange(FlattenMatchingDefinitions(node.Children, symbolName, includeImports));
            }
        }

        return matches;
    }

    private static IReadOnlyList<CodeSymbolNode> DeduplicateCandidates(IEnumerable<CodeSymbolNode> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CodeSymbolNode>();
        foreach (var c in items)
        {
            string key = $"{c.FilePath}|{c.Line}|{c.Name}";
            if (seen.Add(key))
            {
                list.Add(c);
            }
        }

        return list;
    }

    private static string ReadBufferOrDisk(string fullPath, IReadOnlyDictionary<string, string>? unsavedOpenBuffers)
    {
        if (unsavedOpenBuffers is not null && unsavedOpenBuffers.TryGetValue(fullPath, out string? buf))
        {
            return buf;
        }

        try
        {
            return File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static List<string> EnumerateWorkspaceLanguageFiles(string workspaceRoot, string activeExtension)
    {
        var matchingExts = GetCompatibleExtensions(activeExtension);
        var results = new List<string>();
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(workspaceRoot));

        while (stack.Count > 0 && results.Count < 600)
        {
            string dir = stack.Pop();
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (!SkippedDirectories.Contains(name) && !name.StartsWith('.'))
                    {
                        stack.Push(sub);
                    }
                }

                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(file);
                    if (matchingExts.Contains(ext))
                    {
                        results.Add(Path.GetFullPath(file));
                        if (results.Count >= 600) return results;
                    }
                }
            }
            catch
            {
                // Skip inaccessible directories cleanly.
            }
        }

        return results;
    }

    private static HashSet<string> GetCompatibleExtensions(string ext)
    {
        string lower = (ext ?? string.Empty).ToLowerInvariant();
        if (lower is ".py" or ".pyw") return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".py", ".pyw" };
        if (lower is ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs")
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".js", ".jsx", ".ts", ".tsx", ".mjs" };
        }

        return new HashSet<string>(StringComparer.OrdinalIgnoreCase) { string.IsNullOrWhiteSpace(lower) ? ".txt" : lower };
    }

    private static void AddNode(List<MutableSymbolBuilder> roots, MutableSymbolBuilder? parent, MutableSymbolBuilder child)
    {
        if (parent is not null) parent.Children.Add(child);
        else roots.Add(child);
    }

    private static void UpdateBraceStack(string codeOnly, int lineNum, ref int braceDepth, List<MutableSymbolBuilder> scopeStack)
    {
        foreach (char ch in codeOnly)
        {
            if (ch == '{')
            {
                braceDepth++;
            }
            else if (ch == '}')
            {
                braceDepth = Math.Max(0, braceDepth - 1);
                while (scopeStack.Count > 0 && braceDepth <= scopeStack[^1].ScopeDepth)
                {
                    scopeStack[^1].EndLine = lineNum;
                    scopeStack.RemoveAt(scopeStack.Count - 1);
                }
            }
        }
    }

    private static string StripCStyleLineCommentsAndStrings(string line, ref bool inBlockComment)
    {
        var sb = new StringBuilder(line.Length);
        int i = 0;
        while (i < line.Length)
        {
            if (inBlockComment)
            {
                int close = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (close < 0) return sb.ToString();
                inBlockComment = false;
                i = close + 2;
                continue;
            }

            char c = line[i];
            if (c == '/' && i + 1 < line.Length)
            {
                if (line[i + 1] == '/') break;
                if (line[i + 1] == '*')
                {
                    inBlockComment = true;
                    i += 2;
                    continue;
                }
            }

            if (c is '"' or '\'' or '`')
            {
                char q = c;
                sb.Append(' ');
                i++;
                while (i < line.Length && line[i] != q)
                {
                    if (line[i] == '\\') i += 2;
                    else i++;
                }
                if (i < line.Length) i++;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static string StripInlineComment(string text, char commentChar)
    {
        bool inDouble = false;
        bool inSingle = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\') { i++; continue; }
            if (c == '"' && !inSingle) inDouble = !inDouble;
            else if (c == '\'' && !inDouble) inSingle = !inSingle;
            else if (c == commentChar && !inDouble && !inSingle) return text[..i];
        }

        return text;
    }

    private static string TruncateDetail(string text, int maxLen = 30) =>
        text.Length <= maxLen ? text : text[..(maxLen - 3)] + "...";

    private static int ComputeIndentColumns(string line)
    {
        int cols = 0;
        foreach (char c in line)
        {
            if (c == ' ') cols++;
            else if (c == '\t') cols += 4;
            else break;
        }
        return cols;
    }

    private static int CountOccurrences(string text, string sub)
    {
        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(sub, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += sub.Length;
        }
        return count;
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsPythonExtension(string? ext) =>
        string.Equals(ext, ".py", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".pyw", StringComparison.OrdinalIgnoreCase);

    private static bool IsJsOrTs(string? ext) =>
        ext is not null &&
        (ext.Equals(".js", StringComparison.OrdinalIgnoreCase) ||
         ext.Equals(".jsx", StringComparison.OrdinalIgnoreCase) ||
         ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) ||
         ext.Equals(".tsx", StringComparison.OrdinalIgnoreCase) ||
         ext.Equals(".mjs", StringComparison.OrdinalIgnoreCase));

    private static string ResolveExtension(string? filePath, string? languageExtensionOverride)
    {
        if (!string.IsNullOrWhiteSpace(languageExtensionOverride))
        {
            return languageExtensionOverride.StartsWith('.')
                ? languageExtensionOverride.ToLowerInvariant()
                : "." + languageExtensionOverride.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(filePath);
            if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();
        }

        return ".py";
    }
}
