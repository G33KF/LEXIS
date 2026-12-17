"""LEXIS: accounts_ce.

The public scripts/artifacts/accounts_ce.py with lexis_artifacts/patches/accounts_ce.diff applied at run time
(lexis_common.extend): Accounts_ce, Authentication tokens and Account Extras run as upstream ships them, except that
Account Extras keeps the rows of an extras table that lacks accounts_id, key or value (the missing columns blank)
instead of failing on that database. When the patch no longer applies, the public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from scripts.ilapfuncs import does_column_exist_in_db
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'accounts_ce')
