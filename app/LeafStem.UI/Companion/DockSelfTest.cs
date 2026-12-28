using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using LeafStem.Engine.Companion;

namespace LeafStem.UI.Companion;

/// <summary>S6.82 (K2, K8 A): the window dock's steps with two real windows (Leaf Studio.exe --dock-selftest makes them). "Leaf" docks
/// beside "the other program": the other gets narrower, Leaf beside it, full height; the other is made narrower by hand and Leaf
/// follows; undocked, Leaf goes back where it was and the other (changed by hand) stays as it was made; docked and undocked again
/// without a change, both go back; maximizing the other ends the dock; closing it ends the dock. done gets ok, error, steps and the
/// longest gap of the window's thread. Automated only: AUTOMATED_PASS_ONLY at most.</summary>
[SupportedOSPlatform("windows")]
public static class DockSelfTest
{
    public static void Start(Window other, Window leaf, double seconds, Action<JsonObject> done)
    {
        var started = Stopwatch.StartNew();
        var steps = new JsonArray();
        string error = "";
        double maxGap = 0, last = -1;
        bool ok = true;
        void Step(string name, bool pass, string said)
        {
            steps.Add(new JsonObject { ["step"] = name, ["pass"] = pass, ["said"] = said });
            ok &= pass;
        }
        void Finish() => done(new JsonObject { ["ok"] = ok, ["error"] = error, ["steps"] = steps, ["max_ui_gap_s"] = Math.Round(maxGap, 3) });
                    var dock = new WindowDock(TimeSpan.FromMilliseconds(100));
                    var ended = new List<DockEnd>();
                    dock.Ended += e => { lock (ended) ended.Add(e); };
                    nint o = 0, l = 0;
                    DockRect leafWas = default, otherWas = default, work = default;
                    int stage = 0;
                    double at = 0;
                    var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
                    {
                        double now = started.Elapsed.TotalSeconds;
                        if (last >= 0) maxGap = Math.Max(maxGap, now - last);
                        last = now;
                        bool Wait(double s) => now - at >= s;
                        void Next() { stage++; at = now; }
                        try
                        {
                            switch (stage)
                            {
                                case 0 when Wait(1):
                                    o = other.TryGetPlatformHandle()?.Handle ?? 0;
                                    l = leaf.TryGetPlatformHandle()?.Handle ?? 0;
                                    WindowDock.Visible(o, out otherWas);
                                    WindowDock.Visible(l, out leafWas);
                                    work = WindowDock.WorkArea(o);
                                    Step("windows", o != 0 && l != 0 && otherWas.IsValid && leafWas.IsValid, $"other {otherWas}, leaf {leafWas}, work {work}");
                                    Step("dock", dock.Dock(o, "the other program", l), "docked");
                                    Next();
                                    break;
                                case 1 when Wait(0.6):
                                {
                                    WindowDock.Visible(o, out var a);
                                    WindowDock.Visible(l, out var b);
                                    bool beside = Math.Abs(a.Right - b.Left) <= 16 && Math.Abs(b.Right - work.Right) <= 16 && Math.Abs(a.Left - work.Left) <= 16;
                                    bool tall = Math.Abs(a.Height - work.Height) <= 16 && Math.Abs(b.Height - work.Height) <= 16;
                                    double share = b.Width / (double)work.Width;
                                    Step("side by side", beside && tall && share is >= 0.2 and <= 0.49, $"other {a}, leaf {b}, Leaf's share {share:0.00}");
                                    // the person makes the other narrower: Leaf follows
                                    SetWindowPos(o, 0, a.Left, a.Top + 40, a.Width - 300, a.Height - 120, 0x0004 | 0x0010);
                                    Next();
                                    break;
                                }
                                case 2 when Wait(0.8):
                                {
                                    WindowDock.Visible(o, out var a);
                                    WindowDock.Visible(l, out var b);
                                    Step("follows", Math.Abs(a.Right - b.Left) <= 16 && Math.Abs(a.Top - b.Top) <= 16, $"other {a}, leaf {b}");
                                    dock.Undock();
                                    Next();
                                    break;
                                }
                                case 3 when Wait(0.6):
                                {
                                    WindowDock.Visible(l, out var b);
                                    WindowDock.Visible(o, out var a);
                                    Step("undocked: Leaf back, the other as the person made it", Near(b, leafWas) && !Near(a, otherWas) && a.Width < work.Width - 300, $"leaf {b} (was {leafWas}), other {a}");
                                    // put the other back where it was, dock and undock with no change: both go back
                                    SetWindowPos(o, 0, otherWas.Left, otherWas.Top, otherWas.Width, otherWas.Height, 0x0004 | 0x0010);
                                    Next();
                                    break;
                                }
                                case 4 when Wait(0.4):
                                    WindowDock.Visible(o, out otherWas);
                                    Step("dock again", dock.Dock(o, "the other program", l), "docked");
                                    Next();
                                    break;
                                case 5 when Wait(0.6):
                                    dock.Undock();
                                    Next();
                                    break;
                                case 6 when Wait(0.6):
                                {
                                    WindowDock.Visible(l, out var b);
                                    WindowDock.Visible(o, out var a);
                                    Step("undocked with no change: both back", Near(b, leafWas) && Near(a, otherWas), $"leaf {b} (was {leafWas}), other {a} (was {otherWas})");
                                    lock (ended) ended.Clear();
                                    Step("dock for maximizing", dock.Dock(o, "the other program", l), "docked");
                                    Next();
                                    break;
                                }
                                case 7 when Wait(0.5):
                                    ShowWindow(o, 3);          // the person maximizes the other
                                    Next();
                                    break;
                                case 8 when Wait(0.8):
                                {
                                    WindowDock.Visible(l, out var b);
                                    bool gone;
                                    lock (ended) gone = ended.Contains(DockEnd.TargetMaximized);
                                    Step("maximized: the dock ends, Leaf goes back", gone && !dock.Docked && Near(b, leafWas), $"ended {string.Join(",", ended)}, leaf {b}");
                                    ShowWindow(o, 9);
                                    Next();
                                    break;
                                }
                                case 9 when Wait(0.5):
                                    lock (ended) ended.Clear();
                                    Step("dock for closing", dock.Dock(o, "the other program", l), "docked");
                                    Next();
                                    break;
                                case 10 when Wait(0.5):
                                    other.Close();
                                    Next();
                                    break;
                                case 11 when Wait(0.8):
                                {
                                    WindowDock.Visible(l, out var b);
                                    bool gone;
                                    lock (ended) gone = ended.Contains(DockEnd.TargetClosed);
                                    Step("closed: the dock ends, Leaf goes back", gone && !dock.Docked && Near(b, leafWas), $"ended {string.Join(",", ended)}, leaf {b}");
                                    Next();
                                    break;
                                }
                                case 12:
                                    stage = 99;
                                    dock.Dispose();
        Finish();
                                    leaf.Close();
                                    break;
                            }
                            if (now > seconds && stage != 99)
                            {
                                error = "timed out at stage " + stage;
                                ok = false;
                                stage = 99;
                                dock.Dispose();
        Finish();
                                leaf.Close();
                                other.Close();
                            }
                        }
                        catch (Exception e)
                        {
                            error = e.GetType().Name + ": " + e.Message;
                            ok = false;
                            stage = 99;
                            dock.Dispose();
        Finish();
                            leaf.Close();
                            other.Close();
                        }
                    });
                    timer.Start();
    }

    private static bool Near(DockRect a, DockRect b) => Math.Abs(a.Left - b.Left) <= 8 && Math.Abs(a.Top - b.Top) <= 8 && Math.Abs(a.Width - b.Width) <= 8 && Math.Abs(a.Height - b.Height) <= 8;

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
}
