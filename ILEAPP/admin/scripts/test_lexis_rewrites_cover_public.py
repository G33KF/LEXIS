"""The LEXIS WeChat module, rebuilt from scratch, replaces the public weChat module only while it reports everything
the public one reports: the live public module and LEXIS_WeChat run on the same store, and every value of every
public row must be in one LEXIS row. A LEAPP update that makes the public module report data LEXIS lacks fails here.
"""
import datetime
import html
import pathlib
import shutil
import sys
import unittest

HERE = pathlib.Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parents[1]), str(HERE)]
# pylint: disable=wrong-import-position
import test_lexis_wechat_recovery as tw
from scripts.artifacts import weChat


class Ctx:
    def __init__(self, files):
        self.files = files

    def get_files_found(self):
        return self.files

    @staticmethod
    def get_relative_path(path):
        return path


def norm(value):
    if value is None:
        return ''
    if isinstance(value, datetime.datetime):
        if value.tzinfo is None:
            value = value.replace(tzinfo=datetime.timezone.utc)
        return '' if value.timestamp() == 0 else value.astimezone(datetime.timezone.utc).strftime('%Y-%m-%d %H:%M:%S')
    text = html.unescape(str(value)).strip()
    return '' if text in ('None', 'null') else text


def rows(mod, key, files):
    func = getattr(mod, key)
    headers, data, _ = getattr(func, '__wrapped__', func)(Ctx(files))
    names = [h[0] if isinstance(h, tuple) else h for h in headers]
    return names, [[norm(v) for v in r] for r in data]


def found(value, row):
    return any(value == x or (len(value) > 3 and value.replace(' ', '') in x.replace(' ', '')) for x in row)


class TestWeChatCoversPublic(unittest.TestCase):
    def test_every_public_value_is_in_a_lexis_row(self):
        case = tw.WeChatRecovery('setUp')
        case.setUp()
        self.addCleanup(shutil.rmtree, case.folder, True)
        self.addCleanup(case.writer.close)
        files = sorted(str(p) for p in pathlib.Path(case.folder).rglob('*') if p.is_file())
        for key in ('weChatMessages', 'weChatContacts'):
            with self.subTest(key=key):
                names, public = rows(weChat, key, files)
                _, lexis = rows(tw.wechat, key, files)
                self.assertTrue(public, f'{key}: the public module reads nothing from the store, check it by hand')
                for row in public:
                    values = [(n, v) for n, v in zip(names, row) if v]
                    best = max(lexis, key=lambda l, vs=values: sum(found(v, l) for _, v in vs), default=[])
                    self.assertEqual([(n, v) for n, v in values if not found(v, best)], [], key)


if __name__ == '__main__':
    unittest.main()
