using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S6.83i2: makes the test PDFs and TEST-ONLY certificates that replace the engine repo's fixtures (the old
/// environment is gone). Run once by hand (--make-s83i2 &lt;folder&gt;); the result is kept in tests/fixtures/s83i2/src
/// and never made again by the tests. Signatures are made with OpenSSL (Git's), over our own hand-written PDFs.</summary>
internal static partial class Program
{
    private static readonly DateTimeOffset MakeNow = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A PDF's objects, numbered from 1, written with a classic xref table.</summary>
    private sealed class PdfObjs
    {
        public readonly SortedDictionary<int, byte[]> Objs = [];
        public int Next = 1;
        public int Reserve() => Next++;
        public int Add(string body) { int n = Next++; Set(n, body); return n; }
        public void Set(int n, string body) => Objs[n] = Latin(body);
        public int AddStream(string dict, byte[] data) { int n = Next++; SetStream(n, dict, data); return n; }
        public int AddStream(string dict, string data) => AddStream(dict, Latin(data));
        public void SetStream(int n, string dict, byte[] data) =>
            Objs[n] = [.. Latin($"<< {dict} /Length {data.Length} >>\nstream\n"), .. data, .. Latin("\nendstream")];
    }

    private static byte[] Latin(string s) => Encoding.Latin1.GetBytes(s);
    private static string Nm(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Lit(string s) => "(" + s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";

    /// <summary>The whole file. <paramref name="encrypt"/>: (object number of the /Encrypt dictionary, the file key, the
    /// file id); every stream but that one is RC4-encrypted (the encrypted PDFs hold no strings outside streams).</summary>
    private static byte[] WritePdf(PdfObjs o, int root, (int Obj, byte[] Key, byte[] Id)? encrypt = null)
    {
        var ms = new MemoryStream();
        void W(byte[] b) => ms.Write(b);
        W(Latin("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n"));
        var offsets = new SortedDictionary<int, long>();
        foreach (var (n, body) in o.Objs)
        {
            offsets[n] = ms.Position;
            W(Latin($"{n} 0 obj\n"));
            W(encrypt is { } e && n != e.Obj ? EncryptStream(body, e.Key, n) : body);
            W(Latin("\nendobj\n"));
        }
        long xref = ms.Position;
        int size = o.Objs.Keys.Max() + 1;
        var sb = new StringBuilder($"xref\n0 {size}\n0000000000 65535 f \n");
        for (int n = 1; n < size; n++)
            sb.Append(offsets.TryGetValue(n, out long off) ? $"{off:D10} 00000 n \n" : "0000000000 00000 f \n");
        string id = encrypt is { } en ? $" /Encrypt {en.Obj} 0 R /ID [<{Convert.ToHexString(en.Id)}> <{Convert.ToHexString(en.Id)}>]" : "";
        sb.Append($"trailer\n<< /Size {size} /Root {root} 0 R{id} >>\nstartxref\n{xref}\n%%EOF\n");
        W(Latin(sb.ToString()));
        return ms.ToArray();
    }

    /// <summary>An incremental revision: the objects in <paramref name="changed"/> appended after <paramref name="prev"/>.</summary>
    private static byte[] AppendRevision(byte[] prev, PdfObjs all, IEnumerable<int> changed, int root)
    {
        string text = Encoding.Latin1.GetString(prev);
        int sx = text.LastIndexOf("startxref", StringComparison.Ordinal);
        long prevXref = long.Parse(text[(sx + 9)..].Trim().Split('\n')[0].Trim(), CultureInfo.InvariantCulture);
        var ms = new MemoryStream();
        ms.Write(prev);
        var offsets = new SortedDictionary<int, long>();
        foreach (int n in changed.Distinct().Order())
        {
            offsets[n] = ms.Position;
            ms.Write(Latin($"{n} 0 obj\n"));
            ms.Write(all.Objs[n]);
            ms.Write(Latin("\nendobj\n"));
        }
        long xref = ms.Position;
        var sb = new StringBuilder("xref\n0 1\n0000000000 65535 f \n");
        foreach (var (n, off) in offsets) sb.Append($"{n} 1\n{off:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {all.Objs.Keys.Max() + 1} /Root {root} 0 R /Prev {prevXref} >>\nstartxref\n{xref}\n%%EOF\n");
        ms.Write(Latin(sb.ToString()));
        return ms.ToArray();
    }

    // ---------------------------------------------------------------- RC4, revision 2 (40-bit), as notes TestPdfs
    private static readonly byte[] PdfPad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
    private static byte[] Padded(string pw) => [.. Latin(pw).Take(32), .. PdfPad.Take(32 - Math.Min(32, pw.Length))];

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        var o = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255; j = (j + s[i]) & 255; (s[i], s[j]) = (s[j], s[i]);
            o[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
        }
        return o;
    }

