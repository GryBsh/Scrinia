"""Synthetic live probes. Imported by preflight; never runs during offline checks."""
import asyncio
import base64
from io import BytesIO
import json
import os
from pathlib import Path
import random
import secrets
import tempfile
import time
from types import SimpleNamespace
from freeze_experiment import SERVED_MODELS, digest, read
from filesystem import io_path, io_name

def validate_attestation(value, config):
    expected = {"temperature": 0.6, "top_p": 0.95, "top_k": 20,
        "controller_output": 16384, "reader_output": 20000}
    revision = value.get("model_revision", "")
    if (value.get("version") != 1 or value.get("model") not in SERVED_MODELS
            or value.get("model") != config["controller"]["model"]
            or value.get("model") != config["reader"]["model"]
            or value.get("endpoint") != config["reader"]["base_url"]
            or value.get("endpoint") != config["controller"]["endpoint"]
            or value.get("reader_thinking_default") is not True
            or type(value.get("context_tokens")) is not int or value["context_tokens"] < 220000
            or value.get("precision") != "BF16" or type(value.get("mtp")) is not bool
            or not value.get("hardware") or value["hardware"] == "unverified"
            or not isinstance(revision, str) or len(revision) != 40 or any(c not in "0123456789abcdef" for c in revision)
            or value.get("applied_options") != expected or not value.get("verification_method")
            or not value.get("evidence")):
        raise ValueError("Deployment evidence is missing, unknown, conflicting, clamped or below the required capacity.")
    if "deployment" in config:
        declared = config["deployment"]
        for key in ("precision", "mtp", "hardware", "reader_thinking_default", "model_revision"):
            if value.get(key) != declared.get(key):
                raise ValueError("Live deployment evidence conflicts with the frozen deployment identity.")
    for item in value["evidence"]:
        if set(item) != {"path", "sha256"} or not Path(item["path"]).is_absolute() or digest(Path(item["path"])) != item["sha256"]:
            raise ValueError("Deployment evidence artifact changed.")
    return {"classification": "operator-attested", "details": value}

def verify_response(response, model, expected=None):
    # OpenAI reports this verified dated snapshot for the official judge alias.
    accepted = {model, "gpt-5.2-2025-12-11"} if model == "gpt-5.2" else {model}
    if response.model not in accepted:
        raise ValueError(f"Live provider model {response.model!r} differs from frozen model {model!r}.")
    if not response.choices or response.choices[0].finish_reason not in ("stop", "tool_calls"):
        finish = response.choices[0].finish_reason if response.choices else None
        raise ValueError(f"Live response was truncated or unsupported (finish_reason={finish!r}).")
    if expected is not None:
        # Synthetic probes only: keep official reader outputs and scoring untouched.
        content = (response.choices[0].message.content or "").strip()
        if (content.startswith("<think>") and content.count("<think>") == 1
                and content.count("</think>") == 1):
            content = content.split("</think>", 1)[1].strip()
        if content != expected:
            raise ValueError("Synthetic text/image/context answer failed.")

