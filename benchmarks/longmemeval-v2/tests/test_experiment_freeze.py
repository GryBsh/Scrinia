"""Offline freeze boundary tests; all data and payloads are invented."""
import copy
from contextlib import nullcontext, redirect_stderr
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[3]
ADAPTER = ROOT / "benchmarks/longmemeval-v2"
UPSTREAM = ROOT / "artifacts/longmemeval-v2/upstream"
sys.path[:0] = [str(ADAPTER), str(UPSTREAM)]
from freeze_experiment import freeze_experiment, verify_frozen, resolve_pair, estimate_measurements
from preflight import offline_preflight
from package_submission import validate_runs
from experiment_config import method_fingerprint
from scrinia_memory import _DEFAULT_CONTROLLER

class UpstreamBindingTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.helper = self.root / "memory_modules/trajectory_store.py"
        self.helper.parent.mkdir()
        self.helper.write_bytes(b"VALUE = 1\n")
        self.git("init", "--quiet")
        self.git("config", "core.autocrlf", "false")
        self.git("config", "core.hooksPath", str(self.root / "unused-hooks"))
        self.git("add", "memory_modules/trajectory_store.py")
        self.git("-c", "user.name=Freeze Test", "-c", "user.email=freeze@example.invalid",
                 "commit", "--quiet", "-m", "Invented upstream fixture")
        revision = self.git("rev-parse", "HEAD").decode().strip()
        pinned = patch("freeze_experiment.UPSTREAM_REVISION", revision)
        pinned.start()
        self.addCleanup(pinned.stop)

    def git(self, *arguments):
        return subprocess.check_output(["git", "-C", str(self.root), *arguments], stderr=subprocess.PIPE)

    def test_initial_capture_refuses_changes_after_git_checks(self):
        import freeze_experiment as module
        original = module.upstream_hashes
        def changed(root):
            self.helper.write_bytes(b"VALUE = 2\n")
            return original(root)
        with patch.object(module, "upstream_hashes", side_effect=changed):
            with self.assertRaisesRegex(ValueError, "pinned upstream"):
                module.verify_upstream(self.root)

    def test_initial_capture_refuses_added_python_after_git_checks(self):
        import freeze_experiment as module
        original = module.upstream_hashes
        def added(root):
            (self.helper.parent / "extra.py").write_bytes(b"VALUE = 2\n")
            return original(root)
        with patch.object(module, "upstream_hashes", side_effect=added):
            with self.assertRaisesRegex(ValueError, "pinned upstream"):
                module.verify_upstream(self.root)

    def test_pinned_source_allows_git_crlf_checkout(self):
        import freeze_experiment as module
        self.git("config", "core.autocrlf", "true")
        self.helper.write_bytes(b"VALUE = 1\r\n")
        self.git("add", "memory_modules/trajectory_store.py")
        self.git("diff", "--cached", "--exit-code")
        actual = module.verify_upstream(self.root)
        self.assertEqual(module.digest(self.helper), actual["memory_modules/trajectory_store.py"])

class FreezeTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        from run_scrinia import upstream_hashes
        self.upstream_files = upstream_hashes(UPSTREAM)
        source = self.root / "source"
        (source / "src").mkdir(parents=True)
        (source / "src/prompt.txt").write_text("invented prompt", encoding="utf-8")
        (source / "Directory.Build.props").write_text("<Project/>", encoding="utf-8")
        payload = self.root / "payload"
        payload.mkdir()
        for name in ("worker.exe", "scri.exe", "sibling.dll"):
            (payload / name).write_bytes(name.encode())
        processor = self.root / "processor"
        processor.mkdir()
        (processor / "config.json").write_text("{}", encoding="utf-8")
        catalog = self.root / "tools.json"
        catalog.write_text(json.dumps([{"name": n, "inputSchema": {"type": "object"}}
            for n in ("remember", "recall", "search", "list")]), encoding="utf-8")
        guide = self.root / "guide.txt"
        guide.write_text("invented guide", encoding="utf-8")
        self.pair = {"version": 1, "source_root": str(source), "upstream_root": str(UPSTREAM),
            "guide_path": str(guide), "experiments": {},
            "policies": {"image": "original-bytes-no-resize", "query_learning": False},
            "deployment": {"precision": "BF16", "mtp": True, "hardware": "unverified",
                "reader_thinking_default": "unverified", "model_revision": "unverified"},
            "exposure_log": [], "measurements": []}
        for domain in ("web", "enterprise"):
            data = self.root / domain
            data.mkdir()
            (data / "invented.json").write_text('{"synthetic":true}', encoding="utf-8")
            (data / "questions.jsonl").write_text(json.dumps({"id": domain + "-q", "domain": domain,
                "question": "invented", "image": None}) + "\n", encoding="utf-8")
            (data / "trajectories.jsonl").write_text(json.dumps({"id": "history", "goal": "invented",
                "start_url": "https://synthetic.invalid", "states": [{"url": "https://synthetic.invalid",
                    "text": "invented", "screenshot": "invented.json"}]}) + "\n", encoding="utf-8")
            (data / "haystacks").mkdir()
            (data / "haystacks/lme_v2_small.json").write_text(json.dumps({domain + "-q": ["history"]}), encoding="utf-8")
            config = {"version": 1, "mode": "synthetic", "domain": domain, "tier": "small",
                "data": {"root": str(data), "revision": "invented-v1"},
                "processor": {"assets": str(processor), "model": "Qwen/Qwen3.5-9B",
                    "revision": "c202236235762e1c871ad0ccb60c8ee5ba337b9a"},
                "run_root": str(self.root / ("runs-" + domain)),
                "memory": {"worker_command": [str(payload / "worker.exe")],
                    "learning": {"mcp_executable": str(payload / "scri.exe"), "mcp_prefix_arguments": [],
                        "tool_catalog_path": str(catalog), "served_context_tokens": 220000}},
                "controller": {**_DEFAULT_CONTROLLER, "endpoint": "http://localhost:1/v1",
                    "model": "unsloth/Qwen3.5-9B-MTP-GGUF:BF16"},
                "reader": {"model": "unsloth/Qwen3.5-9B-MTP-GGUF:BF16", "base_url": "http://localhost:1/v1",
                    "api_key_env": "BENCH_AGENT_API_KEY", "temperature": 0.6, "top_p": 0.95,
                    "top_k": 20, "enable_thinking": True, "max_completion_tokens": 20000,
                    "memory_context_max_tokens": 200000, "timeout_seconds": 180},
                "judge": {"model": "gpt-5.2", "base_url": "http://localhost:1/v1",
                    "api_key_env": "GPT52_API_KEY", "reasoning_effort": "medium",
                    "max_completion_tokens": 4096, "timeout_seconds": 180},
                "limits": {"limit": None, "question_ids": None, "prompt_build_max_workers": 1,
                    "reader_max_concurrent_requests": 1}, "method_fingerprint": "0" * 64}
            self.pair["experiments"][domain] = config
        self.source_location = patch("freeze_experiment.EXECUTING_SOURCE_ROOT", source, create=True)
        self.source_location.start()
        self.addCleanup(self.source_location.stop)
        self.dependencies = patch("freeze_experiment.dependency_inventory",
            return_value={"python": sys.version, "packages": [], "files": []})
        self.dependencies.start()
        self.addCleanup(self.dependencies.stop)

    def freeze(self):
        return freeze_experiment(self.pair, self.root / "frozen")

    def test_pair_freezes_long_controller_deadlines_without_changing_official_roles(self):
        original_roles = {d: (copy.deepcopy(c["reader"]), copy.deepcopy(c["judge"]))
                          for d, c in self.pair["experiments"].items()}
        for config in self.pair["experiments"].values():
            config["controller"].update(networkTimeoutSeconds=900, episodeSeconds=1800)
        resolved = resolve_pair(self.pair)
        for domain, config in resolved["experiments"].items():
            self.assertEqual(config["controller"]["maxOutputTokens"], 16384)
            self.assertEqual((config["reader"], config["judge"]), original_roles[domain])
        changed = copy.deepcopy(self.pair)
        changed["experiments"]["web"]["controller"]["networkTimeoutSeconds"] = 180
        with self.assertRaises(ValueError):
            resolve_pair(changed)

    def test_pair_accepts_explicit_disabled_mtp_but_rejects_nonboolean_states(self):
        self.pair["deployment"]["mtp"] = False
        resolved = resolve_pair(self.pair)
        self.assertIs(resolved["deployment"]["mtp"], False)
        for value in (None, 0, 1, "false"):
            with self.subTest(value=value):
                self.pair["deployment"]["mtp"] = value
                with self.assertRaises(ValueError):
                    resolve_pair(self.pair)

    def test_shared_roots_are_hashed_once_per_pass_but_never_cached_across_passes(self):
        import freeze_experiment as freeze_module
        from collections import Counter
        self.pair["experiments"]["enterprise"]["data"]["root"] = self.pair["experiments"]["web"]["data"]["root"]
        data = self.root / "web"
        with (data / "questions.jsonl").open("a", encoding="utf-8") as stream:
            stream.write((self.root / "enterprise/questions.jsonl").read_text(encoding="utf-8"))
        (data / "haystacks/lme_v2_small.json").write_text(json.dumps({
            "web-q": ["history"], "enterprise-q": ["history"]}), encoding="utf-8")
        actual_digest = freeze_module.digest
        counts = Counter()
        def counted(path):
            counts[str(Path(path))] += 1
            return actual_digest(path)
        with patch("freeze_experiment.digest", side_effect=counted):
            before = freeze_module._bindings(self.pair, self.upstream_files)
        for relative in ("web/invented.json", "processor/config.json", "payload/sibling.dll",
                         "source/src/prompt.txt"):
            self.assertEqual(counts[str(self.root / relative)], 1, relative)
        path = self.root / "web/invented.json"
        old_stat = path.stat()
        path.write_text('{"synthetic":null}', encoding="utf-8")
        os.utime(path, ns=(old_stat.st_atime_ns, old_stat.st_mtime_ns))
        counts.clear()
        with patch("freeze_experiment.digest", side_effect=counted):
            after = freeze_module._bindings(self.pair, self.upstream_files)
        self.assertNotEqual(before, after)
        self.assertEqual(counts[str(path)], 1)

    def test_freeze_reads_only_runtime_dataset_inputs_and_ignores_preparation_outputs(self):
        import freeze_experiment as module
        data = self.root / "web"
        unused = ("trajectory_screenshots/archive.tar.gz", "trajectory_screenshots/copy.png",
                  "screenshots/unused.png", ".cache/download.lock", "haystacks/lme_v2_medium.json")
        for name in unused:
            path = data / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"not a runtime input")
        original = module.digest
        def checked(path):
            self.assertNotIn(Path(path), [data / name for name in unused])
            return original(path)
        with patch("freeze_experiment.digest", side_effect=checked):
            folder = self.freeze()
            before = verify_frozen(folder)
        for name in unused:
            (data / name).write_bytes(b"changed preparation output")
        self.assertEqual(verify_frozen(folder), before)
        bound = before["bindings"]["datasets"][str(data)]
        self.assertEqual(set(bound), {"questions.jsonl", "trajectories.jsonl",
            "haystacks/lme_v2_small.json", "invented.json"})

    def test_dataset_scope_includes_question_images_and_selected_history_only(self):
        import freeze_experiment as module
        data = self.root / "web"
        rows = [{"id": name, "domain": "web", "question": "invented", "image": image}
                for name, image in (("first", "question.png"), ("second", "unused-question.png"))]
        (data / "questions.jsonl").write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
        trajectory = json.loads((data / "trajectories.jsonl").read_text())
        unused = copy.deepcopy(trajectory)
        unused.update(id="unused")
        unused["states"][0]["screenshot"] = "missing-unused.png"
        with (data / "trajectories.jsonl").open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(unused) + "\n")
        (data / "question.png").write_bytes(b"question image")
        (data / "haystacks/lme_v2_small.json").write_text(json.dumps({
            "first": ["history"], "second": ["unused"]}), encoding="utf-8")
        self.pair["experiments"]["web"]["limits"]["limit"] = 1
        # The same selection as the official materializer, without invoking inference.
        from data.public_data import materialize_runtime_questions, materialize_runtime_haystack
        selected = materialize_runtime_questions(data_root=data, domain="web", question_ids=None,
            limit=1, output_path=self.root / "questions.json")
        selected_history = materialize_runtime_haystack(data_root=data, tier="small",
            selected_questions=selected, output_path=self.root / "haystack.json")
        self.assertEqual(selected_history, {"first": ["history"]})
        bindings = module._bindings(self.pair, self.upstream_files)
        self.assertEqual(set(bindings["datasets"][str(data)]), {"questions.jsonl", "trajectories.jsonl",
            "haystacks/lme_v2_small.json", "invented.json", "question.png"})

    def test_dataset_reference_escape_and_missing_file_fail_closed(self):
        import freeze_experiment as module
        data = self.root / "web"
        (self.root / "outside.png").write_bytes(b"outside")
        original = json.loads((data / "trajectories.jsonl").read_text())
        for name in ("../outside.png", str(self.root / "outside.png"), "missing.png"):
            with self.subTest(name=name):
                original["states"][0]["screenshot"] = name
                (data / "trajectories.jsonl").write_text(json.dumps(original) + "\n", encoding="utf-8")
                with self.assertRaises((ValueError, FileNotFoundError, RuntimeError)):
                    module._bindings(self.pair, self.upstream_files)

    def test_new_higher_priority_screenshot_changes_bindings(self):
        import freeze_experiment as module
        data = self.root / "web"
        (data / "screenshots").mkdir()
        (data / "invented.json").rename(data / "screenshots/invented.json")
        before = module._bindings(self.pair, self.upstream_files)
        (data / "invented.json").write_bytes(b"new higher priority source")
        self.assertNotEqual(module._bindings(self.pair, self.upstream_files), before)

    def test_progress_reports_live_counts_and_phase_completion_without_content(self):
        import freeze_experiment as module
        output = io.StringIO()
        with redirect_stderr(output):
            module._bindings(self.pair, self.upstream_files)
        events = [json.loads(line) for line in output.getvalue().splitlines() if line.startswith("{")]
        datasets = [event for event in events if event.get("phase") == "dataset"]
        self.assertTrue(any(event["status"] == "started" for event in datasets))
        complete = [event for event in datasets if event["status"] == "complete"]
        self.assertEqual(len(complete), 2)
        self.assertTrue(all(event["files"] == 4 and event["bytes"] > 0 for event in complete))
        self.assertNotIn('"synthetic":true', output.getvalue())

    def test_dataset_tables_are_read_once_and_bind_all_bytes(self):
        import freeze_experiment as module
        from filesystem import canonical_path
        from collections import Counter
        import hashlib
        data = self.root / "web"
        names = ("questions.jsonl", "trajectories.jsonl", "haystacks/lme_v2_small.json")
        expected = {name: hashlib.sha256((data / name).read_bytes()).hexdigest() for name in names}
        counts = Counter()
        original = Path.open
        def opened(path, *args, **kwargs):
            counts[canonical_path(path)] += 1
            return original(path, *args, **kwargs)
        with patch.object(Path, "open", opened):
            bindings = module._bindings(self.pair, self.upstream_files)
        for name in names:
            self.assertEqual(counts[data / name], 1, name)
            self.assertEqual(bindings["datasets"][str(data)][name], expected[name])

    def test_linked_dataset_file_is_rejected(self):
        import freeze_experiment as module
        data = self.root / "web"
        path = data / "invented.json"
        target = data / "actual.json"
        path.rename(target)
        try:
            path.symlink_to(target)
        except OSError as error:
            self.skipTest("Symlink creation unavailable: " + str(error))
        with self.assertRaisesRegex(ValueError, "unlinked"):
            module._bindings(self.pair, self.upstream_files)

    def test_upstream_is_authenticated_before_dataset_path_code_executes(self):
        folder = self.freeze()
        with patch("freeze_experiment.verify_upstream", side_effect=ValueError("upstream changed")), patch(
                "freeze_experiment._bindings") as capture:
            with self.assertRaisesRegex(ValueError, "upstream changed"):
                verify_frozen(folder)
            capture.assert_not_called()

    def test_changed_helper_bytes_never_execute_after_authentication(self):
        import freeze_experiment as module
        from run_scrinia import upstream_hashes
        authenticated = upstream_hashes(UPSTREAM)
        relative = "memory_modules/trajectory_store.py"
        original = (UPSTREAM / relative).read_bytes()
        upstream = self.root / "upstream-copy"
        helper = upstream / relative
        helper.parent.mkdir(parents=True)
        self.pair["upstream_root"] = str(upstream)
        marker = self.root / "unauthenticated-code-executed"
        changed = original + f"\nPath({str(marker)!r}).write_text('executed')\n".encode()
        actual_dataset_tree = module.dataset_tree
        for phase in ("first-capture", "final-capture", "verification"):
            with self.subTest(phase=phase):
                helper.write_bytes(original)
                marker.unlink(missing_ok=True)
                folder = self.root / "frozen"
                calls = 0
                def replace_helper(*args, **kwargs):
                    nonlocal calls
                    calls += 1
                    # Each capture scans web and enterprise separately.
                    if calls == (3 if phase == "final-capture" else 1):
                        helper.write_bytes(changed)
                    return actual_dataset_tree(*args, **kwargs)
                try:
                    # Authentication is the external boundary; only its retained
                    # hashes are substituted. The loader executes real temp files.
                    with patch("freeze_experiment.verify_upstream", return_value=authenticated):
                        if phase == "verification":
                            self.freeze()
                        with patch("freeze_experiment.dataset_tree", side_effect=replace_helper):
                            with self.assertRaisesRegex(ValueError, "trajectory helper changed"):
                                verify_frozen(folder) if phase == "verification" else self.freeze()
                finally:
                    if folder.exists():
                        shutil.rmtree(folder)
                    self.assertFalse(marker.exists(), "Unauthenticated helper code executed")

    def test_source_root_overlap_keeps_unarchived_runtime_files_bound(self):
        original_pair = copy.deepcopy(self.pair)
        source = self.root / "source"
        sibling = source / "unarchived.dll"
        for role in ("worker", "processor"):
            with self.subTest(role=role):
                self.pair = copy.deepcopy(original_pair)
                sibling.write_bytes(b"original runtime dependency")
                for config in self.pair["experiments"].values():
                    if role == "worker":
                        executable = source / "worker.exe"
                        executable.write_bytes(b"invented executable")
                        config["memory"]["worker_command"] = [str(executable)]
                    else:
                        config["processor"]["assets"] = str(source)
                folder = self.freeze()
                try:
                    self.assertNotIn(sibling.name, verify_frozen(folder)["source_files"])
                    sibling.write_bytes(b"changed runtime dependency")
                    with self.assertRaisesRegex(ValueError, "changed"):
                        verify_frozen(folder)
                finally:
                    shutil.rmtree(folder)

    def test_nested_runtime_question_image_cannot_escape_binding(self):
        import freeze_experiment as module
        data = self.root / "web"
        question = json.loads((data / "questions.jsonl").read_text())
        image = data / "nested.png"
        image.write_bytes(b"nested question image")
        question["question"] = {"text": "invented", "image": str(image)}
        (data / "questions.jsonl").write_text(json.dumps(question) + "\n", encoding="utf-8")
        self.assertIn("nested.png", module._bindings(self.pair, self.upstream_files)["datasets"][str(data)])

    def test_progress_updates_during_hashing_and_aggregates_nested_phases(self):
        from freeze_progress import Progress
        from freeze_experiment import digest
        output = io.StringIO()
        with redirect_stderr(output), patch("freeze_progress.REPORT_INTERVAL_SECONDS", 0):
            with Progress("capture"):
                with Progress("files"):
                    digest(self.root / "web/invented.json")
        events = [json.loads(line) for line in output.getvalue().splitlines()]
        self.assertTrue(any(e["status"] == "running" and e["bytes"] > 0 for e in events))
        end = events[-1]
        self.assertEqual((end["phase"], end["status"], end["files"]), ("capture", "complete", 1))
        self.assertEqual(end["bytes"], 18)

    def test_freeze_uses_two_source_hash_passes_and_rejects_between_pass_mutation(self):
        import freeze_experiment as freeze_module
        actual_digest = freeze_module.digest
        source = self.root / "source/src/prompt.txt"
        count = 0
        def counted(path):
            nonlocal count
            if Path(path) == source:
                count += 1
            return actual_digest(path)
        with patch("freeze_experiment.digest", side_effect=counted):
            self.freeze()
        self.assertEqual(count, 2)
        shutil.rmtree(self.root / "frozen")
        import zipfile
        original = zipfile.ZipFile.writestr
        def mutate(archive, *args, **kwargs):
            result = original(archive, *args, **kwargs)
            (self.root / "web/invented.json").write_text("changed during capture", encoding="utf-8")
            return result
        with patch.object(zipfile.ZipFile, "writestr", mutate):
            with self.assertRaisesRegex(ValueError, "changed during capture"):
                self.freeze()

    def test_source_change_during_final_data_scan_is_rejected(self):
        import freeze_experiment as freeze_module
        original = freeze_module.digest
        data = self.root / "web/invented.json"
        source = self.root / "source/src/prompt.txt"
        scans = 0
        def changing(path):
            nonlocal scans
            if Path(path) == data:
                scans += 1
                if scans == 2:
                    source.write_text("changed during final data scan", encoding="utf-8")
            return original(path)
        with patch("freeze_experiment.digest", side_effect=changing):
            with self.assertRaisesRegex(ValueError, "changed during capture"):
                self.freeze()

    def test_live_preflight_checks_bytes_before_and_after_probes_and_revokes_readiness(self):
        from preflight import live_preflight
        import freeze_experiment as freeze_module
        folder = self.freeze()
        readiness = folder.parent / (folder.name + "-live-preflight.json")
        actual_digest = freeze_module.digest
        watched = self.root / "web/invented.json"
        reads = []
        def counted(path):
            if Path(path) == watched:
                reads.append(watched.read_bytes())
            return actual_digest(path)
        def synthetic_probes(*args):
            self.assertEqual(len(reads), 1)
            return {"status": "ready"}
        env = {"BENCH_AGENT_API_KEY": "invented", "SCRINIA_CONTROLLER_API_KEY": "invented", "GPT52_API_KEY": "invented"}
        with patch.dict(os.environ, env), patch("freeze_experiment.digest", side_effect=counted), patch(
                "live_probe._probe_pair", side_effect=synthetic_probes, create=True):
            live_preflight(folder, "invented-attestation")
        self.assertEqual(len(reads), 2)
        self.assertTrue(readiness.exists())
        def mutating_probes(*args):
            watched.write_text("changed during live probe", encoding="utf-8")
            return {"status": "ready"}
        with patch.dict(os.environ, env), patch("live_probe._probe_pair", side_effect=mutating_probes, create=True):
            with self.assertRaisesRegex(ValueError, "changed"):
                live_preflight(folder, "invented-attestation")
        self.assertFalse(readiness.exists())

    def test_two_worker_pair_freezes_and_concurrency_changes_invalidate_it(self):
        for config in self.pair["experiments"].values():
            config["limits"]["prompt_build_max_workers"] = 2
            config["limits"]["reader_max_concurrent_requests"] = 2
        folder = self.freeze()
        verify_frozen(folder)
        path = folder / "resolved_pair.json"
        value = json.loads(path.read_text(encoding="utf-8"))
        self.assertEqual(value["experiments"]["web"]["limits"]["prompt_build_max_workers"], 2)
        value["experiments"]["web"]["limits"]["prompt_build_max_workers"] = 1
        path.write_text(json.dumps(value), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "changed"):
            verify_frozen(folder)

    def _web_histories(self, second_history):
        data = self.root / "web"
        rows = [{"id": name, "domain": "web", "question": "invented", "image": None}
                for name in ("first", "second")]
        (data / "questions.jsonl").write_text("".join(json.dumps(row) + "\n" for row in rows), encoding="utf-8")
        history = json.loads((data / "trajectories.jsonl").read_text().splitlines()[0])
        other = {**history, "id": "other"}
        (data / "trajectories.jsonl").write_text(
            json.dumps(history) + "\n" + json.dumps(other) + "\n", encoding="utf-8")
        (data / "haystacks/lme_v2_small.json").write_text(json.dumps({
            "first": ["history", "other"], "second": second_history}), encoding="utf-8")

    def test_two_prompt_workers_reject_different_ordered_selected_histories(self):
        for config in self.pair["experiments"].values():
            config["limits"]["prompt_build_max_workers"] = 2
        for second in (["other", "history"], ["history"]):
            with self.subTest(second=second):
                self._web_histories(second)
                try:
                    with self.assertRaisesRegex(ValueError, "same ordered haystack"):
                        self.freeze()
                    self.assertFalse((self.root / "frozen").exists())
                finally:
                    if (self.root / "frozen").exists():
                        shutil.rmtree(self.root / "frozen")

    def test_prompt_history_guard_preserves_shared_selection_and_reader_concurrency(self):
        cases = ((2, ["history", "other"], None),
                 (1, ["other", "history"], None),
                 (2, ["other", "history"], 1))
        for prompt_workers, second, limit in cases:
            with self.subTest(prompt_workers=prompt_workers, second=second, limit=limit):
                self._web_histories(second)
                for config in self.pair["experiments"].values():
                    config["limits"].update(prompt_build_max_workers=prompt_workers,
                        reader_max_concurrent_requests=2, limit=limit)
                folder = self.freeze()
                try:
                    verify_frozen(folder)
                    resolved = json.loads((folder / "resolved_pair.json").read_text())
                    self.assertEqual(resolved["experiments"]["web"]["limits"]["reader_max_concurrent_requests"], 2)
                finally:
                    shutil.rmtree(folder)

    def test_worker_limits_reject_invalid_types_and_unverified_concurrency(self):
        from experiment_config import validate_experiment
        for field in ("prompt_build_max_workers", "reader_max_concurrent_requests"):
            for bad in (0, -1, 3, 4, True, 1.0, 2.0, "2", None):
                with self.subTest(field=field, value=bad):
                    config = copy.deepcopy(self.pair["experiments"]["web"])
                    config["limits"][field] = bad
                    with self.assertRaises(ValueError):
                        validate_experiment(config)

    def test_served_qwen_name_requires_matching_controller_and_reader(self):
        for config in self.pair["experiments"].values():
            config["controller"]["model"] = "unsloth/Qwen3.5-9B-MTP-GGUF"
            config["reader"]["model"] = "unsloth/Qwen3.5-9B-MTP-GGUF"
        resolved = resolve_pair(self.pair)
        self.assertEqual(resolved["experiments"]["web"]["reader"]["model"],
                         "unsloth/Qwen3.5-9B-MTP-GGUF")
        self.pair["experiments"]["web"]["reader"]["model"] += ":BF16"
        with self.assertRaises(ValueError):
            resolve_pair(self.pair)

    def test_freeze_hashes_actual_untracked_source_sibling_payload_and_policies(self):
        folder = self.freeze()
        manifest = verify_frozen(folder)
        self.assertIn("src/prompt.txt", manifest["source_files"])
        self.assertEqual(manifest["capabilities"]["live"], "unverified")
        self.assertTrue((folder / "source.zip").is_file())
        self.assertEqual(offline_preflight(folder)["live"], "unverified")

    def test_mutated_transitive_files_are_rejected(self):
        paths = ["source/src/prompt.txt", "source/Directory.Build.props", "payload/sibling.dll",
                 "payload/worker.exe", "tools.json", "web/invented.json", "processor/config.json", "guide.txt"]
        for relative in paths:
            with self.subTest(relative=relative):
                folder = self.freeze()
                path = self.root / relative
                original = path.read_bytes()
                path.write_bytes(original + b" changed")
                with self.assertRaisesRegex(ValueError, "changed"):
                    verify_frozen(folder)
                path.write_bytes(original)
                shutil.rmtree(folder)

    def test_modified_frozen_policy_and_model_identity_are_rejected(self):
        folder = self.freeze()
        config = folder / "resolved_pair.json"
        original = config.read_text(encoding="utf-8")
        for section in ("policy", "model"):
            value = json.loads(original)
            if section == "policy":
                value["policies"]["image"] = "resize"
            else:
                value["experiments"]["web"]["reader"]["model"] = "changed-model"
            config.write_text(json.dumps(value), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "changed"):
                verify_frozen(folder)

    def test_missing_credentials_wrong_models_domains_and_operating_point_fail(self):
        cases = [("missing-key", lambda p: p["experiments"]["web"]["judge"].pop("api_key_env")),
            ("judge", lambda p: p["experiments"]["web"]["judge"].update(model="gpt-4")),
            ("reader", lambda p: p["experiments"]["web"]["reader"].update(model="wrong")),
            ("controller", lambda p: p["experiments"]["web"]["controller"].update(thinking=False)),
            ("domain", lambda p: p["experiments"].pop("enterprise")),
            ("pair", lambda p: p["experiments"]["enterprise"]["controller"].update(topK=30))]
        for name, change in cases:
            with self.subTest(name=name):
                value = copy.deepcopy(self.pair)
                change(value)
                with self.assertRaises(ValueError):
                    resolve_pair(value)
        value = copy.deepcopy(self.pair)
        value["experiments"]["web"]["reader"]["model"] += "  "
        value["experiments"]["enterprise"]["reader"]["model"] += "  "
        self.assertFalse(resolve_pair(value)["experiments"]["web"]["reader"]["model"].endswith(" "))

    def test_official_package_validator_rejects_omitted_failed_case(self):
        folder = self.freeze()
        run = self.root / "incomplete"
        (run / "runtime_inputs").mkdir(parents=True)
        def write(name, value):
            (run / name).write_text(json.dumps(value), encoding="utf-8")
        write("runtime_inputs/questions.json", [
            {"question_id": "invented-success", "domain": "web", "question_type": "synthetic"},
            {"question_id": "invented-failed", "domain": "web", "question_type": "synthetic"}])
        write("runtime_inputs/haystack.json", {})
        write("run_args.json", {"domain": "web", "model": "Qwen3.5-9B", "evaluator_model": "gpt-5.2"})
        write("aggregated_metrics.json", {"overall": {"count_all_questions": 2}})
        (run / "per_question.jsonl").write_text(json.dumps(
            {"question_id": "invented-success", "question_type": "synthetic"}) + "\n", encoding="utf-8")
        for name in ("prompt_rows.jsonl", "prompt_build_summary.json"):
            (run / name).write_text("{}", encoding="utf-8")
        from leaderboard.submission_utils import SubmissionError
        with self.assertRaisesRegex(SubmissionError, "missing"):
            validate_runs(folder, run, run)

    def test_estimates_keep_unknown_cost_unknown_and_include_failures(self):
        result = estimate_measurements([
            {"phase": "build", "seconds": 2.0, "success": True, "cost_usd": 0.2, "provider": "real"},
            {"phase": "build", "seconds": 3.0, "success": False, "cost_usd": None, "provider": "real"},
            {"phase": "query", "seconds": 1.0, "success": False, "cost_usd": None, "provider": "fake"}])
        self.assertEqual(result["build"]["seconds_total"], 5.0)
        self.assertEqual(result["build"]["attempts"], 2)
        self.assertIsNone(result["build"]["cost_usd_total"])
        self.assertEqual(result["query"]["performance_evidence"], "synthetic-only")


    def test_frozen_launcher_refuses_changed_payload_before_inference(self):
        from run_scrinia import run_frozen_experiment
        folder = self.freeze()
        (self.root / "payload/sibling.dll").write_bytes(b"changed")
        with patch("run_scrinia.run_experiment") as launch:
            with self.assertRaisesRegex(ValueError, "changed"):
                run_frozen_experiment(folder, "web", self.root / "never-started")
            launch.assert_not_called()

    def test_dependency_bytes_and_added_python_source_are_bound(self):
        folder = self.freeze()
        self.dependencies.stop()
        with patch("freeze_experiment.dependency_inventory",
                return_value={"python": "changed", "packages": [], "files": []}):
            with self.assertRaisesRegex(ValueError, "dependency payload changed"):
                verify_frozen(folder)
        self.dependencies.start()
        (self.root / "source/src/new.py").write_text("changed=True", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "changed"):
            verify_frozen(folder)


    def test_submission_launch_requires_live_evidence_bound_to_freeze(self):
        from run_scrinia import run_frozen_experiment
        self.pair["deployment"].update(model_revision="b" * 40, hardware="invented", reader_thinking_default=True)
        for config in self.pair["experiments"].values():
            config["mode"] = "submission"
            config["data"]["revision"] = "a" * 40
        folder = self.freeze()
        with patch("run_scrinia.run_experiment") as launch:
            with self.assertRaisesRegex(ValueError, "live preflight"):
                run_frozen_experiment(folder, "web", self.root / "never-started")
            launch.assert_not_called()


    def test_fresh_identity_does_not_import_official_backends_or_transformers(self):
        import subprocess
        config = resolve_pair(self.pair)["experiments"]["web"]
        path = self.root / "fresh-config.json"
        path.write_text(json.dumps(config), encoding="utf-8")
        code = ("import sys,json;sys.path.insert(0,sys.argv[1]);"
            "from experiment_config import method_fingerprint;"
            "method_fingerprint(json.load(open(sys.argv[2],encoding='utf-8')));"
            "assert 'memory_modules.memory' not in sys.modules;"
            "assert 'transformers' not in sys.modules")
        result = subprocess.run([sys.executable, "-X", "utf8", "-c", code, str(ADAPTER), str(path)],
            capture_output=True, text=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_measurement_records_failed_build_and_successful_query_without_known_cost(self):
        from run_scrinia import measure_memory_calls
        class Memory:
            def insert(self, value):
                raise ValueError("invented failure")
            def query(self, value):
                return []
        original = Memory.insert
        with measure_memory_calls(Memory, self.root, "synthetic"):
            with self.assertRaises(ValueError):
                Memory().insert("invented")
            self.assertEqual(Memory().query("invented"), [])
        self.assertIs(Memory.insert, original)
        records = [json.loads(line) for line in (self.root / "measurements.jsonl").read_text(encoding="utf-8").splitlines()]
        self.assertEqual([(r["phase"], r["success"]) for r in records], [("build", False), ("query", True)])
        self.assertTrue(all(r["seconds"] >= 0 and r["cost_usd"] is None and r["usage"] is None for r in records))
        self.assertEqual(estimate_measurements(records)["build"]["failed_attempts"], 1)


    def test_legacy_submission_config_is_refused_before_cache_or_data_materialization(self):
        from run_scrinia import run_experiment
        config = resolve_pair(self.pair)["experiments"]["web"]
        config["mode"] = "submission"
        with patch("run_scrinia._processor_cache", side_effect=RuntimeError("materialization was reached")) as cache:
            with self.assertRaisesRegex(ValueError, "frozen"):
                run_experiment(UPSTREAM, config, self.root / "never-materialized")
            cache.assert_not_called()

    def test_valid_frozen_submission_evidence_reaches_frozen_runner(self):
        from run_scrinia import run_frozen_experiment
        self.pair["deployment"].update(model_revision="b" * 40, hardware="invented", reader_thinking_default=True)
        for config in self.pair["experiments"].values():
            config["mode"] = "submission"
            config["data"]["revision"] = "a" * 40
        folder = self.freeze()
        from freeze_experiment import digest
        evidence = {"status": "ready", "live": "empirical-probes-passed",
            "frozen_manifest_hash": digest(folder / "manifest.json"), "deployment": {"details": {"invented": True}}}
        (folder.parent / (folder.name + "-live-preflight.json")).write_text(json.dumps(evidence), encoding="utf-8")
        with patch("live_probe.validate_attestation"), patch("run_scrinia.run_experiment", return_value="accepted") as runner:
            self.assertEqual(run_frozen_experiment(folder, "web", self.root / "new-run"), "accepted")
            self.assertEqual(runner.call_args.kwargs["frozen_manifest_hash"], digest(folder / "manifest.json"))

    def test_foreign_adapter_checkout_is_rejected_before_materialization(self):
        import subprocess
        folder = self.freeze()
        other = self.root / "other-checkout"
        adapter = other / "benchmarks/longmemeval-v2"
        adapter.mkdir(parents=True)
        for pattern in ("*.py", "*.json"):
            for path in ADAPTER.glob(pattern):
                shutil.copyfile(path, adapter / path.name)
        for role in ("Learning", "Retrieval"):
            source = ROOT / "benchmarks/Scrinia.LongMemEvalV2.Worker" / role
            target = other / "benchmarks/Scrinia.LongMemEvalV2.Worker" / role
            target.mkdir(parents=True)
            for path in source.glob("*.txt"):
                shutil.copyfile(path, target / path.name)
        code = ("import sys;sys.path.insert(0,sys.argv[1]);"
            "import freeze_experiment,run_scrinia;"
            "freeze_experiment.dependency_inventory=lambda:{'python':sys.version,'packages':[],'files':[]};"
            "run_scrinia.run_experiment=lambda *a,**k:(_ for _ in ()).throw(RuntimeError('MATERIALIZATION_REACHED'));"
            "run_scrinia.run_frozen_experiment(sys.argv[2],'web',sys.argv[3])")
        result = subprocess.run([sys.executable, "-X", "utf8", "-c", code,
            str(adapter), str(folder), str(self.root / "must-not-run")],
            capture_output=True, text=True, timeout=30)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("executing adapter checkout", result.stderr)
        self.assertNotIn("MATERIALIZATION_REACHED", result.stderr)
        self.assertFalse((self.root / "must-not-run").exists())
        self.source_location.stop()
        with self.assertRaisesRegex(ValueError, "executing adapter checkout"):
            freeze_experiment(self.pair, self.root / "must-not-freeze")
        self.source_location.start()

    def test_failed_live_rerun_invalidates_prior_success_before_any_prerequisites(self):
        from preflight import live_preflight
        from run_scrinia import run_frozen_experiment
        from freeze_experiment import digest
        self.pair["deployment"].update(model_revision="b" * 40, hardware="invented", reader_thinking_default=True)
        for config in self.pair["experiments"].values():
            config["mode"] = "submission"
            config["data"]["revision"] = "a" * 40
        folder = self.freeze()
        ready = folder.parent / (folder.name + "-live-preflight.json")
        result = {"status": "ready", "live": "empirical-probes-passed",
            "frozen_manifest_hash": digest(folder / "manifest.json"),
            "deployment": {"details": {"invented": True}}}
        for failure in ("missing-attestation", "offline", "credentials", "probe", "publish"):
            with self.subTest(failure=failure):
                with patch("preflight.offline_preflight", return_value={"credentials_present": {"KEY": True}}), patch(
                        "live_probe._probe_pair", return_value=result):
                    live_preflight(folder, "invented-attestation.json")
                self.assertTrue(ready.is_file())
                if failure == "missing-attestation":
                    offline = patch("preflight.offline_preflight", side_effect=AssertionError("prerequisites reached"))
                elif failure == "offline":
                    offline = patch("preflight.offline_preflight", side_effect=ValueError("offline failure"))
                else:
                    offline = patch("preflight.offline_preflight", return_value={
                        "credentials_present": {"KEY": failure != "credentials"}})
                probe = patch("live_probe._probe_pair", side_effect=ValueError("probe failure")) if failure == "probe" else patch(
                    "live_probe._probe_pair", return_value=result)
                publication = patch("snapshots.os.replace", side_effect=OSError("publication failure")) if failure == "publish" else nullcontext()
                with offline, probe, publication:
                    with self.assertRaises((ValueError, OSError)):
                        live_preflight(folder, None if failure == "missing-attestation" else "invented-attestation.json")
                self.assertFalse(ready.exists())
                self.assertFalse(list(folder.parent.glob(ready.name + ".*.tmp")))
                with patch("run_scrinia.run_experiment") as runner:
                    with self.assertRaisesRegex(ValueError, "live preflight"):
                        run_frozen_experiment(folder, "web", self.root / "never-started")
                    runner.assert_not_called()

if __name__ == "__main__":
    unittest.main()
