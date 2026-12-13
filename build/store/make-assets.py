"""assets/icon/icon_1024.png から MSIX のロゴを作る（build/store/Assets）。アイコンを変えたら作り直す。"""
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent / "Assets"
src = Image.open(ROOT / "assets" / "icon" / "icon_1024.png").convert("RGBA")


def square(name: str, size: int, pad: float = 0.0) -> None:
    inner = round(size * (1 - 2 * pad))
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    icon = src.resize((inner, inner), Image.LANCZOS)
    canvas.paste(icon, ((size - inner) // 2, (size - inner) // 2), icon)
    canvas.save(OUT / name)


def wide(name: str, w: int, h: int) -> None:
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    inner = round(h * 0.8)
    icon = src.resize((inner, inner), Image.LANCZOS)
    canvas.paste(icon, ((w - inner) // 2, (h - inner) // 2), icon)
    canvas.save(OUT / name)


OUT.mkdir(exist_ok=True)
for scale in (100, 200):
    k = scale / 100
    square(f"Square44x44Logo.scale-{scale}.png", round(44 * k))
    square(f"Square150x150Logo.scale-{scale}.png", round(150 * k), 0.15)
    wide(f"Wide310x150Logo.scale-{scale}.png", round(310 * k), round(150 * k))
    square(f"StoreLogo.scale-{scale}.png", round(50 * k))
# タスクバーとスタートの一覧で使う大きさ（背景なし）
for t in (16, 24, 32, 48, 256):
    square(f"Square44x44Logo.targetsize-{t}_altform-unplated.png", t)
    square(f"Square44x44Logo.targetsize-{t}.png", t)
print("assets:", len(list(OUT.glob("*.png"))))
