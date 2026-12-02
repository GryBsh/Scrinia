"""Offline tests for strict live-probe evidence handling; no endpoint calls."""
import copy
import hashlib
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from live_probe import validate_attestation, verify_response, verify_wire
from freeze_experiment import MODEL

class LiveEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        path = Path(self.temp.name) / "server-config.txt"
        path.write_text("invented effective server configuration", encoding="utf-8")
        self.config = {"controller": {"model": MODEL, "endpoint": "https://invented.invalid/v1",
            "temperature": 0.6, "topP": 0.95, "topK": 20, "thinking": True,
            "maxOutputTokens": 16384},
            "reader": {"model": MODEL, "base_url": "https://invented.invalid/v1",
                "temperature": 0.6, "top_p": 0.95, "top_k": 20, "max_completion_tokens": 20000},
            "judge": {"model": "gpt-5.2", "base_url": "https://judge.invalid/v1",
                "reasoning_effort": "medium", "max_completion_tokens": 4096}}
        self.attestation = {"version": 1, "model": MODEL, "model_revision": "a" * 40,
            "precision": "BF16", "mtp": True, "hardware": "invented hardware",
            "context_tokens": 220000, "reader_thinking_default": True,
            "endpoint": self.config["reader"]["base_url"],
            "applied_options": {"temperature": 0.6, "top_p": 0.95, "top_k": 20,
                "controller_output": 16384, "reader_output": 20000},
            "verification_method": "Operator inspected effective server launch/config/log artifacts; no overrides or clamping.",
            "evidence": [{"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}]}

    def test_capacity_markers_are_separate_lines_across_the_full_input_budget(self):
        from live_probe import _capacity_prompt
        class CharacterTokenizer:
            def encode(self, text, add_special_tokens=False):
                return list(text)
        markers = ["0123456789abcdef", "fedcba9876543210", "1122334455667788"]
        prompt = _capacity_prompt(CharacterTokenizer(), 1024, markers)
        self.assertLessEqual(len(prompt), 1016)
        self.assertGreater(len(prompt), 984)
        self.assertEqual([line for line in prompt.splitlines() if line in markers], markers)
        self.assertLess(prompt.index(markers[0]), len(prompt) * 0.15)
        self.assertAlmostEqual(prompt.index(markers[1]) / len(prompt), 0.5, delta=0.1)
        self.assertGreater(prompt.index(markers[2]), len(prompt) * 0.95)

    def test_capacity_padding_does_not_repeat_one_phrase_or_duplicate_both_halves(self):
        from live_probe import _capacity_prompt
        class CharacterTokenizer:
            def encode(self, text, add_special_tokens=False):
                return list(text)
        markers = ["0123456789abcdef", "fedcba9876543210", "1122334455667788"]
        prompt = _capacity_prompt(CharacterTokenizer(), 24576, markers)
        first = prompt.split(markers[0], 1)[1].split(markers[1], 1)[0].strip()
        second = prompt.split(markers[1], 1)[1].split(markers[2], 1)[0].strip()
        self.assertNotEqual(first, second)
        words = (first + " " + second).split()
        phrases = [tuple(words[i:i + 6]) for i in range(len(words) - 5)]
        self.assertGreater(len(set(phrases)) / len(phrases), 0.5)
        self.assertLessEqual(len(prompt), 24568)
        self.assertGreater(len(prompt), 24536)

    def test_deployment_evidence_stays_attested_and_conflicts_or_unknown_fail(self):
        result = validate_attestation(self.attestation, self.config)
        self.assertEqual(result["classification"], "operator-attested")
        for key, bad in (("model", "wrong"), ("reader_thinking_default", False),
                         ("context_tokens", 65536), ("model_revision", "unverified"),
                         ("evidence", []), ("applied_options", {})):
            with self.subTest(key=key):
                value = copy.deepcopy(self.attestation)
                value[key] = bad
                with self.assertRaises(ValueError):
                    validate_attestation(value, self.config)
        Path(self.attestation["evidence"][0]["path"]).write_text("changed", encoding="utf-8")
        with self.assertRaises(ValueError):
            validate_attestation(self.attestation, self.config)

    def test_attestation_accepts_disabled_mtp_only_when_frozen_state_matches(self):
        self.config["deployment"] = {key: self.attestation[key] for key in
            ("precision", "mtp", "hardware", "reader_thinking_default", "model_revision")}
        self.config["deployment"]["mtp"] = False
        self.attestation["mtp"] = False
        validate_attestation(self.attestation, self.config)
        for value in (True, None, 0, 1, "false"):
            with self.subTest(value=value):
                self.attestation["mtp"] = value
                with self.assertRaises(ValueError):
                    validate_attestation(self.attestation, self.config)

    def test_identity_mismatch_and_omitted_image_answer_fail_even_with_http_success(self):
        response = SimpleNamespace(model=MODEL, choices=[SimpleNamespace(
            message=SimpleNamespace(content="592731"), finish_reason="stop")])
        verify_response(response, MODEL, "592731")
        response.model = "other"
        with self.assertRaises(ValueError):
            verify_response(response, MODEL, "592731")
        response.model = MODEL
        response.choices[0].message.content = "I cannot see an image"
        with self.assertRaises(ValueError):
            verify_response(response, MODEL, "592731")

    def test_synthetic_answer_accepts_completed_inline_thinking_without_mutating_response(self):
        content = "<think>Check the image carefully.</think>\n592731"
        response = SimpleNamespace(model=MODEL, choices=[SimpleNamespace(
            message=SimpleNamespace(content=content), finish_reason="stop")])
        verify_response(response, MODEL, "592731")
        self.assertEqual(response.choices[0].message.content, content)

    def test_synthetic_answer_rejects_missing_wrong_or_ambiguous_final_content(self):
        for content in (None, "", "<think>592731</think>", "<think>592731",
                "<think>592731</think>wrong", "592731<think>extra</think>",
                "<think>a</think><think>b</think>592731",
                "<think><think>a</think></think>592731"):
            with self.subTest(content=content):
                response = SimpleNamespace(model=MODEL, choices=[SimpleNamespace(
                    message=SimpleNamespace(content=content), finish_reason="stop")])
                with self.assertRaises(ValueError):
                    verify_response(response, MODEL, "592731")

    def test_attestation_binds_the_actual_served_name_to_both_roles(self):
        served = "unsloth/Qwen3.5-9B-MTP-GGUF"
        self.config["controller"]["model"] = served
        self.config["reader"]["model"] = served
        self.attestation["model"] = served
        validate_attestation(self.attestation, self.config)
        self.config["controller"]["model"] = MODEL
        with self.assertRaises(ValueError):
            validate_attestation(self.attestation, self.config)

    def test_judge_accepts_only_the_verified_snapshot_for_its_alias(self):
        response = SimpleNamespace(model="gpt-5.2-2025-12-11", choices=[SimpleNamespace(
            message=SimpleNamespace(content="ready"), finish_reason="stop")])
        verify_response(response, "gpt-5.2", "ready")
        for wrong in ("gpt-5.2-other", "gpt-5.1", MODEL):
            response.model = wrong
            with self.assertRaises(ValueError):
                verify_response(response, "gpt-5.2", "ready")
        response.model = "unsloth/Qwen3.5-9B-MTP-GGUF"
        with self.assertRaises(ValueError):
            verify_response(response, MODEL, "ready")

    def test_controller_explicit_thinking_and_official_reader_default_remain_distinct(self):
        controller = {"model": MODEL, "max_completion_tokens": 16384,
            "extra_body": {"top_k": 20, "chat_template_kwargs": {"enable_thinking": True}},
            "messages": [{"role": "user", "content": [{"type": "image_url",
                "image_url": {"url": "data:image/png;base64,aW52ZW50ZWQ="}}]}]}
        verify_wire(controller, "controller")
        for change in ("thinking", "image", "limit"):
            value = copy.deepcopy(controller)
            if change == "thinking": value["extra_body"] = {"top_k": 20}
            if change == "image": value["messages"][0]["content"] = []
            if change == "limit": value["max_completion_tokens"] = 20000
            with self.assertRaises(ValueError):
                verify_wire(value, "controller")
        reader = copy.deepcopy(controller)
        reader.pop("max_completion_tokens")
        reader["max_tokens"] = 20000
        reader["extra_body"] = {"top_k": 20}
        verify_wire(reader, "reader")
        reader["extra_body"]["chat_template_kwargs"] = {"enable_thinking": True}
        with self.assertRaises(ValueError):
            verify_wire(reader, "reader")


class ProbeCaptureTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.request = {"model": MODEL, "messages": [{"role": "user", "content": "Synthetic probe"}],
                        "max_completion_tokens": 16384}

    def client(self, body=b"", status=200, timeout=False):
        import httpx
        from openai import AsyncOpenAI
        def respond(request):
            if timeout:
                raise httpx.ReadTimeout("invented timeout", request=request)
            return httpx.Response(status, content=body, headers={"content-type": "application/json"})
        client = AsyncOpenAI(api_key="secret-test-key", max_retries=0,
            http_client=httpx.AsyncClient(transport=httpx.MockTransport(respond)))
        self.addAsyncCleanup(client.close)
        return client

    def body(self, finish="stop", answer="065142"):
        return json.dumps({"id": "synthetic", "object": "chat.completion", "created": 1,
            "model": MODEL, "choices": [{"index": 0, "finish_reason": finish,
                "message": {"role": "assistant", "content": answer, "reasoning_content": "///"}}],
            "usage": {"prompt_tokens": 1106, "completion_tokens": 16384, "total_tokens": 17490}},
            indent=2).encode()

    async def test_truncated_response_is_saved_before_validation_with_usage_and_reason(self):
        from live_probe import _ProbeRecorder
        recorder = _ProbeRecorder(self.root, secret_values=("secret-test-key",))
        body = self.body(finish="length", answer="")
        with self.assertRaisesRegex(ValueError, "length"):
            await recorder.record("controller-image", self.client(body), self.request, expected="065142")
        row = recorder.attempts[0]
        self.assertFalse(row["success"])
        self.assertEqual(row["usage"]["completion_tokens"], 16384)
        self.assertEqual(Path(row["response_path"]).read_bytes(), body)
        saved = json.loads(Path(row["validation_path"]).read_text())
        self.assertEqual(saved["expected"], "065142")
        self.assertEqual(saved["error"]["stage"], "validation")
        self.assertIn("length", saved["error"]["message"])
        self.assertEqual(json.loads(Path(row["request_path"]).read_text()), self.request)

    async def test_wrong_final_answer_keeps_raw_reasoning_and_precise_failure(self):
        from live_probe import _ProbeRecorder
        recorder = _ProbeRecorder(self.root)
        body = self.body(answer="wrong")
        with self.assertRaisesRegex(ValueError, "answer"):
            await recorder.record("controller-image", self.client(body), self.request, expected="065142")
        row = recorder.attempts[0]
        self.assertEqual(Path(row["response_path"]).read_bytes(), body)
        self.assertEqual(row["error"]["stage"], "validation")
        self.assertFalse(row["success"])

    async def test_malformed_response_is_saved_even_when_sdk_parsing_fails(self):
        from live_probe import _ProbeRecorder
        recorder = _ProbeRecorder(self.root)
        body = b'{"incomplete":'
        with self.assertRaises(json.JSONDecodeError):
            await recorder.record("controller-image", self.client(body), self.request)
        row = recorder.attempts[0]
        self.assertEqual(Path(row["response_path"]).read_bytes(), body)
        self.assertEqual(row["error"]["stage"], "parse")
        self.assertEqual(row["error"]["type"], "JSONDecodeError")

    async def test_http_error_preserves_body_and_error_without_credentials(self):
        from live_probe import _ProbeRecorder
        from openai import AuthenticationError
        recorder = _ProbeRecorder(self.root, secret_values=("secret-test-key",))
        request = {**self.request, "extra_headers": {"Authorization": "Bearer custom-secret"}}
        body = b'{"error":{"message":"Rejected secret-test-key","type":"authentication_error"}}'
        with self.assertRaises(AuthenticationError):
            await recorder.record("controller-image", self.client(body, status=401), request)
        row = recorder.attempts[0]
        self.assertEqual(row["status_code"], 401)
        self.assertEqual(row["error"]["stage"], "request")
        self.assertTrue(row["response_redacted"])
        all_bytes = b"".join(p.read_bytes() for p in recorder.folder.iterdir())
        self.assertNotIn(b"secret-test-key", all_bytes)
        self.assertNotIn(b"custom-secret", all_bytes)
        self.assertIn(b"Rejected [REDACTED]", Path(row["response_path"]).read_bytes())

    async def test_timeout_records_no_response_and_each_invocation_has_distinct_files(self):
        from live_probe import _ProbeRecorder
        from openai import APITimeoutError
        recorder = _ProbeRecorder(self.root)
        with self.assertRaises(APITimeoutError):
            await recorder.record("reader-capacity", self.client(timeout=True), self.request)
        row = recorder.attempts[0]
        self.assertNotIn("response_path", row)
        self.assertEqual(row["error"]["type"], "APITimeoutError")
        self.assertTrue(Path(row["request_path"]).is_file())
        other = _ProbeRecorder(self.root)
        self.assertNotEqual(recorder.folder, other.folder)

    async def test_post_response_tool_error_updates_durable_validation(self):
        from live_probe import _ProbeRecorder
        recorder = _ProbeRecorder(self.root)
        await recorder.record("controller-tool", self.client(self.body()), self.request)
        recorder.fail_last(ValueError("Synthetic MCP tool call failed."), stage="tool")
        row = recorder.attempts[0]
        saved = json.loads(Path(row["validation_path"]).read_text())
        self.assertFalse(saved["success"])
        self.assertEqual(saved["error"], {"stage": "tool", "type": "ValueError",
                                         "message": "Synthetic MCP tool call failed."})

if __name__ == "__main__":
    unittest.main()
