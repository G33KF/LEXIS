"""LEXIS: keychain.

The code is the public scripts/artifacts/keychain.py with lexis_artifacts/patches/keychain.diff applied at run time
(lexis_common.extend): Keychain Record Metadata (keychain_generic) adds Label, Description and Data after the public
columns. Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the public module runs
under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'keychain')