    private static byte[] EncryptStream(byte[] body, byte[] fileKey, int obj)
    {
        string text = Encoding.Latin1.GetString(body);
        int a = text.IndexOf("stream\n", StringComparison.Ordinal);
        if (a < 0) return body;
        int start = a + 7, end = text.LastIndexOf("\nendstream", StringComparison.Ordinal);
        var key = MD5.HashData([.. fileKey, (byte)obj, (byte)(obj >> 8), (byte)(obj >> 16), 0, 0])[..Math.Min(16, fileKey.Length + 5)];
        return [.. body[..start], .. Rc4(key, body[start..end]), .. body[end..]];
    }

    /// <summary>Adds the /Encrypt dictionary (Standard, R2, 40-bit) and returns what WritePdf needs.</summary>
    private static (int, byte[], byte[]) Encrypt(PdfObjs o, string user, string owner, int permissions)
    {
        byte[] id = MD5.HashData(Latin("leaf-s83i2-" + user + owner + permissions));
        byte[] ownerValue = Rc4(MD5.HashData(Padded(owner.Length > 0 ? owner : user))[..5], Padded(user));
        byte[] key = MD5.HashData([.. Padded(user), .. ownerValue, .. BitConverter.GetBytes(permissions), .. id])[..5];
        byte[] userValue = Rc4(key, PdfPad);
        int n = o.Add($"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(ownerValue)}> /U <{Convert.ToHexString(userValue)}> /P {permissions} >>");
        return (n, key, id);
    }

    // ---------------------------------------------------------------- pages
    private const string Helv = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";
    private const string Cour = "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>";

    /// <summary>A document skeleton: catalog and page tree; pages are added with <see cref="AddPage"/>.</summary>
    private sealed class Doc
    {
        public readonly PdfObjs O = new();
        public readonly int Catalog, Pages;
        public readonly List<int> Kids = [];
        public string CatalogExtra = "";
        public Doc() { Catalog = O.Reserve(); Pages = O.Reserve(); }
        public int AddPage(double w, double h, string content, string fonts, string extra = "")
        {
            int c = O.AddStream("", content);
            int p = O.Reserve();
            SetPage(p, w, h, c, fonts, extra);
            Kids.Add(p);
            return p;
        }
        public void SetPage(int p, double w, double h, int content, string fonts, string extra) =>
            O.Set(p, $"<< /Type /Page /Parent {Pages} 0 R /MediaBox [0 0 {Nm(w)} {Nm(h)}] /Contents {content} 0 R /Resources << /Font << {fonts} >> >>{extra} >>");
        public void Close()
        {
            O.Set(Pages, $"<< /Type /Pages /Kids [{string.Join(" ", Kids.Select(k => k + " 0 R"))}] /Count {Kids.Count} >>");
            O.Set(Catalog, $"<< /Type /Catalog /Pages {Pages} 0 R{CatalogExtra} >>");
        }
        public byte[] Bytes((int, byte[], byte[])? encrypt = null) { Close(); return WritePdf(O, Catalog, encrypt); }
    }

    private static string TextLines(string font, double size, params (double X, double Y, string Text)[] lines) =>
        string.Concat(lines.Select(l => $"BT /{font} {Nm(size)} Tf {Nm(l.X)} {Nm(l.Y)} Td {Lit(l.Text)} Tj ET\n"));

    private static byte[] PlainPages(int count, double w, double h, string label)
    {
        var d = new Doc();
        for (int i = 1; i <= count; i++)
            d.AddPage(w, h, TextLines("F1", 18, (50, h - 80, $"{label} - page {i}"), (50, h - 120, "Leaf Studio test document (S6.83i2)"))
                + $"0.2 0.4 0.8 RG 2 w 50 {Nm(h - 200)} 200 50 re S\n", $"/F1 {Helv}");
        return d.Bytes();
    }

