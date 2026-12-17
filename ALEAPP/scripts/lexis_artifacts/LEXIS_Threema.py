"""LEXIS: Threema.

The public module with the LEXIS part (patches/Threema.diff): Threema - Messages adds Modified (modifiedAtUtc, which
is not always a copy of readAtUtc), Threema - Contacts adds ID State (contacts.state, as stored), and two artifacts read the same decrypted threema4.db for what the public module does not report: Threema -
Groups and Distribution Lists (m_group, group_member, distribution_list, distribution_list_member) and Threema -
Distribution List Messages (distribution_list_message, decoded with the public _decode)."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'Threema')
