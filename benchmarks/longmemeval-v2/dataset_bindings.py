"""Hash the exact runtime dataset closure, deriving images with the pinned upstream code."""
import hashlib
import json
from pathlib import Path
import stat
from types import ModuleType
from filesystem import canonical_path, io_path
from freeze_progress import Progress, advance


def _trajectory_preparer(upstream_root, expected_sha256):
    # Import only the pinned, dependency-free path/normalization helper, not the
    # evaluator or its model backends. Authenticate the exact buffer we compile.
    path = Path(upstream_root) / "memory_modules/trajectory_store.py"
    source = io_path(path).read_bytes()
    if hashlib.sha256(source).hexdigest() != expected_sha256:
        raise ValueError("Upstream trajectory helper changed after authentication.")
    module = ModuleType("_freeze_trajectory_store")
    # Execute source, never a timestamp/size-matched .pyc outside the source hash.
    exec(compile(source, str(path), "exec"), module.__dict__)
    return module.prepare_trajectory_insert


class InputPaths:
    def __init__(self, root):
        self.root = canonical_path(root).absolute()
        self.directories = {}

    @staticmethod
    def inspect(path, directory):
        info = io_path(path).lstat()
        if (stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400
                or not (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode))):
            raise ValueError("Dataset inputs must be regular files in unlinked directories: " + str(path))
        return info.st_dev, info.st_ino, stat.S_IFMT(info.st_mode)

    def file(self, path):
        path = canonical_path(path)
        if not path.is_absolute():
            path = self.root / path
        if ".." in path.parts or not path.is_relative_to(self.root):
            raise ValueError("Dataset input escapes its root: " + str(path))
        # Check each ancestor once per capture, then again at its end. This also
        # refuses Windows junctions, which Path.is_symlink alone does not cover.
        for parent in reversed(path.parents):
            if parent not in self.directories:
                self.directories[parent] = self.inspect(parent, True)
        self.inspect(path, False)
        return path

    def verify_directories(self):
        for path, identity in self.directories.items():
            if self.inspect(path, True) != identity:
                raise ValueError("Dataset directory changed during capture: " + str(path))


def _records(path, result, root):
    """Parse and hash the same JSONL bytes once, without retaining the full corpus."""
    sha = hashlib.sha256()
    with io_path(path).open("rb") as stream:
        for line in stream:
            sha.update(line)
            advance(path, len(line))
            if line.strip():
                row = json.loads(line.decode("utf-8"))
                if not isinstance(row, dict):
                    raise ValueError("Dataset JSONL records must be objects.")
                yield row
    result[path.relative_to(root).as_posix()] = sha.hexdigest()
    advance(path, complete=True)


def dataset_tree(root, configs, upstream_root, digest, trajectory_helper_sha256):
    """Bind source tables plus images actually reachable by the official selection."""
    paths = InputPaths(root)
    root = paths.root
    result, images = {}, set()
    with Progress("dataset", root):
        questions = list(_records(paths.file("questions.jsonl"), result, root))
        haystacks = {}
        selected_ids = set()
        for config in configs:
            tier = config["tier"]
            if tier not in haystacks:
                path = paths.file("haystacks/lme_v2_" + tier + ".json")
                data = io_path(path).read_bytes()
                result[path.relative_to(root).as_posix()] = hashlib.sha256(data).hexdigest()
                advance(path, len(data), complete=True)
                haystacks[tier] = json.loads(data.decode("utf-8"))
                if not isinstance(haystacks[tier], dict) or any(
                        not isinstance(k, str) or not k or not isinstance(v, list)
                        or not all(isinstance(i, str) and i for i in v)
                        for k, v in haystacks[tier].items()):
                    raise ValueError("Invalid official haystack mapping.")
            # Same ordered selection as public_data.materialize_runtime_questions.
            selected = [q for q in questions if q.get("domain") == config["domain"]]
            requested = config["limits"]["question_ids"]
            if requested:
                selected = [q for q in selected if q.get("id") in set(requested)]
                if set(requested) - {str(q.get("id")) for q in selected}:
                    raise ValueError("Unknown selected question IDs.")
            limit = config["limits"]["limit"]
            if limit is not None:
                selected = selected[:limit]
            if not selected:
                raise ValueError("No questions selected.")
            shared_history = None
            for question in selected:
                ident = str(question["id"])
                if ident not in haystacks[tier]:
                    raise ValueError("Missing selected question haystack.")
                history = haystacks[tier][ident]
                if config["limits"]["prompt_build_max_workers"] > 1:
                    if shared_history is not None and history != shared_history:
                        raise ValueError("Two prompt workers require the same ordered haystack for every selected "
                            + config["domain"] + " question; use one prompt worker for differing histories.")
                    shared_history = history
                selected_ids.update(history)
                image = question.get("image")
                if image is None and isinstance(question.get("question"), dict):
                    # Public materialization passes an existing runtime question
                    # object through unchanged. Its image is CWD-relative upstream.
                    image = question["question"].get("image")
                    if not isinstance(image, str) or not Path(image).is_absolute():
                        raise ValueError("Nested question images require an absolute dataset path.")
                if image is not None:
                    if not isinstance(image, str) or not image.strip():
                        raise ValueError("Question image must be null or a nonempty path.")
                    images.add(paths.file(image))
        prepare = _trajectory_preparer(upstream_root, trajectory_helper_sha256)
        seen = set()
        for row in _records(paths.file("trajectories.jsonl"), result, root):
            ident = row.get("id")
            if not isinstance(ident, str) or not ident or ident in seen:
                raise ValueError("Invalid or duplicate trajectory ID.")
            seen.add(ident)
            if ident in selected_ids:
                prepared = prepare(row, trajectories_root_dir=io_path(root))
                images.update(paths.file(p) for p in prepared.screenshot_sources)
        if selected_ids - seen:
            raise ValueError("Missing selected history trajectories.")
        for path in sorted(images):
            relative = path.relative_to(root).as_posix()
            if relative not in result:
                result[relative] = digest(paths.file(path))
        paths.verify_directories()
    return result
