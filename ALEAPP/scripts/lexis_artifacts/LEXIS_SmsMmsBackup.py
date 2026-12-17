"""LEXIS: smsmmsBackup.

The code is the public scripts/artifacts/smsmmsBackup.py with lexis_artifacts/patches/smsmmsBackup.diff applied at run time
(lexis_common.extend): a backup file under a folder named mirror (such as a Magisk mirror), which the public module
always leaves out, is read when no other copy of it is among the files. Upstream changes outside the LEXIS hunks reach
it; when the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'smsmmsBackup')
