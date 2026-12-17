"""LEXIS: persistentProp.

The code is the public scripts/artifacts/persistentProp.py with lexis_artifacts/patches/persistentProp.diff applied at
run time (lexis_common.extend): Persistent Properties - Matched Text Observations and Persistent Properties - Store
Records are the public ones, and a file larger than the 16 MiB that are read says so in the run log. Upstream changes
outside the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'persistentProp')
