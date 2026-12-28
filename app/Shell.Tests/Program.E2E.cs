// S5.1t (T3 A, user 2026-11-28): the suite's e2e flow A and capability check go through Leaf's own C# hand-off
// (NotesBridge.StartImport / PollResult / ReadCapabilities), the code the 元件 card uses, instead of the Tk program's
// notes_handoff. The checks are the same: the result test_notes writes says SUCCESS; the capability level is
// CAPABILITIES_DECLARED. Test entries only (tools/run_suite.py): nothing here is in DuplexScanPDF.exe.
//   --e2e-flow-a <test_notes.exe> <pdf> <data folder>   prints E2E_JSON {"status", "code", "mode"}
//   --e2e-capabilities <test_notes.exe>                 prints the capability level
using System.Diagnostics;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static int E2eCapabilities(string exe)
    {
        Console.WriteLine(NotesBridge.ReadCapabilities(exe).Level);
        return 0;
    }

    private static int E2eFlowA(string exe, string pdf, string data)
    {
        Directory.CreateDirectory(data);
        var bridge = new NotesBridge(data);
        bridge.SaveConfig(exe: exe);
        var host = RealEngine();
        var started = new List<Process>();
        var reply = new JsonObject();
        try
        {
            var import = bridge.StartImport(pdf, ShellViewModel.Version, path =>
            {
                var engine = host.Get() ?? throw new NotesHandoffException("ENGINE_UNAVAILABLE", host.Problem ?? "");
                var facts = engine.Inspect(path);
                return new HandoffPdf(facts.NeedsPassword, facts.Pages, facts.PageSizes.Select(p => (p.Width, p.Height)).ToArray());
            }, (program, arguments) =>
            {
                var start = new ProcessStartInfo(program) { UseShellExecute = false };
                foreach (string a in arguments) start.ArgumentList.Add(a);
                started.Add(Process.Start(start)!);
            }, DateTimeOffset.Now, "");
            reply["mode"] = import.Mode;
            if (import.Mode == "bridge")
            {
                var clock = Stopwatch.StartNew();
                var result = NotesBridge.PollResult(import, TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), () => clock.Elapsed,
                    Thread.Sleep, () => DateTimeOffset.Now);
                reply["status"] = result?["status"]?.DeepClone();
                reply["code"] = result?["code"]?.DeepClone();
            }
            else reply["code"] = import.Code;
        }
        catch (NotesHandoffException ex) { reply["code"] = ex.Code; }
        finally
        {
            foreach (var p in started)
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            host.Dispose();
        }
        Console.WriteLine("E2E_JSON " + reply.ToJsonString());
        return 0;
    }
}