class _ProbeRecorder:
    """Persist synthetic diagnostics before parsing/validation; never record auth headers."""
    def __init__(self, root, secret_values=()):
        root = Path(root).absolute()
        io_path(root).mkdir(parents=True, exist_ok=True)
        self.folder = Path(tempfile.mkdtemp(prefix="attempt-", dir=io_name(root)))
        self.attempts = []
        self._secrets = tuple(value for value in secret_values if value)

    def redact(self, value):
        if isinstance(value, dict):
            return {key: "[REDACTED]" if key.lower() in
                    {"authorization", "api_key", "api-key", "x-api-key", "extra_headers"}
                    else self.redact(item) for key, item in value.items()}
        if isinstance(value, list):
            return [self.redact(item) for item in value]
        if isinstance(value, str):
            for secret in self._secrets:
                value = value.replace(secret, "[REDACTED]")
        return value

    def _write(self, path, value):
        io_path(Path(path)).write_text(json.dumps(self.redact(value), indent=2) + "\n", encoding="utf-8")

    def _response(self, row, response):
        body = response.content
        safe = body
        for secret in self._secrets:
            safe = safe.replace(secret.encode("utf-8"), b"[REDACTED]")
        path = self.folder / (row["artifact_stem"] + ".response.raw")
        io_path(path).write_bytes(safe)
        row.update(response_path=str(path), status_code=response.status_code,
                   response_redacted=safe != body)

    async def record(self, phase, client, request, expected=None):
        if not phase or any(c not in "abcdefghijklmnopqrstuvwxyz0123456789-" for c in phase):
            raise ValueError("Invalid synthetic probe phase.")
        started = time.monotonic()
        stem = f"{len(self.attempts) + 1:03d}-{phase}"
        row = {"phase": phase, "success": False, "usage": None, "cost_usd": None,
               "artifact_stem": stem, "expected": expected,
               "request_path": str(self.folder / (stem + ".request.json")),
               "validation_path": str(self.folder / (stem + ".validation.json"))}
        self.attempts.append(row)
        self._write(row["request_path"], request)
        self._write(row["validation_path"], row)
        stage = "request"
        try:
            raw = await client.chat.completions.with_raw_response.create(**request)
            self._response(row, raw.http_response)
            stage = "parse"
            response = raw.parse()
            stage = "validation"
            if response.usage is not None:
                row["usage"] = response.usage.model_dump()
            row["observed_model"] = response.model
            row["finish_reason"] = response.choices[0].finish_reason if response.choices else None
            verify_response(response, request["model"], expected)
            row["success"] = True
            return response
        except Exception as error:
            http_response = getattr(error, "response", None)
            if http_response is not None and "response_path" not in row:
                self._response(row, http_response)
            row["error"] = self.redact({"stage": stage, "type": type(error).__name__, "message": str(error)})
            raise
        finally:
            row["seconds"] = time.monotonic() - started
            self._write(row["validation_path"], row)

    def fail_last(self, error, stage="probe"):
        if self.attempts:
            row = self.attempts[-1]
            row["success"] = False
            if "error" not in row:
                row["error"] = self.redact({"stage": stage, "type": type(error).__name__, "message": str(error)})
            self._write(row["validation_path"], row)

def verify_wire(request, role):
    expected = 16384 if role == "controller" else 20000
    extra = {"top_k": 20}
    if role == "controller":
        extra["chat_template_kwargs"] = {"enable_thinking": True}
    images = [p for message in request["messages"] for p in
        (message["content"] if isinstance(message.get("content"), list) else [])
        if p.get("type") == "image_url" and p.get("image_url", {}).get("url", "").startswith("data:image/png;base64,")]
    if request.get("max_completion_tokens" if role == "controller" else "max_tokens") != expected or request.get("extra_body") != extra or not images:
        raise ValueError("Thinking, image serialization or independent output-limit wire contract failed.")

def _image_question():
    from PIL import Image, ImageDraw, ImageFont
    answer = "".join(str(secrets.randbelow(10)) for _ in range(6))
    image = Image.new("RGB", (560, 160), "white")
    draw = ImageDraw.Draw(image)
    draw.text((25, 25), answer, fill="black", font=ImageFont.load_default(size=90))
    buffer = BytesIO()
    image.save(buffer, format="PNG")
    return answer, "data:image/png;base64," + base64.b64encode(buffer.getvalue()).decode("ascii")