    // ---------------------------------------------------------------- the documents
    private static byte[] ReviewThread()
    {
        var d = new Doc();
        int p0 = d.O.Reserve(), p1 = d.O.Reserve();
        string Note(int page, string nm, string author, string contents, double x, double y, string extra = "") =>
            $"<< /Type /Annot /Subtype /Text /Rect [{Nm(x)} {Nm(y)} {Nm(x + 20)} {Nm(y + 20)}] /P {page} 0 R /NM {Lit(nm)} /T {Lit(author)} /Contents {Lit(contents)} /M (D:20261225000000Z) /F 4 /C [1 0.76 0.03]{extra} >>";
        int root1 = d.O.Add(Note(p0, "root-1", "student.name", "Please check this paragraph", 360, 480));
        int reply1 = d.O.Add(Note(p0, "reply-1", "teacher", "Checked, looks fine", 360, 480, $" /IRT {root1} 0 R /RT /R"));
        int state1 = d.O.Add(Note(p0, "state-1", "teacher", "Completed set by teacher", 360, 480, $" /IRT {root1} 0 R /State (Completed) /StateModel (Review)"));
        int hl1 = d.O.Add($"<< /Type /Annot /Subtype /Highlight /Rect [48 505 260 527] /QuadPoints [48 527 260 527 48 505 260 505] /P {p0} 0 R /NM (hl-1) /T (student.name) /Contents (Highlighted heading) /M (D:20261225000000Z) /F 4 /C [1 1 0] >>");
        int root2 = d.O.Add(Note(p1, "root-2", "teacher", "Second page comment", 360, 480));
        int mark2 = d.O.Add(Note(p1, "mark-2", "student.name", "Marked", 360, 480, $" /IRT {root2} 0 R /State (Marked) /StateModel (Marked)"));
        int c0 = d.O.AddStream("", TextLines("F1", 16, (50, 510, "Heading of the review page"), (50, 470, "Please check this paragraph.")));
        int c1 = d.O.AddStream("", TextLines("F1", 16, (50, 510, "Second page")));
        d.SetPage(p0, 420, 595, c0, $"/F1 {Helv}", $" /Annots [{root1} 0 R {reply1} 0 R {state1} 0 R {hl1} 0 R]");
        d.SetPage(p1, 420, 595, c1, $"/F1 {Helv}", $" /Annots [{root2} 0 R {mark2} 0 R]");
        d.Kids.AddRange([p0, p1]);
        return d.Bytes();
    }

