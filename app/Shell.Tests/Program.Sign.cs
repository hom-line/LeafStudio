using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.3c2 T49-T53 (S4_3C_WM_SIGN_SPEC 6.2): ③'s signing, signature list and trusted roots panels and ①'s
/// "簽署這個檔…". They run on <see cref="SignStandIn"/>: the real engine reads and renders the synthetic sample PDFs,
/// and a stand-in answers cert-list / sign-apply / sig-inspect / trust-inspect, so no certificate (not even the engine's
/// test-only ones) and no certificate store is used here; the real signing is app/Collection.Tests X7-X11.
/// Written by Claude before the panels; the implementing branch does not change these.</summary>
internal static partial class Program
{
    /// <summary>The stand-in's password: made up for these tests, not a secret of any certificate.</summary>
    private const string StandInPassword = "shell-test-43c2";

    /// <summary>The real engine for everything except the four S4.3c2 commands, which it answers itself: a PFX "opens"
    /// with <see cref="StandInPassword"/> only, the store holds two certificates, sign-apply copies the PDF and appends a
    /// marker (an incremental revision), sig-inspect finds that marker, trust-inspect describes each root by its hash.
    /// It records what it was sent (the password seen, each Sign without its password) and can be slowed down.</summary>
    private sealed class SignStandIn(DspEngineWorker real) : IPdfWmEngine, IDisposable
    {
        public const string Marker = "\n% DuplexScanPDF shell test: stand-in signature\n";
        public static readonly string SignerSha = new('A', 64);
        public const string SignerName = "Stand-in Signer (SHELL TEST)", RootName = "Stand-in Root (SHELL TEST)";
        public readonly List<string?> PasswordsSeen = [];
        public readonly List<JsonObject> Signs = [];
        public readonly List<bool> PictureSent = [];
        public TimeSpan Delay = TimeSpan.Zero;

