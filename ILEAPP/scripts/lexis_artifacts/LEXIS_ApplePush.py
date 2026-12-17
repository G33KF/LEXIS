"""LEXIS: applePush.

The public scripts/artifacts/applePush.py with lexis_artifacts/patches/applePush.diff applied at run time
(lexis_common.extend): a Source File column after the public ones names the aps.db each row was read
from. Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the public module
runs under its own name. The LEXIS-only apsPushChannels of the same store is LEXIS_ApplePushChannels."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'applePush')