    /// <summary>gen-a5b-form and its variants: text, check box, radio buttons, combo box, list box, a CJK-font text field,
    /// a multi-select list (refused) and a text field on page 2.</summary>
    private static byte[] Form(string variant)
    {
        var d = new Doc();
        int p0 = d.O.Reserve(), p1 = d.O.Reserve();
        int helv = d.O.Add(Helv);
        int fd = d.O.Add("<< /Type /FontDescriptor /FontName /MSung-Light /Flags 6 /FontBBox [0 -200 1000 900] /ItalicAngle 0 /Ascent 880 /Descent -120 /CapHeight 880 /StemV 93 >>");
        int msung = d.O.Add($"<< /Type /Font /Subtype /Type0 /BaseFont /MSung-Light /Encoding /UniCNS-UCS2-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /MSung-Light /CIDSystemInfo << /Registry (Adobe) /Ordering (CNS1) /Supplement 0 >> /FontDescriptor {fd} 0 R >>] >>");
        int Ap(string ops) => d.O.AddStream("/Type /XObject /Subtype /Form /BBox [0 0 14 14]", ops);
        int on = Ap("0 g 3 3 8 8 re f"), off = Ap("0 G 0.5 0.5 13 13 re S");
        string W(int page, double x, double y, double w, double h) => $"/Type /Annot /Subtype /Widget /Rect [{Nm(x)} {Nm(y)} {Nm(x + w)} {Nm(y + h)}] /P {page} 0 R /F 4";
        string aa = variant == "aa" ? " /AA << /K << /S /JavaScript /JS (AFSpecial_Keystroke\\(0\\);) >> >>" : "";
        int name = d.O.Add($"<< {W(p0, 150, 500, 200, 20)} /FT /Tx /T (name) /V (Chen) /DA (/Helv 12 Tf 0 g){aa} >>");
        int agree = d.O.Add($"<< {W(p0, 150, 465, 14, 14)} /FT /Btn /T (agree) /V /Off /AS /Off /AP << /N << /Yes {on} 0 R /Off {off} 0 R >> >> /MK << /CA (4) >> >>");
        int grade = d.O.Reserve();
        int gA = d.O.Add($"<< {W(p0, 150, 430, 14, 14)} /Parent {grade} 0 R /AS /A /AP << /N << /A {on} 0 R /Off {off} 0 R >> >> >>");
        int gB = d.O.Add($"<< {W(p0, 200, 430, 14, 14)} /Parent {grade} 0 R /AS /Off /AP << /N << /B {on} 0 R /Off {off} 0 R >> >> >>");
        d.O.Set(grade, $"<< /FT /Btn /Ff 49152 /T (grade) /V /A /Kids [{gA} 0 R {gB} 0 R] >>");
        int city = d.O.Add($"<< {W(p0, 150, 390, 150, 20)} /FT /Ch /Ff 131072 /T (city) /Opt [(Taichung) (Taipei) (Tainan)] /V (Taipei) /DA (/Helv 12 Tf 0 g) >>");
        int subject = d.O.Add($"<< {W(p0, 150, 310, 150, 60)} /FT /Ch /T (subject) /Opt [(Math) (Physics) (Chemistry)] /V (Physics) /DA (/Helv 12 Tf 0 g) >>");
        int cjk = d.O.Add($"<< {W(p0, 150, 275, 200, 20)} /FT /Tx /T (cjk) /V () /DA (/MSung 12 Tf 0 g) >>");
        int multi = d.O.Add($"<< {W(p0, 150, 215, 150, 40)} /FT /Ch /Ff 2097152 /T (multi) /Opt [(Math) (Physics)] /V (Math) /DA (/Helv 12 Tf 0 g) >>");
        int note = d.O.Add($"<< {W(p1, 150, 500, 200, 20)} /FT /Tx /T (note) /V () /DA (/Helv 12 Tf 0 g) >>");
        string xfa = variant == "xfa"
            ? $" /XFA {d.O.AddStream("", "<?xml version=\"1.0\"?><xdp:xdp xmlns:xdp=\"http://ns.adobe.com/xdp/\"><template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"/></xdp:xdp>")} 0 R"
            : "";
        int acro = d.O.Add($"<< /Fields [{name} 0 R {agree} 0 R {grade} 0 R {city} 0 R {subject} 0 R {cjk} 0 R {multi} 0 R {note} 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv {helv} 0 R /MSung {msung} 0 R >> >>{xfa} >>");
        d.CatalogExtra = $" /AcroForm {acro} 0 R";
        string labels = TextLines("F1", 12, (50, 505, "Name"), (50, 468, "Agree"), (50, 433, "Grade A / B"), (50, 395, "City"), (50, 350, "Subject"), (50, 280, "CJK"), (50, 240, "Multi"));
        int c0 = d.O.AddStream("", TextLines("F1", 16, (50, 550, "Form test (S6.83i2)")) + labels);
        int c1 = d.O.AddStream("", TextLines("F1", 12, (50, 505, "Note")));
        d.SetPage(p0, 420, 595, c0, $"/F1 {Helv}", $" /Annots [{name} 0 R {agree} 0 R {gA} 0 R {gB} 0 R {city} 0 R {subject} 0 R {cjk} 0 R {multi} 0 R]");
        d.SetPage(p1, 420, 595, c1, $"/F1 {Helv}", $" /Annots [{note} 0 R]");
        d.Kids.AddRange([p0, p1]);
        return d.Bytes();
    }

