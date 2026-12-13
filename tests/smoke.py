"""daw コマンドを順に実行して、結果を JSON・WAV・MIDI で確かめる。

  dotnet build してから:  python tests/smoke.py

アプリは開いていなくてよい（一時フォルダのプロジェクトを直接書き換える）。numpy を使う。
"""
import json
import os
import struct
import subprocess
import sys
import tempfile
import wave
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
DAW = ROOT / "src" / "Daw.Cli" / "bin" / "Debug" / "net10.0-windows" / "daw.exe"
TMP = Path(tempfile.mkdtemp(prefix="daw_smoke_"))
PROJ = TMP / "smoke.tkd.json"
ENV = dict(os.environ, TEKUTEKU_PROJECT=str(PROJ), TEKUTEKU_LANG="ja")
failures = []


def daw(*args, ok=True):
    r = subprocess.run([str(DAW), *map(str, args)], env=ENV, capture_output=True, text=True, encoding="utf-8")
    if ok and r.returncode != 0:
        raise SystemExit(f"失敗: daw {' '.join(map(str, args))}\n{r.stdout}{r.stderr}")
    return r


def state():
    return json.loads(daw("json").stdout)


def track(p, name):
    return next(t for t in p["tracks"] if t["name"] == name)


def placed(t):
    """クリップのくり返しを広げた、曲の頭からの位置の音（pitch, start, length）。"""
    out = []
    for c in t["clips"]:
        span = c["loop"] if c["loop"] > 0 else c["length"]
        k = 0
        while k * span < c["length"] - 1e-9:
            for n in c["notes"]:
                rel = n["start"] + k * span
                if rel < c["length"] - 1e-9 and (k == 0 or n["start"] < span - 1e-9):
                    out.append((n["pitch"], c["start"] + rel, min(n["length"], c["length"] - rel)))
            k += 1
            if c["loop"] <= 0:
                break
    return sorted(out, key=lambda x: (x[1], x[0]))


def check(name, cond, detail=""):
    print(("OK   " if cond else "NG   ") + name + ("" if cond else f"  {detail}"))
    if not cond:
        failures.append(name)


def midi_notes(path):
    data = Path(path).read_bytes()
    assert data[:4] == b"MThd"
    ntrk = struct.unpack(">H", data[10:12])[0]
    pos, ons = 14, 0
    for _ in range(ntrk):
        assert data[pos:pos + 4] == b"MTrk"
        ln = struct.unpack(">I", data[pos + 4:pos + 8])[0]
        body, i, status = data[pos + 8:pos + 8 + ln], 0, 0
        while i < len(body):
            while body[i] & 0x80:      # 時間差（可変長）
                i += 1
            i += 1
            b = body[i]
            if b == 0xFF:
                i += 2
                l = 0
                while True:
                    l = (l << 7) | (body[i] & 0x7F)
                    i += 1
                    if not body[i - 1] & 0x80:
                        break
                i += l
                continue
            if b & 0x80:
                status, i = b, i + 1
            if status & 0xF0 == 0x90 and body[i + 1] > 0:
                ons += 1
            i += 2 if status & 0xF0 not in (0xC0, 0xD0) else 1
        pos += 8 + ln
    return ntrk, ons


def peak_freq(samples, rate):
    win = samples * np.hanning(len(samples))
    spec = np.abs(np.fft.rfft(win))
    return np.argmax(spec[20:]) * rate / len(samples) + 20 * rate / len(samples)


# ---- 曲を組む ----
daw("new", PROJ, "--title", "スモーク", "--bpm", 120)
for name, inst in [("メロ", "sine"), ("伴奏", "piano"), ("ドラム", "drums")]:
    daw("add-track", "--name", name, "--instrument", inst)

daw("add-notes", "--track", "メロ", "--melody", "C4/1 D4/1 -/1 E4/1", "--at", "2:1")
m = placed(track(state(), "メロ"))
check("メロディを 2:1 から置く", [(p, s) for p, s, _ in m] == [(60, 4), (62, 5), (64, 7)], m)

daw("chords", "C F G C", "--at", "1:1")
daw("chords-to-track", "--track", "伴奏", "--style", "block")
acc = placed(track(state(), "伴奏"))
check("コードから伴奏（和音3音×4）", len(acc) == 12 and {p for p, s, _ in acc if s == 4} == {53, 57, 60}, acc[:6])

daw("chords-to-track", "--track", "伴奏", "--style", "bass8", "--replace", "--octave", 2)
acc = placed(track(state(), "伴奏"))
check("置き換えでベース（8分×32）", len(acc) == 32 and all(l == 0.5 for _, _, l in acc), len(acc))
daw("undo")
check("元に戻すで和音に戻る", len(placed(track(state(), "伴奏"))) == 12)

daw("drums", "--track", "ドラム", "--at", "1:1", "--repeat", 2,
    "--kick", "x...x...x...x...", "--snare", "....X.......o...", "--hh", "x.x.x.x.x.x.x.x.")
dr = placed(track(state(), "ドラム"))
vels = {n["start"]: n["velocity"] for c in track(state(), "ドラム")["clips"] for n in c["notes"] if n["pitch"] == 38}
check("ドラムの数（(4+2+8)×2）", len(dr) == 28, len(dr))
check("ドラムの音の高さ", {p for p, _, _ in dr} == {36, 38, 42})
check("X は強く o は弱く", vels.get(1) is not None and vels.get(3) is not None and vels[1] > vels[3], vels)

