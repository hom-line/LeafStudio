using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Bridge.Tests;

/// <summary>S6.40 BR30 (spec _handoff/S6_40_CHAT_WORKDIR_SPEC_zh_TW.md, W1-W5 A): event.workdir.offered, only when the person hands a folder over.</summary>
internal static partial class Program
{
    private static void BR30Workdir()
    {
        using var w = new World();
        var root = Ok(w.Reg.ListRoots(Me, w.A.Id), "roots").Single();
        Eq(WorkdirResult.NotConnected, w.Host.OfferWorkdir(w.A.Id, root.Id, "").Result.Result, "not paired: nothing");

        using (var first = new Client(w.Pipe))
            True(((JsonArray)first.Hello()["result"]!["capabilities"]!).Any(x => (string?)x == BridgeContract.WorkdirOffered), "hello names the event");
        using var c = w.Paired();
        string data = w.Data();
        var refused = w.Host.OfferWorkdir(w.A.Id, root.Id, "").Result;
        True(refused.Result == WorkdirResult.Refused && refused.Error == LeafErrors.RegistryNotFound.Code, "a project Leaf Chat may not read");
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Eq(WorkdirResult.Refused, w.Host.OfferWorkdir(w.B.Id, root.Id, "").Result.Result, "another project's folder: no");

        // checked, nothing sent
        var ready = w.Host.CheckWorkdir(w.A.Id, root.Id, "子");
        True(ready.Result == WorkdirResult.Ready && ready.Path == Path.Combine(root.Path, "子"), "checked: " + ready.Path);
        True(c.Events.Count(e => (string?)e["method"] == BridgeContract.WorkdirOffered) == 0, "a check sends nothing");

        // the project folder, then a folder in it, by the name the folder lists
        var sent = w.Host.OfferWorkdir(w.A.Id, root.Id, "").Result;
        True(sent.Result == WorkdirResult.Sent && sent.Path == root.Path, "sent: the project folder");
        var e1 = Offered(c, "the first");
        True((string?)e1["path"] == root.Path && (string?)e1["relativePath"] == "" && (string?)e1["access"] == "read"
            && (string?)e1["projectId"] == LeafIds.Format(w.A.Id) && (string?)e1["rootId"] == LeafIds.Format(root.Id), "what it says");
        Directory.CreateDirectory(Path.Combine(root.Path, "Sub", "Deep"));
        Eq(WorkdirResult.Sent, w.Host.OfferWorkdir(w.A.Id, root.Id, "sub\\deep").Result.Result, "a folder in it");
        var e2 = Offered(c, "the second");
        True((string?)e2["relativePath"] == "Sub\\Deep" && (string?)e2["path"] == Path.Combine(root.Path, "Sub", "Deep"), "the names the folder lists");

        // what cannot be handed over
        string hidden = Path.Combine(root.Path, "藏");
        Directory.CreateDirectory(hidden);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        string outside = Path.Combine(w.Dir, "外面");
        Directory.CreateDirectory(outside);
        BridgeJunction(Path.Combine(root.Path, "連結"), outside);
        foreach (string bad in new[] { "..", "子\\..", "子\\..\\..", "C:\\Windows", "\\\\server\\share", "不存在", "藏", "連結", "子\\清單.txt", "*", "子\\", "CON", new string('a', 1001) })
        {
            var no = w.Host.OfferWorkdir(w.A.Id, root.Id, bad).Result;
            Eq(WorkdirResult.Refused, no.Result, "refused: " + (bad.Length > 40 ? "a long path" : bad));
        }
        Eq(WorkdirResult.Sent, w.Host.OfferWorkdir(w.A.Id, root.Id, "子").Result.Result, "then one that can");
        Eq("子", (string?)Offered(c, "none of them sent: this one is next")["relativePath"], "this one");

        // the record: by the person, where in the project, never the full path
        var rows = w.Reg.Connection.Query("SELECT targets, user_initiated, status, risk FROM agent_actions WHERE action_id = ? ORDER BY created_at", BridgeContract.WorkdirOffer);
        Eq(3, rows.Count, "three handed over, the refused ones not recorded");
        True(rows.All(r => r[1] == "1" && r[2] == "succeeded" && r[3] == "R0" && !r[0]!.Contains(w.Dir, StringComparison.OrdinalIgnoreCase)), "no full path in the record");
        Eq("[\"root:" + LeafIds.Format(root.Id) + "/Sub\\\\Deep\"]", rows[1][0], "where in the project");
        True(Ok(w.Store.Log(), "log").Any(r => r.Action == BridgeContract.WorkdirOffer), "the 紀錄 page has it");
        Eq(data, w.Data(), "nothing else written");

        // not connected: not sent, and nothing waits (W4 A)
        string pairing = c.PairingId;
        byte[] key = c.Key;
        c.Dispose();
        Wait(() => w.Host.Connected == 0, "the connection ends");
        Eq(WorkdirResult.NotConnected, w.Host.OfferWorkdir(w.A.Id, root.Id, "子").Result.Result, "not connected: nothing");
        using var again = new Client(w.Pipe);
        again.Hello(pairing, Client.Proof(key, (string)again.Hello(pairing)["result"]!["challenge"]!));
        Eq(WorkdirResult.Sent, w.Host.OfferWorkdir(w.A.Id, root.Id, "Sub").Result.Result, "a new one");
        True(again.Events.Count == 0 && (string?)Offered(again, "connected again: no old folder comes first")["relativePath"] == "Sub", "only the new one");
        Eq(4, w.Reg.Connection.Query("SELECT 1 FROM agent_actions WHERE action_id = ?", BridgeContract.WorkdirOffer).Count, "not recorded either");

        // taken back: no more
        Ok(w.Store.SetRead(w.A.Id, false), "no read");
        Eq(WorkdirResult.Refused, w.Host.OfferWorkdir(w.A.Id, root.Id, "").Result.Result, "not allowed any more");
        Directory.Delete(Path.Combine(root.Path, "連結"));            // the link only, which this test made
    }

    private static JsonObject Offered(Client c, string what)
    {
        var m = c.Next() ?? throw new Failed("closed: " + what);
        Eq(BridgeContract.WorkdirOffered, (string?)m["method"], what);
        var p = (JsonObject)m["params"]!;
        Eq(null, BridgeContract.CheckEvent(BridgeContract.WorkdirOffered, p), what + ": as actions.json says");
        return p;
    }
}
