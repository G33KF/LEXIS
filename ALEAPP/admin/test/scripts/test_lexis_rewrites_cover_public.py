"""The LEXIS modules rebuilt from scratch replace the public module only while they report everything it reports.

Each case runs the live public module (scripts/artifacts) and the LEXIS module on the same store and requires every
value of every public row in one LEXIS row. A LEAPP update that makes the public module report data the LEXIS module
lacks fails here. Two public values are not data and are named below with the reason the LEXIS module omits them.
"""
import datetime
import fnmatch
import html
import json
import pathlib
import shutil
import sqlite3
import sys
import tempfile
import unittest

HERE = pathlib.Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parents[2]), str(HERE)]
# pylint: disable=wrong-import-position
import test_lexis_alltrails as tat
import test_lexis_oplus_documents as tod
import test_lexis_private_sms_box as tps
import test_lexis_recovery_apps as tra
import test_lexis_skout as tsk
import test_lexis_textnow as ttn
import test_lexis_venmo as tvm
import test_lexis_wellbeing_apps as twb
import test_secretcalculator_photovault as tsc
from scripts.artifacts import (allTrails, chatgpt2, oplusDocumentsReader, privateSmsBox, recoveryApps,
                               secretCalculatorPhotoVault, skout, textnow, venmo, wellbeing)
from scripts.lexis_artifacts import (LEXIS_AllTrails, LEXIS_ChatGPT2, LEXIS_OplusDocumentsReader, LEXIS_PrivateSmsBox,
                                     LEXIS_RecoveryApps, LEXIS_SecretCalculatorPhotoVault, LEXIS_Skout, LEXIS_TextNow,
                                     LEXIS_Venmo, LEXIS_Wellbeing)

# Public columns whose values are inferences, not stored data; the LEXIS notes say why they are not kept.
INFERENCES = {
    ('get_skout_messages', 'User'): '"(local user)" for a sender with no users row',
    ('get_textnow_call_logs', 'End Time (computed from message_text)'): 'start plus message_text, an unproven reading',
}


class Ctx:
    """The files the module's own paths select below root."""
    def __init__(self, root, mod, key):
        self.root = pathlib.Path(root)
        globs = mod.__artifacts_v2__[key]['paths']
        globs = (globs,) if isinstance(globs, str) else globs
        self.found = sorted(str(p) for p in self.root.rglob('*')
                            if p.is_file() and any(fnmatch.fnmatch(p.as_posix(), g) for g in globs))

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return self

    def search(self, pattern):
        return [str(p) for p in self.root.rglob('*') if p.is_file() and fnmatch.fnmatch(p.as_posix(), pattern)]

    @staticmethod
    def get_relative_path(path):
        return path


def norm(value):
    if value is None:
        return ''
    if isinstance(value, str) and len(value) >= 19 and value[4] == '-' and value[10] in 'T ':
        try:
            value = datetime.datetime.fromisoformat(value.replace('Z', '+00:00').split('[')[0])
        except ValueError:
            pass
    if isinstance(value, datetime.datetime):
        if value.tzinfo is None:
            value = value.replace(tzinfo=datetime.timezone.utc)
        return '' if value.timestamp() == 0 else value.astimezone(datetime.timezone.utc).strftime('%Y-%m-%d %H:%M:%S')
    if isinstance(value, float) and value.is_integer():
        value = int(value)
    text = html.unescape(str(value)).strip()
    return '' if text in ('None', 'null') else text


