"""Flushed progress records for long content-validation passes; never part of identity."""
from contextvars import ContextVar
import json
import sys
import time

_current = ContextVar("freeze_progress", default=None)
REPORT_INTERVAL_SECONDS = 5.0


class Progress:
    def __init__(self, phase, root=None):
        self.phase, self.root = phase, str(root) if root is not None else None
        self.files = self.bytes = 0
        self.path = None

    def __enter__(self):
        self.started = self.reported = time.monotonic()
        self.parent = _current.get()
        self.token = _current.set(self)
        self.emit("started")
        return self

    def emit(self, status):
        now = time.monotonic()
        print(json.dumps({"event": "freeze-progress", "phase": self.phase, "root": self.root,
            "status": status, "files": self.files, "bytes": self.bytes,
            "elapsed_seconds": round(now - self.started, 3), "current_file": self.path}),
            file=sys.stderr, flush=True)
        self.reported = now

    def advance(self, path, size=0, complete=False):
        self.path = str(path)
        self.bytes += size
        self.files += int(complete)
        if time.monotonic() - self.reported >= REPORT_INTERVAL_SECONDS:
            self.emit("running")
        if self.parent is not None:
            self.parent.advance(path, size, complete)

    def __exit__(self, kind, value, traceback):
        self.emit("complete" if kind is None else "failed")
        _current.reset(self.token)


def advance(path, size=0, complete=False):
    reporter = _current.get()
    if reporter is not None:
        reporter.advance(path, size, complete)