def _capacity_prompt(tokenizer, target, markers):
    # Deterministic synthetic prose avoids the copying loop induced by repeating
    # one phrase. This diagnostic never supplies content to benchmark questions.
    rng = random.Random(20261022)
    people = "Mara Felix Nora Theo Iris Leo Ada Owen Clara Milo Vera Ellis June Simon Hazel Luca".split()
    places = ["harbor workshop", "northern orchard", "town library", "river observatory",
        "western meadow", "village archive", "hilltop station", "lakeside garden",
        "coastal museum", "old railway depot", "botanical greenhouse", "southern studio"]
    objects = ["ceramic samples", "weather records", "wooden panels", "seed trays",
        "woven baskets", "survey maps", "glass lenses", "stone fragments",
        "printed catalogues", "copper fittings", "water gauges", "linen sheets",
        "acoustic instruments", "painted tiles"]
    actions = "examined sorted measured photographed catalogued compared cleaned transported repaired weighed arranged sketched labelled packed".split()
    conditions = ["after the morning rain", "during a quiet afternoon",
        "before the evening exhibition", "following a brief inspection",
        "near the eastern window", "under the covered terrace", "beside a narrow footpath",
        "while the courtyard remained empty", "after a week of clear weather", "as the daylight faded"]
    sentences, size = [], 0
    while size < target * 12:
        person, colleague = rng.sample(people, 2)
        place, item = rng.choice(places), rng.choice(objects)
        action, condition = rng.choice(actions), rng.choice(conditions)
        sentence = rng.choice([
            f"{person} {action} the {item} at the {place} {condition}.",
            f"At the {place}, {person} and {colleague} discussed how the {item} had changed over the season.",
            f"The {item} were {action} by {person} {condition}, while {colleague} recorded the surrounding conditions.",
            f"{colleague} noticed that the {item} near the {place} differed from those described by {person}.",
            f"Work at the {place} continued {condition}. {person} {action} the {item}, and {colleague} prepared an account of the results.",
            f"According to {person}, the {item} had been kept at the {place} throughout the winter.",
            f"{condition.capitalize()}, {colleague} visited the {place} to compare the {item} with the examples that {person} had collected.",
            f"The visit to the {place} ended after {person} {action} the {item}. {colleague} left the remaining material in its usual location."])
        sentences.append(sentence)
        size += len(sentence) + 1
    corpus = "\n".join(sentences)
    split = len(corpus) // 2
    # Separate padding regions keep the three needles at beginning/middle/end.
    # Fit using the actual tokenizer and preserve the existing eight-token reserve.
    instruction = "Return the three hexadecimal markers in order, separated by spaces."
    lo, hi, prompt = 0, split, ""
    while lo <= hi:
        count = (lo + hi) // 2
        candidate = "\n\n".join((instruction, markers[0], corpus[:count],
            markers[1], corpus[split:split + count], markers[2]))
        tokens = len(tokenizer.encode(candidate, add_special_tokens=False))
        if tokens <= target - 8:
            prompt = candidate
            lo = count + 1
        else:
            hi = count - 1
    return prompt

def _request(config, role, messages):
    if role == "controller":
        settings = config["controller"]
        return {"model": settings["model"], "messages": messages,
            "temperature": settings["temperature"], "top_p": settings["topP"],
            "max_completion_tokens": settings["maxOutputTokens"], "timeout": settings["networkTimeoutSeconds"],
            "extra_body": {"top_k": settings["topK"],
                "chat_template_kwargs": {"enable_thinking": settings["thinking"]}}}
    # Use the official request builder, including its intentional absence of enable_thinking=true.
    from evaluation.harness import build_reader_request
    settings = config["reader"]
    args = SimpleNamespace(**settings, reader_enable_thinking=True,
        repetition_penalty=None, reasoning_effort=None, presence_penalty=None)
    return build_reader_request(args, messages)

async def _tool_probe(config, client, request, record):
    from mcp import ClientSession, StdioServerParameters
    from mcp.client.stdio import stdio_client
    learning = config["memory"]["learning"]
    with tempfile.TemporaryDirectory(prefix="scrinia-v2-live-probe-") as temporary:
        root = Path(temporary)
        (root / "workspace").mkdir()
        (root / "home").mkdir()
        server = StdioServerParameters(command=learning["mcp_executable"], args=[
            *learning["mcp_prefix_arguments"], "serve", "--no-auto-setup", "--workspace-root", str(root / "workspace")],
            env={**os.environ, "SCRINIA_HOME": str(root / "home")})
        async with stdio_client(server) as (receive, send):
            async with ClientSession(receive, send) as session:
                await session.initialize()
                listing = await session.list_tools()
                tool = next(t for t in listing.tools if t.name == "list")
                options = {**request, "tools": [{"type": "function", "function": {
                    "name": tool.name, "description": tool.description, "parameters": tool.inputSchema}}],
                    "tool_choice": {"type": "function", "function": {"name": tool.name}}}
                response = await record("controller-tool", client, options)
                calls = response.choices[0].message.tool_calls or []
                if len(calls) != 1 or calls[0].function.name != "list":
                    raise ValueError("Controller did not make the required real MCP tool call.")
                arguments = json.loads(calls[0].function.arguments)
                observed = await session.call_tool("list", arguments)
                if observed.isError:
                    raise ValueError("The synthetic MCP tool call failed.")
                followup = {**options, "tool_choice": "none", "messages": [
                    *options["messages"], response.choices[0].message.model_dump(exclude_none=True),
                    {"role": "tool", "tool_call_id": calls[0].id, "content":
                        "\n".join(c.text for c in observed.content if hasattr(c, "text"))}]}
                final = await record("controller-tool-followup", client, followup)
                if not final.choices[0].message.content:
                    raise ValueError("Controller omitted its response after the real tool call.")