    private static byte[] CourierPage(string variant)
    {
        var d = new Doc();
        string font = variant == "helvetica" ? Helv : Cour;
        string content = TextLines("F1", 18, (60, 400, "HELLO COURIER")) + TextLines("F1", 18, (60, 280, "SECOND LINE")) + TextLines("F1", 18, (60, 140, "KEEP THIS"));
        string extra = variant == "rotated" ? " /Rotate 90" : "";
        if (variant == "annot")
        {
            int p = d.O.Reserve();
            int a = d.O.Add($"<< /Type /Annot /Subtype /Text /Rect [300 500 320 520] /P {p} 0 R /NM (note-1) /T (teacher) /Contents (A note) /F 4 >>");
            int c = d.O.AddStream("", content);
            d.SetPage(p, 420, 595, c, $"/F1 {font}", $" /Annots [{a} 0 R]");
            d.Kids.Add(p);
        }
        else d.AddPage(420, 595, content, $"/F1 {font}", extra);
        return d.Bytes();
    }

    private static byte[] Encrypted(string user, string owner, int permissions)
    {
        var d = new Doc();
        d.AddPage(420, 595, TextLines("F1", 18, (50, 500, "Encrypted test document (S6.83i2)")), $"/F1 {Helv}");
        var e = Encrypt(d.O, user, owner, permissions);
        return d.Bytes(e);
    }

    private static byte[] TaggedA4()
    {
        var d = new Doc();
        d.AddPage(595, 842, TextLines("F1", 18, (60, 760, "Tagged A4 test document (S6.83i2)"), (60, 720, "The catalog has /MarkInfo and a structure tree.")), $"/F1 {Helv}");
        int str = d.O.Add("<< /Type /StructTreeRoot >>");
        d.CatalogExtra = $" /MarkInfo << /Marked true >> /StructTreeRoot {str} 0 R";
        return d.Bytes();
    }

    private static byte[] DecorSignature()
    {
        var d = new Doc();
        d.AddPage(595, 842, TextLines("F1", 14, (60, 760, "A drawn signature, not a digital one (S6.83i2)"), (60, 200, "Signed:"))
            + "0 0 0.5 RG 1.5 w 120 205 m 140 240 160 180 180 215 c 200 250 220 190 250 210 c S 120 195 m 300 195 l S\n", $"/F1 {Helv}");
        return d.Bytes();
    }

    // ---------------------------------------------------------------- signatures (OpenSSL CMS over our own bytes)
    private const int SigHexLength = 16384;