def rows(mod, key, root):
    func = getattr(mod, key)
    headers, data, _ = getattr(func, '__wrapped__', func)(Ctx(root, mod, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    if isinstance(data, tuple):  # (rows, rows for the HTML report): the first is what TSV and LAVA get
        data = data[0]
    return names, [[norm(v) for v in r] for r in data]


def found(value, row):  # equal, or contained with spaces ignored (list separators differ)
    return any(value == x or (len(value) > 3 and value.replace(' ', '') in x.replace(' ', '')) for x in row)


def chatgpt_store(folder):
    folder.mkdir(parents=True)
    db = sqlite3.connect(folder / 'conversations.db')
    db.execute('CREATE TABLE DBConversation (id TEXT PRIMARY KEY, conversation TEXT)')
    db.execute('CREATE TABLE DBMessageChunk (messageId TEXT, chunkIndex INTEGER, chunk BLOB)')
    db.execute('INSERT INTO DBConversation VALUES (?, ?)', ('c1', json.dumps({'title': 'Trip plan'})))
    # the layout the public module reads: times and conversation on the message, the text in content.content
    messages = {'m1': {'created_date': '2030-01-01T10:00:00.000Z', 'modification_date': '2030-01-01T10:00:05Z',
                       'content': {'content': 'hello model', 'references': 'ref-a'}, 'conversation_id': 'c1',
                       'author': {'role': 'assistant'}},
                'm2': {'created_date': '2030-01-01T10:01:00Z', 'content': {'content': 'plain string reply'},
                       'conversation_id': 'c1', 'role': 'user'}}
    for mid, message in messages.items():
        text = json.dumps(message).encode()
        db.executemany('INSERT INTO DBMessageChunk VALUES (?, ?, ?)', [(mid, 0, text[:20]), (mid, 1, text[20:])])
    db.commit()
    db.close()


def oplus_store(root):
    folder = root / 'data/data/andes.oplus.documentsreader/databases'
    folder.mkdir(parents=True)
    for name, script in tod.SCRIPTS.items():
        db = sqlite3.connect(folder / name)
        db.executescript(script)
        db.commit()
        db.close()


RUNS = [  # (public module, LEXIS module, key, store builder below root)
    (skout, LEXIS_Skout, 'get_skout_messages', lambda r: tsk.store(r / 'data/data/com.skout.android/databases', tsk.ROWS)),
    (skout, LEXIS_Skout, 'get_skout_users', lambda r: tsk.store(r / 'data/data/com.skout.android/databases', tsk.ROWS)),
    *[(textnow, LEXIS_TextNow, k, lambda r: ttn.store(r / 'data/data/com.enflick.android.TextNow/databases', ttn.MESSAGES))
      for k in ('get_textnow_call_logs', 'get_textnow_messages', 'get_textnow_contacts')],
    # upstream's own (pixel7a) columns: the public module reads only that schema
    *[(allTrails, LEXIS_AllTrails, k, lambda r: tat.store(r / 'data/data/com.alltrails.alltrails/databases', old=True))
      for k in ('alltrails_trackpoints', 'alltrails_recorded_activities', 'alltrails_photos', 'alltrails_user')],
    (chatgpt2, LEXIS_ChatGPT2, 'get_chatpgt2', lambda r: chatgpt_store(r / 'data/data/com.openai.chatgpt/databases')),
    # extensions of public modules that upstream took from our proposals (patches/<module>.diff)
    *[(oplusDocumentsReader, LEXIS_OplusDocumentsReader, k, oplus_store)
      for k in ('oplus_docs_recent', 'oplus_docs_operations', 'oplus_docs_reading_positions')],
    *[(privateSmsBox, LEXIS_PrivateSmsBox, k,
       lambda r: tps.store(r / f'data/data/{tps.PKG}/databases', [(1, 'hello there'), (2, 'second')]))
      for k in ('privatesmsbox_messages', 'privatesmsbox_calls', 'privatesmsbox_contacts')],
    (recoveryApps, LEXIS_RecoveryApps, 'get_recoveryAppsMessages', tra.build),
    (secretCalculatorPhotoVault, LEXIS_SecretCalculatorPhotoVault, 'secretcalcphotovault',
     lambda r: tsc.write_media(r, 'guid-1', tsc.JPEG)),
    *[(venmo, LEXIS_Venmo, k,
       lambda r: tvm.build(r / 'data/data' / tvm.PKG, [tvm.story(1, 'lunch', [tvm.user('carol-c', '33')])],
                           [('c1', 'st1', 'thanks')]))
      for k in ('venmo_payments', 'venmo_comments', 'venmo_people', 'venmo_mparticle_attributes')],
    (wellbeing, LEXIS_Wellbeing, 'get_wellbeing_apps',
     lambda r: twb.db(r / 'data/user/0/com.google.android.apps.wellbeing/databases/app_config', twb.APPS,
                      twb.SUSPENSIONS, f"INSERT INTO apps VALUES (1, 'com.example.chat', 0, 1, 1800000, {twb.T0})",
                      "INSERT INTO suspensions VALUES (1, 1, 2)")),
]


class TestRewritesCoverPublic(unittest.TestCase):
    def test_every_public_value_is_in_a_lexis_row(self):
        for pub, lex, key, build in RUNS:
            with self.subTest(key=key):
                root = pathlib.Path(tempfile.mkdtemp())
                self.addCleanup(shutil.rmtree, root, True)
                build(root)
                names, public = rows(pub, key, root)
                _, lexis = rows(lex, key, root)
                self.assertTrue(public, f'{key}: the public module reads nothing from the store, check it by hand')
                for row in public:
                    values = [(n, v) for n, v in zip(names, row) if v and (key, n) not in INFERENCES]
                    best = max(lexis, key=lambda l, vs=values: sum(found(v, l) for _, v in vs), default=[])
                    self.assertEqual([(n, v) for n, v in values if not found(v, best)], [], key)

    def test_chatgpt_messages_of_the_earlier_layout_are_still_read(self):
        """Earlier app versions kept times and conversation one level down, under 'content'."""
        root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, root, True)
        folder = root / 'data/data/com.openai.chatgpt/databases'
        folder.mkdir(parents=True)
        db = sqlite3.connect(folder / 'conversations.db')
        db.execute('CREATE TABLE DBConversation (id TEXT PRIMARY KEY, conversation TEXT)')
        db.execute('CREATE TABLE DBMessageChunk (messageId TEXT, chunkIndex INTEGER, chunk BLOB)')
        db.execute('INSERT INTO DBConversation VALUES (?, ?)', ('c1', json.dumps({'title': 'Trip plan'})))
        old = {'content': {'created_date': '2030-01-01T10:00:00Z', 'content': {'content': 'old text'},
                           'conversation_id': 'c1'}}
        db.execute('INSERT INTO DBMessageChunk VALUES (?, ?, ?)', ('m1', 0, json.dumps(old).encode()))
        db.commit()
        db.close()
        names, lexis = rows(LEXIS_ChatGPT2, 'get_chatpgt2', root)
        row = dict(zip(names, lexis[0]))
        self.assertEqual((row['Creation Time'], row['Conversation Title'], row['Content'], row['Conversation ID']),
                         ('2030-01-01 10:00:00', 'Trip plan', 'old text', 'c1'))


if __name__ == '__main__':
    unittest.main()
