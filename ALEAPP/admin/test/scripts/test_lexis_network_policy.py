"""LEXIS_NetworkPolicy (public networkPolicy.py with the LEXIS patch): netpolicy.xml in ABX (the form the public Android 12 image holds, whitelist written after
policy-list) and plain XML, every record kind of the source (settings, network-policy, uid-policy, app-policy,
whitelist entries, subscription-plan), policy bits named with unknown bits kept, uids named from packages.xml,
unknown elements and attributes kept, bad files logged, a second copy read once. Synthetic values only."""
import datetime
import fnmatch
import pathlib
import shutil
import struct
import sys
import tempfile
import unittest
from unittest import mock
from xml.sax.saxutils import escape

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_NetworkPolicy as npol  # pylint: disable=wrong-import-position

FILE_TIME = 1_638_000_000
SUBSCRIBER = '00101' + '01234' + '56789'  # an invented 15-digit test subscriber id, built at run time
WARNING = str(2 * 10 ** 9)


def _s(text):
    raw = text.encode()
    return struct.pack('>H', len(raw)) + raw


def _interned(text):
    return b'\xff\xff' + _s(text)


def abx(*tops):
    out = bytearray(b'ABX\x00\x10')

    def emit(tag, attrs, children):
        out.extend(b'\x32' + _interned(tag))
        for key, value in attrs.items():
            if isinstance(value, bool):
                out.extend((b'\xcf' if value else b'\xdf') + _interned(key))
            elif isinstance(value, int):
                out.extend(b'\x6f' + _interned(key) + struct.pack('>i', value))
            else:
                out.extend(b'\x2f' + _interned(key) + _s(value))
        for child in children:
            emit(*child)
        out.extend(b'\x33' + _interned(tag))
    for top in tops:
        emit(*top)
    out.extend(b'\x11')
    return bytes(out)


def plain(tag, attrs, children):
    inner = ''.join(plain(*c) for c in children)
    text = ' '.join(f'{k}="{escape(str(v).lower() if isinstance(v, bool) else str(v), {chr(34): "&quot;"})}"'
                    for k, v in attrs.items())
    return f'<{tag} {text}>{inner}</{tag}>'


POLICY = [
    ('policy-list', {'version': 13, 'restrictBackground': True, 'futureAttr': 'z'}, [
        ('network-policy', {'networkTemplate': 1, 'subscriberId': SUBSCRIBER, 'subscriberIdMatchRule': 0,
                            'templateMetered': 1, 'cycleStart': '2021-01-05T00:00Z[UTC]', 'cyclePeriod': 'P1M',
                            'warningBytes': WARNING, 'limitBytes': '-1', 'lastWarningSnooze': '-1',
                            'lastLimitSnooze': '-1', 'metered': True, 'inferred': False, 'extraAttr': 'q'}, []),
        ('network-policy', {'networkTemplate': 42, 'networkId': '"HomeNet"', 'subscriberIdMatchRule': 7,
                            'warningBytes': '-1', 'cycleDay': -1, 'lastSnooze': '-2'}, []),
        ('subscription-plan', {'subId': 3, 'ownerPackage': 'com.example.carrier', 'title': 'Plan',
                               'cycleStart': '2021-01-01T00:00Z[UTC]', 'limitBytes': '5000'}, []),
        ('uid-policy', {'uid': 10123, 'policy': 4}, []),
        ('uid-policy', {'uid': 1_010_123, 'policy': 1}, []),
        ('app-policy', {'appId': 10124, 'policy': 9}, []),
        ('mystery', {'a': 'b'}, []),
    ]),
    ('whitelist', {}, [
        ('restrict-background', {'uid': 10123}, []),
        ('revoked-restrict-background', {'uid': 10999}, []),
    ]),
]

