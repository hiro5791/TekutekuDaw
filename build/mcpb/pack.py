"""MCP バンドル（.mcpb）を作る。公式の MCP Registry と Claude のデスクトップアプリが読む形。

daw を 1 ファイルの実行ファイル（自己完結、x64）として作り、manifest.json・アイコンと一緒に zip にする。
アプリが動いていれば daw mcp は 127.0.0.1:8765 でアプリにつなぎ、動いていなければ曲のファイルを直接扱う。
ファイル名には "mcp" を入れる（MCP Registry が mcpb の URL に求める）。

  python build/mcpb/pack.py --version 0.1.0 [--out artifacts/Mcpb]
"""
import argparse
import hashlib
import json
import pathlib
import shutil
import subprocess
import tempfile
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[2]


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--version", required=True)
    ap.add_argument("--out", default=str(ROOT / "artifacts" / "Mcpb"))
    a = ap.parse_args()
    version = a.version.lstrip("v")
    out = pathlib.Path(a.out)
    out.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory() as tmp:
        stage = pathlib.Path(tmp)
        subprocess.run([
            "dotnet", "publish", str(ROOT / "src" / "Daw.Cli" / "Daw.Cli.csproj"),
            "-c", "Release", "-r", "win-x64", "--self-contained",
            "-p:PublishSingleFile=true", "-p:EnableCompressionInSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:DebugType=none",
            f"-p:DawVersion={version}", "-o", str(stage / "server"),
        ], check=True)
        manifest = (ROOT / "build" / "mcpb" / "manifest.json").read_text(encoding="utf-8")
        manifest = manifest.replace("{{VERSION}}", version)
        json.loads(manifest)  # 壊れていないか
        (stage / "manifest.json").write_text(manifest, encoding="utf-8")
        shutil.copy(ROOT / "assets" / "icon" / "icon_256.png", stage / "icon.png")
        shutil.copy(ROOT / "LICENSE", stage / "LICENSE")

        target = out / f"tekuteku-daw-mcp-{version}.mcpb"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
            for p in sorted(stage.rglob("*")):
                if p.is_file():
                    z.write(p, p.relative_to(stage).as_posix())

    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    print(f"{target} {target.stat().st_size} bytes sha256={digest}")


if __name__ == "__main__":
    main()
