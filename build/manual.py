"""docs/manual/<言語>/README.md を、配布用の HTML（manual/<言語>/index.html と images/）に変える。
使い方: python build/manual.py <出力先のフォルダ> [--site]
--site を付けると GitHub Pages 用に、docs/privacy/<言語>.md の privacy-policy.html と、言語を選ぶ index.html も作る。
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


def page(md_text: str, lang: str, nav: str = "") -> str:
    body = markdown.markdown(md_text, extensions=["tables", "fenced_code"])
    title = md_text.splitlines()[0].lstrip("# ").strip()
    rtl = ' dir="rtl"' if lang in ("ar", "fa") else ""
    return (f'<!DOCTYPE html>\n<html lang="{lang}"{rtl}>\n<head>\n<meta charset="utf-8">\n'
            f'<meta name="viewport" content="width=device-width, initial-scale=1">\n<title>{title}</title>\n'
            f'<style>{CSS}</style>\n</head>\n<body>\n{nav}{body}\n</body>\n</html>\n')


def build(out: Path, site: bool = False) -> None:
    langs = []
    for src in sorted((ROOT / "docs" / "manual").iterdir()):
        md = src / "README.md"
        if not md.exists():
            continue
        lang = src.name
        langs.append(lang)
        dest = out / lang
        dest.mkdir(parents=True, exist_ok=True)
        nav = ""
        if site:
            label = {"ja": "プライバシーポリシー", "en": "Privacy policy"}.get(lang, "Privacy policy")
            nav = f'<p><a href="../en/">English</a> | <a href="../ja/">日本語</a> | <a href="privacy-policy.html">{label}</a> | <a href="https://github.com/hiro5791/TekutekuDaw">GitHub</a></p>\n'
            privacy = ROOT / "docs" / "privacy" / f"{lang}.md"
            if privacy.exists():
                (dest / "privacy-policy.html").write_text(page(privacy.read_text(encoding="utf-8"), lang, nav.replace('privacy-policy.html', 'index.html').replace(label, {"ja": "マニュアル", "en": "Manual"}.get(lang, "Manual"))), encoding="utf-8", newline="\n")
        (dest / "index.html").write_text(page(md.read_text(encoding="utf-8"), lang, nav), encoding="utf-8", newline="\n")
        if (src / "images").exists():
            shutil.copytree(src / "images", dest / "images", dirs_exist_ok=True)
        print("manual:", dest / "index.html")
    if site:
        links = "".join(f'<li><a href="{l}/">{ {"ja": "日本語", "en": "English"}.get(l, l) }</a></li>' for l in langs)
        (out / "index.html").write_text(
            f'<!DOCTYPE html>\n<html lang="en">\n<head>\n<meta charset="utf-8">\n<meta name="viewport" content="width=device-width, initial-scale=1">\n'
            f'<title>Tekuteku DAW</title>\n<style>{CSS}</style>\n</head>\n<body>\n<h1>Tekuteku DAW</h1>\n'
            f'<p>A music app for Windows that you and Claude edit together. / Claude と一緒に曲を作れる Windows の作曲アプリ。</p>\n'
            f'<ul>{links}</ul>\n<p><a href="https://github.com/hiro5791/TekutekuDaw/releases/latest">Download / ダウンロード</a> | '
            f'<a href="https://apps.microsoft.com/detail/9MTWLL1QJK17">Microsoft Store</a> | <a href="https://github.com/hiro5791/TekutekuDaw">GitHub</a></p>\n</body>\n</html>\n',
            encoding="utf-8", newline="\n")


if __name__ == "__main__":
    build(Path(sys.argv[1]), "--site" in sys.argv[2:])
