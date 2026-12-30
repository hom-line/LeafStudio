"""Leaf suite runner checks using fake component folders and isolated profiles."""
import hashlib
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from tools import run_suite as S

ROOT = Path(__file__).resolve().parents[1]


class Runner(unittest.TestCase):
    def setUp(self):
        (ROOT / "tmp").mkdir(exist_ok=True)
        self.folder = tempfile.TemporaryDirectory(prefix="s52b-runner-", dir=ROOT / "tmp")
        self.tmp = Path(self.folder.name)
        (self.tmp / "ev").mkdir()
        (self.tmp / "work").mkdir()
        # fix-tests G1: main() here takes the tests' own lock file, never the computer's
        self.lock_env = mock.patch.dict(os.environ, {"LEAF_SUITE_LOCK": str(self.tmp / "suite.lock")})
        self.lock_env.start()
        self.addCleanup(self.lock_env.stop)

    def tearDown(self):
        self.folder.cleanup()

    def ctx(self):
        return {
            "cfg": {
                "test_notes": {"root": str(self.tmp / "no-notes"), "unit_projects": []},
                "pdfstudio": {"source": str(self.tmp / "no-studio"), "candidate_worker": "", "modes": []},
                "engine": {"source": str(self.tmp / "no-engine")},
            },
            "ev": self.tmp / "ev", "work": self.tmp / "work", "quick": True,
        }

    def test_missing_components_are_not_run(self):
        ctx = self.ctx()
        for fn in (S.section_notes, S.section_studio):
            section = fn(ctx)
            self.assertEqual(section.verdict, "NOT_RUN", section.items)
            self.assertIn("not found", section.items[0]["detail"])

    def test_verdict_rules(self):
        section = S.Section("x")
        section.item("a", True)
        section.item("b", None, "why")
        self.assertEqual(section.close().verdict, "PASS")
        section.item("c", False)
        self.assertEqual(section.close().verdict, "FAIL")
        self.assertEqual(S.Section("empty").close().verdict, "NOT_RUN")

    def test_copy_skips_build_output_and_listing_sees_writes(self):
        src = self.tmp / "src"
        for rel in ("a.cs", "sub/b.cs", "bin/x.dll", "sub/obj/y.json", "evidence/old.json", ".git/HEAD"):
            path = src / rel
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(rel, encoding="utf-8")
        dst = S.copy_source(src, self.tmp / "copy")
        got = sorted(str(p.relative_to(dst)).replace(os.sep, "/") for p in dst.rglob("*") if p.is_file())
        self.assertEqual(got, ["a.cs", "sub/b.cs"])
        before = S.listing(src)
        self.assertNotIn(".git" + os.sep + "HEAD", before)
        (src / "sub" / "b.cs").write_text("changed and longer", encoding="utf-8")
        self.assertNotEqual(S.listing(src), before)

    def test_config_environment_overrides(self):
        config = self.tmp / "suite.json"
        config.write_text(json.dumps({
            "test_notes": {"root": "A"}, "pdfstudio": {"source": "B", "candidate_worker": "C"},
            "tk_reference": {"source": "D"}, "engine": {"source": "E"},
        }), encoding="utf-8")
        with mock.patch.dict(os.environ, {
            "DSP_SUITE_NOTES_ROOT": "X", "DSP_SUITE_STUDIO_SOURCE": "",
            "DSP_SUITE_STUDIO_WORKER": "Z", "LEAF_SUITE_TK_SOURCE": "Y",
        }):
            loaded = S.load_config(config)
        self.assertEqual((loaded["test_notes"]["root"], loaded["pdfstudio"]["source"],
                          loaded["pdfstudio"]["candidate_worker"], loaded["tk_reference"]["source"]),
                         ("X", "B", "Z", "Y"))

    def test_throwaway_environment(self):
        profile = self.tmp / "profile"
        with mock.patch.dict(os.environ, {"APPDATA": str(self.tmp / "fake-real"), "LOCALAPPDATA": str(self.tmp / "fake-local")}):
            env = S.throwaway_env(profile)
        self.assertEqual(env["APPDATA"], str(profile / "roaming"))
        self.assertEqual(env["LOCALAPPDATA"], str(profile / "local"))
        self.assertEqual(env["TESTNOTES_TEST_PROFILE"], str(profile))
        self.assertEqual(env["DS_REAL_APPDATA"], str(profile / "not-real"))
        self.assertTrue((profile / "roaming").is_dir())
        self.assertTrue((profile / "local").is_dir())
        self.assertTrue((profile / "roaming" / "Leaf Studio" / "community_preferences.json").is_file())  # S6.20 (R5 A)

    def test_engine_missing_is_not_run(self):
        ctx = self.ctx()
        section = S.section_engine(ctx)
        self.assertEqual(section.verdict, "NOT_RUN", section.items)
        self.assertIn("not found", section.items[0]["detail"])

    def test_engine_source_environment_override(self):
        config = self.tmp / "suite.json"
        config.write_text(json.dumps({"engine": {"source": "E"}}), encoding="utf-8")
        with mock.patch.dict(os.environ, {"DSP_SUITE_ENGINE_SOURCE": "Y"}):
            self.assertEqual(S.load_config(config)["engine"]["source"], "Y")
        with mock.patch.dict(os.environ, {"DSP_SUITE_ENGINE_SOURCE": ""}):
            self.assertEqual(S.load_config(config)["engine"]["source"], "E")

    def test_engine_manifest_verification(self):
        folder = self.tmp / "worker"
        approval = self.tmp / "pdfium.approved.sha256"
        folder.mkdir()
        (folder / "pdfium.dll").write_bytes(b"approved pdfium")
        (folder / "DspEngine.Worker.exe").write_bytes(b"MZ worker")
        approved = hashlib.sha256(b"approved pdfium").hexdigest().upper()
        approval.write_text(approved + "\r\n", encoding="ascii")

        def manifest(**extra):
            files = [
                {"path": p.name, "size": p.stat().st_size, "sha256": hashlib.sha256(p.read_bytes()).hexdigest().upper()}
                for p in sorted(folder.iterdir()) if p.name != "worker.manifest.json"
            ]
            data = dict({"pdfiumSha256": approved, "selfContained": True, "pdfiumVersion": "158.0.8125",
                         "engineVersion": "0.1.0", "files": files}, **extra)
            (folder / "worker.manifest.json").write_text(json.dumps(data), encoding="utf-8-sig")

        manifest()
        self.assertTrue(S.verify_engine_manifest(folder, approval)[0])
        (folder / "DspEngine.Worker.exe").write_bytes(b"MZ changed")
        self.assertIn("mismatch", S.verify_engine_manifest(folder, approval)[1])
        manifest()
        (folder / "extra.dll").write_bytes(b"x")
        self.assertIn("file set differs", S.verify_engine_manifest(folder, approval)[1])
        (folder / "extra.dll").unlink()
        manifest(selfContained=False)
        self.assertFalse(S.verify_engine_manifest(folder, approval)[0])
        (folder / "pdfium.dll").write_bytes(b"other pdfium")
        manifest(pdfiumSha256=hashlib.sha256(b"other pdfium").hexdigest().upper())
        self.assertIn("not the approved", S.verify_engine_manifest(folder, approval)[1])

    def test_a_failing_section_fails_the_run(self):
        root = self.tmp / "root"
        (root / "test_reports").mkdir(parents=True)
        config = self.tmp / "suite.json"
        config.write_text(json.dumps({
            "test_notes": {"root": str(self.tmp / "none")},
            "pdfstudio": {"source": str(self.tmp / "none"), "candidate_worker": str(self.tmp / "none" / "worker.exe")},
            "engine": {"source": ""}, "tk_reference": {"source": ""}, "engine_fixtures": {"path": ""},
        }), encoding="utf-8")

        def boom(_ctx):
            raise RuntimeError("broken section")

        with mock.patch.object(S, "ROOT", root), mock.patch.object(S, "section_e2e", boom), \
                mock.patch.object(S, "section_notes", lambda _ctx: S.Section("notes").close()):
            code = S.main(["--only", "notes", "--only", "e2e", "--no-wait", "--config", str(config)])
        self.assertEqual(code, 1)
        report = json.loads(next((root / "test_reports").glob("run_suite_*.json")).read_text(encoding="utf-8"))
        self.assertEqual(report["overall"], "FAIL")
        e2e = next(section for section in report["sections"] if section["name"] == "e2e")
        self.assertEqual(e2e["verdict"], "FAIL")
        self.assertIn("broken section", e2e["items"][0]["detail"])

    def test_no_legacy_section_and_no_tk_copy(self):
        # S5.2e (spec section 14, Q11 A): the legacy section is gone; no run copies the old repository
        self.assertNotIn("legacy", S.SECTIONS)
        for name in ("section_legacy", "filter_legacy_copy", "tk_missing"):
            self.assertFalse(hasattr(S, name), name)
        with mock.patch("sys.stderr"), self.assertRaises(SystemExit):
            S.main(["--only", "legacy", "--no-wait"])
        root = self.tmp / "root"
        (root / "test_reports").mkdir(parents=True)
        config = self.tmp / "suite.json"
        config.write_text(json.dumps({
            "test_notes": {"root": str(self.tmp / "none")},
            "pdfstudio": {"source": str(self.tmp / "none"), "candidate_worker": str(self.tmp / "none" / "worker.exe")},
            "engine": {"source": ""}, "tk_reference": {"source": ""}, "engine_fixtures": {"path": ""},
        }), encoding="utf-8")
        with mock.patch.object(S, "ROOT", root), \
                mock.patch.object(S, "section_notes", lambda _ctx: S.Section("notes").close()):
            S.main(["--only", "notes", "--no-wait", "--config", str(config)])
        report = json.loads(next((root / "test_reports").glob("run_suite_*.json")).read_text(encoding="utf-8"))
        integrity = next(section for section in report["sections"] if section["name"] == "integrity")
        item = next(i for i in integrity["items"] if i["item"] == "no Tk copy made")
        self.assertEqual(item["result"], "PASS", item)


    def test_s53a_retired_python_absent(self):
        # S5.3a (U1/U3 A): the retired algorithm Python is gone, and the check sees a file that comes back
        self.assertEqual(S.retired_python_present(), [])
        root = self.tmp / "root"
        (root / "_handoff").mkdir(parents=True)
        for name in S.RETIRED_PYTHON_MAPS:     # S5.3b: the check reads both maps
            (root / "_handoff" / name).write_bytes((ROOT / "_handoff" / name).read_bytes())
        (root / "algo").mkdir()
        (root / "algo" / "algo_worker.py").write_text("", encoding="utf-8")
        (root / "tests").mkdir()
        (root / "tests" / "test_glyphsense_v79.py").write_text("", encoding="utf-8")
        with mock.patch.object(S, "ROOT", root):
            self.assertEqual(S.retired_python_present(), ["algo/algo_worker.py", "tests/test_glyphsense_v79.py", "algo/"])
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        self.assertNotIn("test_algo_worker.py", source)

    def test_s53b_no_python_outside_the_test_tools(self):
        # S5.3b (U9 A): no .py at the repository root, no dsp_core/ or tests/legacy_pymupdf/; the check sees them come back
        self.assertEqual(sorted(p.name for p in ROOT.glob("*.py")), [])
        self.assertFalse((ROOT / "dsp_core").exists())
        self.assertFalse((ROOT / "tests" / "legacy_pymupdf").exists())
        self.assertEqual(S.retired_python_present(), [])
        root = self.tmp / "root53b"
        (root / "_handoff").mkdir(parents=True)
        for name in S.RETIRED_PYTHON_MAPS:
            (root / "_handoff" / name).write_bytes((ROOT / "_handoff" / name).read_bytes())
        (root / "dsp_core").mkdir()
        (root / "dsp_core" / "wm.py").write_text("", encoding="utf-8")
        (root / "engine_client.py").write_text("", encoding="utf-8")
        (root / "tests").mkdir()
        (root / "tests" / "test_translate_v097.py").write_text("", encoding="utf-8")
        with mock.patch.object(S, "ROOT", root):
            self.assertEqual(S.retired_python_present(),
                             ["dsp_core/wm.py", "engine_client.py", "tests/test_translate_v097.py", "dsp_core/"])
        # a missing map is an error, not a pass
        (root / "_handoff" / "S5_3B_PYTHON_MAP.json").unlink()
        with mock.patch.object(S, "ROOT", root), self.assertRaises(OSError):
            S.retired_python_present()
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        for gone in ("m4_real_worker_check.py", "tests.test_engine_parity_", "PDF Studio Worker read-only lists"):
            self.assertNotIn(gone, source)

    def test_s61_contracts_tests_are_a_shell_item(self):
        # S6.1 (X9 A): the shell section builds and runs Leaf.Contracts.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.CONTRACTS_ITEM, "Leaf.Contracts.Tests (K1-K9)")
        self.assertTrue((ROOT / "app" / "Leaf.Contracts.Tests" / "Leaf.Contracts.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Contracts" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Contracts.Tests' / 'Leaf.Contracts.Tests.csproj'", shell)
        self.assertEqual(shell.count("CONTRACTS_ITEM"), 3)        # no .NET SDK, not built, the result
        self.assertIn("code == 0 and ' 0 failed' in summary", shell)

    def test_s62_registry_tests_are_a_shell_item(self):
        # S6.2 (Y9 A): the shell section builds and runs Leaf.Registry.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.REGISTRY_ITEM, "Leaf.Registry.Tests (R1-R17)")   # S6.10 (X9 A): R13; VW0a (W8 A): R17
        self.assertTrue((ROOT / "app" / "Leaf.Registry.Tests" / "Leaf.Registry.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Registry" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Registry.Tests' / 'Leaf.Registry.Tests.csproj'", shell)
        self.assertEqual(shell.count("REGISTRY_ITEM"), 3)         # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Registry.Tests.dll'", shell)
        self.assertIn("l.startswith('REGISTRY TESTS')", shell)

    def test_s63_artifact_tests_are_a_shell_item(self):
        # S6.3 (Z9 A): the shell section builds and runs Leaf.Artifacts.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.ARTIFACTS_ITEM, "Leaf.Artifacts.Tests (A1-A13)")
        self.assertTrue((ROOT / "app" / "Leaf.Artifacts.Tests" / "Leaf.Artifacts.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Artifacts" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Artifacts.Tests' / 'Leaf.Artifacts.Tests.csproj'", shell)
        self.assertEqual(shell.count("ARTIFACTS_ITEM"), 3)        # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Artifacts.Tests.dll'", shell)
        self.assertIn("l.startswith('ARTIFACT TESTS')", shell)

    def test_s64_task_tests_are_a_shell_item(self):
        # S6.4 (Q9 A): the shell section builds and runs Leaf.Tasks.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.TASKS_ITEM, "Leaf.Tasks.Tests (J1-J12)")
        self.assertTrue((ROOT / "app" / "Leaf.Tasks.Tests" / "Leaf.Tasks.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Tasks" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Tasks.Tests' / 'Leaf.Tasks.Tests.csproj'", shell)
        self.assertEqual(shell.count("TASKS_ITEM"), 3)        # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Tasks.Tests.dll'", shell)
        self.assertIn("l.startswith('TASK TESTS')", shell)

    def test_s65_block_tests_are_a_shell_item(self):
        # S6.5 (B9 A): the shell section builds and runs Leaf.Blocks.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.BLOCKS_ITEM, "Leaf.Blocks.Tests (BC1-BC20)")
        self.assertTrue((ROOT / "app" / "Leaf.Blocks.Tests" / "Leaf.Blocks.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Blocks" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Blocks.Tests' / 'Leaf.Blocks.Tests.csproj'", shell)
        self.assertEqual(shell.count("BLOCKS_ITEM"), 3)       # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Blocks.Tests.dll'", shell)
        self.assertIn("l.startswith('BLOCK TESTS')", shell)

    def test_s66_search_tests_are_a_shell_item(self):
        # S6.6 (G9 A): the shell section builds and runs Leaf.Search.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.SEARCH_ITEM, "Leaf.Search.Tests (SR1-SR15)")
        self.assertTrue((ROOT / "app" / "Leaf.Search.Tests" / "Leaf.Search.Tests.csproj").is_file())
        self.assertTrue((ROOT / "app" / "Leaf.Search" / "packages.lock.json").is_file())
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Search.Tests' / 'Leaf.Search.Tests.csproj'", shell)
        self.assertEqual(shell.count("SEARCH_ITEM"), 3)       # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Search.Tests.dll'", shell)
        self.assertIn("l.startswith('SEARCH TESTS')", shell)

    def test_s67_tools_tests_are_a_shell_item(self):
        # S6.7 (P9 A): the shell section builds and runs Leaf.Tools.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.TOOLS_ITEM, "Leaf.Tools.Tests (TL1-TL20)")
        self.assertTrue((ROOT / "app" / "Leaf.Tools.Tests" / "Leaf.Tools.Tests.csproj").is_file())
        for project in ("Leaf.Tools", "Leaf.Tools.Ocr", "Leaf.Tools.Tests"):
            self.assertTrue((ROOT / "app" / project / "packages.lock.json").is_file(), project)
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Tools.Tests' / 'Leaf.Tools.Tests.csproj'", shell)
        self.assertEqual(shell.count("TOOLS_ITEM"), 3)        # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Tools.Tests.dll'", shell)
        self.assertIn("l.startswith('TOOLS TESTS')", shell)

    def test_s68_agents_tests_are_a_shell_item(self):
        # S6.8 (H9 A): the shell section builds and runs Leaf.Agents.Tests; without .NET it is NOT_RUN, not missing
        self.assertEqual(S.AGENTS_ITEM, "Leaf.Agents.Tests (AG1-AG14)")
        self.assertTrue((ROOT / "app" / "Leaf.Agents.Tests" / "Leaf.Agents.Tests.csproj").is_file())
        for project in ("Leaf.Agents", "Leaf.Agents.Tests"):
            self.assertTrue((ROOT / "app" / project / "packages.lock.json").is_file(), project)
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Agents.Tests' / 'Leaf.Agents.Tests.csproj'", shell)
        self.assertEqual(shell.count("AGENTS_ITEM"), 3)       # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Agents.Tests.dll'", shell)
        self.assertIn("l.startswith('AGENTS TESTS')", shell)

    def test_s69_workspace_tests_are_a_shell_item(self):
        # S6.9 (W9 A): the shell section builds and runs Leaf.Workspace.Tests (S6.10, X9 A: the labels grew to WS24, T332;
        # S6.11, E9 A: to WS34, T342; S6.12, G9 A: to WS44, T352)
        self.assertEqual(S.WORKSPACE_ITEM, "Leaf.Workspace.Tests (WS1-WS139)")
        self.assertEqual(S.SHELL_TESTS_ITEM, "Shell.Tests (T1-T729)")
        self.assertTrue((ROOT / "app" / "Leaf.Workspace.Tests" / "Leaf.Workspace.Tests.csproj").is_file())
        for project in ("Leaf.Workspace", "Leaf.Workspace.Tests"):
            self.assertTrue((ROOT / "app" / project / "packages.lock.json").is_file(), project)
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        shell = source[source.index("def section_shell"):source.index("def section_notes(")]
        self.assertIn("'Leaf.Workspace.Tests' / 'Leaf.Workspace.Tests.csproj'", shell)
        self.assertEqual(shell.count("WORKSPACE_ITEM"), 3)    # no .NET SDK, not built, the result
        self.assertIn("'Leaf.Workspace.Tests.dll'", shell)
        self.assertIn("l.startswith('WORKSPACE TESTS')", shell)
        self.assertNotIn("Shell.Tests (T1-T310)", source)
        # the real Leaf folder must not be made by a run when it was not there
        self.assertIn("real %LOCALAPPDATA%\\\\Leaf not created", source)

    def test_s610_file_labels_and_tests(self):
        # S6.10 (X9 A): the labels name the new ranges, the old ones are gone, and the tests they count are there
        self.assertEqual(S.REGISTRY_ITEM, "Leaf.Registry.Tests (R1-R17)")
        # (S6.11, E9 A and S6.12, G9 A: the labels grew again; test_s612_workflow_labels_and_tests checks them)
        self.assertEqual(S.WORKSPACE_ITEM, "Leaf.Workspace.Tests (WS1-WS139)")
        self.assertEqual(S.SHELL_TESTS_ITEM, "Shell.Tests (T1-T729)")
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        for old in ("Shell.Tests (T1-T322)", "Leaf.Workspace.Tests (WS1-WS12)", "Leaf.Registry.Tests (R1-R12)"):
            self.assertNotIn(old, source)
        app = ROOT / "app"
        registry = (app / "Leaf.Registry.Tests" / "Program.cs").read_text(encoding="utf-8")
        self.assertIn('Run("R13-root-access", R13RootAccess);', registry)
        workspace = (app / "Leaf.Workspace.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(13, 25):
            self.assertIn('Run("WS%d-' % n, workspace)
        shell = (app / "Shell.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(323, 333):
            self.assertIn('Run("T%d-s610-' % n, shell)
        self.assertTrue((app / "Leaf.Workspace" / "FileOps.cs").is_file())
        self.assertTrue((app / "Shell.Tests" / "Program.S610.cs").is_file())

    def test_s611_note_labels_and_tests(self):
        # S6.11 (E9 A): the labels name the note editor's tests, the old ones are gone, and the tests they count are there
        self.assertEqual(S.WORKSPACE_ITEM, "Leaf.Workspace.Tests (WS1-WS139)")
        self.assertEqual(S.SHELL_TESTS_ITEM, "Shell.Tests (T1-T729)")
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        for old in ("Shell.Tests (T1-T332)", "Leaf.Workspace.Tests (WS1-WS24)"):
            self.assertNotIn(old, source)
        app = ROOT / "app"
        workspace = (app / "Leaf.Workspace.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(25, 35):
            self.assertIn('Run("WS%d-note-' % n, workspace)
        shell = (app / "Shell.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(333, 343):
            self.assertIn('Run("T%d-s611-' % n, shell)
        self.assertTrue((app / "Leaf.Workspace" / "NoteEditing.cs").is_file())
        self.assertTrue((app / "Leaf.Workspace.Tests" / "Program.Notes.cs").is_file())
        self.assertTrue((app / "Shell.Tests" / "Program.S611.cs").is_file())
        self.assertTrue((ROOT / "_handoff" / "adr" / "ADR-0030-筆記編輯的儲存衝突和提案_zh_TW.md").is_file())

    def test_s612_workflow_labels_and_tests(self):
        # S6.12 (G9 A): the labels name the 工作流程 tab's tests, the old ones are gone, and the tests they count are there
        self.assertEqual(S.WORKSPACE_ITEM, "Leaf.Workspace.Tests (WS1-WS139)")
        self.assertEqual(S.SHELL_TESTS_ITEM, "Shell.Tests (T1-T729)")
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        for old in ("Shell.Tests (T1-T342)", "Leaf.Workspace.Tests (WS1-WS34)"):
            self.assertNotIn(old, source)
        app = ROOT / "app"
        workspace = (app / "Leaf.Workspace.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(35, 45):
            self.assertIn('Run("WS%d-' % n, workspace)
        shell = (app / "Shell.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(343, 353):
            self.assertIn('Run("T%d-s612-' % n, shell)
        self.assertIn('Arg(args, "--seed-workflow")', shell)
        self.assertTrue((app / "Leaf.Workspace" / "Workflows.cs").is_file())
        self.assertTrue((app / "Leaf.Workspace.Tests" / "Program.Workflows.cs").is_file())
        self.assertTrue((app / "Shell.Tests" / "Program.S612.cs").is_file())
        self.assertTrue((app / "Dsp.UI" / "Projects" / "WorkflowView.cs").is_file())
        self.assertTrue((ROOT / "_handoff" / "adr" / "ADR-0031-工作流程和接手的畫面_zh_TW.md").is_file())


    def test_s613_worker_labels_and_tests(self):
        # S6.13 (B9 A): the worker and engine items, the shell label, and the tests they count are there
        self.assertEqual(S.WORKER_ITEM, "Leaf.Worker.Tests (LW1-LW12)")
        self.assertEqual(S.ENGINE_ITEM, "Leaf.Tools.Engine.Tests (EN1-EN8)")
        self.assertEqual(S.SHELL_TESTS_ITEM, "Shell.Tests (T1-T729)")
        source = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        self.assertNotIn("Shell.Tests (T1-T352)", source)
        self.assertIn("8 not run", source)
        app = ROOT / "app"
        worker = (app / "Leaf.Worker.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(1, 13):
            self.assertIn('Run("LW%d-' % n, worker)
        engine = (app / "Leaf.Tools.Engine.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(1, 9):
            self.assertIn("EN%d" % n, engine)
        shell = (app / "Shell.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(353, 361):
            self.assertIn('Run("T%d-s613-' % n, shell)
        self.assertTrue((app / "Leaf.Worker" / "LocalWorker.cs").is_file())
        self.assertTrue((app / "Leaf.Workspace" / "WorkerSwitch.cs").is_file())
        self.assertTrue((app / "Dsp.UI" / "Projects" / "ProjectsViewModel.Worker.cs").is_file())
        self.assertTrue((app / "Shell.Tests" / "Program.S613.cs").is_file())
        self.assertTrue((ROOT / "_handoff" / "adr" / "ADR-0032-本機工作程式和引擎工具_zh_TW.md").is_file())

    def test_s634_bridge_labels_and_tests(self):
        # S6.34 (H7 A): the bridge item and the tests it counts are there
        self.assertEqual(S.BRIDGE_ITEM, "Leaf.Bridge.Tests (BR1-BR36)")
        app = ROOT / "app"
        bridge = (app / "Leaf.Bridge.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(1, 13):
            self.assertIn('Run("BR%d-' % n, bridge)
        shell = (app / "Shell.Tests" / "Program.cs").read_text(encoding="utf-8")
        for n in range(489, 496):
            self.assertIn('Run("T%d-s634-' % n, shell)
        self.assertTrue((ROOT / "tools" / "leaf_bridge_try.py").is_file())
        self.assertTrue((ROOT / "_handoff" / "adr" / "ADR-0043-Leaf-Chat對接_zh_TW.md").is_file())


    def test_fix_tests_g1_one_suite_at_a_time(self):
        # fix-tests G1 (user 2026-12-27): another process holds the lock: this run waits; once that one ends, it goes on
        import subprocess
        import sys
        import time
        lock = self.tmp / "g1.lock"
        env = {k: v for k, v in os.environ.items() if k != S.SUITE_LOCK_HELD}
        env["LEAF_SUITE_LOCK"] = str(lock)
        holder = subprocess.Popen([sys.executable, "-c",
                                   "import sys, time; sys.path.insert(0, sys.argv[1]); import run_suite as S; "
                                   "S.take_suite_lock(say=lambda t: None); print('held', flush=True); time.sleep(3)",
                                   str(ROOT / "tools")], env=env, stdout=subprocess.PIPE, text=True)
        try:
            self.assertEqual("held", holder.stdout.readline().strip())
            with mock.patch.dict(os.environ, {"LEAF_SUITE_LOCK": str(lock)}):
                os.environ.pop(S.SUITE_LOCK_HELD, None)
                said = []
                self.assertIsNone(S.take_suite_lock(say=said.append, poll=0.1, give_up=0.5), "held elsewhere: not taken")
                self.assertTrue(said and "waiting for another run_suite" in said[0] and "pid %d" % holder.pid in said[0], said)
                start = time.monotonic()
                note = S.take_suite_lock(say=lambda t: None, poll=0.1, give_up=30)
                try:
                    self.assertIsNotNone(note, "taken once the other one ended")
                    self.assertTrue(note.startswith("waited") or note == "no other run_suite", note)
                    self.assertLess(time.monotonic() - start, 30)
                    self.assertEqual("1", os.environ.get(S.SUITE_LOCK_HELD), "what this run starts does not wait")
                    self.assertEqual("held by the run that started this one", S.take_suite_lock(say=lambda t: None, give_up=0))
                finally:
                    S.release_suite_lock()
                self.assertIsNone(os.environ.get(S.SUITE_LOCK_HELD))
        finally:
            holder.wait(10)
            holder.stdout.close()
        # --no-wait skips only the CPU check: the lock line comes first in every run
        text = (ROOT / "tools" / "run_suite.py").read_text(encoding="utf-8")
        self.assertLess(text.index("out.line('Lock: %s'"), text.index("out.line('CPU: %s'"))


if __name__ == "__main__":
    unittest.main()
