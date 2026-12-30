namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.48 (spec 3, N1-N7 A): the network: the master switch and first-use notes, reading a web address into the conversation,
/// the downloader, Hugging Face, cloud models. Nothing here connects unless the person pressed something.</summary>
public sealed partial class HomeChatViewModel
{
    private ChatNetwork? _network;
    private ChatDownloads? _downloads;
    private Task<bool> _networkSaving = Task.FromResult(true);

    /// <summary>The network's own settings (network.json beside the conversations).</summary>
    public ChatNetwork Network => _network ??= ChatNetwork.Load(_chat);

    /// <summary>The chat folder (where the cloud keys are kept).</summary>
    internal string? ChatFolder => _chat;

    /// <summary>A connection: tests give their own (never the internet); <c>true</c>: only this computer (a cloud service on 127.0.0.1).</summary>
    public Func<bool, WebAccess> MakeWeb { get; set; } = loopback => new WebAccess(loopback);

    /// <summary>The downloader's connection (agy648 #7: nothing unpacked on the way).</summary>
    public Func<WebAccess> MakeDownloadWeb { get; set; } = () => new WebAccess(false, decompress: false);

    public ChatDownloads Downloads => _downloads ??= new ChatDownloads(() => MakeDownloadWeb()) { Allowed = () => Network.Allowed };

    /// <summary>Written off the window's thread, one after another.</summary>
    public Task<bool> SaveNetwork()
    {
        string json = Network.ToJson().ToJsonString();
        string? chat = _chat;
        return _networkSaving = _networkSaving.ContinueWith(_ => ChatNetwork.Write(chat, json), TaskScheduler.Default);
    }

    /// <summary>允許 Leaf Studio 上網 (N7 A, off at first). Turned off: a cloud model in use goes back to the local one.</summary>
    public async Task<bool> AllowNetwork(bool on)
    {
        bool was = Network.Allowed;
        Network.Allowed = on;
        if (!on) Downloads.All.Where(d => d.State == "running").ToList().ForEach(d => Downloads.Cancel(d.Id));
        if (!on) _refreshing?.Cancel();
        Raise(false);
        int turn = ++_allowTurn;
        bool saved = await SaveNetwork();
        // codex678 #3: turned on but not saved: stays off (nothing goes online on a switch the file does not have)
        if (!saved && on && !was && turn == _allowTurn) { Network.Allowed = false; Raise(false); }
        return saved;
    }

    private int _allowTurn;

    /// <summary>Whether a feature's first-use note was read (N7 A).</summary>
    public bool Explained(string feature) => Network.Explained.Contains(feature);

    public Task<bool> MarkExplained(string feature)
    {
        Network.Explained.Add(feature);
        return SaveNetwork();
    }

    // ---------------------------------------------------------------- cloud models (N6 A)

    /// <summary>This conversation was sent to (agreed to for) this cloud service.</summary>
    public ChatCloud? CloudUsed { get; private set; }

    /// <summary>The cloud model chosen in the model menu; null: the local one.</summary>
    public CloudModel? CloudNow => Eval is { } e ? e.Cloud : Network.Cloud(Prefs.Model);          // S6.LH6: an evaluation's own

    /// <summary>A cloud model is chosen and this conversation was not yet agreed to for it (asked before the first question, N6 A).</summary>
    public bool CloudNeedsConsent => Eval is null && CloudNow is { } c && CloudUsed?.Host != c.Host;

    /// <summary>The person agreed: this conversation goes to the cloud service chosen (kept in the conversation's file: name and host).</summary>
    public void AgreeCloud()
    {
        if (CloudNow is not { } c) return;
        CloudUsed = new ChatCloud(c.Name, c.Host);
        if (Lines.Count > 0 && !Answering) Save();
        Raise(false);
    }

    public Task<bool> UseCloud(CloudModel c)
    {
        Prefs.Model = c.ModelId;
        KeepCompare();
        Raise(false);
        return SavePrefs();
    }

