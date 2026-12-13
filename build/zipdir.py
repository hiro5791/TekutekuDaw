"""フォルダを、そのフォルダ名を頭に付けて zip にする（区切りは '/'）。
使い方: python build/zipdir.py <フォルダ> <出力の zip>
"""
import sys
import zipfile
from pathlib import Path

src, dest = Path(sys.argv[1]), Path(sys.argv[2])
with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for f in sorted(src.rglob("*")):
        if f.is_file():
            z.write(f, (Path(src.name) / f.relative_to(src)).as_posix())
print("zip:", dest)
