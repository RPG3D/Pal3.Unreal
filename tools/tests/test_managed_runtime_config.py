"""Check temporary Mac runtime selection without touching project INIs or launching UE."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


HELPER = Path(__file__).resolve().parents[1] / 'managed-runtime-config.sh'


class RuntimeConfigTests(unittest.TestCase):
    def check_build(self, platform, initial, end, code, edited=False):
        with tempfile.TemporaryDirectory(prefix='runtime config ') as temp:
            root = Path(temp)
            default = root / 'Config/DefaultEngine.ini'
            target = root / f'Config/{platform}/{platform}Engine.ini'
            target.parent.mkdir(parents=True)
            original = b'\xef\xbb\xbf[UnrealSharp]\r\nDotNetRuntimeEditor=Mono\r\nOther=1\r\n'
            default.write_bytes(original)
            if initial is not None:
                target.write_bytes(initial)
            shutil.copyfile(HELPER, root / 'runtime.sh')
            run = subprocess.run(['bash' if os.name != 'nt' else os.environ.get('GIT_BASH', 'C:/Program Files/Git/bin/bash.exe'),
                                  '-c', """
set -euo pipefail
python3() { "$PYTHON_FOR_TEST" "$@"; }
PROJ="$PWD"
EDITOR_RT=CoreCLR
TARGET_RT=Mono
source ./runtime.sh "$1"
cp "$editor_ini" during-editor
cp "$target_ini" during-target
""" + end, 'build', platform], cwd=root,
                                 env=dict(os.environ, PYTHON_FOR_TEST=Path(sys.executable).as_posix()))
            self.assertEqual(run.returncode, code)
            self.assertEqual((root / 'during-editor').read_bytes(), original.replace(b'Mono', b'CoreCLR'))
            selected = (root / 'during-target').read_text()
            self.assertIn('[UnrealSharp]\nDotNetRuntime=Mono', selected)
            self.assertNotIn('DotNetRuntime=CoreCLR', selected)
            if initial:
                self.assertIn('r.ShadowQuality=3', selected)
                self.assertIn('KeepMe=1', selected)
            self.assertEqual(default.read_bytes(), original)
            if edited:
                self.assertIn('NewSetting=42', target.read_text())
                self.assertEqual(next((root / 'Intermediate').glob('runtime-ini.*/target')).read_bytes(), initial)
                return
            self.assertEqual(target.read_bytes() if target.exists() else None, initial)
            self.assertFalse(list((root / 'Intermediate').iterdir()))

    def test_keep_manual_edits(self):
        data = b'[SystemSettings]\nr.ShadowQuality=3\nKeepMe=1'
        self.check_build('Android', data, 'echo NewSetting=42 >> "$target_ini"', 1, edited=True)

    def test_restore(self):
        data = b'[SystemSettings]\nr.ShadowQuality=3\n[UnrealSharp]\nDotNetRuntime=CoreCLR\nKeepMe=1'
        for platform in ['Android', 'IOS']:
            for initial, end, code in [(data, 'exit 0', 0), (data, 'false', 1), (None, 'kill -TERM $$', 143)]:
                with self.subTest(platform=platform, end=end):
                    self.check_build(platform, initial, end, code)


if __name__ == '__main__':
    unittest.main()