        public PdfFacts Inspect(string pdfPath) => real.Inspect(pdfPath);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => real.Render(pdfPath, page, width, height);
        public PdfBuildResult Build(IReadOnlyList<PdfBuildImage> pages, string output) => real.Build(pages, output);
        public PdfBuildResult BuildPlan(PdfPlan plan, string output) => real.BuildPlan(plan, output);
        public string PageText(string pdfPath, int page) => real.PageText(pdfPath, page);
        public PdfPageObjects PageObjects(string pdfPath, int page) => real.PageObjects(pdfPath, page);
        public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100) => real.AnnotationPage(pdfPath, page, offset, limit);
        public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100) => real.PageObjectBatch(pdfPath, page, offset, limit);
        public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages) => real.FormFields(pdfPath, pages);
        public JsonObject ReviewInspect(string pdfPath, JsonObject job) => real.ReviewInspect(pdfPath, job);
        public void Dispose() => real.Dispose();

        private static JsonObject Signer() => new()
        {
            ["subject"] = "CN=" + SignerName, ["commonName"] = SignerName, ["issuer"] = "CN=" + RootName,
            ["notBefore"] = "2026-01-01T00:00:00Z", ["notAfter"] = "2036-01-01T00:00:00Z", ["thumbprint"] = new string('3', 40), ["sha256"] = SignerSha,
        };

        public JsonArray CertList(JsonObject sign)
        {
            lock (this)
            {
                if ((string?)sign["Source"] == "store")
                    return new JsonArray(
                        new JsonObject { ["subject"] = "CN=Store One (SHELL TEST)", ["commonName"] = "Store One (SHELL TEST)", ["issuer"] = "CN=" + RootName,
                            ["notAfter"] = "2036-01-01T00:00:00Z", ["thumbprint"] = new string('1', 40), ["sha256"] = new string('B', 64), ["hasPrivateKey"] = true, ["problems"] = new JsonArray() },
                        new JsonObject { ["subject"] = "CN=Store Two (SHELL TEST)", ["commonName"] = "Store Two (SHELL TEST)", ["issuer"] = "CN=" + RootName,
                            ["notAfter"] = "2036-01-01T00:00:00Z", ["thumbprint"] = new string('2', 40), ["sha256"] = new string('C', 64), ["hasPrivateKey"] = true, ["problems"] = new JsonArray() });
                PasswordsSeen.Add((string?)sign["Password"]);
                if ((string?)sign["Password"] != StandInPassword) throw new EngineException("SIGN_PFX_OPEN_FAILED");
                var row = Signer();
                row["hasPrivateKey"] = true;
                row["keyAlgorithm"] = "RSA";
                row["problems"] = new JsonArray();
                return new JsonArray(row);
            }
        }

        public JsonObject WmApply(string command, string original, string output, JsonObject payload,
            IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default)
        {
            if (command != "sign-apply") return real.WmApply(command, original, output, payload, pictures, cancel);
            var sign = payload["Sign"]!.AsObject();
            lock (this)
            {
                var copy = (JsonObject)sign.DeepClone();
                copy.Remove("Password");
                copy.Remove("PfxBase64");
                Signs.Add(copy);
                PictureSent.Add(pictures?.ContainsKey("sig-look") == true);
                if ((string?)sign["Source"] == "pfx") PasswordsSeen.Add((string?)sign["Password"]);
            }
            if ((string?)sign["Source"] == "pfx" && (string?)sign["Password"] != StandInPassword) throw new EngineException("SIGN_PFX_OPEN_FAILED");
            var until = Stopwatch.StartNew();
            while (until.Elapsed < Delay)
            {
                cancel.ThrowIfCancellationRequested();
                Thread.Sleep(20);
            }
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(output)) throw new EngineException("DESTINATION_EXISTS");
            using (var a = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var b = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                a.CopyTo(b);
                b.Write(Encoding.ASCII.GetBytes(Marker));
            }
            return new JsonObject
            {
                ["sha256"] = Sha(output),
                ["receipt"] = new JsonObject { ["signer"] = Signer(), ["signingTime"] = "2026-11-19T10:30:00Z", ["source"] = (string?)sign["Source"] },
            };
        }

        public JsonObject SigInspect(string pdfPath, JsonObject? trust)
        {
            bool signed = File.ReadAllText(pdfPath, Encoding.Latin1).EndsWith(Marker, StringComparison.Ordinal);
            bool trusted = (trust?["Roots"] as JsonArray)?.Count > 0;
            var rows = new JsonArray();
            if (signed)
                rows.Add(new JsonObject
                {
                    ["index"] = 0, ["field"] = "Signature1", ["signer"] = Signer(), ["signingTime"] = "2026-11-19T10:30:00Z",
                    ["integrity"] = "INTACT", ["trust"] = trusted ? "TRUSTED" : "UNTRUSTED_ROOT", ["timestamp"] = "NONE",
                    ["coversWholeFile"] = true, ["subFilter"] = "adbe.pkcs7.detached", ["chain"] = new JsonArray(SignerName, RootName),
                });
            return new JsonObject { ["signatures"] = rows, ["unsignedFields"] = 0 };
        }

        public JsonObject TrustInspect(JsonObject? trust)
        {
            var roots = new JsonArray();
            int n = 0;
            foreach (var b64 in trust?["Roots"] as JsonArray ?? [])
            {
                n++;
                byte[] der = Convert.FromBase64String((string)b64!);
                roots.Add(new JsonObject
                {
                    ["subject"] = $"CN=Shell Test Root {n}", ["commonName"] = $"Shell Test Root {n}", ["notAfter"] = "2036-01-01T00:00:00Z",
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(der)), ["isCa"] = true, ["selfSigned"] = true,
                });
            }
            return new JsonObject { ["roots"] = roots, ["windowsRoots"] = (bool?)trust?["UseWindowsRoots"] == true ? 3 : 0 };
        }
    }

    private static EngineHost SignEngine(out SignStandIn standIn)
    {
        var real = new DspEngineWorker(Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe), Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("engine-ws"));
        standIn = new SignStandIn(real);
        return EngineHost.FromEngine(standIn);
    }

    /// <summary>A certificate file for the stand-in: any bytes (it never opens them); the real code only reads it.</summary>
    private static string StandInPfx(string dir, string name = "stand-in.pfx")
    {
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, Enumerable.Range(0, 2048).Select(i => (byte)(i * 7)).ToArray());
        return path;
    }

    /// <summary>A self-signed root made here (public certificate only, as PEM).</summary>
    private static string RootPem(string dir, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        string path = Path.Combine(dir, name + ".pem");
        File.WriteAllText(path, cert.ExportCertificatePem());
        return path;
    }

    private static T Panel<T>(Control page) where T : Control =>
        page.GetVisualDescendants().OfType<T>().SingleOrDefault() ?? throw new InvalidOperationException("no " + typeof(T).Name + " in the page");

    private static void ClickWait(Control panel, string name, Func<Task> pending, PdfToolsViewModel tools)
    {
        Click(panel, name);
        Wait(pending());
        Pump(() => !tools.Busy, 120);
    }

    private static string PasswordText(SignPanel panel) => Named<TextBox>(panel, SignPanel.Names.Password).Text ?? "";

    private static IEnumerable<string> Texts(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")
            .Concat(root.GetVisualDescendants().OfType<TextBox>().Where(t => t.Name != SignPanel.Names.Password).Select(t => t.Text ?? ""));

    // ------------------------------------------------------------------------------------------------ T49
    /// <summary>T49: the PDF tools menu has seven items (the S4.3b four, a separator, sign / signature list / trusted
    /// roots), in the context menu too; the three are usable whenever the engine is there, also when the document is
    /// not a single PDF (the panel asks for a PDF); each opens its own panel and closes the others; without the engine
    /// they are greyed out with the reason.</summary>
    private static void T49SignMenu()
    {
        string dir = NewDir("sign49");
        var engine = SignEngine(out _);
        var (window, vm, page, tools, toolsPanel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            var all = PdfToolsViewModel.ToolKeys.Concat(PdfToolsViewModel.SignToolKeys).ToList();
            Eq(7, all.Count, "seven tools");
            var items = all.ToDictionary(t => t, t => PdfToolsItem(page, t));
            foreach (var (t, item) in items) Eq(Ui("pdftools.item." + t), item.Header as string, "item text " + t);
            var button = page.GetVisualDescendants().OfType<Button>().First(b => b.Name == EditPage.Names.PdfTools);
            var flyoutItems = ((MenuFlyout)button.Flyout!).Items.Cast<object>().ToList();
            int text = flyoutItems.IndexOf(items["text"]), sign = flyoutItems.IndexOf(items["sign"]);
            True(sign == text + 2 && flyoutItems[text + 1] is Separator, "a separator between the S4.3b items and signing");
            True(flyoutItems.IndexOf(items["signatures"]) == sign + 1 && flyoutItems.IndexOf(items["trust"]) == sign + 2, "sign, signatures, trust in order");
            var context = page.ViewModel is not null ? Named<Control>(page, EditPage.Names.Canvas).ContextMenu : null;
            var sub = context?.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string) == Ui("pdftools.menu"));
            True(sub is not null && sub.Items.OfType<MenuItem>().Count() == 7, "the canvas context menu has the seven too");
            foreach (string t in PdfToolsViewModel.SignToolKeys) True(items[t].IsEnabled, t + " usable");

            var signPanel = Panel<SignPanel>(page);
            var listPanel = Panel<SignatureListPanel>(page);
            var trustPanel = Panel<TrustRootsPanel>(page);
            True(!signPanel.IsVisible && !listPanel.IsVisible && !trustPanel.IsVisible, "the three panels start closed");
            items["sign"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => signPanel.IsVisible, 20);
            Wait(signPanel.Pending);
            Eq(pdf, tools.SignSource, "signing starts on the document's PDF");
            True(Named<TextBlock>(signPanel, SignPanel.Names.Source).Text?.Contains(Path.GetFileName(pdf), StringComparison.Ordinal) == true, "the panel names the PDF");
            Eq(Ui("sign.scope"), Named<TextBlock>(signPanel, SignPanel.Names.Scope).Text, "the D84 scope line");
            Eq("s43b-plain_已簽署.pdf", Named<TextBox>(signPanel, SignPanel.Names.OutputName).Text, "default output name");
            Eq(dir, Named<TextBox>(signPanel, SignPanel.Names.OutputFolder).Text, "default output folder");
            items["signatures"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => listPanel.IsVisible, 20);
            Wait(listPanel.Pending);
            True(!signPanel.IsVisible && !toolsPanel.IsVisible, "one panel at a time");
            items["trust"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => trustPanel.IsVisible, 20);
            Wait(trustPanel.Pending);
            True(!listPanel.IsVisible, "the signature list closed");
            trustPanel.Close();
            items["review"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => toolsPanel.IsVisible, 20);
            Wait(toolsPanel.Pending);
            items["sign"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => signPanel.IsVisible && !toolsPanel.IsVisible, 20);
            Wait(signPanel.Pending);
            signPanel.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }

        // a document that is not a single PDF: signing still opens and asks for a PDF
        string mixed = NewDir("sign49-mixed");
        var engine2 = SignEngine(out _);
        CollectionSources(mixed, engine2, pictures: 2, pdf: true);
        var (window2, vm2, _, page2) = OpenEdit(engine2, NewDir("sign49-mixed-shell"));
        try
        {
            var e = page2.ViewModel;
            Wait(e.Shared.SetFolder(mixed));
            Wait(e.Shared.SetOrder(CollectionOrder.Direct));
            Pump(() => e.Document.Pages.Count > 0, 20);
            var tools2 = e.PdfTools!;
            True(tools2.DocumentPdf is null, "the document is not a single PDF");
            foreach (string t in new[] { "sign", "signatures" }) True(PdfToolsItem(page2, t).IsEnabled, t + " usable without a single PDF");
            var signPanel = Panel<SignPanel>(page2);
            PdfToolsItem(page2, "sign").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => signPanel.IsVisible, 20);
            Wait(signPanel.Pending);
            True(tools2.SignSource is null, "no PDF chosen yet");
            True(!Named<Button>(signPanel, SignPanel.Names.Sign).IsEffectivelyEnabled, "cannot sign before a PDF is chosen");
            string mixedPdf = Directory.GetFiles(mixed, "*.pdf").Single();
            signPanel.SetPdf(mixedPdf);
            Pump(() => tools2.SignSource == mixedPdf, 5);
            True(Named<TextBlock>(signPanel, SignPanel.Names.Source).Text?.Contains(Path.GetFileName(mixedPdf), StringComparison.Ordinal) == true, "the picked PDF is shown");
            signPanel.Close();
        }
        finally { Close(window2, vm2); engine2.Dispose(); }

        var none = new EngineHost(null, null, null);
        var (window3, vm3, _, page3) = OpenEdit(none, NewDir("sign49-noengine"));
        try
        {
            foreach (string t in PdfToolsViewModel.SignToolKeys)
            {
                var item = PdfToolsItem(page3, t);
                True(!item.IsEnabled, t + " greyed out without the engine");
                True((ToolTip.GetTip(item) as string ?? "").Contains(Ui("pdftools.no_engine"), StringComparison.Ordinal), t + " tooltip names the engine");
            }
        }
        finally { Close(window3, vm3); none.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------ T50
    /// <summary>T50: signing through the panel (stand-in engine): a certificate file (check, then sign invisibly) and a
    /// store certificate (list, pick, a text box in a corner); the password box is emptied when the certificate file
    /// changes, when signing starts and when the panel closes; a wrong password leaves no file; the password never shows
    /// up in the panel's texts, the status, the results or the saved reports.</summary>
    private static void T50Sign()
    {
        string dir = NewDir("sign50"), certs = NewDir("sign50-certs");
        var engine = SignEngine(out var standIn);
        var (window, vm, page, tools, _, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            string sha = Sha(pdf);
            string pfx = StandInPfx(certs), other = StandInPfx(certs, "other.pfx");
            var panel = Panel<SignPanel>(page);
            PdfToolsItem(page, "sign").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => panel.IsVisible, 20);
            Wait(panel.Pending);
            var password = Named<TextBox>(panel, SignPanel.Names.Password);
            True(password.PasswordChar != default(char), "the password box shows dots");

            // certificate file: check
            Named<RadioButton>(panel, SignPanel.Names.FromPfx).IsChecked = true;
            panel.SetPfx(pfx);
            SetText(panel, SignPanel.Names.Password, StandInPassword);
            ClickWait(panel, SignPanel.Names.Check, () => panel.Pending, tools);
            True(Named<TextBlock>(panel, SignPanel.Names.CertInfo).Text?.Contains(SignStandIn.SignerName, StringComparison.Ordinal) == true,
                "the check shows the signer: " + Named<TextBlock>(panel, SignPanel.Names.CertInfo).Text);
            // a different certificate file empties the password
            panel.SetPfx(other);
            Pump(() => true);
            Eq("", PasswordText(panel), "password emptied when the certificate file changes");
            panel.SetPfx(pfx);
            SetText(panel, SignPanel.Names.Password, StandInPassword);

            // sign invisibly
            Named<RadioButton>(panel, SignPanel.Names.Invisible).IsChecked = true;
            SetText(panel, SignPanel.Names.Reason, "核准");
            var signButton = Named<Button>(panel, SignPanel.Names.Sign);
            True(signButton.IsEffectivelyEnabled, "sign button is enabled");
            signButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Eq("", PasswordText(panel), "password emptied as soon as signing starts");
            True(tools.Busy, "the signature is in flight");
            const string nextName = "next-signature.pdf";
            var outputName = Named<TextBox>(panel, SignPanel.Names.OutputName);
            outputName.Text = nextName;
            Wait(panel.Pending);
            Pump(() => !tools.Busy, 120);
            string first = Path.Combine(dir, "s43b-plain_已簽署.pdf");
            True(tools.LastResult?.Ok == true, "signed: " + tools.LastResult?.Message);
            True(File.Exists(first), "the new file is there");
            True(File.ReadAllText(first, Encoding.Latin1).EndsWith(SignStandIn.Marker, StringComparison.Ordinal), "the stand-in signed it");
            Eq(sha, Sha(pdf), "the original is unchanged");
            string result = Named<TextBlock>(panel, SignPanel.Names.Result).Text ?? "";
            True(result.Contains(SignStandIn.SignerName, StringComparison.Ordinal), "the result names the signer");
            True(result.Contains(Ui("pdftools.result.invisible"), StringComparison.Ordinal), "the result says invisible");
            True(result.Contains("沒有時戳", StringComparison.Ordinal), "the result says there is no timestamp");
            Eq(nextName, outputName.Text, "the result is shown without replacing the edited output name");
            var last = standIn.Signs[^1];
            Eq("pfx", (string?)last["Source"], "signed with the file");
            Eq("核准", (string?)last["Reason"], "reason sent");
            True(last["Rect"] is null && !standIn.PictureSent[^1], "invisible: no box, no picture");
            True(standIn.PasswordsSeen.All(p => p == StandInPassword), "the engine got the typed password each time");

            // the panel closes with a password typed: it is gone when the panel opens again
            SetText(panel, SignPanel.Names.Password, StandInPassword);
            Click(panel, SignPanel.Names.Close);
            Pump(() => !panel.IsVisible, 5);
            Eq("", PasswordText(panel), "password emptied when the panel closes");
            PdfToolsItem(page, "sign").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => panel.IsVisible, 20);
            Wait(panel.Pending);
            Eq("", PasswordText(panel), "still empty after opening again");

            // a wrong password: refused, nothing left, the box emptied
            var before = PdfsIn(dir);
            Named<RadioButton>(panel, SignPanel.Names.FromPfx).IsChecked = true;
            panel.SetPfx(pfx);
            SetText(panel, SignPanel.Names.Password, "wrong-password-43c2");
            Click(panel, SignPanel.Names.Sign);
            Wait(panel.Pending);
            Pump(() => !tools.Busy, 120);
            True(tools.LastResult?.Ok == false, "a wrong password is refused");
            string refused = WmMessages.Message("SIGN_PFX_OPEN_FAILED", ShellText.Zh);
            True(Texts(panel).Any(t => t.Contains(refused, StringComparison.Ordinal)), "the panel says why: " + tools.LastResult?.Message);
            Eq(string.Join("|", before), string.Join("|", PdfsIn(dir)), "no file left");
            Eq("", PasswordText(panel), "password emptied after the refused signing");

            // a store certificate, in a text box at the top left of page 1
            Named<RadioButton>(panel, SignPanel.Names.FromStore).IsChecked = true;
            ClickWait(panel, SignPanel.Names.StoreLoad, () => panel.Pending, tools);
            var list = Named<ListBox>(panel, SignPanel.Names.StoreList);
            Eq(2, list.ItemCount, "the store's two certificates");
            list.SelectedIndex = 1;
            Pump(() => true);
            Named<RadioButton>(panel, SignPanel.Names.Box).IsChecked = true;
            Named<NumericUpDown>(panel, SignPanel.Names.Page).Value = 1;
            Named<ComboBox>(panel, SignPanel.Names.Corner).SelectedIndex = Signing.Corners.ToList().IndexOf("top-left");
            SetText(panel, SignPanel.Names.Reason, "");
            Pump(() => true);
            string second = Path.Combine(dir, "s43b-plain_已簽署 (2).pdf");
            Eq(Path.GetFileName(second), Named<TextBox>(panel, SignPanel.Names.OutputName).Text, "the next free name");
            ClickWait(panel, SignPanel.Names.Sign, () => panel.Pending, tools);
            True(tools.LastResult?.Ok == true, "signed with the store certificate: " + tools.LastResult?.Message);
            True(File.Exists(second), "second file");
            last = standIn.Signs[^1];
            Eq("store", (string?)last["Source"], "store source");
            Eq(new string('2', 40), (string?)last["Thumbprint"], "the picked certificate");
            Eq(0, (int?)last["Page"] ?? -1, "page 1");
            True(last["Rect"] is JsonArray r && r.Count == 4 && standIn.PictureSent[^1], "a box with its picture");
            True((Named<TextBlock>(panel, SignPanel.Names.Result).Text ?? "").Contains(Ui("sign.corner.top-left"), StringComparison.Ordinal), "the result names the corner");
            Eq(sha, Sha(pdf), "the original is still unchanged");

            // the password is nowhere
            foreach (string t in Texts(panel).Append(tools.Status).Append(tools.LastResult?.Message ?? ""))
                True(!t.Contains(StandInPassword, StringComparison.Ordinal) && !t.Contains("wrong-password-43c2", StringComparison.Ordinal), "a text shows the password");
            foreach (string report in Directory.GetFiles(tools.ReportFolder!))
            {
                string json = File.ReadAllText(report);
                True(!json.Contains(StandInPassword, StringComparison.Ordinal), "a report holds the password: " + Path.GetFileName(report));
                True(!json.Contains("PfxBase64", StringComparison.Ordinal), "a report holds the certificate file");
            }
            Eq(2, Directory.GetFiles(tools.ReportFolder!).Length, "one report per signed file");
            panel.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------ T51
    /// <summary>T51: the signature list (rows, the detail of the selected row, summary, offline note) and the trusted
    /// roots (import, the Windows switch, remove after asking, cancel the removal), stand-in engine: a signature turns
    /// from "not on the trust list" to "trusted" once a root is imported; a removed root's file is in _removed\.</summary>
    private static void T51SignaturesAndTrust()
    {
        string dir = NewDir("sign51"), roots = NewDir("sign51-roots");
        var engine = SignEngine(out _);
        var (window, vm, page, tools, _, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            string trustDir = Path.Combine(NewDir("sign51-trust"), "trust");
            tools.TrustFolder = trustDir;
            string signed = Path.Combine(dir, "signed.pdf");
            File.Copy(pdf, signed);
            File.AppendAllText(signed, SignStandIn.Marker, Encoding.Latin1);

            var list = Panel<SignatureListPanel>(page);
            PdfToolsItem(page, "signatures").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => list.IsVisible, 20);
            Wait(list.Pending);
            Eq(tools.OfflineNote, Named<TextBlock>(list, SignatureListPanel.Names.Note).Text, "offline note");
            Eq(0, Named<ListBox>(list, SignatureListPanel.Names.List).ItemCount, "the plain PDF has no signature");
            True((Named<TextBlock>(list, SignatureListPanel.Names.Summary).Text ?? "").Contains("0 個簽章", StringComparison.Ordinal), "summary of none");

            Wait(list.SetPdf(signed));
            Pump(() => !tools.Busy, 20);
            var rows = Named<ListBox>(list, SignatureListPanel.Names.List);
            Eq(1, rows.ItemCount, "one signature");
            True((Named<TextBlock>(list, SignatureListPanel.Names.Summary).Text ?? "").Contains("1 個簽章，0 個有效", StringComparison.Ordinal), "summary: not trusted yet");
            True(Texts(list).Any(t => t.Contains("不在信任清單", StringComparison.Ordinal)), "the row says not on the trust list");
            True(Texts(list).Any(t => t.Contains("未檢查", StringComparison.Ordinal)), "revocation not checked");
            rows.SelectedIndex = 0;
            Pump(() => (Named<TextBlock>(list, SignatureListPanel.Names.Detail).Text ?? "").Length > 0, 5);
            string detail = Named<TextBlock>(list, SignatureListPanel.Names.Detail).Text ?? "";
            foreach (var line in tools.SignatureDetail(0)) True(detail.Contains(line, StringComparison.Ordinal), "detail line shown: " + line);

            // the trusted roots, from the list's button
            var trust = Panel<TrustRootsPanel>(page);
            Click(list, SignatureListPanel.Names.Trust);
            Pump(() => trust.IsVisible, 20);
            Wait(trust.Pending);
            Eq(tools.TrustFolderNote, Named<TextBlock>(trust, TrustRootsPanel.Names.Note).Text, "where the files are");
            Eq(0, Named<ListBox>(trust, TrustRootsPanel.Names.List).ItemCount, "no roots yet");
            True(Named<CheckBox>(trust, TrustRootsPanel.Names.Windows).IsChecked != true, "the Windows switch starts off");
            string pem = RootPem(roots, "Shell Root A");
            string pemSha = Sha(pem);
            Wait(trust.ImportFile(pem));
            Pump(() => !tools.Busy, 20);
            Eq(1, Named<ListBox>(trust, TrustRootsPanel.Names.List).ItemCount, "one root");
            Eq(pemSha, Sha(pem), "the imported file is unchanged");
            Eq(1, Directory.GetFiles(trustDir, "*.der").Length, "stored as one DER file");
            True(Texts(trust).Any(t => t.Contains("Shell Test Root 1", StringComparison.Ordinal)), "the root's name is listed");
            True((Named<TextBlock>(trust, TrustRootsPanel.Names.Status).Text ?? "").Contains("1 個根憑證", StringComparison.Ordinal), "status counts it");

            Named<CheckBox>(trust, TrustRootsPanel.Names.Windows).IsChecked = true;
            Pump(() => (Named<TextBlock>(trust, TrustRootsPanel.Names.Status).Text ?? "").Contains("Windows 根憑證：3", StringComparison.Ordinal), 20);
            True(new TrustStore(trustDir).UseWindowsRoots, "the switch is saved");
            Named<CheckBox>(trust, TrustRootsPanel.Names.Windows).IsChecked = false;
            Pump(() => !new TrustStore(trustDir).UseWindowsRoots, 20);

            // the signature is trusted now
            trust.Close();
            Wait(list.Open(signed));
            Pump(() => !tools.Busy, 20);
            True(!Texts(list).Any(t => t.Contains("不在信任清單", StringComparison.Ordinal)), "the row no longer says not on the trust list");
            True((Named<TextBlock>(list, SignatureListPanel.Names.Summary).Text ?? "").Contains("1 個簽章，1 個有效", StringComparison.Ordinal), "summary: valid");
            list.Close();

            // remove: asked first; No keeps it, Yes moves it to _removed\
            Wait(trust.Open());
            Pump(() => !tools.Busy, 20);
            var roots2 = Named<ListBox>(trust, TrustRootsPanel.Names.List);
            roots2.SelectedIndex = 0;
            Pump(() => true);
            Click(trust, TrustRootsPanel.Names.Remove);
            Pump(() => Named<Control>(trust, TrustRootsPanel.Names.Confirm).IsEffectivelyVisible, 5);
            Click(trust, TrustRootsPanel.Names.ConfirmNo);
            Pump(() => !Named<Control>(trust, TrustRootsPanel.Names.Confirm).IsEffectivelyVisible, 5);
            Eq(1, Directory.GetFiles(trustDir, "*.der").Length, "No keeps the root");
            roots2.SelectedIndex = 0;
            Pump(() => true);
            Click(trust, TrustRootsPanel.Names.Remove);
            Pump(() => Named<Control>(trust, TrustRootsPanel.Names.Confirm).IsEffectivelyVisible, 5);
            Click(trust, TrustRootsPanel.Names.ConfirmYes);
            Wait(trust.Pending);
            Pump(() => !tools.Busy, 20);
            Eq(0, Directory.GetFiles(trustDir, "*.der").Length, "removed from the trusted roots");
            Eq(1, Directory.GetFiles(Path.Combine(trustDir, "_removed"), "*.der").Length, "moved to _removed, not deleted");
            Eq(0, Named<ListBox>(trust, TrustRootsPanel.Names.List).ItemCount, "the list follows");

            // a file that is not a certificate: the reason, nothing stored
            string note = Path.Combine(roots, "note.pem");
            File.WriteAllText(note, "not a certificate");
            Wait(trust.ImportFile(note));
            Pump(() => !tools.Busy, 20);
            True(Texts(trust).Any(t => t.Contains("TRUST_NOT_CERTIFICATE", StringComparison.Ordinal)), "the panel says it is not a certificate");
            Eq(0, Directory.GetFiles(trustDir, "*.der").Length, "nothing stored");
            trust.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------ T52
    /// <summary>T52: after ① exports, "簽署這個檔…" appears next to the message; it shows ③ with the signing panel on the
    /// exported file (default output next to it).</summary>
    private static void T52SignExported()
    {
        string dir = NewDir("sign52"), outDir = NewDir("sign52-out");
        var engine = SignEngine(out _);
        CollectionSources(dir, engine, pictures: 2, pdf: false);
        var (window, vm, view, page) = OpenCollection(engine, NewDir("sign52-shell"));
        try
        {
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Wait(c.SetOrder(CollectionOrder.Direct));
            var button = page.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == CollectionPage.Names.SignExport)
                ?? throw new InvalidOperationException("no button " + CollectionPage.Names.SignExport);
            True(!button.IsEffectivelyVisible, "hidden before anything is exported");
            Eq(Ui("collection.sign_export"), button.Content as string, "button text");
            c.SetOutput(outDir, "合集.pdf");
            Wait(c.Export());
            True(c.LastExport is not null, "exported: " + c.Status);
            Pump(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled, 10);
            string exported = c.LastExport!.Path;
            Click(page, CollectionPage.Names.SignExport);
            Pump(() => view.CurrentPage is EditPage, 20);
            var edit = (EditPage)view.CurrentPage!;
            Eq(ShellViewModel.EditKey, vm.CurrentKey, "③ is shown");
            var panel = Panel<SignPanel>(edit);
            Pump(() => panel.IsVisible, 20);
            Wait(panel.Pending);
            Eq(exported, edit.ViewModel.PdfTools!.SignSource, "the signing panel is on the exported file");
            True(Named<TextBlock>(panel, SignPanel.Names.Source).Text?.Contains("合集.pdf", StringComparison.Ordinal) == true, "the panel names it");
            Eq("合集_已簽署.pdf", Named<TextBox>(panel, SignPanel.Names.OutputName).Text, "default output name");
            Eq(outDir, Named<TextBox>(panel, SignPanel.Names.OutputFolder).Text, "next to the exported file");
            panel.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    // ------------------------------------------------------------------------------------------------ T53
    /// <summary>T53: signing a 32-page PDF with a text box while the stand-in engine takes 1.2 s: the UI thread is never
    /// busy for 0.1 s or more; a cancel part-way leaves no file (no output, no temporary file).</summary>
    private static void T53SignResponsive()
    {
        string dir = NewDir("sign53"), certs = NewDir("sign53-certs");
        var engine = SignEngine(out var standIn);
        var (window, vm, page, tools, _, pdf) = OpenPdfTools(engine, dir, "s43b-pages-32.pdf");
        try
        {
            Eq(32, page.ViewModel.Document.Pages.Count, "32 pages");
            string sha = Sha(pdf), pfx = StandInPfx(certs);
            standIn.Delay = TimeSpan.FromSeconds(1.2);
            var panel = Panel<SignPanel>(page);
            PdfToolsItem(page, "sign").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => panel.IsVisible, 20);
            Wait(panel.Pending);
            Named<RadioButton>(panel, SignPanel.Names.FromPfx).IsChecked = true;
            Named<RadioButton>(panel, SignPanel.Names.Box).IsChecked = true;
            Named<NumericUpDown>(panel, SignPanel.Names.Page).Value = 32;
            Named<ComboBox>(panel, SignPanel.Names.Corner).SelectedIndex = 0;

            // cancel part-way
            var start = PdfsIn(dir);
            panel.SetPfx(pfx);
            SetText(panel, SignPanel.Names.Password, StandInPassword);
            Click(panel, SignPanel.Names.Sign);
            Pump(() => tools.Busy, 5);
            Thread.Sleep(300);
            Pump(() => true);
            Click(panel, SignPanel.Names.Cancel);
            Wait(panel.Pending);
            Pump(() => !tools.Busy, 60);
            True(tools.LastResult?.Ok == false, "cancelled part-way");
            Eq(Ui("pdftools.cancelled"), tools.LastResult?.Message, "says cancelled");
            Eq(string.Join("|", start), string.Join("|", PdfsIn(dir)), "no file left (no output, no temporary file)");

            // the whole signing, watching the UI thread
            panel.SetPfx(pfx);
            SetText(panel, SignPanel.Names.Password, StandInPassword);
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            Click(panel, SignPanel.Names.Sign);
            Wait(panel.Pending, 120);
            Pump(() => !tools.Busy, 120);
            double seconds = sw.Elapsed.TotalSeconds, slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            True(tools.LastResult?.Ok == true, "signed: " + tools.LastResult?.Message);
            True(standIn.Signs[^1]["Rect"] is JsonArray && (int?)standIn.Signs[^1]["Page"] == 31, "a box on page 32");
            Measurements["t53_sign_32_pages_standin_s"] = Math.Round(seconds, 3);
            Measurements["t53_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.1, $"longest UI slice while signing {slice:0.000}s (< 0.1 s)");
            Eq(sha, Sha(pdf), "the original is unchanged");
            panel.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
