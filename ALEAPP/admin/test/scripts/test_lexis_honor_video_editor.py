"""LEXIS_HonorVideoEditor finds Video Editor projects by content and resolves only /storage/emulated/N/ paths."""
import fnmatch
import json
import pathlib
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[3]))
from scripts.lexis_artifacts import LEXIS_HonorVideoEditor as lexis  # pylint: disable=wrong-import-position

PROJECT = {'createTime': 1700000000000, 'updateTime': 1700000060000, 'exportUri': '/storage/emulated/0/Movies/out.mp4',
           'dataModel': {'coverFilePath': '/data/user/0/com.hihonor.videoeditor/cover.jpg',
                         'editMaterials': {'videos': [
                             {'id': 'v1', 'path': '/storage/emulated/0/DCIM/Camera/a.mp4', 'lastModifiedTime': 1690000000000},
                             {'id': 'v2', 'path': 'content://media/external/video/media/7', 'reverse_path': 'r.mp4'}]}}}


class Seeker:
    def __init__(self, files):
        self.files = files

    def search(self, pattern):
        return [f for f in self.files if fnmatch.fnmatch(f, pattern)]


class Context:
    def __init__(self, files, staged=()):
        self.files = files
        self.seeker = Seeker([str(s) for s in staged])

    def get_files_found(self):
        return self.files

    def get_seeker(self):
        return self.seeker

    @staticmethod
    def get_relative_path(path):
        return path


def tree(projects):
    root = pathlib.Path(tempfile.mkdtemp())
    folder = root / 'data/data/com.hihonor.videoeditor/files/projects'
    folder.mkdir(parents=True)
    files = []
    for i, content in enumerate(projects):
        (folder / f'p{i}.json').write_text(json.dumps(content), encoding='utf-8')
        files.append(str(folder / f'p{i}.json'))
    media = root / 'data/media/0/Movies'
    media.mkdir(parents=True)
    (media / 'out.mp4').write_bytes(b'\x00\x00\x00\x18ftypmp42')
    return root, files, [media / 'out.mp4']


def run(context):
    with patch.object(lexis, 'check_in_media', side_effect=lambda p, n: 'ref:' + n) as media:
        return lexis.honorVideoEditorProjects.__wrapped__(context), media


class TestHonorVideoEditor(unittest.TestCase):
    def test_two_videos_give_two_rows_in_utc_with_the_staged_export_as_media(self):
        _, files, staged = tree([PROJECT])
        (headers, rows, source), media = run(Context(files, staged))
        self.assertEqual(len(rows), 2)
        self.assertEqual(str(rows[0][0]), '2023-11-14 22:13:20+00:00')
        self.assertEqual(rows[0][3], 'ref:out.mp4')
        self.assertEqual(rows[0][5:8], ('v1', '/storage/emulated/0/DCIM/Camera/a.mp4', ''))
        self.assertEqual(rows[0][9], '')  # the source video is not in the extraction
        self.assertEqual(len(headers), len(rows[0]))
        self.assertEqual(source, files[0])
        media.assert_any_call(str(staged[0]), 'out.mp4')

    def test_a_content_uri_stays_as_recorded_without_media(self):
        _, files, staged = tree([PROJECT])
        (_, rows, _), _ = run(Context(files, staged))
        self.assertEqual((rows[1][6], rows[1][7], rows[1][9]), ('content://media/external/video/media/7', 'r.mp4', ''))

    def test_a_json_without_data_model_is_not_a_project(self):
        _, files, staged = tree([{'createTime': 1, 'exportUri': 'x'}, ['not', 'a', 'dict']])
        (_, rows, source), _ = run(Context(files, staged))
        self.assertEqual((rows, source), ([], ''))

    def test_a_project_without_videos_gives_one_row(self):
        _, files, staged = tree([{'createTime': 1700000000000, 'dataModel': {}}])
        (_, rows, _), _ = run(Context(files, staged))
        self.assertEqual([r[5:10] for r in rows], [('', '', '', '', '')])


if __name__ == '__main__':
    unittest.main()
