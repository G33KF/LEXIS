"""LEXIS: appleWeather.

The public scripts/artifacts/appleWeather.py with lexis_artifacts/patches/appleWeather.diff applied at run time
(lexis_common.extend): Weather - Last Fetch by Coordinate also reads a lastFetch table without latitude and longitude
columns (id, timestamp, products, seen on a private sample), whose id holds the pair; the public query fails there
("no such column: latitude") and gives no row. When the patch no longer applies, the public module runs under its own
name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from scripts.ilapfuncs import does_column_exist_in_db
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'appleWeather')
