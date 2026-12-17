"""Every artifact a LEAPP core loads: key, category, display name and module (Task 100, F2).

Run from inside the core folder with its own Python: .venv\\Scripts\\python.exe ..\\tools\\leapp\\inventory.py out.tsv
"""
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path.cwd()))
from scripts.plugin_loader import PluginLoader  # pylint: disable=wrong-import-position


def main(out):
    rows = sorted(f"{p.name}\t{p.category}\t{(p.artifact_info or {}).get('name', '')}\t{p.module_name}"
                  for p in PluginLoader().plugins)
    pathlib.Path(out).write_text('\n'.join(rows) + '\n', encoding='utf-8')
    print(len(rows), 'INVENTORY END')


if __name__ == '__main__':
    main(sys.argv[1])