PACKAGES = ('packages', {}, [
    ('package', {'name': 'com.example.app', 'userId': 10123}, []),
    ('package', {'name': 'com.example.other', 'userId': 10124}, []),
    ('package', {'name': 'com.example.s1', 'sharedUserId': 10999}, []),
    ('shared-user', {'name': 'com.example.shared', 'userId': 10999}, []),
])


class Info:
    def __init__(self, seconds):
        self.modification_date = seconds


class Seeker:
    def __init__(self, infos):
        self.file_infos = infos


class Context:
    def __init__(self, root, key):
        patterns = npol.__artifacts_v2__[key]['paths']
        self.found = sorted(str(p) for p in root.rglob('*') if p.is_file() and any(
            fnmatch.fnmatchcase('root/' + p.relative_to(root).as_posix(), pat) for pat in patterns))
        self.infos = {p: Info(FILE_TIME) for p in self.found}

    def get_files_found(self):
        return self.found

    def get_seeker(self):
        return Seeker(self.infos)

    @staticmethod
    def get_relative_path(path):
        return path


def run(root, key):
    headers, rows, source = getattr(npol, key).__wrapped__(Context(root, key))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    for row in rows:
        assert len(row) == len(names)
    return [dict(zip(names, r)) for r in rows], source


class TestNetworkPolicy(unittest.TestCase):
    def setUp(self):
        self.root = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root, True)

    def write(self, data, base='', packages=True):
        folder = self.root / base / 'data/system'
        folder.mkdir(parents=True)
        (folder / 'netpolicy.xml').write_bytes(data)
        if packages:
            (folder / 'packages.xml').write_bytes(abx(PACKAGES))

    def check_all(self):
        settings = run(self.root, 'networkPolicySettings')[0]
        rows = [(r['Element'], r['Attribute'], r['Value (as stored)']) for r in settings]
        self.assertEqual(rows[:4], [('policy-list', 'version', '13'), ('policy-list', 'restrictBackground', 'true'),
                                    ('policy-list', 'futureAttr', 'z'), ('policy-list/subscription-plan[1]', 'subId', '3')])
        self.assertEqual(rows[8:10], [('whitelist/restrict-background', 'uid', '10123'),
                                      ('whitelist/revoked-restrict-background', 'uid', '10999')])
        self.assertEqual((len(rows), rows[-1]), (11, ('policy-list/mystery', 'a', 'b')))
        self.assertEqual(list(settings[0])[-1], 'File Time (modified, UTC)')
        self.assertEqual(settings[0]['File Time (modified, UTC)'],
                         datetime.datetime.fromtimestamp(FILE_TIME, datetime.timezone.utc))
        nets = run(self.root, 'networkPolicyNetworks')[0]
        self.assertEqual((nets[0]['Template Name'], nets[0]['Subscriber ID'], nets[0]['Subscriber ID Match Rule'],
                          nets[0]['Cycle Start (as stored)'], nets[0]['Warning Bytes'],
                          nets[0]['Metered'], nets[0]['Inferred'], nets[0]['Other Attributes (as stored)']),
                         ('MOBILE', SUBSCRIBER, '0 (EXACT)', '2021-01-05T00:00Z[UTC]', WARNING, 'true', 'false',
                          '{"extraAttr": "q"}'))
        self.assertEqual((nets[0]['Limit Bytes'], nets[0]['Last Warning Snooze'], nets[0]['Last Limit Snooze']),
                         ('-1 (LIMIT_DISABLED)', '-1 (SNOOZE_NEVER)', '-1 (SNOOZE_NEVER)'))
        self.assertEqual((nets[1]['Warning Bytes'], nets[1]['Cycle Day'], nets[1]['Last Snooze']),
                         ('-1 (WARNING_DISABLED)', '-1 (CYCLE_NONE)', '-2'))
        self.assertEqual((nets[1]['Network Template (as stored)'], nets[1]['Template Name'], nets[1]['Network ID'],
                          nets[1]['Subscriber ID Match Rule']), ('42', '', '"HomeNet"', '7'))
        self.assertEqual(list(nets[0])[-4:], ['File Time (modified, UTC)', 'Cycle Day', 'Cycle Timezone',
                                              'Last Snooze'])
        uids = run(self.root, 'networkPolicyUids')[0]
        self.assertEqual([(r['Element'], r['UID'], r['Android User'], r['Package'], r['Name Source'],
                           r['Policy Flags']) for r in uids],
                         [('uid-policy', '10123', '0', 'com.example.app', 'package',
                           'POLICY_ALLOW_METERED_BACKGROUND'),
                          ('uid-policy', '1010123', '10', 'com.example.app', 'package',
                           'POLICY_REJECT_METERED_BACKGROUND'),
                          ('app-policy', '10124', '', 'com.example.other', 'package',
                           'POLICY_REJECT_METERED_BACKGROUND, unknown(0x8)')])
        self.assertEqual(list(uids[0])[:7], ['UID', 'Android User', 'Package', 'Name Source', 'Policy (as stored)',
                                             'Policy Flags', 'Other Attributes (as stored)'])
        white = run(self.root, 'lexisNetworkPolicyWhitelist')[0]
        self.assertEqual([(r['Element (as stored)'], r['UID'], r['Package'], r['Name Source']) for r in white],
                         [('restrict-background', '10123', 'com.example.app', 'package'),
                          ('revoked-restrict-background', '10999', 'com.example.shared', 'shared-user')])
        plans = run(self.root, 'lexisNetworkPolicySubscriptionPlans')[0]
        self.assertEqual((plans[0]['Subscription ID'], plans[0]['Owner Package'], plans[0]['Limit Bytes (as stored)']),
                         ('3', 'com.example.carrier', '5000'))

    def test_abx(self):
        self.write(abx(*POLICY))
        self.check_all()

    def test_plain(self):
        self.write(("<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n"
                    + ''.join(plain(*t) for t in POLICY)).encode())
        self.check_all()

    def test_policy_flags(self):
        self.assertEqual(npol.base.policy_flags('0'), 'POLICY_NONE')
        self.assertEqual(npol.base.policy_flags('5'), 'POLICY_REJECT_METERED_BACKGROUND, POLICY_ALLOW_METERED_BACKGROUND')
        self.assertEqual(npol.base.policy_flags('x'), '')

    def test_no_packages(self):
        self.write(abx(*POLICY), packages=False)
        with mock.patch.object(npol.base, 'logfunc') as log:
            uids = run(self.root, 'networkPolicyUids')[0]
        self.assertEqual([r['Package'] for r in uids], ['', '', ''])
        self.assertIn('no readable packages.xml', log.call_args[0][0])

    def test_second_copy_not_doubled(self):
        self.write(abx(*POLICY))
        self.write(abx(*POLICY), 'other_root')
        self.assertEqual(len(run(self.root, 'networkPolicyUids')[0]), 3)

    def test_malformed(self):
        for data in (abx(*POLICY)[:70], b'<policy-list version="13"><uid-policy', b'ABX\x00\x10\x77'):
            shutil.rmtree(self.root / 'data', True)
            self.write(data)
            with mock.patch.object(npol.base, 'logfunc') as log:
                rows, source = run(self.root, 'networkPolicyUids')
            self.assertEqual((rows, source), ([], ''))
            self.assertIn('not read', log.call_args_list[0][0][0])


    def test_public_keys_only(self):
        self.assertTrue(getattr(npol.base, 'lexis_applied', False), 'patches/networkPolicy.diff no longer applies')
        self.assertEqual(sorted(npol.__artifacts_v2__), ['lexisNetworkPolicySubscriptionPlans',
                                                        'lexisNetworkPolicyWhitelist', 'networkPolicyNetworks',
                                                        'networkPolicySettings', 'networkPolicyUids'])


if __name__ == '__main__':
    unittest.main()
