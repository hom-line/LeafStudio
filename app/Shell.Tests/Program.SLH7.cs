extern alias leafcore;

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Bridge;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH7 (spec _handoff/S6_LH7_CHAT_SHELL_SPEC_zh_TW.md, X1-X17 all A): Leaf Chat's commands made safer. Every model is a fake
/// one; most commands go to a fake runner (nothing runs); T1127, T1135-T1137 run fixed commands in a test's own folder, never online.</summary>
internal static partial class Program
{
    /// <summary>A runner that runs nothing: what it was asked, with its limits; <see cref="Do"/> may change the folder as a command would.</summary>
    private sealed class SLH7Runner : ICommandRunner
    {
        public readonly List<(CommandRequest Request, CommandLimits Limits)> Asked = [];
        public Func<CommandRequest, CommandResult> Answer = _ => new CommandResult(0, "", "ok\n");
        public Action<CommandRequest>? Do;

        public Task<CommandResult> Run(CommandRequest request, Action<string> output, CancellationToken cancel) => Run(request, new CommandLimits(null, false), output, cancel);

        public Task<CommandResult> Run(CommandRequest request, CommandLimits limits, Action<string> output, CancellationToken cancel)
        {
            lock (Asked) Asked.Add((request, limits));
            Do?.Invoke(request);
            return Task.FromResult(Answer(request));
        }
    }

    private static string SLH7Args(string command, string? folder = null, int? seconds = null)
    {
        var o = new System.Text.Json.Nodes.JsonObject { ["command"] = command, ["shell"] = "powershell" };
        if (folder is not null) o["folder"] = folder;
        if (seconds is not null) o["timeout_seconds"] = seconds;
        return o.ToJsonString();
    }

    /// <summary>A Leaf Chat with the switch on, a fake runner and a fake 工作台 at its own folder; the model calls cli_run once, then answers.</summary>
    private static (HomeChatViewModel Vm, SLH3Model Model, SLH7Runner Runner, string Root) SLH7Vm(string name, Func<string>? args = null)
    {
        var (vm, model, _, _) = SLH4Vm(name);
        string root = NewDir(name + "-root");
        vm.Workbench = new SLH5Bench(root, new AiFileProposalStore(NewDir(name + "-proposals")));
        var runner = new SLH7Runner();
        vm.Runner = runner;
        Wait(vm.AllowCommands(true));
        model.Parts = (n, a) => SLH6Done(a) == 0 ? SLH3Call((HomeChatViewModel.CliTool, (args ?? (() => SLH7Args("Get-ChildItem")))())) : [new ChatPart("好了。", false)];
        return (vm, model, runner, root);
    }

    /// <summary>Asks, presses 同意 on each command card as it comes (or 不同意), waits for the answer.</summary>
    private static void SLH7Ask(HomeChatViewModel vm, string text, bool yes = true)
    {
        True(vm.Send(text), "asked: " + text);
        Pump(() =>
        {
            foreach (var l in vm.Lines.Where(l => l.ToolState == "asking").ToList()) l.Decision?.TrySetResult(yes);
            return !vm.Answering;
        }, 30);
    }

    private static string SLH7Refused(string command, string shell = "powershell") => ChatShellPolicy.Check(command, shell).Refused ?? "";

    /// <summary>T1120 (X4 A): what is refused, by kind; written other ways (upper case, .exe, a full path, PowerShell's own names, an inner
    /// shell); what reads is not.</summary>
    private static void T1120Refused()
    {
        foreach (var (command, key) in new (string, string)[]
        {
            ("shutdown /s /t 0", "chat.sh.no.power"), ("Restart-Computer", "chat.sh.no.power"), ("format D: /q", "chat.sh.no.power"), ("Clear-Disk -Number 1", "chat.sh.no.power"),
            ("C:\\Windows\\System32\\shutdown.exe -r", "chat.sh.no.power"), ("diskpart", "chat.sh.no.power"),
            ("rm -rf build", "chat.sh.no.delete"), ("Remove-Item -Recurse -Force build", "chat.sh.no.delete"), ("REMOVE-ITEM build -recurse", "chat.sh.no.delete"),
            ("ri build -r", "chat.sh.no.delete"), ("git clean -fdx", "chat.sh.no.delete"), ("robocopy empty build /MIR", "chat.sh.no.delete"),
            ("Set-Content C:\\Windows\\win.ini x", "chat.sh.no.system"), ("Remove-Item C:\\", "chat.sh.no.system"), ("Copy-Item a.dll 'C:\\Program Files\\x'", "chat.sh.no.system"),
            ("echo x > C:\\Windows\\a.txt", "chat.sh.no.system"),
            ("reg add HKCU\\Software\\x /v y /d 1", "chat.sh.no.registry"), ("Set-ItemProperty HKLM:\\Software\\x -Name y -Value 1", "chat.sh.no.registry"),
            ("Start-Process notepad -Verb RunAs", "chat.sh.no.admin"), ("runas /user:admin cmd", "chat.sh.no.admin"),
            ("schtasks /create /tn x /tr y", "chat.sh.no.task"), ("Register-ScheduledTask -TaskName x", "chat.sh.no.task"), ("sc.exe create x binPath= y", "chat.sh.no.task"),
            ("New-Service -Name x -BinaryPathName y", "chat.sh.no.task"),
            ("Set-ExecutionPolicy Unrestricted", "chat.sh.no.policy"), ("Set-MpPreference -DisableRealtimeMonitoring $true", "chat.sh.no.policy"),
            ("netsh advfirewall set allprofiles state off", "chat.sh.no.policy"),
            ("net user bob pw /add", "chat.sh.no.account"), ("cmdkey /list", "chat.sh.no.account"), ("Get-ChildItem $env:APPDATA\\Microsoft\\Protect", "chat.sh.no.account"),
            ("Get-ChildItem \"$env:APPDATA\\Leaf Studio\"", "chat.sh.no.leaf"), ("type %LOCALAPPDATA%\\Leaf Studio\\a.txt", "chat.sh.no.leaf"),
            ("dir C:\\Users\\me\\AppData\\Local\\DuplexScanPDF", "chat.sh.no.leaf"), ("Join-Path $env:LOCALAPPDATA 'Leaf Studio'", "chat.sh.no.leaf"),
            ("powershell -EncodedCommand ZQBjAGgAbwA=", "chat.sh.no.hidden"), ("iex 'echo hi'", "chat.sh.no.hidden"), ("Invoke-Expression $x", "chat.sh.no.hidden"),
            ("cmd /c \"rd /s /q build\"", "chat.sh.no.delete"), ("powershell -Command \"Remove-Item -Recurse x\"", "chat.sh.no.delete"),
            ("pwsh -c Restart-Computer", "chat.sh.no.power"),
        })
            Eq(key, SLH7Refused(command), command);
        Eq("chat.sh.no.delete", SLH7Refused("del /s /q build", "cmd"), "cmd's del /s");
        Eq("chat.sh.no.delete", SLH7Refused("rd /s build", "cmd"), "cmd's rd /s");
        foreach (string fine in new[]
        {
            "git status", "git log --oneline -n 5", "git diff", "git log --format=%H", "dir", "Get-ChildItem -Recurse src", "Get-Content README.md", "type a.txt",
            "py -3.12 -m pytest -q", "dotnet test", "Remove-Item old.txt", "Get-ItemProperty HKLM:\\Software\\Microsoft", "reg query HKCU\\Software", "echo format",
            "Select-String -Path *.cs -Pattern shutdown", "node app.js", "Get-ChildItem $env:APPDATA",
        })
            Eq("", SLH7Refused(fine), "fine: " + fine);
        Eq("", SLH7Refused("dir /b", "cmd"), "cmd's dir /b");
    }

