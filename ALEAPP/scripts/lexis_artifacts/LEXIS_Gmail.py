"""LEXIS: gmailEmails.

The code is the public scripts/artifacts/gmailEmails.py with lexis_artifacts/patches/gmailEmails.diff applied at run
time (lexis_common.extend). Upstream now reads Field 2 and Field 4 Addresses, Thread Sender, Thread Sender Name, Labels
and Android User (our PR #2301), and Message ID and In Reply To ID; Gmail - App Emails keeps those public columns and
values and adds Folder and Read from Labels, To (every field 1 entry), Field 3 Addresses and Source File. Gmail - Label
Details, Gmail - Download Requests and Gmail - Attachments are the public ones. When the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'gmailEmails')
