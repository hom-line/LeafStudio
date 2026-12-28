// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Multi-modal asset routing classification for files opened in Leaf Stem's unified tab viewer.
/// Non-text binary assets are never loaded into a plain TextBox.
/// </summary>
public enum AssetPreviewKind
{
    TextCode,
    Image,
    MatlabMat,
    MatlabFig,
    OfficeWord,
    OfficeExcel,
    OfficePowerPoint,
    OfficeVisio,
    CsvTable,
    MediaVideoAudio,
    PdfDocument,
    Notebook,
    GgufModel,
    BinaryHex,
    ZipArchive,
    BinaryUnsupported
}

public static class AssetPreviewClassifier
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif", ".ico", ".svg"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".wmv"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".ogg"
    };

    private static readonly HashSet<string> BinaryHexExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bin", ".dat", ".dll", ".exe", ".pdb", ".obj", ".lib", ".so", ".dylib", ".sqlite", ".db"
    };

    private static readonly HashSet<string> BinaryUnsupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".tar", ".gz"
    };

    public static AssetPreviewKind Classify(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            return AssetPreviewKind.TextCode;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ImageExtensions.Contains(ext)) return AssetPreviewKind.Image;
        if (ext == ".mat") return AssetPreviewKind.MatlabMat;
        if (ext == ".fig") return AssetPreviewKind.MatlabFig;
        if (ext == ".docx") return AssetPreviewKind.OfficeWord;
        if (ext == ".xlsx") return AssetPreviewKind.OfficeExcel;
        if (ext == ".pptx") return AssetPreviewKind.OfficePowerPoint;
        if (ext is ".vsdx" or ".vsd") return AssetPreviewKind.OfficeVisio;
        if (ext is ".csv" or ".tsv") return AssetPreviewKind.CsvTable;
        if (VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext)) return AssetPreviewKind.MediaVideoAudio;
        if (ext == ".pdf") return AssetPreviewKind.PdfDocument;
        if (ext == ".ipynb") return AssetPreviewKind.Notebook;
        if (ext == ".gguf") return AssetPreviewKind.GgufModel;
        if (BinaryHexExtensions.Contains(ext)) return AssetPreviewKind.BinaryHex;
        if (ext == ".zip") return AssetPreviewKind.ZipArchive;
        if (BinaryUnsupportedExtensions.Contains(ext)) return AssetPreviewKind.BinaryUnsupported;

        return AssetPreviewKind.TextCode;
    }

    public static bool IsAudioFile(string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath) && AudioExtensions.Contains(Path.GetExtension(filePath));

    public static bool IsVideoFile(string? filePath) =>
        !string.IsNullOrWhiteSpace(filePath) && VideoExtensions.Contains(Path.GetExtension(filePath));

    public static bool IsBinaryAsset(AssetPreviewKind kind) => kind != AssetPreviewKind.TextCode;

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
