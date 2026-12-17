"""LEXIS: googleAppSearchHistory.

The public scripts/artifacts/googleAppSearchHistory.py with lexis_artifacts/patches/googleAppSearchHistory.diff
applied at run time (lexis_common.extend): a Source File column after the public ones names the searchhistory.db
each row was read from. Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the
public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'googleAppSearchHistory')
