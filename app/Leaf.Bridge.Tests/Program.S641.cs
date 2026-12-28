using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Workspace;

namespace Leaf.Bridge.Tests;

/// <summary>S6.41 BR31 (spec _handoff/S6_41_CHAT_TRANSLATE_SPEC_zh_TW.md, T2-T5 A): translate.prepare and translate.status.</summary>
internal static partial class Program
{
    private sealed partial class Window
    {
        public TranslateAnswer Translating = new(null, State: new TranslateState(true, 3, 0, 12, false, "zh-TW", "manual"));
        public TranslateState TranslateNow = TranslateState.Closed;
        public List<(ProjectId Project, Guid Source)> Prepared = [];
        public List<Guid> Callers = [];

        public Task<TranslateAnswer> PrepareTranslation(ProjectId project, ContentItem source, Guid caller, CancellationToken cancel)
        {
            Prepared.Add((project, source.Id));
            Callers.Add(caller);
            return Task.FromResult(Translating);
        }

        public Task<TranslateState> TranslationState(ProjectId project, Guid caller, CancellationToken cancel) => Task.FromResult(TranslateNow);
    }

    private static void BR31Translate()
    {
        using var w = new World();
        using var c = w.Paired();
        JsonObject Source(Guid id) => new() { ["sourceId"] = Id(id) };
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("translate.prepare", w.A, Source(w.Source.Id.Value)), "a project it may not read");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("translate.status", w.A), "nor its state");
        Eq(0, w.Window.Prepared.Count, "the window was not asked");
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        string data = w.Data();

        var list = (JsonArray)c.Call("action.list")["result"]!["actions"]!;
        True(list.Any(a => (string?)a!["actionId"] == "translate.prepare" && (string?)a["risk"] == "R1")
            && list.Any(a => (string?)a!["actionId"] == "translate.status" && (string?)a["risk"] == "R0"), "listed, with their risk");

        var prepared = c.Invoke("translate.prepare", w.A, Source(w.Source.Id.Value));
        Eq("succeeded", (string?)prepared["status"], "prepared");
        Eq(null, BridgeContract.CheckOutput("translate.prepare", prepared["output"]), "as actions.json says");
        True((int?)prepared["output"]!["pages"] == 3 && (string?)prepared["output"]!["engine"] == "manual" && (string?)prepared["output"]!["targetLang"] == "zh-TW", "what ④ holds");
        True(w.Window.Prepared.Count == 1 && w.Window.Prepared[0] == (w.A.Id, w.Source.Id.Value), "the source of this project");
        var row = w.Reg.Connection.Query("SELECT targets, risk, status FROM agent_actions WHERE action_id = 'translate.prepare' AND status = 'succeeded'").Single();
        True(row[0] == "[\"source:" + Id(w.Source.Id.Value) + "\"]" && row[1] == "R1", "recorded: " + row[0]);

        // only sources of the project, by their ID
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("translate.prepare", w.A, Source(w.Artifact.Id.Value)), "an artifact is not a source");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("translate.prepare", w.A, Source(Guid.NewGuid())), "no such source");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("translate.prepare", w.B, Source(w.Source.Id.Value)), "another project");
        Denied(BridgeFault.Schema, c.Invoke("translate.prepare", w.A, new JsonObject { ["sourceId"] = Id(w.Source.Id.Value), ["targetLang"] = "en" }), "the language is not Leaf Chat's (T4 A)");
        Denied(BridgeFault.Schema, c.Invoke("translate.prepare", w.A, new JsonObject()), "which source");
        Eq(1, w.Window.Prepared.Count, "none of these reached the window");

        // what ④ says
        w.Window.Translating = new TranslateAnswer(BridgeFault.Busy);
        var busy = c.Invoke("translate.prepare", w.A, Source(w.Source.Id.Value));
        Denied(BridgeFault.Busy, busy, "④ holds the person's work");
        True((bool?)busy["error"]!["retryable"] == true, "it can be tried later");
        w.Window.Translating = new TranslateAnswer(BridgeFault.NotReadable, "file");
        Denied(BridgeFault.NotReadable, c.Invoke("translate.prepare", w.A, Source(w.Source.Id.Value)), "the file changed");

        // the state: numbers only, and only what it loaded
        var closed = c.Invoke("translate.status", w.A);
        Eq(null, BridgeContract.CheckOutput("translate.status", closed["output"]), "closed: as actions.json says");
        Eq("{\"open\":false}", closed["output"]!.ToJsonString(), "nothing about the person's own file");
        w.Window.TranslateNow = new TranslateState(true, 3, 5, 12, true, "zh-TW", "local");
        var open = c.Invoke("translate.status", w.A);
        Eq(null, BridgeContract.CheckOutput("translate.status", open["output"]), "open: as actions.json says");
        True((int?)open["output"]!["done"] == 5 && (bool?)open["output"]!["translating"] == true && open["output"]!.AsObject().Count == 7, "the numbers, nothing else");

        // a cloud model, for a project not allowed for it (C3 A)
        Eq(BridgeFault.CloudDenied, Error(c.Invoke("translate.prepare", w.A, Source(w.Source.Id.Value), cloud: true)), "not with a cloud model");
        Eq(3, w.Window.Prepared.Count, "the window was asked only for the allowed ones");
        Eq(data, w.Data(), "nothing written but the record");
    }
}
