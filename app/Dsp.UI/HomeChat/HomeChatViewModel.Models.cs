namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>A model of the list as it is on this computer: <see cref="Ready"/>: its file is there with the right size; <see cref="Other"/>: a file of
/// that name is there but is not it; <see cref="Part"/>: the bytes of an unfinished download; <see cref="Usable"/>: may be chosen: the program's own (the
/// runtime reads its SHA-256 before it starts), or one whose SHA-256 was read (codex665 #8).</summary>
public sealed record OfficialModel(CatalogModel Model, string Path, bool Ready, bool Other, long Part, bool Usable);

/// <summary>S6.65 (spec _handoff/S6_65_MODEL_DOWNLOAD_SPEC_zh_TW.md): Leaf's own models. Nothing connects unless the person pressed something.</summary>
public sealed partial class HomeChatViewModel
{
    private ModelList? _moreModels;
    private bool _moreRead;
    private CancellationTokenSource? _refreshing;

    /// <summary>The list that came with 更新清單 (this time or before); null: only the program's.</summary>
    public ModelList? MoreModels => _moreModels;

    /// <summary>The models of the list and their files, read off the window's thread.</summary>
    public async Task<IReadOnlyList<OfficialModel>> Official()
    {
        string folder = ModelsFolder;
        string? chat = _chat;
        if (!_moreRead)
        {
            var kept = await Task.Run(() => ModelCatalog.Kept(chat));
            if (!_moreRead) (_moreModels, _moreRead) = (kept, true);
        }
        var more = _moreModels;
        return await Task.Run(() => (IReadOnlyList<OfficialModel>)[.. ModelCatalog.All(more).Select(m =>
        {
            string path = ChatDownloads.ModelPath(m, folder);
            var file = new FileInfo(path);
            bool ready = file.Exists && file.Length == m.SizeBytes && ChatModels.Plain(file) && ChatModels.Gguf(path);
            return new OfficialModel(m, path, ready, file.Exists && !ready, new FileInfo(ChatDownloads.PartPath(m, folder)) is { Exists: true } part ? part.Length : 0,
                ready && (m.BuiltIn || chat is not null && ModelChecks.Has(chat, m.Sha256, file)));
        })]);
    }

    /// <summary>更新清單. Throws <see cref="WebProblem"/>; <see cref="OperationCanceledException"/> when the network was turned off, the page closed or it
    /// was pressed again (codex665 #10, #17: only the last one counts).</summary>
    public async Task<ModelList> RefreshModels()
    {
        if (!Network.Allowed) throw new WebProblem("chat.web.off");
        var make = MakeWeb;
        string? chat = _chat;
        _refreshing?.Cancel();
        var mine = _refreshing = new CancellationTokenSource();
        var cancel = mine.Token;
        var list = await Task.Run(async () => { using var web = make(false); return await ModelCatalog.Refresh(web, chat, cancel).ConfigureAwait(false); }, cancel);
        cancel.ThrowIfCancellationRequested();
        (_moreModels, _moreRead) = (list, true);
        return list;
    }

    /// <summary>下載／繼續 (or 檢查檔案, which needs no network). Null when it started, else the key of why not.</summary>
    public Task<string?> GetModel(CatalogModel m, bool check = false, bool replace = false)
    {
        bool allowed = check || Network.Allowed;
        string folder = ModelsFolder;
        var downloads = Downloads;
        string? chat = _chat;
        downloads.Verified ??= (sha, path) => { if (chat is not null) ModelChecks.Keep(chat, sha, new FileInfo(path)); };
        return Task.Run(() =>
        {
            // codex665 #16: one that is all there only has to be read (RunModel asks again before it connects)
            if (!allowed && (new FileInfo(ChatDownloads.PartPath(m, folder)) is not { Exists: true } part || part.Length != m.SizeBytes)) return "chat.web.off";
            return downloads.StartModel(m, folder, check, replace);
        });
    }

    public Task<bool> ClearModelPart(CatalogModel m)
    {
        string folder = ModelsFolder;
        var downloads = Downloads;
        return Task.Run(() => downloads.ClearPart(m, folder));
    }

    /// <summary>使用這個模型. One that is not the program's is added as the person's own (spec 4.1).</summary>
    public Task<bool> UseOfficial(OfficialModel o)
    {
        if (!o.Usable) return Task.FromResult(false);
        if (!o.Model.BuiltIn && !Prefs.Added(o.Path))
        {
            if (Prefs.ModelFiles.Count >= ChatPrefs.MaxAdded) return Task.FromResult(false);
            Prefs.ModelFiles.Add(o.Path);
        }
        return UseModel(new ChatModelEntry(o.Model.BuiltIn ? o.Model.Filename : o.Path, ChatModels.NameOf(o.Model.Filename), o.Path, o.Model.SizeBytes, o.Model.BuiltIn, true));
    }
}
