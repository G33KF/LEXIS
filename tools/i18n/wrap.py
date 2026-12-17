"""Marks LEXIS's interface texts for translation (see docs/superpowers/specs/2026-10-29-interface-languages-design.md).

  python -I tools/i18n/wrap.py <file.xaml|file.cs>...   wraps the plain texts in place
  python -I tools/i18n/wrap.py --todo                      lists the marked texts without a translation (JSON)

XAML: Text/Content/Header/ToolTip/Title="Plain text" -> "{local:T 'Plain text'}".
C#: Text/Content/Header/ToolTip/Title = "Plain text" -> Core.Loc.T("Plain text"); interpolated strings ($"...")
and everything else are left for a person, who decides what is shown and what is data.
Glyphs, product names and texts without a letter are left as they are.
"""
import html, json, pathlib, re, sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
KEEP = {"LEXIS", "LEAPP READER", "ALEAPP", "iLEAPP", "OCR", "MCP", "SHA-256", "SQLite", "Tesseract", "whisper.cpp",
        "Ollama", "LM Studio", "Claude CLI", "LAVA", "JSON", "CSV", "HTML", "PDF", "OK", "…"}


def shown(text):
    t = html.unescape(text).strip()
    return re.search(r"[A-Za-z]", t) is not None and t not in KEEP and not re.fullmatch(r"(Ctrl|Alt|Shift)\+\S+", t)


def wrap_xaml(s):
    def rep(m):
        attr, value = m.group(1), m.group(2)
        if value.startswith("{") or not shown(value):
            return m.group(0)
        return f'{attr}="{{local:T \'{value.replace(chr(92), chr(92) * 2).replace(chr(39), chr(92) + chr(39))}\'}}"'
    return re.sub(r'\b(Text|Content|Header|ToolTip|Title)="([^"]*)"', rep, s)


def wrap_cs(s):
    def rep(m):
        prop, lit = m.group(1), m.group(2)
        if not shown(bytes(lit, "utf-8").decode("unicode_escape", errors="ignore")):
            return m.group(0)
        return f'{prop} = Core.Loc.T("{lit}")'
    return re.sub(r'\b(Text|Content|Header|ToolTip|Title)\s*=\s*"((?:[^"\\]|\\.)*)"', rep, s)


def todo():
    src = ROOT / "src"
    keys = set()
    for f in src.rglob("*.cs"):
        if "obj" in f.parts or "bin" in f.parts:
            continue
        t = f.read_text(encoding="utf-8-sig")
        keys |= {json.loads('"' + m + '"') for m in re.findall(r'Loc\.T\(\s*"((?:[^"\\]|\\.)*)"', t)}
        keys |= {a + "|" + json.loads('"' + b + '"') for a, b in re.findall(r'Loc\.Tc\(\s*"([^"]*)"\s*,\s*"((?:[^"\\]|\\.)*)"', t)}
        keys |= {"choice|" + json.loads('"' + m + '"') for m in re.findall(r'/\*choice\*/"((?:[^"\\]|\\.)*)"', t)}
    for f in src.rglob("*.xaml"):
        if "obj" in f.parts or "bin" in f.parts:
            continue
        for m in re.findall(r"\{local:T\s+'((?:[^'\\]|\\.)*)'\}", f.read_text(encoding="utf-8-sig")):
            keys.add(html.unescape(re.sub(r"^\{\}|\\(.)", r"\1", m)))
    lang = src / "AleappReader.Core" / "Resources" / "Lang"
    have = set(json.loads((lang / "ui.it.json").read_text(encoding="utf-8-sig")))
    sys.stdout.reconfigure(encoding="utf-8")
    json.dump(sorted(keys - have), sys.stdout, ensure_ascii=False, indent=1)


if __name__ == "__main__":
    if sys.argv[1:] == ["--todo"]:
        todo()
        sys.exit()
    for name in sys.argv[1:]:
        p = pathlib.Path(name)
        with open(p, encoding="utf-8-sig", newline="") as f:
            s = f.read()
        new = wrap_xaml(s) if p.suffix == ".xaml" else wrap_cs(s)
        if new != s:
            with open(p, "w", encoding="utf-8-sig", newline="") as f:
                f.write(new)
