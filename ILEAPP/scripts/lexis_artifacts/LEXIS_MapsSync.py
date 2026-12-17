"""LEXIS: mapsSync.

The code is the public scripts/artifacts/mapsSync.py with lexis_artifacts/patches/mapsSync.diff applied at run time
(lexis_common.extend): Maps Sync adds, after the public columns, Journey Position Not Valid, naming the journey endpoint
(From, To) whose stored position is out of range, NaN, infinite or 0,0. The public columns keep the positions as stored.
Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its
own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'mapsSync')
