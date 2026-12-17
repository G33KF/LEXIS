"""LEXIS: fileSystemEvents (FSEvents and its Items of Interest).

The code is the public scripts/artifacts/fileSystemEvents.py with lexis_artifacts/patches/fileSystemEvents.diff applied
at run time (lexis_common.extend): the connection that reads the shared FSEvents cache is closed when the artifact has
read it. On Python 3.14 it stayed open until a garbage collection, so on Windows the cache could not be deleted: an
artifact that rebuilt the cache failed (seen on a public iOS 17 full file system image, FSEvents - Communications &
Accounts), and at exit the cache, 2.9 GB on that image, was left in the temp folder. Upstream changes outside the LEXIS
hunks reach it; when the patch no longer applies, the public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from contextlib import closing
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'fileSystemEvents')