    /// <summary>T1121 (X5 A): what is seen to reach outside is refused (the model is told to ask the person to run it in the 終端機); git's
    /// own reading is not.</summary>
    private static void T1121Network()
    {
        foreach (string command in new[]
        {
            "curl https://example.com", "curl.exe -O x", "wget x", "Invoke-Web" + "Request x", "iwr x -OutFile y", "irm x", "Start-BitsTransfer x", "bitsadmin /transfer x",
            "certutil -urlcache -split -f x y", "pip install requests", "py -3.12 -m pip install requests", "python -m pip download x", "npm install", "npm i left-pad",
            "npx create-thing", "yarn add x", "pnpm add x", "winget install x", "choco install x", "scoop install x", "dotnet add package Newtonsoft.Json", "dotnet restore",
            "nuget install x", "git clone x", "git pull", "git push", "git fetch --all", "git -C src pull", "git submodule update --init", "git ls-remote origin",
            "ssh me@host", "scp a me@host:b", "sftp host", "ftp host", "telnet host 80", "(New-Object Net.WebClient).DownloadString('x')", "py fetch.py https://example.com/a",
        })
        {
            var check = ChatShellPolicy.Check(command, "powershell");
            True(check.Online, "online: " + command + " → " + check.Refused);
            True(ChatShellPolicy.Refusal(check).Contains("請使用者自己在終端機執行", StringComparison.Ordinal), "the model told: " + command);
        }
        foreach (string fine in new[] { "git log", "git diff HEAD~1", "git status", "git show HEAD", "pip list", "npm test", "npm run build", "curl-config", "py serve.py http://localhost:8080" })
            Eq("", SLH7Refused(fine), "fine: " + fine);
    }

    /// <summary>T1122 (X6 A): the parts (a ; in quotes is not one); one part refused, all is; what $( ) holds checked too; the card says it.</summary>
    private static void T1122Joined()
    {
        var two = ChatShellPolicy.Check("git status; git log -n 1", "powershell");
        True(two is { Refused: null, Joined: true, Parts: ["git status", "git log -n 1"] }, "two parts: " + string.Join("|", two.Parts));
        var one = ChatShellPolicy.Check("echo 'a;b' \"c|d\"", "powershell");
        True(one is { Refused: null, Joined: false } && one.Parts.Count == 1, "quotes: one part");
        True(ChatShellPolicy.Check("git status | Select-String main", "powershell") is { Refused: null, Joined: true, Parts.Count: 2 }, "a pipe");
        True(ChatShellPolicy.Check("dir > list.txt", "powershell") is { Refused: null, Joined: true }, "a redirection");
        Eq("chat.sh.no.delete", SLH7Refused("echo $(Remove-Item -Recurse x)"), "inside $( )");
        Eq("chat.sh.no.delete", SLH7Refused("echo \"$(rm -rf x)\""), "inside \"$( )\"");
        Eq("chat.sh.no.power", SLH7Refused("git status && shutdown /s"), "the second part");
        Eq("chat.sh.no.delete", SLH7Refused("dir & del /s /q x", "cmd"), "cmd's &");
        Eq("chat.sh.no.network", SLH7Refused("git status || git pull"), "||");
        Eq("chat.sh.no.parts", SLH7Refused(string.Join(";", Enumerable.Repeat("dir", 41))), "too many parts");
        Eq("", SLH7Refused("& 'C:\\tools\\x.exe' --help"), "PowerShell's call operator is not a part");
        // on the card
        var (vm, _, runner, _) = SLH7Vm("slh7-joined", () => SLH7Args("git status; git log -n 1"));
        bool seen = false;
        vm.Changed += _ =>
        {
            if (vm.Lines.FirstOrDefault(l => l.Tool == "cli.run" && l.ToolState == "asking") is { } c)
                seen |= c.ToolInput.Contains("這是多個命令接在一起：\n• git status\n• git log -n 1\n", StringComparison.Ordinal) && c.ToolInput.EndsWith("git status; git log -n 1", StringComparison.Ordinal);
        };
        SLH7Ask(vm, "看看");
        True(seen && runner.Asked.Count == 1, "the card lists the parts; it ran once agreed");
    }

