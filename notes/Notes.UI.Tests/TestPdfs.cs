using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DuplexScanPDF.Notes.UI.Tests;

/// <summary>S6.83i (I1 A, the user 2026-12-25): the old environment (C:\DSPDF, with the engine's test PDFs) no longer
/// exists, so the PDFs the desktop smokes need are written here on the spot: plain pages of a given size with Helvetica
/// text and a few shapes, one needing a password (RC4 40-bit, the standard security handler, revision 2), one broken.
/// The same name always gives the same bytes.</summary>
internal static class TestPdfs
{
    public const string UserPassword = "leaf-test";

    private static readonly (double W, double H) A3 = (842, 1191), A4 = (595, 842), A5 = (420, 595);

    /// <summary>Writes the stand-in for <paramref name="name"/> (a name of the old engine test files) to <paramref name="path"/>.</summary>
    public static void Write(string name, string path)
    {
        byte[] bytes = name switch
        {
            "gen-a3-pages.pdf" => Pages(3, A3, "A3"),
            "gen-a4-source.pdf" => Pages(2, A4, "A4 source"),
            "gen-a5-source.pdf" => Pages(2, A5, "A5 source"),
            "pages-12.pdf" => Pages(12, A4, "twelve pages"),
            "gen-a5d-helvetica.pdf" => Pages(1, A5, "HELLO HELVETICA"),
            "decor-rich.pdf" => Pages(1, A4, "decorations", rich: true),
            "high-pages.pdf" => Pages(150, A5, "many pages"),
            "gen-a5-pages-33.pdf" => Pages(33, A5, "thirty-three pages"),
            "decor-encrypted.pdf" => Pages(1, A4, "locked", password: UserPassword),
            "decor-broken.pdf" => Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R\nthis file is cut off here"),
            _ => throw new ArgumentException("no stand-in for " + name),
        };
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>A PDF of <paramref name="count"/> pages: each has its number, <paramref name="label"/> and a frame.</summary>
    public static byte[] Pages(int count, (double W, double H) size, string label, bool rich = false, string? password = null)
    {
        // objects: 1 catalog, 2 pages, 3 font, then a page and its content per page
        var bodies = new List<byte[]>();
        int pageObj(int i) => 4 + 2 * i;
        var kids = string.Join(" ", Enumerable.Range(0, count).Select(i => $"{pageObj(i)} 0 R"));
        bodies.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        bodies.Add(Ascii($"<< /Type /Pages /Kids [{kids}] /Count {count} >>"));
        bodies.Add(Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        byte[] id = MD5.HashData(Encoding.UTF8.GetBytes($"leaf-test|{count}|{size.W}x{size.H}|{label}|{rich}|{password}"));
        byte[]? fileKey = password is null ? null : FileKey(password, id);
        for (int i = 0; i < count; i++)
        {
            string w = N(size.W), h = N(size.H);
            bodies.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /Font << /F1 3 0 R >> >> /Contents {pageObj(i) + 1} 0 R >>"));
            var c = new StringBuilder();
            c.Append(CultureInfo.InvariantCulture, $"0.2 0.4 0.3 RG 2 w 20 20 {N(size.W - 40)} {N(size.H - 40)} re S\n");
            if (rich)
                c.Append("0.9 0.6 0.2 rg 60 60 120 80 re f\n0.2 0.5 0.9 rg 200 60 m 260 160 l 320 60 l f\n0 0 0 RG 1 w 60 200 m 400 260 l S\n");
            c.Append(CultureInfo.InvariantCulture, $"BT /F1 24 Tf 0 0 0 rg 48 {N(size.H - 80)} Td ({Escape(label)}) Tj 0 -36 Td (Page {i + 1} of {count}) Tj ET\n");
            byte[] data = Ascii(c.ToString());
            if (fileKey is not null) data = Rc4(ObjectKey(fileKey, pageObj(i) + 1), data);
            bodies.Add([.. Ascii($"<< /Length {data.Length} >>\nstream\n"), .. data, .. Ascii("\nendstream")]);
        }
        string? encrypt = null;
        if (password is not null)
        {
            byte[] o = OwnerValue(password + "-owner", password), u = Rc4(fileKey!, Pad);
            bodies.Add(Ascii($"<< /Filter /Standard /V 1 /R 2 /Length 40 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P {Permissions} >>"));
            encrypt = $" /Encrypt {bodies.Count} 0 R";
        }

        var pdf = new MemoryStream();
        pdf.Write(Ascii("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n"));
        var offsets = new List<long>();
        for (int n = 0; n < bodies.Count; n++)
        {
            offsets.Add(pdf.Position);
            pdf.Write(Ascii($"{n + 1} 0 obj\n"));
            pdf.Write(bodies[n]);
            pdf.Write(Ascii("\nendobj\n"));
        }
        long xref = pdf.Position;
        var x = new StringBuilder($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) x.Append(CultureInfo.InvariantCulture, $"{off:0000000000} 00000 n \n");
        string hex = Convert.ToHexString(id);
        x.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {bodies.Count + 1} /Root 1 0 R{encrypt} /ID [<{hex}> <{hex}>] >>\nstartxref\n{xref}\n%%EOF\n");
        pdf.Write(Ascii(x.ToString()));
        return pdf.ToArray();
    }

    // ------------------------------------------------------------------ the standard security handler, revision 2
    private const int Permissions = -44;          // print allowed, modifying and copying not

    private static readonly byte[] Pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");

    private static byte[] Padded(string password)
    {
        var b = Encoding.Latin1.GetBytes(password);
        return [.. b.Take(32), .. Pad.Take(32 - Math.Min(32, b.Length))];
    }

    private static byte[] OwnerValue(string owner, string user) => Rc4(MD5.HashData(Padded(owner))[..5], Padded(user));

    private static byte[] FileKey(string user, byte[] id)
    {
        // the O value must be known first: it is computed from the owner password, which is the user's plus "-owner"
        byte[] o = OwnerValue(user + "-owner", user);
        byte[] p = BitConverter.GetBytes(Permissions);
        return MD5.HashData([.. Padded(user), .. o, .. p, .. id])[..5];
    }

    private static byte[] ObjectKey(byte[] fileKey, int obj) =>
        MD5.HashData([.. fileKey, (byte)obj, (byte)(obj >> 8), (byte)(obj >> 16), 0, 0])[..Math.Min(fileKey.Length + 5, 16)];

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255;
            j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            output[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
        }
        return output;
    }

    private static byte[] Ascii(string text) => Encoding.Latin1.GetBytes(text);

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
}
