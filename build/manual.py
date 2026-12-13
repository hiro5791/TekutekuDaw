"""docs/manual/<言語>/README.md を、配布用の HTML（manual/<言語>/index.html と images/）に変える。
使い方: python build/manual.py <出力先のフォルダ>
"""
import shutil
import sys
from pathlib import Path

import markdown

ROOT = Path(__file__).resolve().parent.parent
CSS = """
body { font-family: "Yu Gothic UI", "Segoe UI", sans-serif; max-width: 860px; margin: 2em auto; padding: 0 1.2em; line-height: 1.75; color: #1f2933; }
h1 { font-size: 1.8em; border-bottom: 3px solid #3b82f6; padding-bottom: .2em; }
h2 { font-size: 1.35em; margin-top: 2em; border-left: 5px solid #3b82f6; padding-left: .5em; }
h3 { font-size: 1.1em; margin-top: 1.5em; }
img { max-width: 100%; border: 1px solid #d5dae0; border-radius: 4px; }
code { background: #f1f4f8; padding: 0 .3em; border-radius: 3px; font-family: Consolas, monospace; }
pre { background: #1f2933; color: #e4f7ec; padding: .8em 1em; border-radius: 6px; overflow-x: auto; }
pre code { background: none; color: inherit; }
table { border-collapse: collapse; margin: 1em 0; }
th, td { border: 1px solid #d5dae0; padding: .35em .7em; text-align: left; vertical-align: top; }
th { background: #f4f6f8; }
"""


def build(out: Path) -> None:
    for src in sorted((ROOT / "docs" / "manual").iterdir()):
        md = src / "README.md"
        if not md.exists():
            continue
        text = md.read_text(encoding="utf-8")
        body = markdown.markdown(text, extensions=["tables", "fenced_code"])
        title = text.splitlines()[0].lstrip("# ").strip()
        lang = src.name
        rtl = ' dir="rtl"' if lang in ("ar", "fa") else ""
        dest = out / lang
        dest.mkdir(parents=True, exist_ok=True)
        html = f'<!DOCTYPE html>\n<html lang="{lang}"{rtl}>\n<head>\n<meta charset="utf-8">\n<title>{title}</title>\n<style>{CSS}</style>\n</head>\n<body>\n{body}\n</body>\n</html>\n'
        (dest / "index.html").write_text(html, encoding="utf-8", newline="\n")
        if (src / "images").exists():
            shutil.copytree(src / "images", dest / "images", dirs_exist_ok=True)
        print("manual:", dest / "index.html")


if __name__ == "__main__":
    build(Path(sys.argv[1]))
