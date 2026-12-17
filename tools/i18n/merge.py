"""Adds translations to LEXIS's dictionaries: python -I tools/i18n/merge.py <code> <new.json>...

Each new.json maps English texts to the language <code>; entries already there are replaced, and a text mapped to
null is removed (a reworded text leaves its old entry unused, which the tests refuse). The dictionary is written
sorted, so a diff shows only what changed, and keeps its byte order mark and its LF line ends.
"""
import json, pathlib, sys

LANG = pathlib.Path(__file__).resolve().parents[2] / "src" / "AleappReader.Core" / "Resources" / "Lang"
BOM = b"\xef\xbb\xbf"

code, files = sys.argv[1], sys.argv[2:]
path = LANG / f"ui.{code}.json"
raw = path.read_bytes()
d = json.loads(raw.decode("utf-8-sig"))
for f in files:
    d.update(json.loads(pathlib.Path(f).read_text(encoding="utf-8-sig")))
d = {k: v for k, v in sorted(d.items()) if v is not None}
text = json.dumps(d, ensure_ascii=False, indent=1) + "\n"
path.write_bytes((BOM if raw.startswith(BOM) else b"") + text.encode("utf-8"))
print(path.name, len(d))
