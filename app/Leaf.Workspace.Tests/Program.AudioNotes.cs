using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

/// <summary>S6.19 WS91-WS94 (spec _handoff/S6_19_AUDIO_SPEC_zh_TW.md A3, A4, A6, A8 A): an audio file put in a note (a
/// streamed copy, checked again; FILE_CHANGED when changed), its clip saved and checked, and the line the exports write
/// for it (Markdown, HTML, plain text, Word; Excel unchanged).</summary>
internal static partial class Program
{
    /// <summary>A project with a folder holding <paramref name="name"/> = <paramref name="bytes"/>, listed.</summary>
    private static (WorkspaceService S, ProjectId Project, RootInfo Root, string Folder) AudioProject(string name, byte[] bytes)
    {
        var (s, _) = OpenWithOcr();
        var (project, _, _, _) = E2EProject(s);
        string folder = NewDir("audio-in");
        File.WriteAllBytes(Path.Combine(folder, name), bytes);
        var root = Ok(s.AddFolder(project, folder), "audio folder");
        return (s, project, root, folder);
    }

    private static FileEntry AudioEntry(WorkspaceService s, RootInfo root, string name) =>
        Ok(s.Files(root.Id), "list").Entries.Single(e => e.Name == name);

    // ------------------------------------------------------------------ WS91 插入: a streamed copy (A3, A4 A)