    private static string SigDict(string reason) =>
        $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 0000000000 0000000000 0000000000] /Contents <{new string('0', SigHexLength)}> /M (D:20261225120000Z) /Reason {Lit(reason)} >>";

    /// <summary>Fills the last signature placeholder: /ByteRange over the whole file, CMS from OpenSSL.</summary>
    private static byte[] SignLast(byte[] pdf, string certPem, string keyPem, string? chainPem, string work)
    {
        string text = Encoding.Latin1.GetString(pdf);
        int br = text.LastIndexOf("/ByteRange [0 ", StringComparison.Ordinal);
        int lt = text.IndexOf("/Contents <", br, StringComparison.Ordinal) + 10;
        int gt = text.IndexOf('>', lt);
        long[] range = [0, lt, gt + 1, pdf.Length - (gt + 1)];
        string old = "0 0000000000 0000000000 0000000000";
        string now = string.Join(" ", range.Select(v => v.ToString(CultureInfo.InvariantCulture))).PadRight(old.Length);
        var bytes = (byte[])pdf.Clone();
        Latin(now).CopyTo(bytes, br + "/ByteRange [".Length);
        Directory.CreateDirectory(work);
        string content = Path.Combine(work, "content.bin"), der = Path.Combine(work, "sig.der");
        File.WriteAllBytes(content, [.. bytes[..lt], .. bytes[(gt + 1)..]]);
        var args = new List<string> { "cms", "-sign", "-binary", "-md", "sha256", "-in", content, "-signer", certPem, "-inkey", keyPem, "-outform", "DER", "-out", der };
        if (chainPem is not null) args.AddRange(["-certfile", chainPem]);
        var psi = new System.Diagnostics.ProcessStartInfo(OpenSsl) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(psi)!)
        {
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException("openssl cms -sign: " + err);
        }
        string hex = Convert.ToHexString(File.ReadAllBytes(der));
        if (hex.Length > SigHexLength) throw new InvalidOperationException("signature too long");
        Latin(hex.PadRight(SigHexLength, '0')).CopyTo(bytes, lt + 1);
        return bytes;
    }

    private sealed record Signer(string Cert, string Key, string? Chain);

    /// <summary>A one-page A4 document with an invisible signature field, signed (optionally a text field too).</summary>
    private sealed class SignedDoc
    {
        public readonly Doc D = new();
        public int Page, Content, Acro;
        public readonly List<int> Fields = [], Annots = [];
        public string Fonts = $"/F1 {Helv}";
        public byte[] Bytes = [];

        public SignedDoc(string title, Func<SignedDoc, IEnumerable<int>>? fields = null)
        {
            Page = D.O.Reserve();
            Content = D.O.AddStream("", TextLines("F1", 18, (60, 760, title), (60, 720, "Leaf Studio test document (S6.83i2)")));
            if (fields is not null) foreach (int f in fields(this)) { Fields.Add(f); Annots.Add(f); }
            Acro = D.O.Reserve();
            D.Kids.Add(Page);
            D.CatalogExtra = $" /AcroForm {Acro} 0 R";
        }

        public int AddSigField(string name, string reason)
        {
            int v = D.O.Add(SigDict(reason));
            int f = D.O.Add($"<< /Type /Annot /Subtype /Widget /FT /Sig /T {Lit(name)} /V {v} 0 R /Rect [0 0 0 0] /F 132 /P {Page} 0 R >>");
            Fields.Add(f); Annots.Add(f);
            return f;
        }

        public void Write()
        {
            D.SetPage(Page, 595, 842, Content, Fonts, $" /Annots [{string.Join(" ", Annots.Select(a => a + " 0 R"))}]");
            D.O.Set(Acro, $"<< /Fields [{string.Join(" ", Fields.Select(a => a + " 0 R"))}] /SigFlags 3 /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv {D.O.Add(Helv)} 0 R >> >> >>");
        }
    }

    private static byte[] SignedOnce(string title, Signer s, string work, Func<SignedDoc, IEnumerable<int>>? fields = null)
    {
        var doc = new SignedDoc(title, fields);
        doc.AddSigField("Signature1", "Leaf Studio test");
        doc.Write();
        return SignLast(doc.D.Bytes(), s.Cert, s.Key, s.Chain, work);
    }

    private static (byte[] Signed, SignedDoc Doc) SignedOnceDoc(string title, Signer s, string work)
    {
        var doc = new SignedDoc(title);
        doc.AddSigField("Signature1", "Leaf Studio test");
        doc.Write();
        return (SignLast(doc.D.Bytes(), s.Cert, s.Key, s.Chain, work), doc);
    }

    // ---------------------------------------------------------------- certificates (TEST ONLY)
    private static X509Certificate2 MakeCert(string cn, AsymmetricAlgorithm key, X509Certificate2? issuer, bool ca,
        X509KeyUsageFlags usage, DateTimeOffset from, DateTimeOffset to, byte serial)
    {
        string subject = $"CN={cn} (TEST ONLY), O=Leaf Studio tests";
        CertificateRequest req = key is RSA rsa
            ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        if (issuer is null) return req.CreateSelfSigned(from, to);
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(issuer, true, false));
        using var issuerKey = issuer.GetRSAPrivateKey()!;
        using var cert = req.Create(issuer.SubjectName, X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1), from, to, [0x53, 0x83, 0x12, serial]);
        return key is RSA r ? cert.CopyWithPrivateKey(r) : cert.CopyWithPrivateKey((ECDsa)key);
    }

    private static string KeyPem(X509Certificate2 c) =>
        (c.GetRSAPrivateKey() as AsymmetricAlgorithm ?? c.GetECDsaPrivateKey())!.ExportPkcs8PrivateKeyPem();

    private static void SavePem(string path, params X509Certificate2[] certs) =>
        File.WriteAllText(path, string.Concat(certs.Select(c => c.ExportCertificatePem() + "\n")));

    /// <summary>--make-s83i2 &lt;folder&gt;: writes every file into &lt;folder&gt;/src (signing keys only in &lt;folder&gt;/work, not kept).</summary>
    private static int MakeS83i2(string folder)
    {
        string src = Path.Combine(folder, "src"), work = Path.Combine(folder, "work");
        Directory.CreateDirectory(Path.Combine(src, "a2-ca"));
        Directory.CreateDirectory(work);
        var day = MakeNow;
        using var caKey = RSA.Create(2048);
        var ca = MakeCert("Leaf Test Root CA", caKey, null, true, X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, day.AddDays(-1), day.AddYears(30), 1);
        var sign = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation;
        using var k1 = RSA.Create(2048);
        using var k2 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var k3 = RSA.Create(2048);
        using var k4 = RSA.Create(2048);
        using var k5 = RSA.Create(2048);
        using var k6 = RSA.Create(2048);
        using var k7 = RSA.Create(2048);
        var rsaCert = MakeCert("Chen Mei", k1, ca, false, sign, day.AddDays(-1), day.AddYears(10), 2);
        var ecCert = MakeCert("Lin Wei", k2, ca, false, sign, day.AddDays(-1), day.AddYears(10), 3);
        var expired = MakeCert("Expired Signer", k3, ca, false, sign, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero), 4);
        var usage = MakeCert("Key Usage Without Signature", k4, ca, false, X509KeyUsageFlags.KeyEncipherment, day.AddDays(-1), day.AddYears(10), 5);
        var noKey = MakeCert("No Private Key", k5, ca, false, sign, day.AddDays(-1), day.AddYears(10), 6);
        var self = MakeCert("Self Signed", k6, null, false, sign, day.AddDays(-1), day.AddYears(10), 7);
        var second = MakeCert("Leaf Test Second CA", k7, null, true, X509KeyUsageFlags.KeyCertSign, day.AddDays(-1), day.AddYears(30), 8);

        var passwords = new JsonObject();
        void Pfx(string name, X509Certificate2 cert, bool withKey, string password)
        {
            // as the engine repo's: the signer and the test CA in one file (no key: the certificate alone)
            byte[] data = withKey
                ? new X509Certificate2Collection { X509CertificateLoader.LoadCertificate(ca.RawData), cert }.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password)!
                : new X509Certificate2Collection { X509CertificateLoader.LoadCertificate(cert.RawData) }.ExportPkcs12(Pkcs12ExportPbeParameters.Pbes2Aes256Sha256, password)!;
            File.WriteAllBytes(Path.Combine(src, name), data);
            passwords[name] = new JsonObject
            {
                ["password"] = password, ["sha256"] = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant(),
                ["subject"] = cert.Subject, ["note"] = "TEST ONLY: made by Collection.Tests --make-s83i2 (S6.83i2)",
            };
        }
        Pfx("a6-rsa.pfx", rsaCert, true, "leaf-test-rsa");
        Pfx("a6-ec.pfx", ecCert, true, "leaf-test-ec");
        Pfx("a6-expired.pfx", expired, true, "leaf-test-expired");
        Pfx("a6-usage.pfx", usage, true, "leaf-test-usage");
        Pfx("a6-nokey.pfx", noKey, false, "leaf-test-nokey");
        File.WriteAllText(Path.Combine(src, "expected_a6.json"), new JsonObject { ["pfx"] = passwords }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
        SavePem(Path.Combine(src, "a2-ca", "ca.pem"), ca);
        SavePem(Path.Combine(src, "two.pem"), ca, second);
        SavePem(Path.Combine(src, "outside.pem"), second);
        File.WriteAllBytes(Path.Combine(src, "self.der"), self.RawData);
        File.WriteAllBytes(Path.Combine(src, "self.cer"), self.RawData);

        Signer Keys(string name, X509Certificate2 c, bool chain)
        {
            string cert = Path.Combine(work, name + ".pem"), key = Path.Combine(work, name + ".key");
            SavePem(cert, c);
            File.WriteAllText(key, KeyPem(c));
            return new Signer(cert, key, chain ? Path.Combine(src, "a2-ca", "ca.pem") : null);
        }
        var sRsa = Keys("rsa", rsaCert, true);
        var sEc = Keys("ec", ecCert, true);
        var sSelf = Keys("self", self, false);

        void Save(string name, byte[] data) => File.WriteAllBytes(Path.Combine(src, name), data);
        Save("gen-a5-source.pdf", PlainPages(2, 420, 595, "A5 source"));
        Save("gen-a5-pages-33.pdf", PlainPages(33, 420, 595, "33 pages"));
        Save("gen-a4-source.pdf", TaggedA4());
        Save("gen-review-thread.pdf", ReviewThread());
        Save("gen-a5b-form.pdf", Form(""));
        Save("gen-a5b-form-aa.pdf", Form("aa"));
        Save("gen-a5b-form-xfa.pdf", Form("xfa"));
        Save("gen-a5d-courier.pdf", CourierPage(""));
        Save("gen-a5d-rotated.pdf", CourierPage("rotated"));
        Save("gen-a5d-helvetica.pdf", CourierPage("helvetica"));
        Save("gen-a5d-courier-annot.pdf", CourierPage("annot"));
        Save("password.pdf", Encrypted("leaf-open", "leaf-owner", -4));
        Save("gen-no-copy.pdf", Encrypted("", "leaf-owner", -20));
        Save("decor-signature.pdf", DecorSignature());
        Save("gen-sig-rsa-valid.pdf", SignedOnce("Signed by Chen Mei (TEST ONLY)", sRsa, Path.Combine(work, "1")));
        Save("gen-sig-self-signed.pdf", SignedOnce("Signed by a self-signed certificate (TEST ONLY)", sSelf, Path.Combine(work, "2")));
        Save("gen-form-kinds.pdf", SignedOnce("A signed form (TEST ONLY)", sRsa, Path.Combine(work, "3"), doc =>
        [
            doc.D.O.Add($"<< /Type /Annot /Subtype /Widget /Rect [150 600 350 620] /P {doc.Page} 0 R /F 4 /FT /Tx /T (full_name) /V () /DA (/Helv 12 Tf 0 g) >>"),
            doc.D.O.Add($"<< /Type /Annot /Subtype /Widget /Rect [150 560 350 580] /P {doc.Page} 0 R /F 4 /FT /Tx /T (email) /V () /DA (/Helv 12 Tf 0 g) >>"),
        ]));
        {
            // modified after: a later revision changes the page text
            var (signed, doc) = SignedOnceDoc("Signed, then changed (TEST ONLY)", sRsa, Path.Combine(work, "4"));
            int c2 = doc.D.O.AddStream("", TextLines("F1", 18, (60, 760, "Signed, then changed (TEST ONLY)"), (60, 680, "This line was added after the signature.")));
            doc.Content = c2;
            doc.Write();
            Save("gen-sig-modified-after.pdf", AppendRevision(signed, doc.D.O, [c2, doc.Page, doc.Acro, doc.D.O.Next - 1], doc.D.Catalog));
        }
        {
            // two signatures: the second revision adds another signature field, signed over the whole file
            var (signed, doc) = SignedOnceDoc("Two signatures (TEST ONLY)", sRsa, Path.Combine(work, "5"));
            int first = doc.D.O.Next;
            doc.AddSigField("Signature2", "Second signer");
            doc.Write();
            var changed = Enumerable.Range(first, doc.D.O.Next - first).Append(doc.Page).Append(doc.Acro);
            Save("gen-sig-two.pdf", SignLast(AppendRevision(signed, doc.D.O, changed, doc.D.Catalog), sEc.Cert, sEc.Key, sEc.Chain, Path.Combine(work, "6")));
        }
        {
            var doc = new SignedDoc("An empty signature field (TEST ONLY)");
            int f = doc.D.O.Add($"<< /Type /Annot /Subtype /Widget /FT /Sig /T (EmptySignature) /Rect [360 60 560 120] /F 4 /P {doc.Page} 0 R >>");
            doc.Fields.Add(f); doc.Annots.Add(f);
            doc.Write();
            Save("gen-unsigned-signature-field.pdf", doc.D.Bytes());
        }
        Directory.Delete(work, true);
        File.WriteAllText(Path.Combine(src, "README.md"),
            "# S6.83i2 test files (TEST ONLY)\n\nMade once by `DuplexScanPDF.Collection.Tests --make-s83i2 <folder>` (app/Collection.Tests/Program.S83i2Make.cs).\n" +
            "They replace the engine repo's fixtures (the old environment is gone). The certificates, keys and passwords are for these tests only\n" +
            "and must never be trusted anywhere else.\n");
        Console.WriteLine("S6.83i2 files written: " + src);
        return 0;
    }
}
