using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DuplexScanPDF.Update;

/// <summary>S6.83p (U4 A) and S6.83q (Q10 A): what the release key signs, ECDSA P-256 with SHA-256 (the signature as r‖s, Base64):
/// these lines in UTF-8. v2 adds whether the version changes how the data is kept (nothing was released with v1).</summary>
public static class UpdateSignature
{
    public const string Head = "leaf-update-v2";

    public static byte[] Bytes(string version, string file, long size, string sha256, bool dataChange) =>
        Encoding.UTF8.GetBytes(string.Join('\n', Head, version, file, size.ToString(CultureInfo.InvariantCulture), sha256, dataChange ? "data-change" : "no-data-change"));

    public static bool Verify(string? publicKey, string? signature, string version, string file, long size, string sha256, bool dataChange)
    {
        if (string.IsNullOrWhiteSpace(publicKey) || string.IsNullOrWhiteSpace(signature)) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey.Trim()), out _);
            if (key.KeySize != 256) return false;
            return key.VerifyData(Bytes(version, file, size, sha256, dataChange), Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return false; }
    }

    /// <summary>SHA-256 (lower-case hex) and the length of a file.</summary>
    public static (string Sha256, long Size) Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return (Convert.ToHexStringLower(SHA256.HashData(stream)), stream.Length);
    }
}
