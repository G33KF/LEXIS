"""WhatsApp Business registration prefs and Chrome Accounts of other Chromium browsers."""
import json
import pathlib
import sys
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_chromeAccounts  # pylint: disable=wrong-import-position
from scripts.lexis_artifacts import LEXIS_WhatsApp  # pylint: disable=wrong-import-position


def context(root, paths):
    return SimpleNamespace(get_files_found=lambda: paths,
                           get_relative_path=lambda p: pathlib.Path(p).relative_to(root).as_posix())


def write(root, relative, content):
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode('utf-8'))
    return str(path)


class LexisArtifactsTest(unittest.TestCase):
    def test_whatsapp_business_registration_prefs(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            prefs = 'data/data/com.whatsapp.w4b/shared_prefs/'
            reg = 'com.whatsapp.registration.RegisterPhone.'
            paths = [
                write(root, prefs + 'register_phone_prefs.xml',
                      f'<map><string name="{reg}country_code">39</string>'
                      f'<string name="{reg}phone_number">3330000000</string>'
                      f'<int name="{reg}verification_state" value="2" /></map>'),
                write(root, prefs + 'startup_prefs.xml', '<map><string name="version">2.25.1.1</string></map>'),
            ]
            # LEXIS keeps the Registration Screen columns the public WhatsApp Business User Profile leaves out
            profile = getattr(LEXIS_WhatsApp, 'get_whatsapp_business_user_profile')
            headers, rows, _ = profile.__wrapped__(context(root, paths))
            self.assertEqual(len(rows), 1)
            row = dict(zip(headers, rows[0]))
            self.assertEqual(row['Version'], '2.25.1.1')
            self.assertEqual((headers[-1], row['Package']), ('Package', 'com.whatsapp.w4b'))   # LEXIS, after the public
            self.assertEqual((row['Registration Screen Country Code'], row['Registration Screen Phone Number'],
                              row['Registration Screen Verification State (as stored)']), ('39', '3330000000', '2'))
            self.assertEqual(row['Mobile Number'], '')

    def test_chrome_accounts_of_samsung_internet_opera_and_webview(self):
        """The extended public chromeAccounts: Samsung Internet, Opera (no profile folder) and WebView Preferences are
        read as Chrome's; a file with no account gives no row."""
        self.assertTrue(LEXIS_chromeAccounts.base.lexis_applied)
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)

            def prefs(email, gaia):
                return json.dumps({'account_info': [{'email': email, 'gaia': gaia, 'account_id': gaia,
                                                     'full_name': 'A B'}, 'junk'],
                                   'google': {'services': {'last_signed_in_username': email}}})
            paths = [write(root, 'data/data/com.android.chrome/app_chrome/Default/Preferences', prefs('a@example.com', '1')),
                     write(root, 'data/data/com.sec.android.app.sbrowser/app_sbrowser/Default/Preferences',
                           prefs('b@example.com', '2')),
                     write(root, 'data/data/com.opera.browser/app_opera/Preferences', prefs('c@example.com', '3')),
                     write(root, 'data/data/com.example.app/app_webview/Default/Preferences', '{"no_accounts": 1}')]
            headers, rows, source = LEXIS_chromeAccounts.chromeAccounts.__wrapped__(context(root, paths))
            names = [h[0] if isinstance(h, tuple) else h for h in headers]
            got = sorted((r['Browser'], r['Profile'], r['Email'], r['GAIA ID'], r['Last Signed-In Username'])
                         for r in (dict(zip(names, row)) for row in rows))
            self.assertEqual(got, [('com.android.chrome', 'Default', 'a@example.com', '1', 'a@example.com'),
                                   ('com.opera.browser', '', 'c@example.com', '3', 'c@example.com'),
                                   ('com.sec.android.app.sbrowser', 'Default', 'b@example.com', '2', 'b@example.com')])
            self.assertEqual(sorted(source.split('\n')), sorted(paths[:3]))


class TestReportedModule(unittest.TestCase):
    def test_report_names_the_lexis_module(self):
        """artifact_processor reports func.__module__: an artifact run from a private copy names the LEXIS module."""
        from scripts import plugin_loader  # pylint: disable=import-outside-toplevel
        with patch('builtins.print'):
            plugins = plugin_loader.PluginLoader().plugins
        lexis = [p for p in plugins if p.module_name.startswith('LEXIS_')]
        self.assertGreater(len(lexis), 100)
        for spec in lexis:
            func = getattr(spec.method, '__wrapped__', spec.method)
            self.assertEqual(func.__module__.split('.')[-1], spec.module_name, spec.name)


if __name__ == '__main__':
    unittest.main()