    /// <summary>Adds or changes a cloud model and its key (an empty key keeps the one there was; <paramref name="forget"/> drops it). Null
    /// when it was kept; else the key of why not.</summary>
    public async Task<string?> SaveCloud(CloudModel c, string? key, bool forget = false)
    {
        if (ChatNetwork.CheckCloud(c.Url) is { } bad) return bad;
        key = key?.Trim();
        if (!WebAccess.KeyOk(key)) return "chat.cloud.keybad";
        // agy648 #2: another service (scheme, host or port) never gets the key that was kept for the one before
        if (string.IsNullOrEmpty(key) && !forget && Network.Clouds.FirstOrDefault(x => x.Id == c.Id) is { } was && !SameService(was.Url, c.Url)) forget = true;
        if (c.Name.Trim().Length is 0 or > ChatNetwork.MaxName || c.Model.Trim().Length is 0 or > 200) return "chat.cloud.fields";
        int at = Network.Clouds.FindIndex(x => x.Id == c.Id);
        if (at < 0 && Network.Clouds.Count >= ChatNetwork.MaxClouds) return "chat.cloud.toomany";
        string? chat = _chat;
        if (forget || !string.IsNullOrEmpty(key))
            if (!await Task.Run(() => ChatNetwork.SetKey(chat, c.Id, forget ? null : key))) return "chat.cloud.keystore";
        var kept = c with { Name = c.Name.Trim(), Url = c.Url.Trim(), Model = c.Model.Trim() };
        if (at < 0) Network.Clouds.Add(kept); else Network.Clouds[at] = kept;
        Raise(false);
        return await SaveNetwork() ? null : "settings.chat.savefailed";
    }

    /// <summary>The same service: scheme, host and port.</summary>
    internal static bool SameService(string a, string b) =>
        Uri.TryCreate(a.Trim(), UriKind.Absolute, out var x) && Uri.TryCreate(b.Trim(), UriKind.Absolute, out var y)
        && x.Scheme == y.Scheme && string.Equals(x.Host, y.Host, StringComparison.OrdinalIgnoreCase) && x.Port == y.Port;

    public async Task<bool> RemoveCloud(string id)
    {
        string? chat = _chat;
        await Task.Run(() => ChatNetwork.SetKey(chat, id, null));
        Network.Clouds.RemoveAll(c => c.Id == id);
        if (Prefs.Model == ChatNetwork.CloudPrefix + id) { Prefs.Model = ""; await SavePrefs(); }
        // agy649 #10: side B gone with it
        if (CompareWith == ChatNetwork.CloudPrefix + id) CompareWith = null;
        KeepCompare();
        Raise(false);
        return await SaveNetwork();
    }

    /// <summary>The last 4 characters of a cloud model's key ("" when there is none), read off the window's thread.</summary>
    public Task<string> KeyTail(string id)
    {
        string? chat = _chat;
        return Task.Run(() => ChatNetwork.Tail(ChatNetwork.Key(chat, id)));
    }

    /// <summary>測試連線: null when the service answered; else the key of what went wrong.</summary>
    public async Task<string?> ProbeCloud(CloudModel c, string? key, CancellationToken cancel)
    {
        if (!Network.Allowed) return "chat.web.off";
        if (c.Models is not { } models) return "chat.cloud.badurl";
        string? chat = _chat;
        key = key?.Trim();
        if (!WebAccess.KeyOk(key)) return "chat.cloud.keybad";
        // agy648 #2: the kept key only for the service it was kept for
        if (string.IsNullOrEmpty(key) && Network.Clouds.FirstOrDefault(x => x.Id == c.Id) is { } was && SameService(was.Url, c.Url))
            key = await Task.Run(() => ChatNetwork.Key(chat, c.Id));
        using var web = MakeWeb(c.Local);
        return await web.Probe(models, key, cancel);
    }

