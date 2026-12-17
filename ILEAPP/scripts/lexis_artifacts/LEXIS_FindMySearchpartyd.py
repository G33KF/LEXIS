"""LEXIS: Find My searchpartyd records; Find My Beacon Names and Find My Safe Locations (public since iLEAPP 3f3e735e)
also look searchpartyd's keys up in the keychain the Keychain artifacts read, and add Source File (and Reference Frame)
after the public columns.

The code is the public scripts/artifacts/findMySearchpartyd.py with lexis_artifacts/patches/findMySearchpartyd.diff
applied at run time (lexis_common.extend): upstream changes outside the LEXIS hunks reach it; when the patch no longer
applies, the public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from scripts.lexis_artifacts import LEXIS_Keychain
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'findMySearchpartyd')
