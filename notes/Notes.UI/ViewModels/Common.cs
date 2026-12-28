using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>Plain INotifyPropertyChanged base (no MVVM package).</summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Re-reads every bound property (PropertyChanged with an empty name).</summary>
    protected void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>S4.10 R6: the notes centre's view models (the shell's view models also use <see cref="ViewModelBase"/>
/// and keep their own language handling).</summary>
public abstract class NotesViewModelBase : ViewModelBase
{
    private string _language = DuplexScanPDF.Dsp.ShellText.Zh;

    /// <summary>S4.10 R6 (D146 A): the interface language (<c>zh-TW</c> or <c>en-US</c>). Changing it re-reads every
    /// bound property (PropertyChanged with an empty name), so texts change in place and nothing else is lost; a
    /// view model with children passes the language on in <see cref="OnLanguageChanged"/>.</summary>
    public string Language
    {
        get => _language;
        set
        {
            if (_language == value) return;
            _language = value;
            NotifyLanguageChanged();
        }
    }

    protected virtual void NotifyLanguageChanged()
    {
        OnLanguageChanged();
        RaiseAll();
    }

    protected virtual void OnLanguageChanged() { }

    /// <summary>Texts for XAML: <c>{Binding T[key]}</c>.</summary>
    public NotesTexts T => NotesTexts.For(_language);
    public bool IsEnglish => DuplexScanPDF.Dsp.ShellText.EnglishBase(_language);
    /// <summary>The text for <paramref name="key"/> in this view model's language.</summary>
    protected string Tx(string key) => NotesText.Get(_language, key);
    protected string Tx(string key, params object?[] args) => NotesText.Format(_language, key, args);
    protected string TxCount(string key, long n, params object?[] more) => NotesText.Count(_language, key, n, more);
    protected string TxMessage(NoteMessage? message, string fallback = "") => NotesText.Message(_language, message, fallback);

    protected string ErrorLabel(Exception error, string key = "error.operation")
    {
        // These are validation decisions from the notes formats and the recording contract.
        // Keep their accepted wording while excluding filenames, document text and OS error details.
        string? refusal = error switch
        {
            IOException { Message: DuplexScanPDF.Notes.Exchange.NoteExchange.TargetExistsMessage } =>
                Tx("core.export.target_exists"),
            IOException { Message: "Destination must be a new, nonexistent folder; no overwrites." } =>
                Tx("core.restore.destination_exists"),
            IOException { Message: "Restored version already exists." } =>
                Tx("core.restore.version_exists"),
            IOException { Message: "This import output already exists; never overwrite." } =>
                Tx("core.import.output_exists"),
            IOException { Message: "Import source changed after preview; inspect again." } =>
                Tx("core.import.source_changed"),
            InvalidDataException { Message: "Snapshot list changed since preview; inspect again before exchange." } =>
                Tx("core.exchange.snapshots_changed"),
            InvalidDataException { Message: "Clip output must be outside the recording folders (Leaf's and test_notes')." } =>
                Tx("core.audio.clip_inside_recordings"),
            InvalidOperationException { Message: "Stop recording/playback before recycling." } =>
                Tx("core.audio.stop_before_recycling"),
            InvalidDataException { Message: "Vault requires 1–100 Markdown files." } =>
                Tx("core.import.vault_size"),
            InvalidDataException { Message: "Untrusted ZIP path or directory." } =>
                Tx("core.archive.untrusted_path"),
            InvalidDataException { Message: "Unknown or oversize archive entry." } =>
                Tx("core.archive.unknown_entry"),
            InvalidDataException { Message: "SHA-256 mismatch." } =>
                Tx("core.archive.hash_mismatch"),
            InvalidDataException e when e.Message.StartsWith("Source note changed since scan: ", StringComparison.Ordinal) =>
                Tx("core.export.note_changed"),
            ArgumentException { ParamName: "filePath" } e when e.Message.StartsWith("Only .txt export is supported.", StringComparison.Ordinal) =>
                Tx("core.export.txt_only"),
            System.Text.DecoderFallbackException =>
                Tx("core.text.not_utf8"),
            _ => null,
        };
        if (refusal is not null) return refusal;
        DuplexScanPDF.Dsp.Diagnostics.Record(error);
        return DuplexScanPDF.Dsp.ShellText.Get(_language, key);
    }
}

public sealed class RelayCommand(Action<object?> run, Func<object?, bool>? can = null) : ICommand
{
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can is null ? null : _ => can()) { }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => can?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) run(parameter); }
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public enum NotesFilter { All, Recording, Pdf, Recent, Handwritten, Document }
public enum NotesSort { Modified, Title }
