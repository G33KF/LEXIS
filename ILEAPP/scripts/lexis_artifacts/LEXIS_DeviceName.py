"""LEXIS: the public Device Name and Lockdown Data Ark rows, plus the bookkeeping keys, a Time and a Source File.

The code is the public scripts/artifacts/deviceName.py with lexis_artifacts/patches/deviceName.diff applied at run
time (lexis_common.extend): upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the
public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import json
from datetime import datetime, timezone
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'deviceName')
