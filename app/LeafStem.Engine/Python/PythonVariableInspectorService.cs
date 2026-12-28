// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Processes;

namespace LeafStem.Engine.Python;

public sealed record PythonVariableTablePreview(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    int TotalRows,
    int TotalColumns,
    bool IsTruncated);

public sealed record PythonVariableEntry(
    string Name,
    string TypeName,
    string Category,
    string ShapeOrLength,
    string Dtype,
    string SummaryValue,
    PythonVariableTablePreview? TablePreview);

public sealed record PythonVariableSnapshot(
    DateTimeOffset CapturedAt,
    string ScriptPath,
    IReadOnlyList<PythonVariableEntry> Variables,
    string? ErrorNote = null);

/// <summary>
/// Offline Python post-execution Variable Explorer service (PyCharm SciView style).
/// Wraps user script execution with standard-library <c>runpy.run_path</c> inside an isolated
/// temporary wrapper script and extracts top-level user variables (scalars, dicts, lists,
/// <c>numpy.ndarray</c>, <c>pandas.DataFrame</c> up to 100 rows x 30 cols) as UTF-8 JSON.
/// Never modifies original user source files and requires zero external packages.
/// </summary>
public sealed class PythonVariableInspectorService
{
    public const int MaxPreviewRows = 100;
    public const int MaxPreviewCols = 30;

