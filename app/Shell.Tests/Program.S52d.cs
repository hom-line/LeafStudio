using DuplexScanPDF.Dsp.Handwriting;
using System.Diagnostics;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    // S5.2d (D1): test_gui_stall_v0916.MainThreadNeverWaits.test_bank_available_without_wait_returns_while_a_build_holds_the_lock.
    // Same limit (0.2 s) and answers; plus a real bank build in the background. Written by Claude.
    private static void T283BankCheckNeverWaits()
    {
        string path = AuthorBank.BankPath() ?? throw new InvalidOperationException("author bank missing");
        string missingPath = Path.Combine(NewDir("t283-missing"), "no_such_bank.json");

        // 1. Another thread holds the build lock (as the warm-up inside Shared() does), no bank built yet.
        AuthorBank.ClearShared();
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var builder = new Thread(() =>
        {
            lock (AuthorBank.SharedLockForTests) { held.Set(); release.Wait(10_000); }
        }) { IsBackground = true };
        builder.Start();
        try
        {
            True(held.Wait(5_000), "builder holds the bank lock");
            var watch = Stopwatch.StartNew();
            bool ok = AuthorBank.AvailableNoWait();
            bool missing = AuthorBank.AvailableNoWait(missingPath);
            watch.Stop();
            True(watch.Elapsed.TotalSeconds < 0.2, $"waited {watch.Elapsed.TotalSeconds:0.000} s for the bank build");
            Eq(File.Exists(path), ok, "bank file present");
            True(!missing, "missing bank file");
        }
        finally
        {
            release.Set();
            True(builder.Join(10_000), "builder released the lock");
        }

        // 2. A real build (with synthesis) in the background: every check during it returns at once.
        AuthorBank.ForgetAll();
        var build = Task.Run(() => AuthorBank.Shared());
        double longest = 0;
        int during = 0;
        while (!build.IsCompleted)
        {
            var one = Stopwatch.StartNew();
            bool available = AuthorBank.AvailableNoWait();
            one.Stop();
            if (build.IsCompleted) break;
            True(available, "bank file present during the build");
            longest = Math.Max(longest, one.Elapsed.TotalSeconds);
            during++;
            Thread.Sleep(5);
        }
        True(build.Result is not null, "real bank built");
        True(during > 0, "checked while the bank was being built");
        True(longest < 0.2, $"longest check during the build {longest:0.000} s");
        True(AuthorBank.AvailableNoWait(), "built bank reported available");
        Console.WriteLine($"  note: T283 {during} checks during the build, longest {longest * 1000:0.0} ms");
    }
}
