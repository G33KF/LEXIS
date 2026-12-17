"""LEXIS base of scripts/artifacts/sms.py. Not a plugin (lexis_artifacts/base is not scanned): LEXIS_Carved loads it in
place of the original (lexis_common.load_base). Every artifact is the standard one except SMS & iMessage - Messages,
which gains Chat Type after Chat Participants."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, load
from scripts.lexis_artifacts.lexis_ios import query

_std = load(HERE.parent / 'artifacts' / 'sms.py', 'lexis_sms_standard')
globals().update({k: v for k, v in vars(_std).items() if not k.startswith('__')})
__artifacts_v2__ = _std.__artifacts_v2__

NOTE = (' LEXIS: Chat Type is the style of the message\'s chat in the chat table, 43 Group and 45 Private (the values '
        'published iMessage research gives); for another or no style, Group when Chat Participants names more than one '
        'handle (the distinct handle ids chat_handle_join links to the chat, joined with commas), Private when it names '
        'one, blank when the message has no chat or the chat no handle. On the tested image the one chat named one '
        'handle, so Group is code-present only (tier 3).')
_STYLES = {43: 'Group', 45: 'Private'}


def chat_type(participants, style=None):
    """The chat style when it is 43 or 45, else Group for more than one handle, Private for one, '' for none."""
    if style in _STYLES:
        return _STYLES[style]
    n = len([h for h in str(participants or '').split(',') if h.strip()])
    return 'Group' if n > 1 else 'Private' if n == 1 else ''


@artifact_processor
def sms(context):
    """The standard rows with Chat Type after Chat Participants."""
    headers, rows, source = _std.sms.__wrapped__(context)
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    at, chat = names.index('Chat Participants') + 1, names.index('Chat ID')
    styles = dict(query(source, 'chat', 'SELECT ROWID, style FROM chat')) if source else {}
    return ((*headers[:at], 'Chat Type', *headers[at:]),
            [(*row[:at], chat_type(row[at - 1], styles.get(row[chat])), *row[at:]) for row in rows], source)


__artifacts_v2__['sms']['notes'] = __artifacts_v2__['sms'].get('notes', '') + NOTE
