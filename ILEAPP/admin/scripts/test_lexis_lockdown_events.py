"""lockdownEvents: a Detected upgrade line written by perform_migration is counted, as one written by roll_keys.
The LEXIS extension that added this was retired once upstream merged it; this test now guards the public module.
Invented log lines with the structure of lockdownd.log."""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[2]))
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
# pylint: disable=wrong-import-position
from scripts.artifacts import lockdownEvents as upstream
from test_lexis_ios_system_stores import run

LOG = ('01/02/24 10:00:00.000000 pid=11 main: Starting Up\n'
       '01/02/24 10:00:01.000000 pid=11 roll_keys: Detected upgrade from 21A1 to 21B1\n'
       '01/02/24 10:00:02.000000 pid=11 perform_migration: Detected upgrade from 21B1 to 21C1\n'
       '01/02/24 10:00:03.000000 pid=11 perform_migration: Detected upgrade from (NULL)\n'
       '01/02/24 10:00:04.000000 pid=11 unrelated line\n')


class TestLockdownEvents(unittest.TestCase):
    def test_perform_migration_upgrade_is_counted(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / 'lockdownd.log'
            path.write_text(LOG, encoding='utf-8')
            events = [r['Event'] for r in run(upstream, 'lockdownEvents', [path])]
        self.assertEqual(events, ['Lockdownd startup', 'Upgrade detected by lockdownd', 'Upgrade detected by lockdownd',
                                  'Upgrade detected by lockdownd, from (NULL)'])


if __name__ == '__main__':
    unittest.main()
