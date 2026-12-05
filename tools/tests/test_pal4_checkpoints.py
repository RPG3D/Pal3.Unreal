import sys
from pathlib import Path
import unittest
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from pal4_checkpoints import build, validate_names


class CheckpointNames(unittest.TestCase):
    def test_scanned_entry_does_not_merge_into_a_matching_manual_point(self):
        class Client:
            info = {"capabilities": {"simulatedClock": True}}

            def call(self, command, args=None):
                if command == "source-saves":
                    return [{"index": 0, "title": "House", "scene": "Q01", "block": "Q01", "progress": 10300,
                             "position": {"x": 1, "y": 2, "z": 3}}]
                if command == "locate":
                    return [{"block": "Q01", "error": 0}]
                if command == "describe":
                    return {"chapter": "Prologue", "title": "Wake", "area": "House"}
                self.point = args["point"]
                return self.pulse(0)

            def pulse(self, count):
                p = self.point
                return {"scene": p["scene"], "block": p["block"], "dataBlock": p.get("dataBlock", p["block"]),
                        "progress": p["progress"], "position": [p["x"], p["y"], p["z"]], "canWalk": True, "dialogs": 0}

        import json
        manual = {"id": "manual-house", "label": "Manual", "scene": "Q01", "block": "Q01", "progress": 10300,
                  "x": 1, "y": 2, "z": 3, "source": "curated", "aliases": ["save-000"]}
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary)
            self.assertEqual(build(Client(), {"points": [manual]}, output), 0)
            points = json.loads((output / "StoryPoints.json").read_text(encoding="utf-8"))["points"]
            self.assertEqual(len(points), 2)
            scanned = next(p for p in points if p["source"] == "original-save:0")
            self.assertEqual(scanned["id"], "save-000")
            self.assertEqual(scanned["label"], "Prologue · Wake · House [10300]")
            self.assertNotIn("save-000", next(p for p in points if p["id"] == "manual-house")["aliases"])

    def test_recorded_bookmark_cannot_shadow_a_legacy_id(self):
        with self.assertRaisesRegex(ValueError, "bagongshan"):
            validate_names([{"id": "bagongshan"}, {"id": "bagongshan", "source": "continuous"}])

    def test_aliases_are_also_unique_case_insensitively(self):
        with self.assertRaises(ValueError):
            validate_names([{"id": "old", "aliases": ["save-001"]}, {"id": "SAVE-001"}])

    def test_flow_prefix_preserves_both_entry_identities(self):
        validate_names([{"id": "bagongshan", "aliases": ["save-005"]}, {"id": "flow-bagongshan-entry"}])
