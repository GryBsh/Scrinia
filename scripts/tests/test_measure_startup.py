"""Offline safety checks; no Scrinia executable or model endpoint is invoked.

Run: python -m unittest discover -s scripts/tests -v
"""

from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "measure-startup.ps1"
PWSH = shutil.which("pwsh")


@unittest.skipUnless(sys.platform == "win32" and PWSH, "Windows PowerShell 7 required")
class StartupCopySafetyTests(unittest.TestCase):
    def invoke(self, workspace, destination):
        # Tests only supply paths inside their disposable workspace.
        self.assertTrue(destination.resolve().is_relative_to(self.test_root))
        return subprocess.run(
            [PWSH, "-NoProfile", "-File", str(SCRIPT), "-Exe", sys.executable,
             "-WorkspaceRoot", str(workspace), "-CopyWorkspaceTo", str(destination),
             "-Runs", "1", "-Warmup", "0"],
            capture_output=True, text=True, timeout=30,
        )

    def test_existing_destinations_are_refused_without_modification(self):
        for kind in ("directory", "empty-directory", "file", "source-workspace"):
            with self.subTest(kind=kind), tempfile.TemporaryDirectory(prefix="scri-startup-safety-") as temp:
                self.test_root = Path(temp).resolve()
                workspace = self.test_root / "source"
                memory = workspace / ".scrinia" / "memory.txt"
                memory.parent.mkdir(parents=True)
                memory.write_text("source must survive", encoding="utf-8")
                destination = workspace if kind == "source-workspace" else self.test_root / "existing"
                if kind == "directory":
                    destination.mkdir()
                    (destination / "keep.txt").write_text("destination must survive", encoding="utf-8")
                elif kind == "empty-directory":
                    destination.mkdir()
                elif kind == "file":
                    destination.write_text("file must survive", encoding="utf-8")
                before = {p.relative_to(self.test_root): p.read_bytes()
                          for p in self.test_root.rglob("*") if p.is_file()}
                result = self.invoke(workspace, destination)
                after = {p.relative_to(self.test_root): p.read_bytes()
                         for p in self.test_root.rglob("*") if p.is_file()}
                self.assertNotEqual(0, result.returncode)
                self.assertEqual(before, after, "An existing destination was changed")
                self.assertIn("must not already exist", result.stderr)
                self.assertEqual(kind != "file", destination.is_dir())

    def test_new_destination_copies_memory_without_changing_source(self):
        with tempfile.TemporaryDirectory(prefix="scri-startup-safety-") as temp:
            self.test_root = Path(temp).resolve()
            workspace = self.test_root / "source"
            memory = workspace / ".scrinia" / "memory.txt"
            memory.parent.mkdir(parents=True)
            memory.write_text("source must survive", encoding="utf-8")
            destination = self.test_root / "new-copy"
            result = self.invoke(workspace, destination)
            self.assertEqual(b"source must survive", memory.read_bytes())
            self.assertEqual(memory.read_bytes(), (destination / ".scrinia" / "memory.txt").read_bytes())
            # Python is an intentionally unsuitable scri substitute: fail at verb validation,
            # after copying, so this regression check never runs an actual benchmark.
            self.assertNotEqual(0, result.returncode)
            self.assertIn("hint (match)", result.stderr)


if __name__ == "__main__":
    unittest.main()
