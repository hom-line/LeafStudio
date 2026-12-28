using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Leaf.Contracts.Tests;

/// <summary>S6.1 K1-K9 (spec 4.3). Usage: Leaf.Contracts.Tests [--repo &lt;repository root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Without --repo the root is found by walking up to suite_components.json. Prints one line
/// "CONTRACTS TESTS: n passed, m failed, t total"; exit 0 only when nothing failed. Reads files, writes only the
/// evidence folder; no network, no user data.</summary>
internal static class Program
{
    private sealed class Failed(string why) : Exception(why);

    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static string _repo = "";

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        void Run(string name, Action test)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.Ordinal)) return;
            var sw = Stopwatch.StartNew();
            try { test(); Results.Add((name, true, "", sw.Elapsed.TotalSeconds)); }
            catch (Exception e) { Results.Add((name, false, e.GetType().Name + ": " + e.Message, sw.Elapsed.TotalSeconds)); }
            var r = Results[^1];
            Console.WriteLine($"  {(r.Pass ? "PASS" : "FAIL")}  {name}{(r.Pass ? "" : "  " + r.Detail)}");
        }
        Run("K1-ids", K1Ids);
        Run("K2-id-kinds-distinct", K2IdKinds);
        Run("K3-error-registry", K3Errors);
        Run("K4-contexts", K4Contexts);
        Run("K5-task-states", K5TaskStates);
        Run("K6-handoff-json", K6HandoffJson);
        Run("K7-handoff-no-secrets-no-grant", K7HandoffSecrets);
        Run("K8-tool-record", K8Tools);
        Run("K9-no-network-no-file-writes", K9Source);
        int pass = Results.Count(r => r.Pass), fail = Results.Count - pass;
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            var json = new JsonObject
            {
                ["schema"] = "leaf.contracts-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "contracts_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"CONTRACTS TESTS: {pass} passed, {fail} failed, {Results.Count} total");
        return fail == 0 && Results.Count > 0 ? 0 : 1;
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "suite_components.json"))) return d.FullName;
        return "";
    }

    private static void True(bool ok, string what)
    {
        if (!ok) throw new Failed(what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Failed($"{what}: expected {expected}, got {actual}");
    }

    private static void Code<T>(string expected, Result<T> r, string what)
    {
        if (r.Ok) throw new Failed($"{what}: expected {expected}, got OK");
        if (r.Failure!.Code != expected) throw new Failed($"{what}: expected {expected}, got {r.Failure}");
    }

    // ------------------------------------------------------------------ K1

    private static void K1Ids()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => LeafIds.New<TaskId>()).ToList();
        Eq(2000, ids.Select(i => i.Value).Distinct().Count(), "new IDs are unique");
        True(ids.All(i => i.Value.Version == 7), "new IDs are version 7");
        var a = LeafIds.New<NoteId>();
        Thread.Sleep(5);
        var b = LeafIds.New<NoteId>();
        True(string.CompareOrdinal(a.ToString(), b.ToString()) < 0, "a later ID sorts after an earlier one");
        True(LeafIds.TryParse<NoteId>(a.ToString(), out var back) && back == a, "text round trip");
        Eq(a.ToString(), LeafIds.Format(a), "Format = ToString");
        Eq(36, a.ToString().Length, "D form");
        foreach (string? bad in new[] { null, "", "00000000-0000-0000-0000-000000000000", a.ToString().ToUpperInvariant(),
                     "{" + a + "}", a.Value.ToString("N"), a + " ", "not-an-id" })
            True(!LeafIds.TryParse<NoteId>(bad, out _), "refused: " + (bad ?? "null"));
        True(!LeafIds.TryFrom<NoteId>(Guid.Empty, out _), "empty Guid refused");
        True(!LeafIds.IsValid(default(ProjectId)), "default is not valid");
        var tnote = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301"); // a version 4 Guid, as .tnote files have
        True(LeafIds.TryFrom<NoteId>(tnote, out var old) && old.Value == tnote, "existing .tnote Guids are accepted");
    }

    // ------------------------------------------------------------------ K2

    private static readonly Type[] IdTypes =
    [
        typeof(WorkspaceId), typeof(ProjectId), typeof(NoteId), typeof(SourceId), typeof(ArtifactId),
        typeof(TaskId), typeof(RunId), typeof(StepId), typeof(AttemptId), typeof(HandoffId),
    ];

    /// <summary>C# converts between two different struct types only through a user-defined conversion operator, so
    /// "no op_Implicit / op_Explicit on any ID type" means one kind can never be passed for another (nor for Guid)
    /// without the compiler refusing it.</summary>
    private static void K2IdKinds()
    {
        var all = typeof(LeafIds).Assembly.GetTypes()
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ILeafId<>))).ToList();
        Eq(IdTypes.Length, all.Count, "number of ID kinds");
        True(IdTypes.All(all.Contains), "the ten kinds of spec X4");
        foreach (var t in all)
        {
            True(t.IsValueType, t.Name + " is a struct");
            var ops = t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name is "op_Implicit" or "op_Explicit").ToList();
            Eq(0, ops.Count, t.Name + " conversion operators");
            True(t.GetInterfaces().Count(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ILeafId<>)) == 1, t.Name + " one kind");
        }
        var kinds = all.Select(t => (string)t.GetProperty("Kind", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!).ToList();
        Eq(kinds.Count, kinds.Distinct().Count(), "kind names are unique");
        Guid g = Guid.CreateVersion7();
        True(!new WorkspaceId(g).Equals(new ProjectId(g)), "same Guid, different kinds are not equal");
    }

    // ------------------------------------------------------------------ K3

    private static void K3Errors()
    {
        var codes = LeafErrors.All.Select(e => e.Code).ToList();
        True(codes.Count >= 18, "registry has the spec's codes");
        Eq(codes.Count, codes.Distinct().Count(), "codes are unique");
        foreach (var e in LeafErrors.All)
        {
            True(LeafErrors.IsCode(e.Code), "code format: " + e.Code);
            True(e.Zh.Length > 0 && e.En.Length > 0 && e.Zh != e.En, "both messages: " + e.Code);
            True(Enum.IsDefined(e.Category), "category: " + e.Code);
            True(ReferenceEquals(LeafErrors.Find(e.Code), e), "Find: " + e.Code);
        }
        True(LeafErrors.Find("NO_SUCH_CODE") is null, "unknown code");
        True(!LeafErrors.IsCode("lower") && !LeafErrors.IsCode("") && !LeafErrors.IsCode(new string('A', 65)), "bad code text");
        // Leaf's existing codes: none of the registry's may already be used by another area (spec X5 A).
        True(Directory.Exists(Path.Combine(_repo, "app")) && Directory.Exists(Path.Combine(_repo, "notes")), "repository found: " + _repo);
        var used = new Dictionary<string, string>(StringComparer.Ordinal);
        var literal = new Regex("\"([A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+)\"");
        int files = 0;
        foreach (string top in new[] { "app", "notes" })
            foreach (string f in Directory.EnumerateFiles(Path.Combine(_repo, top), "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(_repo, f).Replace('\\', '/');
                if (rel.StartsWith("app/Leaf.Contracts", StringComparison.Ordinal) || rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
                files++;
                foreach (Match m in literal.Matches(File.ReadAllText(f))) used.TryAdd(m.Groups[1].Value, rel);
            }
        True(files > 300 && used.Count > 200, $"scanned {files} files, {used.Count} codes");
        var clash = codes.Where(used.ContainsKey).Select(c => c + " (" + used[c] + ")").ToList();
        Eq("", string.Join(", ", clash), "codes already used elsewhere");
    }

    // ------------------------------------------------------------------ K4

    private static void K4Contexts()
    {
        True(ActorContext.Create("user-local", ActorType.User).Ok, "user");
        True(ActorContext.Create("worker-translate", ActorType.ServiceWorker).Ok, "service worker");
        True(ActorContext.Create("qa.agent_1", ActorType.Agent).Ok, "agent");
        True(ActorContext.Create("guest", ActorType.Guest).Ok, "guest");
        Code("ACTOR_INVALID", ActorContext.Create(null, ActorType.User), "null id");
        Code("ACTOR_INVALID", ActorContext.Create("", ActorType.User), "empty id");
        Code("ACTOR_INVALID", ActorContext.Create("User", ActorType.User), "upper case");
        Code("ACTOR_INVALID", ActorContext.Create("-x", ActorType.User), "starts with a dash");
        Code("ACTOR_INVALID", ActorContext.Create(new string('a', 65), ActorType.User), "65 characters");
        Code("ACTOR_INVALID", ActorContext.Create("a b", ActorType.User), "space");
        Code("ACTOR_INVALID", ActorContext.Create("x", (ActorType)99), "unknown type");
        Code("ACTOR_INVALID", ActorContext.Create("guest", ActorType.Guest, "member-1"), "a guest has no member ID");
        True(ActorContext.Create("user-a", ActorType.User, "member-1").Ok, "member");
        var ws = LeafIds.New<WorkspaceId>();
        var p = LeafIds.New<ProjectId>();
        True(ProjectContext.Create(ws, p).Ok, "project");
        True(ProjectContext.Create(ws, p, LeafIds.New<ProjectId>()).Ok, "subproject");
        Code("CONTEXT_INVALID", ProjectContext.Create(default, p), "empty workspace");
        Code("CONTEXT_INVALID", ProjectContext.Create(ws, default), "empty project");
        Code("CONTEXT_INVALID", ProjectContext.Create(ws, p, p), "subproject = project");
        Code("CONTEXT_INVALID", ProjectContext.Create(ws, p, default(ProjectId)), "empty subproject");
    }

    // ------------------------------------------------------------------ K5

    private static void K5TaskStates()
    {
        var states = Enum.GetValues<TaskState>();
        Eq(14, states.Length, "V5.4 8.1 has 14 states");
        var names = states.Select(TaskStates.Name).ToList();
        Eq("CREATED,READY,RUNNING,VERIFYING,COMPLETED,WAITING_PERMISSION,WAITING_RESOURCE,BLOCKED,PAUSED,NEEDS_REVIEW,FAILED,CANCEL_REQUESTED,CANCELLED,SUPERSEDED",
            string.Join(",", names), "names");
        foreach (var s in states) True(TaskStates.TryParse(TaskStates.Name(s), out var back) && back == s, "name round trip " + s);
        True(!TaskStates.TryParse("DONE", out _) && !TaskStates.TryParse("completed", out _), "unknown names");
        Eq("Verifying", string.Join(",", states.Where(s => TaskStates.CanMove(s, TaskState.Completed))), "COMPLETED only from VERIFYING");
        Eq("Completed,Cancelled,Superseded", string.Join(",", states.Where(TaskStates.IsTerminal)), "terminal states");
        True(!TaskStates.IsTerminal(TaskState.Failed) && TaskStates.CanMove(TaskState.Failed, TaskState.Ready), "FAILED can be retried");
        True(states.All(s => !TaskStates.CanMove(s, s)), "no move to the same state");
        True(states.All(s => !TaskStates.CanMove(s, TaskState.Created)), "nothing goes back to CREATED");
        True(!TaskStates.CanMove(TaskState.CancelRequested, TaskState.Running), "a cancel request is not undone");
        True(!TaskStates.CanMove(TaskState.Running, TaskState.Cancelled), "a running task is cancelled through CANCEL_REQUESTED");
        // every state can reach an end
        foreach (var s in states)
        {
            var seen = new HashSet<TaskState> { s };
            var queue = new Queue<TaskState>([s]);
            while (queue.Count > 0) foreach (var n in TaskStates.Next(queue.Dequeue())) if (seen.Add(n)) queue.Enqueue(n);
            True(seen.Any(TaskStates.IsTerminal), "an end is reachable from " + s);
        }

        var t = TaskSnapshot.New(LeafIds.New<TaskId>());
        Eq(TaskState.Created, t.State, "new task");
        Code("REVISION_CONFLICT", TaskStates.Move(t, TaskState.Ready, 5), "stale revision");
        Code("TRANSITION_NOT_ALLOWED", TaskStates.Move(t, TaskState.Running, 0), "CREATED -> RUNNING");
        var ready = TaskStates.Move(t, TaskState.Ready, 0).Value;
        Eq(1L, ready.Revision, "revision goes up");
        var running = TaskStates.Move(ready, TaskState.Running, 1).Value;
        var verifying = TaskStates.Move(running, TaskState.Verifying, 2).Value;
        Code("EVIDENCE_REQUIRED", TaskStates.Move(verifying, TaskState.Completed, 3), "no evidence");
        Code("EVIDENCE_REQUIRED", TaskStates.Move(verifying, TaskState.Completed, 3, []), "empty evidence");
        Code("EVIDENCE_REQUIRED", TaskStates.Move(verifying, TaskState.Completed, 3, [" "]), "blank evidence");
        var done = TaskStates.Move(verifying, TaskState.Completed, 3, ["evidence/S1/x/results.json"]).Value;
        Code("STATE_TERMINAL", TaskStates.Move(done, TaskState.Ready, 4), "COMPLETED is terminal");
        var failed = TaskStates.Move(running, TaskState.Failed, 2).Value;
        var retry = TaskStates.Move(failed, TaskState.Ready, 3).Value;
        True(retry.Attempt != failed.Attempt && retry.AttemptNumber == 2, "retry is a new attempt");
        True(failed.AttemptNumber == 1 && failed.State == TaskState.Failed, "the failed attempt is unchanged");
        Eq(running.Attempt, failed.Attempt, "failing keeps the attempt");
    }

    // ------------------------------------------------------------------ K6

    private static readonly string Sha = new('a', 64);

    private static HandoffPacket Sample() => new(
        LeafIds.New<HandoffId>(), LeafIds.New<WorkspaceId>(), LeafIds.New<ProjectId>(), LeafIds.New<TaskId>(), LeafIds.New<RunId>(),
        "worker-translate", "agent-qa", [new SourceVersion("paper.pdf", Sha)], ["import", "extract", "translate-p1-p6"],
        ["verify-p7", "approve", "export"], ["translation-draft-v2"], "checkpoint-006",
        [new KnownError("FORMULA_REVIEW_REQUIRED", null)], TaskState.NeedsReview);

    private static JsonObject SampleJson() => JsonNode.Parse(LeafJson.WriteHandoff(Sample()).Value)!.AsObject();

    private static Result<HandoffPacket> ReadWith(Action<JsonObject> change)
    {
        var o = SampleJson();
        change(o);
        return LeafJson.ReadHandoff(o.ToJsonString());
    }

    private static void K6HandoffJson()
    {
        var p = Sample();
        string json = LeafJson.WriteHandoff(p).Value;
        var back = LeafJson.ReadHandoff(json);
        True(back.Ok, "reads back: " + back);
        Eq(json, LeafJson.WriteHandoff(back.Value).Value, "write -> read -> write is the same text");
        Eq(p.HandoffId, back.Value.HandoffId, "handoff id");
        Eq("verify-p7,approve,export", string.Join(",", back.Value.RemainingSteps), "remaining steps");
        True(back.Value.KnownErrors.Single().VerifiedRootCause is null, "an unverified cause stays null");
        True(LeafJson.ReadHandoff(json.Replace("\"agent-qa\"", "null")).Value.ToActorId is null, "to_actor_id may be null");

        var required = SampleJson().Select(kv => kv.Key).Where(k => k is not "to_actor_id" and not "checkpoint_ref").ToList();
        foreach (string field in required)
            Code("FIELD_MISSING", ReadWith(o => o.Remove(field)), "missing " + field);
        Code("FIELD_UNKNOWN", ReadWith(o => o["extra"] = 1), "unknown field");
        Code("FIELD_UNKNOWN", ReadWith(o => o["source_versions"]![0]!.AsObject()["size"] = 1), "unknown nested field");
        Code("SCHEMA_UNSUPPORTED", ReadWith(o => o["schema"] = "leaf.handoff/2"), "newer version");
        Code("SCHEMA_UNSUPPORTED", ReadWith(o => o["schema"] = "dsp.handoff/1"), "the dsp.* format is another format");
        Code("FIELD_TYPE", ReadWith(o => o["schema"] = 1), "schema not a string");
        Code("FIELD_TOO_LONG", ReadWith(o => o["checkpoint_ref"] = new string('x', LeafJson.MaxString + 1)), "long string");
        Code("FIELD_TYPE", ReadWith(o => o["source_versions"]![0]!["sha256"] = "ABC"), "bad sha256");
        Code("ID_INVALID", ReadWith(o => o["project_id"] = "00000000-0000-0000-0000-000000000000"), "empty project id");
        Code("ID_INVALID", ReadWith(o => o["source_task_id"] = "x"), "bad task id");
        Code("ACTOR_INVALID", ReadWith(o => o["from_actor_id"] = "Bad Actor"), "bad actor");
        Code("FIELD_TYPE", ReadWith(o => o["review_status"] = "DONE"), "unknown state");
        Code("FIELD_TYPE", ReadWith(o => o["known_errors"]![0]!["code"] = "lower"), "bad error code");
        Code("FIELD_TYPE", ReadWith(o => o["completed_steps"] = "import"), "list not an array");
        Code("FIELD_TYPE", ReadWith(o => o["requires_new_authorization"] = "true"), "bool as text");
        Code("LIST_TOO_LONG", ReadWith(o => o["artifact_refs"] = new JsonArray([.. Enumerable.Range(0, LeafJson.MaxItems + 1).Select(i => (JsonNode)JsonValue.Create("a" + i))])), "1001 items");
        Code("JSON_INVALID", LeafJson.ReadHandoff("{"), "broken JSON");
        Code("JSON_INVALID", LeafJson.ReadHandoff("[]"), "not an object");
        Code("JSON_INVALID", LeafJson.ReadHandoff(null), "null");
        Code("JSON_TOO_LARGE", LeafJson.ReadHandoff("{\"x\":\"" + new string('x', LeafJson.MaxBytes) + "\"}"), "over 256 KiB");
        Code("JSON_INVALID", LeafJson.ReadHandoff(string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40))), "too deep");

        // never throws: cut the text at every length, and change one character at a time
        var rnd = new Random(61);
        for (int i = 0; i <= json.Length; i += 3) _ = LeafJson.ReadHandoff(json[..i]);
        for (int i = 0; i < 600; i++)
        {
            var chars = json.ToCharArray();
            chars[rnd.Next(chars.Length)] = "{}[]\",:0a- \\nul"[rnd.Next(15)];
            var r = LeafJson.ReadHandoff(new string(chars));
            True(r.Ok || LeafErrors.Find(r.Failure!.Code) is not null, "a registered code for mutation " + i);
        }
    }

    // ------------------------------------------------------------------ K7

    private static void K7HandoffSecrets()
    {
        foreach (string key in new[] { "token", "access_token", "Password", "client_secret", "credentials", "api_key", "ApiKey", "cookie", "private_key", "passwd" })
            Code("HANDOFF_SECRET_FIELD", ReadWith(o => o[key] = "x"), "top-level " + key);
        Code("HANDOFF_SECRET_FIELD", ReadWith(o => o["known_errors"]![0]!.AsObject()["oauth_token"] = "x"), "nested");
        Code("HANDOFF_SECRET_FIELD", ReadWith(o => o["extra"] = new JsonObject { ["inner"] = new JsonArray(new JsonObject { ["refresh_token"] = "x" }) }), "deep");
        Eq("known_errors.[0].x_token", LeafJson.SecretField(JsonNode.Parse("{\"known_errors\":[{\"x_token\":1}]}"), ""), "path of the field");
        Code("HANDOFF_AUTH_REQUIRED", ReadWith(o => o["requires_new_authorization"] = false), "a packet that grants");
        var granting = Sample() with { RequiresNewAuthorization = false };
        Code("HANDOFF_AUTH_REQUIRED", LeafJson.WriteHandoff(granting), "cannot write a packet that grants");
        var props = typeof(HandoffPacket).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToList();
        True(!props.Any(n => LeafJson.SecretWords.Any(w => n.Contains(w.Replace("_", "")))), "the record has no secret-like member");
        True(!props.Any(n => n.Contains("permission") || n.Contains("grant") || n.Contains("scope")), "the record has no permission member");
    }

    // ------------------------------------------------------------------ K8

    private static void K8Tools()
    {
        var ok = ToolDescriptor.Create("dspengine.render", "0.9.2", RiskTier.Low, [ToolPermission.Read], "cpu", Idempotency.Safe, 60);
        True(ok.Ok, "valid tool: " + ok);
        string json = LeafJson.WriteTool(ok.Value);
        var back = LeafJson.ReadTool(json);
        True(back.Ok, "reads back: " + back);
        Eq(json, LeafJson.WriteTool(back.Value), "round trip");
        Eq("write_new", LeafJson.Snake(nameof(ToolPermission.WriteNew)), "snake names");
        Result<ToolDescriptor> Make(string? id = "t", string? v = "1.0", RiskTier r = RiskTier.Low, ToolPermission[]? p = null,
            string? rc = "io", Idempotency i = Idempotency.Safe, int s = 10) => ToolDescriptor.Create(id, v, r, p ?? [ToolPermission.Read], rc, i, s);
        void Bad(string field, Result<ToolDescriptor> r) { Code("TOOL_INVALID", r, field); Eq(field, r.Failure!.Detail, field + " named"); }
        Bad("tool_id", Make(id: "Bad Tool"));
        Bad("version", Make(v: "1.x"));
        Bad("version", Make(v: "1.2.3.4.5"));
        Bad("risk_tier", Make(r: (RiskTier)9));
        Bad("permissions", Make(p: []));
        Bad("permissions", Make(p: [ToolPermission.Read, ToolPermission.Read]));
        Bad("resource_class", Make(rc: "quantum"));
        Bad("idempotency", Make(i: (Idempotency)9));
        Bad("timeout_seconds", Make(s: 0));
        Bad("timeout_seconds", Make(s: ToolDescriptor.MaxTimeoutSeconds + 1));
        Bad("risk_tier", Make(p: [ToolPermission.Delete], r: RiskTier.Medium, i: Idempotency.NeverRetry));
        Bad("idempotency", Make(p: [ToolPermission.Shell], r: RiskTier.High, i: Idempotency.Safe));
        True(Make(p: [ToolPermission.ExternalSend], r: RiskTier.High, i: Idempotency.NeverRetry).Ok, "a high-risk, never-retried sender is a valid record");
        var o = JsonNode.Parse(json)!.AsObject();
        o["permissions"] = new JsonArray(JsonValue.Create("root"));
        Code("FIELD_TYPE", LeafJson.ReadTool(o.ToJsonString()), "unknown permission");
        o = JsonNode.Parse(json)!.AsObject();
        o["timeout_seconds"] = 1.5;
        Code("FIELD_TYPE", LeafJson.ReadTool(o.ToJsonString()), "timeout not an integer");
        o = JsonNode.Parse(json)!.AsObject();
        o["schema"] = "dsp.capabilities/1";
        Code("SCHEMA_UNSUPPORTED", LeafJson.ReadTool(o.ToJsonString()), "test_notes' capability file is not a tool record");
    }

    // ------------------------------------------------------------------ K9

    private static void K9Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Contracts");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 7, "source files found: " + files.Count);
        // The three network words are joined at run time: Shell.Tests' shell-no-telemetry scans every .cs under app\
        // for them as plain text, and this list must not look like a network call to it.
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "Process", "File.Write", "File.Create",
            "File.Delete", "File.Move", "File.Copy", "File.Replace", "FileStream", "Directory.Create", "Directory.Delete",
            "GetFolderPath", "Registry", "DllImport", "LibraryImport"];
        var hits = new List<string>();
        foreach (string f in files)
        {
            string text = File.ReadAllText(f);
            foreach (string word in forbidden)
                if (Regex.IsMatch(text, @"\b" + Regex.Escape(word) + @"\b")) hits.Add(Path.GetFileName(f) + ": " + word);
        }
        Eq("", string.Join(", ", hits), "network, process or file-writing calls in Leaf.Contracts");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Contracts.csproj"));
        True(!csproj.Contains("<ProjectReference") && !csproj.Contains("<PackageReference"), "no project or package reference");
        var refs = typeof(LeafIds).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n == "netstandard"), "only framework assemblies: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
    }
}
