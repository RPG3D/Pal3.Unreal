"""Client-side schema/response assertions; no game assemblies or editor required."""
import sys
from pathlib import Path
import unittest
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from pal4_scenario import matches, validate_scenario


class ScenarioChecks(unittest.TestCase):
    def test_misspelled_assertion_is_rejected(self):
        with self.assertRaises(ValueError):
            validate_scenario({"schema": 1, "steps": [{"action": "new"}, {"action": "expect", "progess": 21900}]})

    def test_empty_assertion_is_rejected(self):
        with self.assertRaises(ValueError):
            validate_scenario({"schema": 1, "steps": [{"action": "new"}, {"action": "expect"}]})

    def test_intermediate_checkpoint_cannot_fake_continuity(self):
        with self.assertRaises(ValueError):
            validate_scenario({"schema": 1, "steps": [{"action": "new"}, {"action": "checkpoint", "id": "late"}]})

    def test_loading_is_not_idle(self):
        self.assertFalse(matches({"canWalk": True, "worldLoading": True}, {}, "idle"))

    def test_walkable_event_is_not_idle(self):
        self.assertFalse(matches({"canWalk": True, "eventRunning": True}, {}, "idle"))
        self.assertTrue(matches({"canWalk": True, "eventRunning": False, "parallelRunning": True}, {}, "idle"))

    def test_world_map_wait_matches_actual_open_state(self):
        self.assertFalse(matches({"worldMapOpen": False}, {"worldMapOpen": True}))
        self.assertTrue(matches({"worldMapOpen": True}, {"worldMapOpen": True}))

    def test_fault_is_never_success(self):
        with self.assertRaises(RuntimeError):
            matches({"faults": 1, "canWalk": True}, {"canWalk": True})

    def test_scene_and_progress_both_must_match(self):
        self.assertFalse(matches({"scene": "Q01", "progress": 10300}, {"scene": "Q03", "progress": 10300}))

    def test_night_assertion_is_not_ignored(self):
        self.assertFalse(matches({"night": False}, {"night": True}))

    def test_parallel_script_must_finish_when_requested(self):
        self.assertFalse(matches({"canWalk": True, "parallelRunning": True}, {"parallelRunning": False}, "idle"))


if __name__ == "__main__":
    unittest.main()