    /// <summary>
    /// Creates an isolated Python wrapper script and target JSON output path under <c>(stem)\temp_run\</c>.
    /// </summary>
    public (string WrapperScriptPath, string OutputJsonPath) CreateInspectionWrapper(
        string targetScriptPath,
        string? workingDirectory,
        string tempRunDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetScriptPath))
        {
            throw new ArgumentException("Target script path is required.", nameof(targetScriptPath));
        }

        string runDir = StemFiles.Given(tempRunDirectory, nameof(tempRunDirectory));

        string token = $"{DateTime.Now:HHmmss}_{Guid.NewGuid():N}"[..15];
        string wrapperPath = Path.Combine(runDir, $"leaf_varprobe_{token}.py");
        string outputJsonPath = Path.Combine(runDir, $"leaf_vars_{token}.json");

        string escapedTarget = EscapePyString(Path.GetFullPath(targetScriptPath));
        string escapedOut = EscapePyString(Path.GetFullPath(outputJsonPath));
        string escapedWorkDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? string.Empty
            : EscapePyString(Path.GetFullPath(workingDirectory));

        string wrapperCode = BuildWrapperPythonSource(escapedTarget, escapedOut, escapedWorkDir);
        StemFiles.Write(runDir, wrapperPath, wrapperCode);

        return (wrapperPath, outputJsonPath);
    }

    public string BuildWrappedRunCommand(string pythonExecutablePath, string wrapperScriptPath)
    {
        string pyExe = string.IsNullOrWhiteSpace(pythonExecutablePath) ? "python" : pythonExecutablePath;
        return $"& \"{pyExe}\" -u \"{wrapperScriptPath}\"";
    }

    public PythonVariableSnapshot ReadSnapshot(string outputJsonPath, string originalScriptPath)
    {
        if (string.IsNullOrWhiteSpace(outputJsonPath) || !File.Exists(outputJsonPath))
        {
            return new PythonVariableSnapshot(
                DateTimeOffset.Now,
                originalScriptPath,
                Array.Empty<PythonVariableEntry>(),
                "未產生變數探針快照（腳本可能提前終止或尚未完成）。");
        }

        try
        {
            string json = File.ReadAllText(outputJsonPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var list = new List<PythonVariableEntry>();
            if (root.TryGetProperty("variables", out var varsEl) && varsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in varsEl.EnumerateArray())
                {
                    string name = GetString(item, "name");
                    string typeName = GetString(item, "type");
                    string category = GetString(item, "category", "Object");
                    string shapeOrLen = GetString(item, "shape");
                    string dtype = GetString(item, "dtype");
                    string summary = GetString(item, "summary");

                    PythonVariableTablePreview? table = null;
                    if (item.TryGetProperty("table", out var tableEl) && tableEl.ValueKind == JsonValueKind.Object)
                    {
                        var cols = new List<string>();
                        if (tableEl.TryGetProperty("columns", out var colsEl) && colsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var c in colsEl.EnumerateArray())
                            {
                                cols.Add(c.GetString() ?? string.Empty);
                            }
                        }

                        var rows = new List<IReadOnlyList<string>>();
                        if (tableEl.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var r in rowsEl.EnumerateArray())
                            {
                                if (r.ValueKind != JsonValueKind.Array) continue;
                                var rowCells = new List<string>();
                                foreach (var cell in r.EnumerateArray())
                                {
                                    rowCells.Add(cell.GetString() ?? string.Empty);
                                }
                                rows.Add(rowCells);
                            }
                        }

                        int totalRows = tableEl.TryGetProperty("totalRows", out var tr) && tr.TryGetInt32(out int trv) ? trv : rows.Count;
                        int totalCols = tableEl.TryGetProperty("totalCols", out var tc) && tc.TryGetInt32(out int tcv) ? tcv : cols.Count;
                        bool truncated = tableEl.TryGetProperty("truncated", out var trunc) && trunc.ValueKind == JsonValueKind.True;

                        table = new PythonVariableTablePreview(cols, rows, totalRows, totalCols, truncated);
                    }

                    list.Add(new PythonVariableEntry(name, typeName, category, shapeOrLen, dtype, summary, table));
                }
            }

            string? errorNote = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                ? errEl.GetString()
                : null;

            return new PythonVariableSnapshot(DateTimeOffset.Now, originalScriptPath, list, errorNote);
        }
        catch (Exception ex)
        {
            return new PythonVariableSnapshot(
                DateTimeOffset.Now,
                originalScriptPath,
                Array.Empty<PythonVariableEntry>(),
                $"解析變數探針 JSON 失敗：{ex.Message}");
        }
    }

    public async Task<(int ExitCode, string StdOut, string StdErr, PythonVariableSnapshot Snapshot)> RunAndInspectAsync(
        string pythonExecutablePath,
        string targetScriptPath,
        string? workingDirectory,
        string tempRunDirectory,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var (wrapperPath, outputJsonPath) = CreateInspectionWrapper(targetScriptPath, workingDirectory, tempRunDirectory);
        string workDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Path.GetDirectoryName(Path.GetFullPath(targetScriptPath)) ?? Environment.CurrentDirectory;

        var psi = new ProcessStartInfo
        {
            FileName = string.IsNullOrWhiteSpace(pythonExecutablePath) ? "python" : pythonExecutablePath,
            WorkingDirectory = workDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(wrapperPath);
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));

        try
        {
            using var held = StemProcess.Start(psi, workDir, chosenRoot: ChosenRoot(pythonExecutablePath));
            var proc = held.Process;

            Task<string> outTask = held.ReadToEnd(held.StandardOutput!, cts.Token);
            Task<string> errTask = held.ReadToEnd(held.StandardError!, cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            string stdOut = await outTask.ConfigureAwait(false);
            string stdErr = await errTask.ConfigureAwait(false);
            var snapshot = ReadSnapshot(outputJsonPath, targetScriptPath);

            return (proc.ExitCode, stdOut, stdErr, snapshot);
        }
        catch (StemProcessException e)
        {
            return (-1, string.Empty, e.Message, new PythonVariableSnapshot(DateTimeOffset.Now, targetScriptPath, Array.Empty<PythonVariableEntry>(), "無法啟動 Python 程序。"));
        }
        finally
        {
            TryDeleteQuietly(wrapperPath);
            TryDeleteQuietly(outputJsonPath);
        }
    }

    private static string BuildWrapperPythonSource(string targetScript, string outputJson, string workDir)
    {
        return $$"""
# Leaf Stem v4.21 Isolated Variable Inspector Wrapper (100% offline stdlib)
import json
import os
import runpy
import sys
import types

_LEAF_TARGET = r'''{{targetScript}}'''
_LEAF_OUT = r'''{{outputJson}}'''
_LEAF_WORKDIR = r'''{{workDir}}'''
_LEAF_MAX_ROWS = {{MaxPreviewRows}}
_LEAF_MAX_COLS = {{MaxPreviewCols}}

def _leaf_safe_str(v, limit=120):
    try:
        s = repr(v) if isinstance(v, (str, bytes)) else str(v)
    except Exception:
        s = f"<{type(v).__name__}>"
    s = s.replace("\r\n", " ").replace("\n", " ")
    return s if len(s) <= limit else s[:limit - 1] + "…"

def _leaf_inspect_var(name, val):
    tname = type(val).__name__
    mod = getattr(type(val), "__module__", "")
    category = "Object"
    shape_str = ""
    dtype_str = tname
    summary = _leaf_safe_str(val, 140)
    table = None

    # 1. pandas DataFrame (duck-typed, zero import overhead if not used)
    if tname == "DataFrame" and hasattr(val, "iloc") and hasattr(val, "columns") and hasattr(val, "shape"):
        category = "DataFrame"
        r_total, c_total = int(val.shape[0]), int(val.shape[1])
        shape_str = f"{r_total} × {c_total}"
        dtype_str = "DataFrame"
        r_lim = min(r_total, _LEAF_MAX_ROWS)
        c_lim = min(c_total, _LEAF_MAX_COLS)
        sub = val.iloc[:r_lim, :c_lim]
        cols = ["Index"] + [str(c) for c in sub.columns.tolist()]
        rows = []
        idx_list = sub.index.tolist()
        for i in range(r_lim):
            row_vals = [str(idx_list[i])]
            for j in range(c_lim):
                row_vals.append(_leaf_safe_str(sub.iloc[i, j], 80))
            rows.append(row_vals)
        summary = f"DataFrame({r_total} rows × {c_total} cols)"
        table = {
            "columns": cols,
            "rows": rows,
            "totalRows": r_total,
            "totalCols": c_total,
            "truncated": (r_total > r_lim) or (c_total > c_lim)
        }
    # 2. numpy ndarray (1D / 2D / ND)
    elif tname == "ndarray" and hasattr(val, "shape") and hasattr(val, "dtype") and hasattr(val, "tolist"):
        category = "Array"
        shp = tuple(int(x) for x in val.shape)
        shape_str = str(shp)
        dtype_str = str(val.dtype)
        summary = f"ndarray{shape_str} dtype={dtype_str}"
        if len(shp) == 1:
            r_total = shp[0]
            r_lim = min(r_total, _LEAF_MAX_ROWS)
            sliced = val[:r_lim].tolist()
            rows = [[str(i), _leaf_safe_str(sliced[i], 80)] for i in range(r_lim)]
            table = {
                "columns": ["Index", "Value"],
                "rows": rows,
                "totalRows": r_total,
                "totalCols": 1,
                "truncated": r_total > r_lim
            }
        elif len(shp) == 2:
            r_total, c_total = shp[0], shp[1]
            r_lim = min(r_total, _LEAF_MAX_ROWS)
            c_lim = min(c_total, _LEAF_MAX_COLS)
            sliced = val[:r_lim, :c_lim].tolist()
            cols = ["Row"] + [f"[{j}]" for j in range(c_lim)]
            rows = []
            for i in range(r_lim):
                rows.append([str(i)] + [_leaf_safe_str(sliced[i][j], 80) for j in range(c_lim)])
            table = {
                "columns": cols,
                "rows": rows,
                "totalRows": r_total,
                "totalCols": c_total,
                "truncated": (r_total > r_lim) or (c_total > c_lim)
            }
    # 3. dict
    elif isinstance(val, dict):
        category = "Dict"
        total = len(val)
        shape_str = f"len={total}"
        dtype_str = "dict"
        lim = min(total, _LEAF_MAX_ROWS)
        rows = []
        for idx, (k, v) in enumerate(val.items()):
            if idx >= lim:
                break
            rows.append([_leaf_safe_str(k, 60), type(v).__name__, _leaf_safe_str(v, 100)])
        table = {
            "columns": ["Key", "Type", "Value"],
            "rows": rows,
            "totalRows": total,
            "totalCols": 3,
            "truncated": total > lim
        }
    # 4. list / tuple / set
    elif isinstance(val, (list, tuple, set)):
        category = "List"
        seq = list(val)
        total = len(seq)
        shape_str = f"len={total}"
        dtype_str = tname
        lim = min(total, _LEAF_MAX_ROWS)
        rows = [[str(i), type(seq[i]).__name__, _leaf_safe_str(seq[i], 100)] for i in range(lim)]
        table = {
            "columns": ["Index", "Type", "Value"],
            "rows": rows,
            "totalRows": total,
            "totalCols": 3,
            "truncated": total > lim
        }
    # 5. Scalar primitives
    elif isinstance(val, (int, float, bool, str, bytes, complex)) or val is None:
        category = "Scalar"
        shape_str = f"len={len(val)}" if isinstance(val, (str, bytes)) else "-"
        dtype_str = tname

    entry = {
        "name": name,
        "type": tname,
        "category": category,
        "shape": shape_str or "-",
        "dtype": dtype_str,
        "summary": summary
    }
    if table is not None:
        entry["table"] = table
    return entry

def _leaf_main():
    target_dir = os.path.dirname(os.path.abspath(_LEAF_TARGET))
    if target_dir and target_dir not in sys.path:
        sys.path.insert(0, target_dir)
    if _LEAF_WORKDIR and os.path.isdir(_LEAF_WORKDIR):
        os.chdir(_LEAF_WORKDIR)

    ns = None
    run_error = None
    try:
        ns = runpy.run_path(_LEAF_TARGET, run_name="__main__")
    except SystemExit:
        raise
    except Exception as exc:
        run_error = f"{type(exc).__name__}: {exc}"
        raise
    finally:
        variables = []
        if isinstance(ns, dict):
            for k, v in ns.items():
                if not isinstance(k, str) or k.startswith("_"):
                    continue
                if isinstance(v, types.ModuleType):
                    continue
                if isinstance(v, type) or callable(v):
                    # Skip imported classes/functions to keep Variable Explorer focused on data
                    if not hasattr(v, "shape"):
                        continue
                try:
                    variables.append(_leaf_inspect_var(k, v))
                except Exception:
                    pass
        variables.sort(key=lambda item: item["name"].lower())
        payload = {"variables": variables}
        if run_error:
            payload["error"] = run_error
        try:
            with open(_LEAF_OUT, "w", encoding="utf-8") as fh:
                json.dump(payload, fh, ensure_ascii=False)
        except Exception:
            pass

if __name__ == "__main__":
    _leaf_main()
""";
    }

    private static string GetString(JsonElement el, string prop, string fallback = "")
    {
        return el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;
    }

    /// <summary>The caller names the interpreter the person chose: its folder (…\Scripts for a virtual environment).</summary>
    private static string? ChosenRoot(string? python) =>
        !string.IsNullOrWhiteSpace(python) && Path.IsPathFullyQualified(python) ? Path.GetDirectoryName(python) : null;

    private static string EscapePyString(string path)
    {
        return path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore temp cleanup failure
        }
    }
}
