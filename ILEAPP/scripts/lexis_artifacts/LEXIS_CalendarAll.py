"""LEXIS: calendarAll.

The code is the public scripts/artifacts/calendarAll.py with lexis_artifacts/patches/calendarAll.diff applied at run time
(lexis_common.extend): upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the
public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from scripts.ilapfuncs import open_sqlite_db_readonly, does_table_exist_in_db, does_column_exist_in_db,\
    convert_ts_human_to_utc, artifact_processor, get_birthdate, null_absent_columns
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'calendarAll')