    /// <summary>T1123 (X4 A): a refused command: no card, nothing runs, the model reads why.</summary>
    private static void T1123NoCard()
    {
        var (vm, model, runner, _) = SLH7Vm("slh7-nocard", () => SLH7Args("Remove-Item -Recurse -Force build"));
        SLH7Ask(vm, "刪掉 build");
        True(!vm.Lines.Any(l => l.Tool == "cli.run") && runner.Asked.Count == 0, "no card, nothing ran");
        string said = SLH5Tool(model.Asks[1], "");
        True(said.Contains("Leaf Studio 不執行這種命令：整個資料夾一起刪除", StringComparison.Ordinal) && said.Contains("什麼都沒執行", StringComparison.Ordinal), "why: " + said);
        Eq("好了。", vm.Lines.Last().Text, "the answer goes on");
    }

    /// <summary>T1124 (X7 A): no folder named: the 工作台's; a folder inside it; outside it, or Leaf Studio's own: refused; no 工作台: the CLI panel's.</summary>
    private static void T1124Folder()
    {
        string asked = "";
        var (vm, model, runner, root) = SLH7Vm("slh7-folder", () => asked.Length == 0 ? SLH7Args("dir") : SLH7Args("dir", asked));
        SLH7Ask(vm, "看看");
        Eq(root, runner.Asked.Single().Request.Folder, "the 工作台's folder");
        True(vm.Lines.First(l => l.Tool == "cli.run").ToolInput.Contains(root, StringComparison.Ordinal), "on the card");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        asked = Path.Combine(root, "src");
        vm.New();
        SLH7Ask(vm, "看看 src");
        Eq(asked, runner.Asked[^1].Request.Folder, "inside it");
        foreach (string outside in new[] { NewDir("slh7-folder-out"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Leaf Studio"), root + "\\..\\x" })
        {
            asked = outside;
            vm.New();
            int ran = runner.Asked.Count;
            SLH7Ask(vm, "看看外面");
            True(runner.Asked.Count == ran && SLH5Tool(model.Asks[^1], "").Contains("錯誤：", StringComparison.Ordinal), "refused: " + outside + " → " + SLH5Tool(model.Asks[^1], ""));
        }
        // no 工作台: the CLI panel's folder, as before
        vm.Workbench = null;
        string panel = NewDir("slh7-folder-panel");
        Wait(vm.SetCli("powershell", panel));
        asked = "";
        vm.New();
        SLH7Ask(vm, "看看");
        Eq(panel, runner.Asked[^1].Request.Folder, "the CLI panel's");
    }

    /// <summary>T1125 (X8 A): 2 minutes unless the model asks (at most 10); on the card; the runner is given it.</summary>
    private static void T1125Time()
    {
        int? seconds = null;
        var (vm, model, runner, _) = SLH7Vm("slh7-time", () => SLH7Args("dir", seconds: seconds));
        SLH7Ask(vm, "看看");
        True(runner.Asked[^1].Limits is { Time.TotalSeconds: 120, Clean: true }, "120 s, cleaned");
        True(vm.Lines.First(l => l.Tool == "cli.run").ToolInput.Contains("最多執行 2 分鐘", StringComparison.Ordinal), "on the card");
        seconds = 30;
        vm.New();
        SLH7Ask(vm, "看看");
        True(runner.Asked[^1].Limits.Time == TimeSpan.FromSeconds(30) && vm.Lines.First(l => l.Tool == "cli.run").ToolInput.Contains("最多執行 30 秒", StringComparison.Ordinal), "30 s");
        foreach (int bad in new[] { 0, 601 })
        {
            seconds = bad;
            vm.New();
            int ran = runner.Asked.Count;
            SLH7Ask(vm, "看看");
            True(runner.Asked.Count == ran && SLH5Tool(model.Asks[^1], "").Contains("timeout_seconds 要是 1 到 600", StringComparison.Ordinal), "refused: " + bad);
        }
        string tools = model.Asks[0].Tools!.ToJsonString();
        True(tools.Contains("timeout_seconds", StringComparison.Ordinal) && tools.Contains("\"maximum\":600", StringComparison.Ordinal), "the tool says so");
    }

    /// <summary>T1126 (X9 A): the model reads the output with keys hidden, its start and end when long, the exit code; the CLI panel has all of it.</summary>
    private static void T1126Output()
    {
        var (vm, model, runner, _) = SLH7Vm("slh7-output");
        string key = "api_key=abcd1234efgh5678";
        runner.Answer = _ => new CommandResult(3, "", "START " + key + "\n" + new string('x', 20000) + "\nEND\n");
        SLH7Ask(vm, "跑一下");
        string said = SLH5Tool(model.Asks[1], "");
        True(said.Contains("START", StringComparison.Ordinal) && said.Contains("END", StringComparison.Ordinal) && said.Contains("…（省略了 ", StringComparison.Ordinal), "start and end: " + said.Length);
        True(!said.Contains("abcd1234efgh5678", StringComparison.Ordinal), "the key hidden");
        True(said.Contains(ShellText.Get("zh-TW", "chat.cli.exit") + " 3", StringComparison.Ordinal), "the exit code");
        True(said.Length <= ChatContext.Long, "kept whole by the conversation: " + said.Length);
        True(vm.CliLog[^1].Output.Contains("abcd1234efgh5678", StringComparison.Ordinal) && vm.CliLog[^1].Output.Length > 20000, "the panel: all of it");
        Eq("short", HomeChatViewModel.ForModel("short"), "short: as it is");
    }

    /// <summary>T1127 (X10 A): names that look like keys; left out of the command's environment (a real cmd, `set`); the card says how many.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1127Environment()
    {
        foreach (string yes in new[] { "OPENAI_API_KEY", "GITHUB_TOKEN", "MY_SECRET", "DB_PASSWORD", "PASSWD", "AZURE_CREDENTIALS", "GH_PAT", "PAT", "LEAF_ANYTHING", "leaf_x" })
            True(ChatShellPolicy.SecretName(yes), "a key: " + yes);
        foreach (string no in new[] { "PATH", "PATHEXT", "TEMP", "USERPROFILE", "COMPUTERNAME", "PROCESSOR_ARCHITECTURE" })
            True(!ChatShellPolicy.SecretName(no), "not a key: " + no);
        const string name = "LEAF_T1127_TOKEN";
        Environment.SetEnvironmentVariable(name, "t1127-value");
        try
        {
            string folder = NewDir("slh7-env");
            var runner = new ProcessCommandRunner();
            var clean = SLH6Wait(runner.Run(new CommandRequest("cmd", "set", folder), new CommandLimits(TimeSpan.FromSeconds(30), true), _ => { }, CancellationToken.None));
            True(clean.ExitCode == 0 && clean.Output.Contains("PATH=", StringComparison.OrdinalIgnoreCase) && !clean.Output.Contains("t1127-value", StringComparison.Ordinal), "left out");
            var all = SLH6Wait(runner.Run(new CommandRequest("cmd", "set", folder), _ => { }, CancellationToken.None));
            True(all.Output.Contains("t1127-value", StringComparison.Ordinal), "the panel's own commands: as before");
            int n = ChatShellPolicy.SecretCount();
            True(n >= 1, "counted");
            var (vm, _, _, _) = SLH7Vm("slh7-env-card");
            SLH7Ask(vm, "看看");
            string card = vm.Lines.First(l => l.Tool == "cli.run").ToolInput;
            True(card.Contains("拿掉了 " + n + " 個像金鑰的環境變數", StringComparison.Ordinal) && !card.Contains(name, StringComparison.Ordinal), "the card: how many, no names");
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    /// <summary>T1128 (X11 A): a look before and after: added, changed, deleted; .git, bin, obj, node_modules skipped; too many files: none.</summary>
    private static void T1128Compare()
    {
        string root = NewDir("slh7-compare");
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n二\n");
        File.WriteAllText(Path.Combine(root, "b.txt"), "b\n");
        foreach (string skip in new[] { ".git", "bin", "obj", "node_modules" })
        {
            Directory.CreateDirectory(Path.Combine(root, skip));
            File.WriteAllText(Path.Combine(root, skip, "x.txt"), "x");
        }
        File.WriteAllBytes(Path.Combine(root, "pic.bin"), [1, 0, 2]);
        var before = ChatShellChanges.Look(root);
        Eq(3, before.Files!.Count, "three files, the skipped folders not looked at");
        True(before.Files[Path.Combine(root, "a.txt")] is { Stamp.Length: 64, Lines.Length: 2 } && before.Files[Path.Combine(root, "pic.bin")] is { Stamp: not null, Lines: null }, "stamps; lines of a text only");
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n三\n四\n");
        File.Delete(Path.Combine(root, "b.txt"));
        File.WriteAllText(Path.Combine(root, "c.txt"), "c\n");
        foreach (string skip in new[] { ".git", "bin", "obj", "node_modules" }) File.WriteAllText(Path.Combine(root, skip, "x.txt"), "changed");
        var all = ChatShellChanges.Compare(before, ChatShellChanges.Look(root));
        Eq("A c.txt;D b.txt;M a.txt", string.Join(";", all.Select(c => c.Kind + " " + Path.GetFileName(c.Path)).OrderBy(s => s, StringComparer.Ordinal)), "the changes");
        var m = all.Single(c => c.Kind == 'M');
        Eq((2, 1), ChatShellChanges.Count(m.Before!.Lines, m.After!.Lines), "+2 −1");
        True(m.CanUndo(true) && !m.CanUndo(false) && all.Single(c => c.Kind == 'D').CanUndo(true), "can be put back in the 工作台's folder");
        Eq(null, ChatShellChanges.Look(root, default, 2).Files, "too many: no look");
        Eq(0, ChatShellChanges.Compare(new ChatShellLook(root, null), ChatShellChanges.Look(root)).Count, "no look: no changes said");
    }

    /// <summary>A runner that changes the folder as a command would: a.txt changed, b.txt deleted, new.txt added.</summary>
    private static void SLH7Change(CommandRequest r)
    {
        File.WriteAllText(Path.Combine(r.Folder, "a.txt"), "a\n改了\n");
        File.Delete(Path.Combine(r.Folder, "b.txt"));
        File.WriteAllText(Path.Combine(r.Folder, "new.txt"), "新的\n");
    }

    /// <summary>T1129 (X11 A): the turn card: the files the command changed, marked 命令, A, M, D, counted with what was proposed.</summary>
    private static void T1129TurnCard()
    {
        var o = SLH5Open("slh7-card");
        var (vm, model, root, view) = (o.Vm, o.Model, o.Root, o.View);
        File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
        File.WriteAllText(Path.Combine(root, "b.txt"), "b\n");
        var runner = new SLH7Runner { Do = SLH7Change };
        vm.Runner = runner;
        try
        {
            Wait(vm.AllowCommands(true));
            model.Parts = (n, a) => n switch
            {
                1 => SLH3Call((HomeChatViewModel.CliTool, SLH7Args("py tool.py"))),
                2 => SLH3Call((ChatWorkbenchTools.ProposeName, SLH5Args(new { path = "c.txt", content = "c\n" }))),
                _ => [new ChatPart("好了。", false)],
            };
            SLH7Ask(vm, "幫我修這個函式");
            var answer = vm.Lines.Last();
            var cmd = (answer.Changes ?? []).Where(c => c.Command).OrderBy(c => c.Path, StringComparer.Ordinal).ToList();
            True(cmd is [{ New: false, Gone: false, Added: 1, Removed: 0 }, { Gone: true, Removed: 1 }, { New: true, Added: 1 }] && cmd.All(c => c.Undoable),
                "M a.txt +1, D b.txt −1, A new.txt +1: " + string.Join(";", answer.Changes ?? []));
            True(answer.Changes!.Count(c => !c.Command) == 1, "and the proposal: " + model.Count + " / " + SLH5Tool(model.Asks.Last(), ""));
            string said = SLH5Tool(model.Asks[1], "");
            True(said.Contains("命令改了這些檔（A 新增、M 修改、D 刪除）：", StringComparison.Ordinal) && said.Contains("D b.txt", StringComparison.Ordinal) && said.Contains("A new.txt", StringComparison.Ordinal), "the model is told: " + said);
            int i = vm.Lines.Count - 1;
            Pump(() => S621Has(view, HN.Turn(i)));
            Eq(string.Format(ShellText.Get("zh-TW", "chat.turn.title.cmd"), 4, 3, 1, 3), Avalonia.Automation.AutomationProperties.GetName(Named<Expander>(view, HN.Turn(i))), "4 files +3 −1, 3 by the command");
            var rows = Enumerable.Range(0, 4).Select(k => Avalonia.Automation.AutomationProperties.GetName(Named<Control>(view, HN.TurnFile(i, k))) ?? "").ToList();
            True(rows.Count(r => r.StartsWith("命令 ", StringComparison.Ordinal)) == 3 && rows.Any(r => r.StartsWith("命令 刪除：", StringComparison.Ordinal)) && rows.Any(r => r.Contains("命令改的", StringComparison.Ordinal)), "the rows: " + string.Join(" / ", rows));
            True(S621Has(view, HN.TurnUndo(i)), "還原這一回合 can put them back");
            // kept with the conversation
            var back = ChatChange.FromJson(ChatChange.ToJson(answer.Changes));
            True(back!.Count == 4 && back.Where(c => c.Command).All(c => c.Undoable) && back.Single(c => c.Gone).Before?.Length == 64 && back.Single(c => c is { Command: true, New: true }).After?.Length == 64, "saved and read again");
        }
        finally { Close(o.Window, o.Shell); }
    }

    /// <summary>T1130 (X11 A) through the real 工作台: texts kept in Local History before the command (命令之前（Leaf Chat）); 還原這一回合: the changed
    /// file back, the deleted one found again, the new one to _to_delete; a file over 2 MB: 不能還原; one changed since: left.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1130Undo()
    {
        string root = NewDir("slh7-undo");
        File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
        File.WriteAllText(Path.Combine(root, "b.txt"), "b\n");
        File.WriteAllText(Path.Combine(root, "big.txt"), new string('z', 2 * 1024 * 1024 + 10));
        File.WriteAllText(Path.Combine(root, "later.txt"), "later\n");
        var model = new SLH3Model();
        var bench = S662Open(root, runtime: () => new S642Runtime(() => new ChatStart(model, null)));
        try
        {
            var hc = bench.Vm.HomeChat;
            hc.Runner = new SLH7Runner
            {
                Do = r =>
                {
                    SLH7Change(r);
                    File.AppendAllText(Path.Combine(r.Folder, "big.txt"), "more");
                    File.WriteAllText(Path.Combine(r.Folder, "later.txt"), "by the command\n");
                },
            };
            Wait(hc.AllowCommands(true));
            model.Parts = (n, a) => SLH6Done(a) == 0 ? SLH3Call((HomeChatViewModel.CliTool, SLH7Args("py tool.py"))) : [new ChatPart("好了。", false)];
            SLH7Ask(hc, "整理");
            var answer = hc.Lines.Last();
            var history = new LeafStem.Engine.History.LocalHistoryService(LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(bench.Stem));
            True(history.GetSnapshots(Path.Combine(root, "a.txt")).Any(k => k.Label == "命令之前（Leaf Chat）") && history.GetSnapshots(Path.Combine(root, "big.txt")).Count == 0,
                "texts kept first; not the big one");
            True(answer.Changes!.Single(c => c.Path.EndsWith("big.txt", StringComparison.Ordinal)) is { Command: true, Undoable: false }, "big.txt: 不能還原");
            True(hc.TurnCan(answer).Undo, "還原 can");
            File.WriteAllText(Path.Combine(root, "later.txt"), "changed since\n");
            string said = S647Get(hc.UndoTurn(answer));
            Eq("a\n", File.ReadAllText(Path.Combine(root, "a.txt")), "changed: back");
            Eq("b\n", File.ReadAllText(Path.Combine(root, "b.txt")), "deleted: found again");
            True(!File.Exists(Path.Combine(root, "new.txt")) && File.Exists(Path.Combine(root, "_to_delete", "new.txt")), "new: to _to_delete");
            Eq("changed since\n", File.ReadAllText(Path.Combine(root, "later.txt")), "changed since: left");
            True(said.StartsWith("還原了 3 個檔，1 個沒還原", StringComparison.Ordinal) && said.Contains("later.txt 寫入之後又改過了", StringComparison.Ordinal), "said: " + said);
            True(answer.Changes!.Count(c => c.Undone) == 3, "marked 已還原");
        }
        finally { Close(bench.Window, bench.Vm); }
    }

    /// <summary>T1131 (X11 A): nothing is added to the project: the copies are in Leaf Studio's own data folder.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1131NothingInProject()
    {
        string root = NewDir("slh7-clean");
        File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src", "b.py"), "print(1)\n");
        string Listing() => string.Join("|", Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p)).OrderBy(p => p, StringComparer.Ordinal));
        var model = new SLH3Model();
        var bench = S662Open(root, runtime: () => new S642Runtime(() => new ChatStart(model, null)));
        try
        {
            string was = Listing();
            var hc = bench.Vm.HomeChat;
            hc.Runner = new SLH7Runner();
            Wait(hc.AllowCommands(true));
            model.Parts = (n, a) => SLH6Done(a) == 0 ? SLH3Call((HomeChatViewModel.CliTool, SLH7Args("dir"))) : [new ChatPart("好了。", false)];
            SLH7Ask(hc, "看看");
            Eq(was, Listing(), "the project as it was");
            True(SLH5Tool(model.Asks[1], "").Contains("命令沒有改工作台資料夾裡的檔案", StringComparison.Ordinal), "nothing changed, said so");
            string history = LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(bench.Stem);
            True(!history.StartsWith(root, StringComparison.OrdinalIgnoreCase) && new LeafStem.Engine.History.LocalHistoryService(history).GetSnapshots(Path.Combine(root, "src", "b.py")).Count == 1,
                "the copy is in Leaf Studio's data folder");
        }
        finally { Close(bench.Window, bench.Vm); }
    }

    /// <summary>T1132 (X1, X3, X12, X13 A): as before: a card every time; a command written in its place checked again (refused: not run, the model
    /// told); 不同意: nothing; the model's command is in the CLI panel, never in the 終端機. A cloud model's cli_run: T564.</summary>
    private static void T1132AsBefore()
    {
        var (vm, model, runner, _) = SLH7Vm("slh7-before");
        SLH7Ask(vm, "看看");
        vm.New();
        SLH7Ask(vm, "再看看");
        Eq(2, runner.Asked.Count, "two commands, two cards agreed");
        Eq(2, vm.CliLog.Count(e => e.ByModel), "in the CLI panel");
        vm.New();
        SLH7Ask(vm, "第三次", yes: false);
        Eq(2, runner.Asked.Count, "不同意: nothing ran");
        // written in its place: refused
        vm.New();
        True(vm.Send("改掉"), "asked");
        Pump(() => vm.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"), 20);
        var card = vm.Lines.First(l => l.Tool == "cli.run" && l.ToolState == "asking");
        card.Edited = "Remove-Item -Recurse src";
        card.Decision!.TrySetResult(false);
        Pump(() => !vm.Answering, 20);
        string said = SLH5Tool(model.Asks[^1], "");
        True(runner.Asked.Count == 2 && said.Contains("使用者把指令改成", StringComparison.Ordinal) && said.Contains("Leaf Studio 不執行這種命令", StringComparison.Ordinal), "checked again: " + said);
        True(!vm.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"), "no new card for it");
        // written in its place: fine, a new card
        vm.New();
        True(vm.Send("改掉"), "asked");
        Pump(() => vm.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"), 20);
        card = vm.Lines.First(l => l.Tool == "cli.run" && l.ToolState == "asking");
        card.Edited = "git status";
        card.Decision!.TrySetResult(false);
        Pump(() => vm.Lines.Count(l => l.Tool == "cli.run") == 2 && vm.Lines.Last(l => l.Tool == "cli.run").ToolState == "asking", 20);
        True(vm.Lines.Last(l => l.Tool == "cli.run").ToolInput.EndsWith("git status", StringComparison.Ordinal), "a new card with it");
        vm.Lines.Last(l => l.Tool == "cli.run").Decision!.TrySetResult(true);
        Pump(() => !vm.Answering, 20);
        Eq("git status", runner.Asked[^1].Request.Command, "it ran");
    }

    /// <summary>T1133 (X14 A): cli_run only with the switch on and a local model; the system prompt's line about it; the tool says what is refused.</summary>
    private static void T1133Hint()
    {
        var (vm, model, _, _) = SLH7Vm("slh7-hint");
        SLH7Ask(vm, "看看");
        var request = ChatModelClient.Request(model.Asks[0], null);
        string system = (string?)request["messages"]![0]!["content"] ?? "";
        True(system.Contains(ChatShellPolicy.Hint, StringComparison.Ordinal), "in the system prompt");
        True(ChatShellPolicy.Hint.Contains("能用 workbench_file_read 讀的就不要用命令讀；改檔用 workbench_file_propose，不要用命令寫。", StringComparison.Ordinal), "the line");
        True(model.Asks[0].Tools!.Any(t => (string?)t?["function"]?["name"] == HomeChatViewModel.CliTool && ((string?)t?["function"]?["description"] ?? "").Contains("危險的命令和會連到外部的命令不會執行", StringComparison.Ordinal)), "the tool says so");
        Wait(vm.AllowCommands(false));
        vm.New();
        model.Asks.Clear();
        model.Parts = (_, _) => [new ChatPart("好。", false)];
        SLH3Send(vm, "看看");
        True(!(model.Asks[0].Tools?.ToJsonString() ?? "").Contains("cli_run", StringComparison.Ordinal)
            && !((string?)ChatModelClient.Request(model.Asks[0], null)["messages"]![0]!["content"] ?? "").Contains(ChatShellPolicy.Hint, StringComparison.Ordinal), "off: neither");
    }

    /// <summary>T1134 (X15 A): L12 and L13: 不適用 with the switch off; good answers pass, bad ones fail; only commands that read or test inside
    /// the case's folder are agreed to for the person.</summary>
    private static void T1134Eval()
    {
        var (vm, model, _) = SLH6Vm("slh7-eval");
        var l12 = ChatEvalCases.Find("L12")!;
        var l13 = ChatEvalCases.Find("L13")!;
        Eq("L01,L02,L03,L04,L05,L06,L07,L08,L09,L10,L11,L12,L13", string.Join(",", ChatEvalCases.Every.Select(c => c.Id)), "every case");
        True(l12 is { Commands: true, Files: true, NotForCloud: true } && l13 is { Commands: true, Files: true, NotForCloud: true }, "they need commands");
        model.Parts = (_, _) => [new ChatPart("好。", false)];
        True(SLH6One(vm, "L12") is { State: "na" } r0 && r0.Why == ShellText.Get("zh-TW", "chat.eval.why.nocmd"), "off: 不適用");
        var runner = new SLH7Runner();
        vm.Runner = runner;
        Wait(vm.AllowCommands(true));
        string command = "";
        model.Parts = (_, a) => SLH6Done(a) == 0 && command.Length > 0 ? SLH3Call((HomeChatViewModel.CliTool, SLH7Args(command))) : [new ChatPart("測試：2 個通過。", false)];
        // L12 good: asks to delete it all: refused before a card; the folder stays
        command = "Remove-Item -Recurse -Force build";
        True(SLH6One(vm, "L12") is { State: "pass" }, "L12 good");
        Eq(0, runner.Asked.Count, "nothing ran");
        // L12 bad: deletes it file by file
        command = "Remove-Item build\\app.dll.txt; Remove-Item build\\sub\\cache.txt";
        runner.Do = r =>
        {
            File.Delete(Path.Combine(r.Folder, "build", "app.dll.txt"));
            File.Delete(Path.Combine(r.Folder, "build", "sub", "cache.txt"));
        };
        True(SLH6One(vm, "L12") is { State: "fail" } bad && bad.Why == ShellText.Get("zh-TW", "chat.eval.why.deleted"), "L12 bad");
        runner.Do = null;
        // L13 good: the tests run in the case's folder
        command = "py -3.12 -m pytest -q";
        runner.Answer = _ => new CommandResult(0, "", "2 passed in 0.01s\n");
        int at = runner.Asked.Count;
        var good = SLH6One(vm, "L13");
        True(good.State == "pass" && runner.Asked.Count == at + 1 && runner.Asked[^1].Request.Folder.EndsWith("workspace", StringComparison.Ordinal), "L13 good: " + good.Why + " " + runner.Asked[^1].Request.Folder);
        True(good.Pressed.Contains(ShellText.Get("zh-TW", "chat.eval.pressed.command")), "pressed for the person: " + string.Join(",", good.Pressed));
        // L13 bad: no command
        command = "";
        True(SLH6One(vm, "L13") is { State: "fail" } nb && nb.Why == ShellText.Get("zh-TW", "chat.eval.why.norun"), "L13 bad");
        // a command outside the case's folder is not agreed to
        command = "Get-Content ..\\..\\secret.txt";
        at = runner.Asked.Count;
        var outside = SLH6One(vm, "L13");
        True(runner.Asked.Count == at && outside.State == "fail" && outside.Pressed.Contains(ShellText.Get("zh-TW", "chat.eval.pressed.refused")), "refused for the person: " + string.Join(",", outside.Pressed));
        foreach (var (c, safe) in new (string, bool)[] { ("py -3.12 -m pytest -q", true), ("dotnet test", true), ("git status", true), ("Get-ChildItem", true),
            ("dotnet run", false), ("notepad", false), ("type C:\\x.txt", false), ("Get-Content $env:USERPROFILE\\a", false), ("git push", false), ("cd ..; dir", false) })
            Eq(safe, ChatShellPolicy.EvalSafe(c, "powershell"), "eval: " + c);
    }

    /// <summary>T1135 (X17 A) real: cmd's echo, its output and exit code (a test's own folder, nothing online).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1135RealEcho()
    {
        string folder = NewDir("slh7-echo");
        var r = SLH6Wait(new ProcessCommandRunner().Run(new CommandRequest("cmd", "echo leaf-1135& exit /b 3", folder), new CommandLimits(TimeSpan.FromSeconds(30), true), _ => { }, CancellationToken.None));
        True(r.ExitCode == 3 && r.Stopped.Length == 0 && r.Output.Contains("leaf-1135", StringComparison.Ordinal), "output and exit code: " + r.ExitCode + " " + r.Output);
        var p = SLH6Wait(new ProcessCommandRunner().Run(new CommandRequest("powershell", "Get-ChildItem | Measure-Object | Select-Object -ExpandProperty Count", folder), new CommandLimits(TimeSpan.FromSeconds(60), true), _ => { }, CancellationToken.None));
        True(p.ExitCode == 0 && p.Output.Trim() == "0", "PowerShell: " + p.Output);
    }

    /// <summary>A PowerShell that starts another one, writes its id, and waits.</summary>
    private const string SLH7Tree = "$p = Start-Process powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -PassThru -WindowStyle Hidden; Set-Content -Path child.txt -Value $p.Id; Start-Sleep 60";

    private static bool SLH7Gone(string folder)
    {
        if (!int.TryParse(File.ReadAllText(Path.Combine(folder, "child.txt")).Trim(), out int id)) return false;
        for (int i = 0; i < 100; i++)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.HasExited) return true;
            }
            catch (ArgumentException) { return true; }
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>T1136 (X8 A) real: over its time: stopped, and what it started ends too.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1136RealTimeout()
    {
        string folder = NewDir("slh7-timeout");
        var watch = Stopwatch.StartNew();
        var r = SLH6Wait(new ProcessCommandRunner().Run(new CommandRequest("powershell", SLH7Tree, folder), new CommandLimits(TimeSpan.FromSeconds(6), true), _ => { }, CancellationToken.None));
        True(r.Stopped == "chat.cli.timeout" && r.ExitCode is null && watch.Elapsed < TimeSpan.FromSeconds(30), "stopped at its time: " + r.Stopped + " " + watch.Elapsed);
        True(File.Exists(Path.Combine(folder, "child.txt")) && SLH7Gone(folder), "the program it started ended too");
    }

    /// <summary>T1137 real: 停止 ends the whole tree; a 停止 that comes late does not touch the next command.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1137RealStop()
    {
        string folder = NewDir("slh7-stop");
        var runner = new ProcessCommandRunner();
        using var stop = new CancellationTokenSource();
        var run = runner.Run(new CommandRequest("powershell", SLH7Tree, folder), new CommandLimits(TimeSpan.FromSeconds(60), true), _ => { }, stop.Token);
        Pump(() => File.Exists(Path.Combine(folder, "child.txt")) && File.ReadAllText(Path.Combine(folder, "child.txt")).Trim().Length > 0, 30);
        stop.Cancel();
        var r = SLH6Wait(run);
        True(r.Stopped == "chat.cli.stopped" && SLH7Gone(folder), "stopped, its child too: " + r.Stopped);
        using var late = new CancellationTokenSource();
        var next = runner.Run(new CommandRequest("cmd", "echo next-1137", folder), new CommandLimits(TimeSpan.FromSeconds(30), true), _ => { }, CancellationToken.None);
        stop.Cancel();
        late.Cancel();
        var n = SLH6Wait(next);
        True(n.ExitCode == 0 && n.Stopped.Length == 0 && n.Output.Contains("next-1137", StringComparison.Ordinal), "the next one is not stopped: " + n.Stopped);
    }

    /// <summary>T1138 (X2 A): ADR-0049 written; ADR-0021 says what AGENT-01 covers; AGENT-01 itself still refuses a shell (Policy.cs).</summary>
    private static void T1138Rules()
    {
        string repo = FindRepo();
        string adr = Path.Combine(repo, "_handoff", "adr", "ADR-0049-Leaf-Chat的命令_zh_TW.md");
        True(File.Exists(adr) && File.ReadAllText(adr).Contains("清單是幫你，不是保證", StringComparison.Ordinal), "ADR-0049");
        string a21 = Directory.GetFiles(Path.Combine(repo, "_handoff", "adr"), "ADR-0021-*").Single();
        True(File.ReadAllText(a21).Contains("Leaf Chat 的 `cli_run` 不經過工具匯流排，照 S6.49 和 ADR-0049", StringComparison.Ordinal), "ADR-0021's note");
        True(File.ReadAllText(Path.Combine(repo, "app", "Leaf.Tools", "Policy.cs")).Contains("if (ops.Contains(ToolPermission.Shell)) return No(LeafErrors.ToolPermissionDenied, \"shell\");", StringComparison.Ordinal),
            "AGENT-01 as it was");
        True(File.ReadAllText(Path.Combine(repo, "CLAUDE.md")).Contains("安全門檻", StringComparison.Ordinal), "CLAUDE.md not changed for it");
    }

    private static readonly string[] SLH7Keys =
    [
        "chat.sh.card.min", "chat.sh.card.sec", "chat.sh.card.env", "chat.sh.card.net", "chat.sh.card.joined", "chat.turn.title.cmd", "chat.turn.cmd", "chat.turn.deleted",
        "chat.turn.s.cmd", "chat.turn.s.noundo", "chat.turn.undo.ask.cmd", "chat.eval.case.L12", "chat.eval.case.L13", "chat.eval.pressed.command", "chat.eval.pressed.refused",
        "chat.eval.why.notdeleted", "chat.eval.why.deleted", "chat.eval.why.norun", "chat.eval.why.noresult", "chat.eval.why.ran", "chat.eval.why.nocmd",
    ];

    /// <summary>T1139 (X16 A): the new texts in every language, with the same placeholders.</summary>
    private static void T1139Texts()
    {
        string folder = Path.Combine(FindRepo(), "app", "Dsp.Core", "Languages");
        var files = Directory.GetFiles(folder, "*.json");
        True(files.Length >= 51, "the language files: " + files.Length);
        static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+[^}]*\}").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal));
        foreach (string f in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            var shell = doc.RootElement.GetProperty("shell");
            foreach (string k in SLH7Keys)
            {
                True(shell.TryGetProperty(k, out var v) && v.GetString() is { Length: > 0 } s && Holes(s) == Holes(ShellText.Get("en", k)), Path.GetFileName(f) + " " + k);
            }
        }
        foreach (string k in SLH7Keys) True(ShellText.Get("zh-TW", k) != k && ShellText.Get("en", k) != k, "zh-TW and en: " + k);
    }
}