# クリップ：作る・ループ・分ける・複製
daw("add-clip", "--track", "メロ", "--at", "5:1", "--bars", 1, "--name", "リフ")
daw("add-notes", "--track", "メロ", "--notes", "G4:16:0.5,A4:16.5:0.5")
daw("loop-clip", "--clip", "リフ", "--loop", 1, "--repeat", 1)
daw("resize-clip", "--clip", "リフ", "--bars", 2)
riff = [x for x in placed(track(state(), "メロ")) if x[1] >= 16]
check("ループで2小節に広がる（2音×8回）", len(riff) == 16 and riff[-1][1] == 23.5, riff[-3:])

mel = track(state(), "メロ")
first = mel["clips"][0]["id"]
daw("split-clip", "--clip", first, "--at", "2:3")
mel = track(state(), "メロ")
check("分けると2つのクリップに", len([c for c in mel["clips"] if c["start"] < 16]) == 2, [(c["start"], c["length"]) for c in mel["clips"]])
check("分けても音の位置は同じ", [(p, s) for p, s, _ in placed(mel) if s < 16] == [(60, 4), (62, 5), (64, 7)])

daw("duplicate-clip", "--clip", "リフ", "--at", "9:1", "--count", 2)
dup = [c for c in track(state(), "メロ")["clips"] if c["start"] >= 32]
check("複製2つ（9:1 と 11:1）", [c["start"] for c in dup] == [32, 40], [c["start"] for c in dup])

# 範囲のコピー
before = len(placed(track(state(), "伴奏")))
daw("copy-range", "--from", "1:1", "--to", "3:1", "--dest", "13:1", "--track", "伴奏")
acc = placed(track(state(), "伴奏"))
check("範囲のコピー（2小節分の和音6音）", len(acc) == before + 6 and {p for p, s, _ in acc if s == 48} == {48, 52, 55}, len(acc) - before)

# 音の一括の変更
daw("transpose", "--track", "メロ", "--from", "1:1", "--to", "5:1", "--semitones", 12)
check("移調", [p for p, s, _ in placed(track(state(), "メロ")) if s < 16] == [72, 74, 76])
daw("shift", "--track", "メロ", "--from", "2:1", "--to", "3:1", "--beats", 0.1)
daw("quantize", "--track", "メロ", "--from", "2:1", "--to", "3:1", "--grid", 0.5)
check("ずらしてクオンタイズで戻る", [s for p, s, _ in placed(track(state(), "メロ")) if s < 16] == [4, 5, 7])

# マーカー・拍子・テンポ
daw("time-sig", "3/4", "--bar", 3)
daw("add-marker", "--name", "サビ", "--at", "4:1")
mk = state()["markers"][0]
check("3/4 のあとの小節の位置（4:1＝11拍）", mk["start"] == 11, mk)
daw("remove-time-sig", "--bar", 3)
check("拍子の変更を消してもマーカーは同じ拍に残る", state()["markers"][0]["start"] == 11)

r = daw("add-notes", "--track", "ない", "--melody", "C4", ok=False)
check("知らないトラックはエラー（終了コード1）", r.returncode == 1 and "エラー" in r.stderr, r.stderr)
r = daw("chord", "--chord", "Hm7", "--at", "1:1", ok=False)
check("読めないコード名はエラー", r.returncode == 1, r.stderr)
r = daw("add-clip", "--track", "メロ", "--at", "5:2", "--bars", 1, ok=False)
check("重なるクリップはエラー", r.returncode == 1, r.stdout + r.stderr)

# MIDI
mid = TMP / "smoke.mid"
daw("export", "midi", mid)
ntrk, ons = midi_notes(mid)
total = sum(len(placed(t)) for t in state()["tracks"])
check("MIDI：トラック数（指揮＋3）", ntrk == 4, ntrk)
check("MIDI：ノートオンの数＝置いた音（ループを広げた数）", ons == total, (ons, total))

# WAV：音の高さとテンポの変化
daw("new", TMP / "pitch.tkd.json", "--bpm", 60)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "pitch.tkd.json")
daw("add-track", "--name", "s", "--instrument", "sine")
daw("add-notes", "--track", "s", "--notes", "A4:0:2,C5:2:2,E5:8:4")
daw("tempo", 120, "--at", "3:1")
wav = TMP / "pitch.wav"
daw("export", "wav", wav)
with wave.open(str(wav)) as w:
    rate, ch, n = w.getframerate(), w.getnchannels(), w.getnframes()
    x = np.frombuffer(w.readframes(n), dtype=np.int16).reshape(-1, ch)[:, 0].astype(float) / 32768
f1 = peak_freq(x[int(0.3 * rate):int(1.6 * rate)], rate)
f2 = peak_freq(x[int(2.3 * rate):int(3.6 * rate)], rate)
# 3:1（8拍目）からは 120：4拍(60)=4秒 + 4拍(60)=4秒 → 8拍目は 8秒。E5 は 8〜10秒
f3 = peak_freq(x[int(8.3 * rate):int(9.6 * rate)], rate)
check("WAV：A4＝440Hz", abs(f1 - 440) < 3, f1)
check("WAV：C5＝523Hz", abs(f2 - 523.25) < 3, f2)
check("WAV：テンポ変更後の E5＝659Hz（8秒目から）", abs(f3 - 659.26) < 4, f3)
quiet = np.abs(x[int(10.6 * rate):int(10.9 * rate)]).max() if n > 10.9 * rate else 0
check("WAV：E5 は 10秒で終わる（4拍×0.5秒）", quiet < 0.02, quiet)

print()
print("すべて OK" if not failures else f"NG {len(failures)}件: {', '.join(failures)}")
sys.exit(1 if failures else 0)