    private static void WS91AudioCommit()
    {
        byte[] wave = AudioWave();
        var (s, project, root, folder) = AudioProject("會議.wav", wave);
        using var service = s;
        var preview = Ok(s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "會議.wav")), "prepare");
        Eq(ImportKind.Audio, preview.Kind, "an audio file");
        Eq(new AudioFacts("wav", "audio/wav", 2500, 16000, 1, false), preview.Audio, "its header");
        Eq(0, preview.Bytes.Length, "the file is not read into memory (A4 A)");
        var blocks = Ok(s.Notes.CommitImport(preview, null), "commit");
        var block = blocks.Single();
        Eq("audio", block.Kind, "one audio block");
        Eq(Guid.Empty == AudioText.ArtifactOf(block), false, "names an artifact");
        Eq(((long?)null, (long?)null), AudioText.Clip(block), "the whole file");
        var info = Ok(s.Notes.AudioInfo(block), "audio info");
        Eq("會議.wav", info.Artifact.FileName, "the file name");
        Eq("audio/wav", info.Artifact.MediaType, "the media type");
        Eq(Sha(Path.Combine(folder, "會議.wav")), info.Artifact.Sha256, "the artifact is the file");
        Eq((long)wave.Length, info.Artifact.Length, "all of it");
        Eq(2500L, info.Facts.DurationMs, "its length read again from the artifact");
        string copy = Ok(s.OpenArtifact(info.Artifact.Id), "the playing copy");
        Eq(Sha(Path.Combine(folder, "會議.wav")), Sha(copy), "the copy is checked");

        // changed between showing and 插入: refused (the person sees what goes in)
        var again = Ok(s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "會議.wav")), "prepare again");
        File.WriteAllBytes(Path.Combine(folder, "會議.wav"), AudioWave(dataSize: 64000, physicalSize: 64000));
        Code(LeafErrors.FileChanged, s.Notes.CommitImport(again, null), "changed after it was shown");
        // a file that is not what its name says is not offered as audio
        File.WriteAllBytes(Path.Combine(folder, "fake.mp3"), AudioWave());
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "fake.mp3")), "a WAV named .mp3", "mismatch");

        // agy's review (S6.19): the parser's fixes
        RefuseAudio(AudioWave(encoding: 0xfffe), ".wav", "not_audio", "EXTENSIBLE without its SubFormat");
        Eq(2500L, Ok(ProbeAudio(AudioExtensible(1), ".wav"), "EXTENSIBLE PCM").DurationMs, "EXTENSIBLE PCM plays");
        RefuseAudio(AudioExtensible(2), ".wav", "not_audio", "EXTENSIBLE ADPCM");
        Eq(2499L, Ok(ProbeAudio(AudioWave(dataSize: 79999, physicalSize: 79999), ".wav"), "odd last chunk, no pad byte").DurationMs, "the missing pad byte is accepted");
        RefuseAudio(AudioM4a(duration: uint.MaxValue), ".m4a", "not_audio", "mvhd v0 length not known");
        byte[] bigType = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bigType, 100u << 20);
        "ftypM4A "u8.CopyTo(bigType.AsSpan(4));
        using (var huge = new AudioHeaderStream(bigType, 200L << 20))
            Code(LeafErrors.ArtifactFormat, AudioImport.Probe(huge, ".m4a"), "a 100 MB file type box is not read", "not_audio");
    }

    /// <summary>A WAVE_FORMAT_EXTENSIBLE WAV (40-byte fmt) whose SubFormat starts with <paramref name="subFormat"/>.</summary>
    private static byte[] AudioExtensible(ushort subFormat)
    {
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write("RIFF"u8); w.Write(4u + 48 + 8 + 80000); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(40u); w.Write((ushort)0xfffe); w.Write((ushort)1); w.Write(16000u); w.Write(32000u); w.Write((ushort)2); w.Write((ushort)16);
        w.Write((ushort)22); w.Write((ushort)16); w.Write(4u); w.Write(subFormat); w.Write(new byte[14]);
        w.Write("data"u8); w.Write(80000u); w.Write(new byte[80000]);
        return bytes.ToArray();
    }

    // ------------------------------------------------------------------ WS92 the clip (A6 A)

    private static void WS92AudioClip()
    {
        var (s, project, root, _) = AudioProject("a.wav", AudioWave());
        using var service = s;
        var audio = Ok(s.Notes.CommitImport(Ok(s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "a.wav")), "prepare"), null), "commit").Single();
        var note = Ok(s.Notes.Create(project, "錄音", [audio]), "a note with audio");
        var stored = note.Document.Blocks[0];
        var clipped = NoteEditing.WithClip(stored, 500, 1500);
        Eq(stored.Id, clipped.Id, "the same block");
        Eq(NoteEditing.Text(stored, "artifact_ref"), NoteEditing.Text(clipped, "artifact_ref"), "the same file");
        var saved = Ok(s.Notes.Save(note.Id, note.Revision, [clipped]), "the clip saved");
        Eq(((long?)500, (long?)1500), AudioText.Clip(Ok(s.Notes.Open(note.Id), "open").Document.Blocks[0]), "read back");
        Code(LeafErrors.BlockInvalid, s.Notes.Save(note.Id, saved.Revision, [NoteEditing.WithClip(stored, 1500, 500)]), "the end before the start");
        var cleared = NoteEditing.WithClip(clipped, null, null);
        True(cleared.Data["start_ms"] is null && cleared.Data["end_ms"] is null, "清除片段 removes both");
        Ok(s.Notes.Save(note.Id, saved.Revision, [cleared]), "cleared saved");
        Eq(((long?)null, (long?)2000), AudioText.Clip(NoteEditing.WithClip(stored, null, 2000)), "only an end");
        Eq((long?)0, AudioText.Clip(NoteEditing.WithClip(stored, -5, null)).Start, "never below 0");
    }

    // ------------------------------------------------------------------ WS93 the export line (A8 A)

    private static void WS93AudioExportText()
    {
        var (s, project, root, _) = AudioProject("會議.wav", AudioWave());
        using var service = s;
        var audio = Ok(s.Notes.CommitImport(Ok(s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "會議.wav")), "prepare"), null), "commit").Single();
        var note = Ok(s.Notes.Create(project, "會議紀錄", [NoteEditing.Paragraph(null, "見 [0:01]"), NoteEditing.WithClip(audio, 1000, 2000)]), "a note");
        var rw = Ok(s.AddFolder(project, NewDir("audio-out"), RootAccess.ReadWrite), "a read_write folder");
        using var driver = new Driver(s);
        const string line = "〔音訊：會議.wav，長度 0:02，片段 0:01～0:02〕";
        string md = File.ReadAllText(ExportToEnd(s, driver, project, note.Id, "markdown", rw));
        True(md.Contains("〔音訊：會議.wav，長度 0:02，片段 0:01～0:02〕", StringComparison.Ordinal), "Markdown: " + md);
        True(md.Contains("見 [0:01]", StringComparison.Ordinal) || md.Contains("見 \\[0:01\\]", StringComparison.Ordinal), "the time stays as written");
        string html = File.ReadAllText(ExportToEnd(s, driver, project, note.Id, "html", rw));
        True(html.Contains("<p>" + line + "</p>", StringComparison.Ordinal), "HTML: a paragraph");
        string plain = File.ReadAllText(ExportToEnd(s, driver, project, note.Id, "plain", rw));
        True(plain.Contains(line, StringComparison.Ordinal), "plain text");
        Eq("1.2.0", NoteExportTool.Version, "the tool's version moved with its output (S6.18's lesson)");
        // a name with Markdown's characters is escaped; HTML's are escaped
        var block = NoteEditing.Audio(ArtifactId.FromGuid(Guid.NewGuid()));
        var labels = new Dictionary<Guid, string> { [AudioText.ArtifactOf(block)!.Value] = "a*b<c>.mp3，長度 0:05" };
        Eq(@"〔音訊：a\*b\<c\>.mp3，長度 0:05〕", NoteExportTool.Render(new BlockDocument([block]), CopyFormat.Markdown, null, null, labels).Trim(), "Markdown escapes");
        Eq("<p>〔音訊：a*b&lt;c&gt;.mp3，長度 0:05〕</p>", NoteExportTool.Render(new BlockDocument([block]), CopyFormat.Html, null, null, labels).Trim(), "HTML escapes");
        Eq("〔音訊〕", NoteExportTool.Render(new BlockDocument([block]), CopyFormat.PlainText).Trim(), "without a label: only 〔音訊〕");
    }

    // ------------------------------------------------------------------ WS94 Word, and Excel unchanged (A8 A)

    private static void WS94AudioExportOffice()
    {
        var (s, project, root, _) = AudioProject("會議.wav", AudioWave());
        using var service = s;
        var audio = Ok(s.Notes.CommitImport(Ok(s.Notes.PrepareImport(project, root.Id, AudioEntry(s, root, "會議.wav")), "prepare"), null), "commit").Single();
        var note = Ok(s.Notes.Create(project, "紀錄", [NoteEditing.Heading(null, "會議", 1), audio, NoteEditing.Table(null, ["項目"], [["甲"]])]), "a note");
        var rw = Ok(s.AddFolder(project, NewDir("audio-office"), RootAccess.ReadWrite), "a read_write folder");
        using var driver = new Driver(s);
        var back = Ok(OfficeImport.Docx(File.ReadAllBytes(ExportToEnd(s, driver, project, note.Id, "docx", rw))), "Word reads back");
        True(back.Blocks.Any(b => b.Kind == "paragraph" && NoteEditing.Text(b, "text") == "〔音訊：會議.wav，長度 0:02〕"), "Word: the audio line");
        byte[] xlsx = File.ReadAllBytes(ExportToEnd(s, driver, project, note.Id, "xlsx", rw));
        Eq("會議", string.Join(",", Ok(OfficeImport.XlsxSheets(xlsx), "sheets")), "Excel: only the table (unchanged)");
        Eq("甲", Ok(OfficeImport.Xlsx(xlsx, 0), "sheet").Blocks.Single().Data["rows"]![0]![0]!.GetValue<string>(), "its cell");
    }
}