def _probe_pair(folder, attestation_path):
    """Run synthetic probes between the full validations owned by live_preflight."""
    from openai import AsyncOpenAI
    from batching import ProcessorCounter
    pair = read(folder / "resolved_pair.json")
    config = {**pair["experiments"]["web"], "deployment": pair["deployment"]}
    evidence = validate_attestation(read(Path(attestation_path)), config)
    processor = ProcessorCounter(config["processor"]["assets"])
    secret_values = [os.environ.get(config[role][
        "apiKeyEnvironmentVariable" if role == "controller" else "api_key_env"], "")
        for role in ("controller", "reader", "judge")]
    recorder = _ProbeRecorder(folder.parent / (folder.name + "-probe-attempts"), secret_values)
    attempts = recorder.attempts
    async def run():
        clients = {}
        try:
            for role in ("controller", "reader", "judge"):
                settings = config[role]
                key = settings["apiKeyEnvironmentVariable" if role == "controller" else "api_key_env"]
                endpoint = settings["endpoint" if role == "controller" else "base_url"]
                clients[role] = AsyncOpenAI(base_url=endpoint, api_key=os.environ[key], max_retries=0)
            record = recorder.record
            for role in ("controller", "reader"):
                answer, url = _image_question()
                image_messages = [{"role": "user", "content": [
                    {"type": "text", "text": "Read the six digits in this image. Reply only with those digits."},
                    {"type": "image_url", "image_url": {"url": url}}]}]
                request = _request(config, role, image_messages)
                verify_wire(request, role)
                await record(role + "-image", clients[role], request, expected=answer)
                nonce = secrets.token_hex(12)
                text = _request(config, role, [{"role": "user", "content": "Reply exactly: " + nonce}])
                await record(role + "-text", clients[role], text, expected=nonce)
                # Empirically exercise the declared input capacity with markers across the full context.
                target = 24576 if role == "controller" else 200000
                markers = [secrets.token_hex(8) for _ in range(3)]
                tokenizer = processor.processor.tokenizer
                prompt = _capacity_prompt(tokenizer, target, markers)
                capacity = _request(config, role, [{"role": "user", "content": prompt}])
                await record(role + "-capacity", clients[role], capacity, expected=" ".join(markers))
                attempts[-1]["measured_input_tokens"] = len(tokenizer.encode(prompt, add_special_tokens=False))
                if role == "controller":
                    await _tool_probe(config, clients[role], _request(config, role, [
                        {"role": "user", "content": "Call list once on this empty synthetic workspace and report the result."}]), record)
            nonce = secrets.token_hex(12)
            judge = config["judge"]
            request = {"model": judge["model"], "messages": [{"role": "user", "content": "Reply exactly: " + nonce}],
                "reasoning_effort": judge["reasoning_effort"], "max_completion_tokens": judge["max_completion_tokens"],
                "timeout": judge["timeout_seconds"]}
            await record("judge-text", clients["judge"], request, expected=nonce)
        finally:
            for client in clients.values():
                await client.close()
    try:
        asyncio.run(run())
    except Exception as error:
        recorder.fail_last(error)
        # Raw synthetic bodies are separate artifacts; credential values are redacted.
        from freeze_experiment import write
        write(folder.parent / (folder.name + "-failed-live-probe.json"),
            {"status": "failed", "failure": type(error).__name__, "error": recorder.redact(str(error)),
             "diagnostics_dir": str(recorder.folder), "attempts": attempts})
        raise ValueError(f"Live synthetic probe failed: {recorder.redact(str(error))} Diagnostics: {recorder.folder}") from None
    # Detect server-evidence changes; the caller revalidates all frozen inputs.
    validate_attestation(read(Path(attestation_path)), config)
    return {"status": "ready", "live": "empirical-probes-passed",
        "frozen_manifest_hash": digest(folder / "manifest.json"),
        "wire": "verified", "deployment": evidence, "attempts": attempts,
        "diagnostics_dir": str(recorder.folder),
        "claims": {"images": "empirically-verified", "tool_calls": "empirically-verified",
            "context": "empirically-verified", "effective_sampling": "operator-attested",
            "reader_thinking_default": "operator-attested"},
        "full_scored_run": "not-started"}
