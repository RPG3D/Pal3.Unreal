"""Failure-path checks for the RC regression assertions (no editor needed)."""
import json
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
from pal4_verify import connect_or_launch, require_ok, require_healthy, write_result


class VerificationFailureTests(unittest.TestCase):
    def test_existing_editor_or_commandlet_blocks_second_launch(self):
        for image in ("UnrealEditor.exe", "UnrealEditor-Cmd.exe"):
            with self.subTest(image=image), \
                 patch('pal4_verify.os', SimpleNamespace(name='nt', environ={})), \
                 patch('pal4_verify.urllib.request.urlopen', side_effect=OSError('offline')), \
                 patch('pal4_verify.subprocess.run', return_value=SimpleNamespace(
                     stdout=f'"{image}","1234","Console","1","100 K"\n')), \
                 patch('pal4_verify.subprocess.Popen') as launch:
                with self.assertRaisesRegex(RuntimeError, 'already running'):
                    connect_or_launch(Path('.'), 30010, ['editor'], {}, Path('unused.log'))
                launch.assert_not_called()

    def test_failed_jump_is_not_success(self):
        with self.assertRaises(AssertionError):
            require_ok("no-spot", "return jump")

    def test_locked_player_is_not_ready(self):
        with self.assertRaises(AssertionError):
            require_healthy("faults=0 aborts=0", "canWalk=False worldLoad=False screen=False")

    def test_script_abort_is_not_success(self):
        with self.assertRaises(AssertionError):
            require_healthy("faults=0 aborts=1", "canWalk=True worldLoad=False screen=False")

    def test_loading_is_not_ready(self):
        with self.assertRaises(AssertionError):
            require_healthy("faults=0 aborts=0", "canWalk=True worldLoad=True screen=True")

    def test_failure_is_recorded(self):
        with tempfile.TemporaryDirectory() as directory:
            write_result(directory, AssertionError("gate stayed locked"), [])
            result = json.loads((Path(directory) / "Result.json").read_text(encoding="utf-8"))
            self.assertFalse(result["passed"])
            self.assertIn("locked", result["error"])


if __name__ == "__main__":
    unittest.main()
