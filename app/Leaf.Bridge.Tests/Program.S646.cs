using System.Text.Json.Nodes;
using Leaf.Bridge;
using Leaf.Contracts;
using Leaf.Search;

namespace Leaf.Bridge.Tests;

internal static partial class Program
{
    private sealed partial class Window
    {
        public TextCache? TextStore;
        public TextCache? Texts => TextStore;
    }

    /// <summary>BR36 (S6.46 K6 A): knowledge.retrieve: the passages of a project open to Leaf Chat, numbered, with where each is; file words from
    /// the text cache; the arguments checked; not for a project that is not open or archived; recorded; for the program outside too.</summary>
    private static void BR36Knowledge()
    {
        using var w = new World();
        Denied(LeafErrors.RegistryNotFound.Code, Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "開會" }), "A is not open to Leaf Chat yet");
        Ok(w.Store.SetRead(w.A.Id, true), "read A");
        var found = Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "三月五日在哪裡開會" });
        Eq("succeeded", Status(found), "found: " + found.ToJsonString());
        var first = (JsonObject)((JsonArray)found["output"]!["passages"]!)[0]!;
        Eq(1, (int)first["n"]!, "numbered from 1");
        Eq(("note", Id(w.NoteA.Id.Value), "會議"), ((string?)first["item"]!["kind"], (string?)first["item"]!["id"], (string?)first["item"]!["name"]), "the note");
        True(first["blockId"] is not null && ((string)first["text"]!).Contains("三月五日", StringComparison.Ordinal), "its block and words");
        True((int)found["output"]!["looked"]! >= 1, "looked");

        using var texts = TextCache.Open(Path.Combine(w.Dir, "search-text.sqlite"));
        w.Window.TextStore = texts;
        texts.Put(w.Source.Sha256, TextCache.Done, [new TextPart(0, "清單內容：今年的預算是五萬元。")]);
        var file = Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "預算多少" });
        var item = ((JsonArray)file["output"]!["passages"]!)[0]!["item"]!;
        Eq(("source", "清單.txt", "子/清單.txt"), ((string?)item["kind"], (string?)item["name"], (string?)item["relativePath"]), "the words inside a source");
        Eq(0, ((JsonArray)Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "預算多少", ["kinds"] = new JsonArray("note") })["output"]!["passages"]!).Count,
            "notes only");
        w.Window.TextStore = null;
        Eq(0, ((JsonArray)Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "預算多少" })["output"]!["passages"]!).Count, "file words only while Leaf Studio reads them");

        Denied(BridgeFault.Schema, Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "" }), "an empty question");
        Denied(BridgeFault.Schema, Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "x", ["limit"] = 11 }), "more than 10");
        Denied(BridgeFault.Schema, Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "x", ["kinds"] = new JsonArray("file") }), "a kind that is not there");
        Denied(BridgeFault.Schema, Local(w, "knowledge.retrieve", w.A, new JsonObject { ["query"] = "x", ["other"] = 1 }), "an unknown argument");
        Denied(LeafErrors.RegistryNotFound.Code, Local(w, "knowledge.retrieve", w.B, new JsonObject { ["query"] = "秘密" }), "B is not open");
        _ = w.Store.SetRead(w.C.Id, true);      // refused or not: an archived project is not read
        True(Status(Local(w, "knowledge.retrieve", w.C, new JsonObject { ["query"] = "封存" })) != "succeeded", "not an archived project");
        // agy S6.46 #7: the count asks the grant as it is now
        True(w.Store.MayRead(w.A.Id) && w.Store.CountKnowledge(w.A.Id).Ok, "A counted");
        True(!w.Store.MayRead(w.B.Id) && !w.Store.CountKnowledge(w.B.Id).Ok && !w.Store.MayRead(w.C.Id) && !w.Store.CountKnowledge(w.C.Id).Ok, "B (not open) and C (archived) not counted");

        var rows = w.Reg.Connection.Query("SELECT pairing_id, model_location FROM agent_actions WHERE action_id = 'knowledge.retrieve' AND status = 'succeeded'");
        True(rows.Count >= 4 && rows.All(r => r[0] == Id(BridgeHost.LocalPairingId) && r[1] == "local"), "recorded as Leaf Studio's own Leaf Chat");

        using var c = w.Paired();
        var outside = c.Invoke("knowledge.retrieve", w.A, new JsonObject { ["query"] = "開會" });
        True(outside["error"] is null && (string?)outside["status"] == "succeeded" && ((JsonArray)outside["output"]!["passages"]!).Count >= 1, "the program outside may too: " + outside.ToJsonString());
    }
}
