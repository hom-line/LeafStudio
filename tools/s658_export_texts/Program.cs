// S6.58: reads the built ShellText and NotesText tables (S6.59: and UiPhrases) by reflection (they are internal) and writes
// {"shell": {key: {"en", "zh"}}, "notes": {...}} for tools\s658_zh_cn.py and the translators.
using System.Reflection;
using System.Text.Json;
using System.Text.Encodings.Web;
// args: bin folder, output json
var bin = args[0];
var core = Assembly.LoadFrom(Path.Combine(bin, "DuplexScanPDF.Dsp.Core.dll"));
var notes = Assembly.LoadFrom(Path.Combine(bin, "DuplexScanPDF.Notes.UI.dll"));
IReadOnlyDictionary<string,string> F(Type t, string name) => (IReadOnlyDictionary<string,string>)t.GetField(name, BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)!.GetValue(null)!;
var st = core.GetType("DuplexScanPDF.Dsp.ShellText")!;
var nt = notes.GetTypes().First(t => t.Name == "NotesText");
object Sec(IReadOnlyDictionary<string,string> zh, IReadOnlyDictionary<string,string> en) =>
    en.Keys.Union(zh.Keys).OrderBy(k => k, StringComparer.Ordinal).ToDictionary(k => k, k => new { en = en.GetValueOrDefault(k), zh = zh.GetValueOrDefault(k) });
// the mode names and details (ModeCatalog) are interface texts too, keyed "mode.<id>.title" and so on
var modes = (IEnumerable<(string Key, string Zh, string En)>)core.GetType("DuplexScanPDF.Dsp.ModeCatalog")!.GetMethod("Texts")!.Invoke(null, null)!;
var shellZh = F(st, "ZhTable").Concat(modes.Select(m => KeyValuePair.Create(m.Key, m.Zh))).ToDictionary();
var shellEn = F(st, "EnTable").Concat(modes.Select(m => KeyValuePair.Create(m.Key, m.En))).ToDictionary();
// S6.59 (M3 A): the small tables' texts, keyed by their English (DuplexScanPDF.Shell.UI.UiPhrases)
var ui = Assembly.LoadFrom(Path.Combine(bin, "DuplexScanPDF.Shell.UI.dll"));
var pairs = (IReadOnlyList<(string Zh, string En)>)ui.GetType("DuplexScanPDF.Shell.UI.UiPhrases")!.GetMethod("All")!.Invoke(null, null)!;
var phrases = pairs.OrderBy(p => p.En, StringComparer.Ordinal).ToDictionary(p => p.En, p => new { en = (string?)p.En, zh = (string?)p.Zh });
var o = new { shell = Sec(shellZh, shellEn), notes = Sec(F(nt, "ZhTable"), F(nt, "EnTable")), phrases };
File.WriteAllText(args[1], JsonSerializer.Serialize(o, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
Console.WriteLine("ok");
