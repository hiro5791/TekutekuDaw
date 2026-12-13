"""てくてく作曲のアイコンを作る。

紺の角丸の四角に、ピアノロールのうすい方眼。音符が階段のように右上へ「てくてく」のぼっていく。
音は青（あなた）とオレンジ（Claude）が交互で、アプリの中の色分けと同じ。
1024px で描いてから縮め、16〜256px を入れた .ico と、確認用の PNG を書き出す。

  python assets/icon/make_icon.py
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
S = 1024
SS = 4                      # なめらかにするため4倍で描いて縮める
W = S * SS

NAVY_TOP = (30, 41, 66)
NAVY_BOTTOM = (15, 23, 42)
GRID = (255, 255, 255, 18)
BAR = (255, 255, 255, 34)
BLUE = (59, 130, 246)
BLUE_HI = (147, 197, 253)
ORANGE = (249, 115, 22)
ORANGE_HI = (253, 186, 116)
PLAYHEAD = (52, 211, 153)


def sc(v):
    return int(round(v * SS))


def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    ImageDraw.Draw(m).rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m


def draw(simple=False):
    pad = 40                     # 角丸の四角のまわりの余白（Windows のアイコンらしく少し空ける）
    box = S - pad * 2
    img = Image.new("RGBA", (W, W), (0, 0, 0, 0))

    # 背景：上から下へ少し暗くなる紺
    bg = Image.new("RGBA", (sc(box), sc(box)))
    d = ImageDraw.Draw(bg)
    for y in range(sc(box)):
        t = y / sc(box)
        c = tuple(int(NAVY_TOP[i] + (NAVY_BOTTOM[i] - NAVY_TOP[i]) * t) for i in range(3))
        d.line([(0, y), (sc(box), y)], fill=c + (255,))

    # ピアノロールの方眼（横は音の高さ、縦は拍。4拍ごとに少し濃く）
    grid = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    g = ImageDraw.Draw(grid)
    cols, rows = 16, 12
    cw, rh = box / cols, box / rows
    for i in range(1, cols if not simple else 1):
        x = sc(i * cw)
        g.line([(x, 0), (x, sc(box))], fill=BAR if i % 4 == 0 else GRID, width=sc(3 if i % 4 == 0 else 2))
    for j in range(1, rows if not simple else 1):
        y = sc(j * rh)
        g.line([(0, y), (sc(box), y)], fill=GRID, width=sc(2))
    bg = Image.alpha_composite(bg, grid)

    # 音符の階段：左下から右上へ4段。青とオレンジが交互（小さいアイコンでも段が読めるよう太く）
    notes = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    gloss = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    gl = ImageDraw.Draw(gloss)
    shadow = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    n = ImageDraw.Draw(notes)
    sh = ImageDraw.Draw(shadow)
    steps = 4
    if simple:
        x0, y0 = 0.9 * cw, box - 3.0 * rh
        note_w, note_h = 4.2 * cw, 1.9 * rh
        dx, dy = 3.3 * cw, 2.45 * rh
    else:
        x0, y0 = 1.3 * cw, box - 2.9 * rh
        note_w, note_h = 3.6 * cw, 1.5 * rh
        dx, dy = 3.3 * cw, 2.35 * rh
    r = sc(note_h * 0.32)
    for k in range(steps):
        x, y = x0 + k * dx, y0 - k * dy
        base, hi = (BLUE, BLUE_HI) if k % 2 == 0 else (ORANGE, ORANGE_HI)
        rect = [sc(x), sc(y), sc(x + note_w), sc(y + note_h)]
        off = sc(10)
        sh.rounded_rectangle([rect[0] + off, rect[1] + off, rect[2] + off, rect[3] + off], radius=r, fill=(0, 0, 0, 110))
        n.rounded_rectangle(rect, radius=r, fill=base + (255,))
        # 上の縁に明るい線を入れて、少し立体に見せる
        if not simple:
            gl.rounded_rectangle([rect[0] + sc(14), rect[1] + sc(10), rect[2] - sc(14), rect[1] + sc(26)],
                                 radius=sc(8), fill=hi + (150,))
    shadow = shadow.filter(ImageFilter.GaussianBlur(sc(9)))
    bg = Image.alpha_composite(bg, shadow)
    bg = Image.alpha_composite(bg, notes)
    bg = Image.alpha_composite(bg, gloss)

    # 再生位置の線（緑）を、2段目と3段目のあいだに縦に
    ph = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    p = ImageDraw.Draw(ph)
    px = sc(x0 + 2 * dx - 0.5 * cw)
    p.line([(px, sc(rh * 0.6)), (px, sc(box - rh * 0.6))], fill=PLAYHEAD + (235,), width=sc(9))
    tri = [(px - sc(26), sc(rh * 0.45)), (px + sc(26), sc(rh * 0.45)), (px, sc(rh * 0.45) + sc(34))]
    p.polygon(tri, fill=PLAYHEAD + (255,))
    if not simple:
        bg = Image.alpha_composite(bg, ph)

    # 角丸で切り抜いて、四角の内側にうすい縁
    mask = rounded_mask(sc(box), sc(box * 0.22))
    edge = Image.new("RGBA", bg.size, (0, 0, 0, 0))
    ImageDraw.Draw(edge).rounded_rectangle([sc(3), sc(3), sc(box) - sc(4), sc(box) - sc(4)],
                                           radius=sc(box * 0.22) - sc(3), outline=(255, 255, 255, 40), width=sc(4))
    bg = Image.alpha_composite(bg, edge)
    img.paste(bg, (sc(pad), sc(pad)), mask)
    return img.resize((S, S), Image.LANCZOS)


def main():
    big = draw()
    small = draw(simple=True)

    def at(s):
        return (small if s <= 32 else big).resize((s, s), Image.LANCZOS)

    big.save(HERE / "icon_1024.png")
    big.resize((256, 256), Image.LANCZOS).save(HERE / "icon_256.png")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [at(s) for s in sizes]
    frames[-1].save(ROOT / "src" / "Daw.App" / "app.ico", sizes=[(s, s) for s in sizes], append_images=frames[:-1])
    # 小さいときの見え方を確かめる一覧
    sheet = Image.new("RGBA", (sum(sizes) + 12 * len(sizes) + 12, 280), (240, 240, 240, 255))
    x = 12
    for s in sizes:
        sheet.alpha_composite(at(s), (x, 12))
        x += s + 12
    dark = Image.new("RGBA", sheet.size, (32, 32, 32, 255))
    x = 12
    for s in sizes:
        dark.alpha_composite(at(s), (x, 12))
        x += s + 12
    both = Image.new("RGBA", (sheet.width, 560))
    both.paste(sheet, (0, 0))
    both.paste(dark, (0, 280))
    both.save(HERE / "icon_sizes.png")
    print("ok")


if __name__ == "__main__":
    main()
