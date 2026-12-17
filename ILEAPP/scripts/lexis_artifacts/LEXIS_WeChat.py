"""LEXIS: weChat.

The code is the public scripts/artifacts/weChat.py with lexis_artifacts/patches/weChat.diff applied at run time
(lexis_common.extend). WeChat - Messages keeps the public columns and adds Source File, the conversation view and the
carved deleted rows with their Edit History; WeChat - Media Files names a file of such a row Deleted and adds Source
File; WeChat - Moments adds Source File; every one of them keeps the LEXIS notes of the devices it was verified on;
WeChat - Contacts runs as upstream ships it; WeChat - Recovered Messages is a LEXIS addition. Upstream changes outside
the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import functools
from scripts.lexis_artifacts import sqlite_carver
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'weChat')