    /// <summary>A cloud model for one question: its key read (off the window's thread) when it starts.</summary>
    private sealed class CloudRuntime(HomeChatViewModel vm, CloudModel cloud) : IChatRuntime
    {
        private WebAccess? _web;

        public async Task<ChatStart> Start(CancellationToken cancel)
        {
            if (cloud.Chat is not { } chat) return new ChatStart(null, "cloud", vm.Words("chat.cloud.badurl"));
            // agy648 #6: the key read (a file, DPAPI) off the window's thread
            string? folder = vm._chat;
            string? key = await Task.Run(() => ChatNetwork.Key(folder, cloud.Id), cancel).ConfigureAwait(false);
            _web = vm.MakeWeb(cloud.Local);
            return new ChatStart(new ChatModelClient(_web, chat, cloud.Model, key), null);
        }

        public void Dispose() => _web?.Dispose();
    }

    // ---------------------------------------------------------------- 讀網址 (N3 A)

    /// <summary>Reads a web page the person asked for and attaches its words (reading mode) to the next question. Null when attached;
    /// else the key of why not. The model is never given a way to do this itself.</summary>
    public async Task<string?> FetchPage(string address, CancellationToken cancel)
    {
        if (_disposed) return "chat.web.failed";
        if (!Network.Allowed) return "chat.web.off";
        if (WebAccess.Check(address) is not { } url) return "chat.web.badurl";
        if (Pending.Count >= MaxPending) return "chat.home.attach.failed";
        try
        {
            var page = await ReadPage(url, cancel);
            if (_disposed || Pending.Count >= MaxPending) return "chat.home.attach.failed";
            Pending.Add(WebReader.Attachment(page, DateTimeOffset.Now));
            Raise(false);
            return null;
        }
        catch (WebProblem p) { return p.Key; }
        catch (OperationCanceledException) { return "chat.web.stopped"; }
    }

    /// <summary>A page in reading mode, fetched and read off the window's thread.</summary>
    public async Task<WebText> ReadPage(Uri url, CancellationToken cancel)
    {
        if (!Network.Allowed) throw new WebProblem("chat.web.off");
        var make = MakeWeb;
        return await Task.Run(async () =>
        {
            using var web = make(false);
            var got = await web.Page(url, cancel).ConfigureAwait(false);
            return WebReader.Read(got.Body, got.Final, got.MediaType, got.Cut);
        }, cancel);
    }

    // ---------------------------------------------------------------- Hugging Face (N5 A)

    public async Task<IReadOnlyList<HfModel>> SearchHf(string query, CancellationToken cancel)
    {
        if (!Network.Allowed) throw new WebProblem("chat.web.off");
        var make = MakeWeb;
        return await Task.Run(async () => { using var web = make(false); return await HuggingFace.Search(web, query, cancel).ConfigureAwait(false); }, cancel);
    }

    public async Task<IReadOnlyList<HfFile>> HfFiles(string repo, CancellationToken cancel)
    {
        if (!Network.Allowed) throw new WebProblem("chat.web.off");
        var make = MakeWeb;
        return await Task.Run(async () => { using var web = make(false); return await HuggingFace.List(web, repo, cancel).ConfigureAwait(false); }, cancel);
    }

    /// <summary>Downloads a Hugging Face file to <paramref name="path"/>; its SHA-256 must match. Not added to the model list (N5 A).</summary>
    public string? DownloadHf(HfFile file, string path) =>
        !Network.Allowed ? "chat.web.off" : file.Sha256 is null ? "chat.hf.unverified" : Downloads.Start(file.Url, path, file.Sha256, HuggingFace.HostOk);

    /// <summary>Downloads any address the person gave (N4 A).</summary>
    public string? Download(string address, string path) =>
        !Network.Allowed ? "chat.web.off" : WebAccess.Check(address) is { } url ? Downloads.Start(url, path) : "chat.web.badurl";
}
