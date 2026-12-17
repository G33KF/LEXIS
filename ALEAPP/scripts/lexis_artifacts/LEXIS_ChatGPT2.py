"""LEXIS: chatgpt2.

The public scripts/artifacts/chatgpt2.py with lexis_artifacts/patches/chatgpt2.diff applied at run time
(lexis_common.extend): messages from DBMessage.messageNode where no chunk holds them, messages that do not parse kept
as rows, the earlier layout (times and conversation under content), any ISO 8601 time with an offset, a row for each
conversation with no stored message, and the files a message's attachments name (Attachments, Attachment Names,
after the public columns). When the patch no longer applies, the public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
from scripts.artifacts.storagePathViews import canonical_path
from scripts.ilapfuncs import check_in_media
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'chatgpt2')
