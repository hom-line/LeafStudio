namespace DuplexScanPDF.Notes;

/// <summary>S4.10 R6 (D145 A): a message the notes centre shows on screen. Notes.Core does not know the interface
/// language: it keeps the Chinese text it always had (<see cref="Zh"/>, unchanged, so Chinese screens and the existing
/// tests see exactly the old words) and adds a stable <see cref="Key"/> with its <see cref="Args"/> (file names, page
/// numbers, sizes - never translated), which Notes.UI looks up in its text table (<c>NotesText</c>) for English.</summary>
public sealed record NoteMessage(string Key, string Zh, IReadOnlyList<string> Args)
{
    public static NoteMessage Of(string key, string zh, params string[] args) => new(key, zh, args);
}
