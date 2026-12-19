"""daw コマンドを順に実行して、結果を JSON・WAV・MIDI で確かめる。

  dotnet build してから:  python tests/smoke.py

アプリは開いていなくてよい（一時フォルダのプロジェクトを直接書き換える）。numpy を使う。
"""
import json
import shutil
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
ENV = dict(os.environ, TEKUTEKU_PROJECT=str(PROJ), TEKUTEKU_LANG="ja", TEKUTEKU_SETTINGS=str(TMP / "settings.json"))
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

# 楽譜（MusicXML）：どの小節も、音符と休符の長さの合計が小節の長さになる
import xml.etree.ElementTree as ET
mx = TMP / "smoke.musicxml"
daw("export", "musicxml", mx)
root = ET.parse(mx).getroot()
parts = root.findall("part")
pitched = [t for t in state()["tracks"] if t["instrument"] != "audio" and placed(t)]
check("楽譜：パートの数＝音のあるトラック（ドラムも含む）", len(parts) == len(pitched), (len(parts), len(pitched)))
def measure_errors(root):
    """どの小節も、段・声部ごとに音符と休符の長さの合計が小節の長さになり、はみ出さない。"""
    out = []
    for part in root.findall("part"):
        beats, btype = 4, 4
        for m in part.findall("measure"):
            if (t := m.find("attributes/time")) is not None:
                beats, btype = int(t.find("beats").text), int(t.find("beat-type").text)
            length, pos, sums = beats * 96 // btype, 0, {}
            for el in m:
                if el.tag == "backup":
                    pos -= int(el.find("duration").text)
                elif el.tag == "note" and el.find("chord") is None:
                    d = int(el.find("duration").text)
                    pos += d
                    if pos > length:
                        out.append((part.get("id"), m.get("number"), "over"))
                    key = (el.findtext("staff", "1"), el.findtext("voice"))
                    sums[key] = sums.get(key, 0) + d
            out += [(part.get("id"), m.get("number"), k, v) for k, v in sums.items() if v != length]
    return out
bad = measure_errors(root)
check("楽譜：小節の長さがそろう", not bad, bad[:5])
# 3連符とドラム譜
daw("new", TMP / "score.tkd.json")
ENV["TEKUTEKU_PROJECT"] = str(TMP / "score.tkd.json")
daw("add-track", "--name", "m", "--instrument", "piano")
daw("add-track", "--name", "d", "--instrument", "drums")
t3 = 1 / 3
daw("add-notes", "--track", "m", "--melody", f"C4/{t3} D4/{t3} E4/{t3} F4/1 G4/{2*t3} A4/{2*t3} B4/{2*t3} C5/1")
daw("drums", "--track", "d", "--kick", "x...x...", "--snare", "..x...x.", "--hh", "xxxxxxxx", "--step", 0.5)
mx2 = TMP / "score.musicxml"
daw("export", "musicxml", mx2)
r2 = ET.parse(mx2).getroot()
p1, p2 = r2.findall("part")
check("楽譜：8分の3連と4分の3連がそれぞれ1つのまとまり", len(p1.findall(".//tuplet[@type='start']")) == 2 and len(p1.findall(".//time-modification")) == 6,
      (len(p1.findall(".//tuplet[@type='start']")), len(p1.findall(".//time-modification"))))
check("楽譜：3連符の小節も長さがそろう", not measure_errors(r2), measure_errors(r2)[:5])
check("楽譜：ドラムはドラム譜（percussion・× の符頭）", p2.find(".//clef/sign").text == "percussion" and len(p2.findall(".//notehead")) == 8, len(p2.findall(".//notehead")))
# 32分音符・大譜表・2声部・強弱
daw("add-notes", "--track", "m", "--notes", "C6:6:0.125,D6:6.125:0.125,E6:6.25:0.125,F6:6.375:0.125")
daw("add-track", "--name", "w", "--instrument", "piano")
daw("add-notes", "--track", "w", "--notes", "C5:0:1:40,E5:1:1:40,G4:0:4:40,C3:0:4:40,G2:0:4:40,C5:4:4:110,C3:4:4:110")
daw("export", "musicxml", mx2)
r3 = ET.parse(mx2).getroot()
p1, p2, p3 = r3.findall("part")
check("楽譜：32分音符", len(p1.findall(".//note[type='32nd']")) == 4, len(p1.findall(".//note[type='32nd']")))
check("楽譜：音域の広いピアノは大譜表（2段）", p3.findtext(".//staves") == "2" and len(p3.findall(".//note[staff='2']")) >= 2)
check("楽譜：長さの違う音が重なると2声部", any(n.findtext("voice") == "2" for n in p3.findall(".//note")))
dyn = [list(d)[0].tag for d in p3.findall(".//dynamics")]
check("楽譜：強弱（弱く→強く）", dyn == ["pp", "ff"], dyn)
check("楽譜：大譜表と2声部でも長さがそろう", not measure_errors(r3), measure_errors(r3)[:5])
png = TMP / "score.png"
daw("export", "score", png)
check("楽譜：画像を書き出せる", png.exists() and png.stat().st_size > 1000)
# 奏法・スラー・ペダル・転調
daw("add-track", "--name", "a", "--instrument", "piano")
daw("add-notes", "--track", "a", "--melody", "C4/1 D4/1 E4/1 F4/1 G4/2 F#4/2")
ids = {n["pitch"]: n["id"] for c in track(state(), "a")["clips"] for n in c["notes"]}
daw("note-style", "--track", "a", "--ids", ids[60], "--art", "staccato")
daw("note-style", "--track", "a", "--ids", ids[62], "--art", "accent")
daw("note-style", "--track", "a", "--ids", ids[64], "--art", "tenuto")
daw("note-style", "--track", "a", "--ids", f"{ids[64]},{ids[65]}", "--slur", "on")
check("奏法：名前の違う奏法は断る", daw("note-style", "--track", "a", "--ids", ids[60], "--art", "x", ok=False).returncode != 0)
daw("key", "G", "--bar", 2)
daw("pedal", "--track", "a", "--bars")
daw("pedal", "--track", "a", "--up", "1:3")
ta = track(state(), "a")
check("ペダル：小節ごとに踏み、途中で離せる", [(r["start"], r["end"]) for r in ta["pedal"]] == [(0, 2), (4, 8)], ta["pedal"])
check("転調：2小節目から G", state()["keyChanges"] == [{"bar": 2, "key": "G"}], state()["keyChanges"])
daw("export", "musicxml", mx2)
r4 = ET.parse(mx2).getroot()
pa = r4.findall("part")[-1]
arts = [a.tag for a in pa.findall(".//articulations/*")]
check("楽譜：スタッカート・アクセント・テヌート", sorted(arts) == ["accent", "staccato", "tenuto"], arts)
check("楽譜：スラーは E4 から G4 まで1本", [x.get("type") for x in pa.findall(".//slur")] == ["start", "stop"], [x.get("type") for x in pa.findall(".//slur")])
check("楽譜：転調で調号が変わる", [k.text for k in pa.findall(".//key/fifths")] == ["0", "1"], [k.text for k in pa.findall(".//key/fifths")])
check("楽譜：転調後の F# に臨時記号を付けない", all(n.find("accidental") is None for n in pa.findall(".//note") if n.findtext("pitch/step") == "F"))
peds = [(x.get("type")) for x in pa.findall(".//pedal")]
check("楽譜：ペダルの印（踏む・離す）", peds[:2] == ["start", "stop"] and peds.count("start") == 2, peds)
check("楽譜：奏法・転調・ペダルがあっても長さがそろう", not measure_errors(r4), measure_errors(r4)[:5])
mid4 = TMP / "art.mid"
daw("export", "midi", mid4)
check("MIDI：ペダルはコントロールチェンジ64", b"\xb0\x40\x7f" in mid4.read_bytes() or b"\x40\x7f" in mid4.read_bytes())
# 小節の挿入・削除：後ろの音・コード・マーカー・テンポ・転調・ペダルがまとめてずれる
daw("new", TMP / "bars.tkd.json")
ENV["TEKUTEKU_PROJECT"] = str(TMP / "bars.tkd.json")
daw("add-track", "--name", "p", "--instrument", "piano")
daw("add-notes", "--track", "p", "--melody", "C4/4 D4/4 E4/4 F4/4")
daw("chords", "C G Am F")
daw("add-marker", "--name", "B", "--at", "3:1")
daw("tempo", 100, "--at", "4:1")
daw("key", "G", "--bar", 3)
daw("pedal", "--track", "p", "--bars")
before = state()
daw("insert-bars", "--bar", 2, "--count", 2)
st = state()
starts = sorted(n["start"] + c["start"] for c in track(st, "p")["clips"] for n in c["notes"])
check("小節の挿入：2小節目から後ろが2小節ずれる", starts == [0, 12, 16, 20], starts)
check("小節の挿入：コード・マーカー・テンポ・転調もずれる",
      [c["start"] for c in st["chords"]] == [0, 12, 16, 20] and st["markers"][0]["start"] == 16
      and st["tempos"][0]["beat"] == 20 and st["keyChanges"] == [{"bar": 5, "key": "G"}],
      (st["chords"], st["markers"], st["tempos"], st["keyChanges"]))
check("小節の挿入：ペダルもずれる", [r["start"] for r in track(st, "p")["pedal"]] == [0, 12, 16, 20], track(st, "p")["pedal"])
daw("remove-bars", "--bar", 2, "--count", 2)
st = state()
starts2 = sorted(n["start"] + c["start"] for c in track(st, "p")["clips"] for n in c["notes"])
check("小節の削除：挿入した小節を消すと元に戻る", starts2 == [0, 4, 8, 12] and st["tempos"][0]["beat"] == 12 and st["keyChanges"] == before["keyChanges"],
      (starts2, st["tempos"], st["keyChanges"]))
daw("remove-bars", "--bar", 3, "--count", 1)
st = state()
check("小節の削除：消した小節の転調は、後ろの調が変わらないように残す", st["keyChanges"] == [{"bar": 3, "key": "G"}], st["keyChanges"])
check("小節の削除：0小節は断る", daw("remove-bars", "--bar", 2, "--count", 0, ok=False).returncode != 0)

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


def load_wav(path):
    with wave.open(str(path)) as w:
        rate, ch, n = w.getframerate(), w.getnchannels(), w.getnframes()
        return np.frombuffer(w.readframes(n), dtype=np.int16).reshape(-1, ch)[:, 0].astype(float) / 32768, rate


def rms(x, rate, a, b):
    s = x[int(a * rate):int(b * rate)]
    return float(np.sqrt((s ** 2).mean())) if len(s) else 0.0


# 音色：内蔵のプリセットはどれも鳴る、調整が効く
daw("new", TMP / "presets.tkd.json", "--bpm", 120)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "presets.tkd.json")
names = [l.split()[0] for l in daw("sounds").stdout.splitlines() if l.startswith("  ") and len(l.split()) >= 2 and "：" not in l.split()[0] and l.split()[0].isascii() and l.split()[0].isalpha()]
names = [n for n in names if n not in ("drums",) and len(n) > 2][:12]
for i, nm in enumerate(names):
    daw("add-track", "--name", nm, "--instrument", nm)
    daw("add-notes", "--track", nm, "--notes", f"C4:{i * 4}:2")
wav = TMP / "presets.wav"
daw("export", "wav", wav)
x, rate = load_wav(wav)
silent = [nm for i, nm in enumerate(names) if rms(x, rate, i * 2 + 0.05, i * 2 + 0.6) < 0.005]
check("内蔵の音色12種がどれも鳴る", len(names) == 12 and not silent, (names, silent))
daw("add-track", "--name", "slow", "--instrument", "lead")
daw("sound", "--track", "slow", "--attack", 1.5)
daw("add-notes", "--track", "slow", "--notes", "C4:60:4")
x, rate = load_wav(daw("export", "wav", wav) and wav)
check("立ち上がりを遅くすると鳴り始めが小さい", rms(x, rate, 30.0, 30.15) < rms(x, rate, 31.4, 31.6) * 0.3,
      (rms(x, rate, 30.0, 30.15), rms(x, rate, 31.4, 31.6)))
r = daw("sound", "--track", "slow", "--attack", 99, ok=False)
check("範囲外の値はエラー", r.returncode == 1, r.stderr)

# サンプラー：440Hz の WAV を A4 として読み、C5 で 523Hz、ループで長く鳴る
import math, struct
a440 = TMP / "a440.wav"
with wave.open(str(a440), "wb") as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(48000)
    w.writeframes(b"".join(struct.pack("<h", int(10000 * math.sin(2 * math.pi * 440 * i / 48000))) for i in range(48000)))
sub = TMP / "song"
sub.mkdir(exist_ok=True)
daw("new", sub / "smp.tkd.json", "--bpm", 60)
ENV["TEKUTEKU_PROJECT"] = str(sub / "smp.tkd.json")
daw("add-track", "--name", "s")
daw("sample", "--track", "s", "--file", a440, "--root", "A4")
check("サンプルは曲の隣のフォルダに写る", (sub / "smp.files" / "a440.wav").exists())
daw("add-notes", "--track", "s", "--notes", "A4:0:0.8,C5:1:0.8")
daw("add-track", "--name", "l")
daw("sample", "--track", "l", "--file", a440, "--root", "A4", "--loop")
daw("add-notes", "--track", "l", "--notes", "E5:3:3")
daw("export", "wav", wav)
x, rate = load_wav(wav)
fa, fc, fe = peak_freq(x[int(0.1 * rate):int(0.7 * rate)], rate), peak_freq(x[int(1.1 * rate):int(1.7 * rate)], rate), peak_freq(x[int(4.5 * rate):int(5.8 * rate)], rate)
check("サンプラー：A4＝440Hz", abs(fa - 440) < 3, fa)
check("サンプラー：C5＝523Hz（高さを変えて鳴らす）", abs(fc - 523.25) < 3, fc)
check("サンプラー：ループで1秒の音が3秒鳴る（E5＝659Hz）", abs(fe - 659.26) < 4 and rms(x, rate, 5.5, 5.9) > 0.01, (fe, rms(x, rate, 5.5, 5.9)))

# SoundFont：テスト用の小さな .sf2 を作って読む
sf2 = TMP / "test.sf2"
subprocess.run([sys.executable, str(ROOT / "tests" / "make_test_sf2.py"), str(sf2)], check=True, capture_output=True)
lst = daw("soundfont-list", sf2).stdout
check("SoundFont の音色の一覧", "Test Sine" in lst and "128:0" in lst, lst)
daw("new", TMP / "sf.tkd.json", "--bpm", 60)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "sf.tkd.json")
daw("add-track", "--name", "sf")
daw("soundfont", "--track", "sf", "--file", sf2, "--name", "sine")
daw("add-notes", "--track", "sf", "--notes", "A4:0:2,C5:2:2")
daw("add-track", "--name", "kit")
daw("soundfont", "--track", "kit", "--file", sf2, "--drums")
check("SoundFont のドラムはドラムとして入力できる", daw("drums", "--track", "kit", "--at", "5:1", "--kick", "x...").returncode == 0)
daw("export", "wav", wav)
x, rate = load_wav(wav)
f1, f2 = peak_freq(x[int(0.3 * rate):int(1.0 * rate)], rate), peak_freq(x[int(2.3 * rate):int(3.6 * rate)], rate)
check("SoundFont：A4＝440Hz（ループ）", abs(f1 - 440) < 3, f1)
check("SoundFont：C5＝523Hz", abs(f2 - 523.25) < 3, f2)
check("SoundFont：離したあと余韻で消える", rms(x, rate, 4.4, 4.6) < 0.001 < rms(x, rate, 3.0, 3.9), (rms(x, rate, 3.0, 3.9), rms(x, rate, 4.4, 4.6)))
check("SoundFont のドラムが鳴る（16秒目）", rms(x, rate, 16.0, 16.2) > 0.005, rms(x, rate, 16.0, 16.2))
r = daw("soundfont", "--track", "sf", "--file", sf2, "--preset", 99, ok=False)
check("無い音色はエラー", r.returncode == 1, r.stderr)
mid = TMP / "sf.mid"
daw("export", "midi", mid)
check("SoundFont の曲も MIDI に書き出せる", midi_notes(mid)[1] == 3)

# ミキサー：新しい曲にはリバーブとディレイのバスがある。センド・エフェクト・リミッター
daw("new", TMP / "mix.tkd.json", "--bpm", 120)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "mix.tkd.json")
st = state()
check("新しい曲にはリバーブとディレイのバス", [b["effects"][0]["type"] for b in st["buses"]] == ["reverb", "delay"], st["buses"])
daw("add-track", "--name", "pf", "--instrument", "piano")
daw("add-notes", "--track", "pf", "--notes", "C4:0:0.5")
daw("export", "wav", wav)
x, rate = load_wav(wav)
dry_tail = rms(x, rate, 1.0, 1.5)
daw("send", "--track", "pf", "--bus", st["buses"][0]["name"], "--level", 0.6)
daw("export", "wav", wav)
x, rate = load_wav(wav)
check("リバーブに送ると余韻が残る", rms(x, rate, 1.0, 1.5) > dry_tail * 5 + 0.002, (dry_tail, rms(x, rate, 1.0, 1.5)))
daw("send", "--track", "pf", "--bus", st["buses"][0]["name"], "--level", 0)
daw("add-effect", "--track", "pf", "--type", "delay", "--time", 1, "--feedback", 0.5, "--mix", 0.5)
daw("export", "wav", wav)
x, rate = load_wav(wav)
# 1拍＝0.5秒。0.5秒後にこだまが返る
check("ディレイのこだまが1拍後に返る", rms(x, rate, 0.5, 0.7) > 0.01 and rms(x, rate, 0.35, 0.45) < rms(x, rate, 0.5, 0.7), (rms(x, rate, 0.35, 0.45), rms(x, rate, 0.5, 0.7)))
fx = [e for t in state()["tracks"] if t["name"] == "pf" for e in t["effects"]][0]
daw("set-effect", fx["id"], "--bypass")
daw("export", "wav", wav)
x, rate = load_wav(wav)
check("オフにしたエフェクトは素通り", rms(x, rate, 0.5, 0.7) < 0.01, rms(x, rate, 0.5, 0.7))
daw("remove-effect", fx["id"])
daw("set-track", "--track", "pf", "--volume", 1.5)
daw("add-effect", "--master", "--type", "limiter", "--gain", 24, "--ceiling", -6)
daw("export", "wav", wav)
x, rate = load_wav(wav)
check("リミッターで -6 dB（0.5）より上に出ない", np.abs(x).max() < 0.505, np.abs(x).max())
r = daw("add-effect", "--track", "pf", "--type", "eq", "--bogus", 1, ok=False)
check("知らない項目はエラー", r.returncode == 1, r.stderr)
r = daw("add-effect", "--track", "pf", "--type", "flanger", ok=False)
check("知らないエフェクトはエラー", r.returncode == 1, r.stderr)
out = daw("mixer").stdout
check("daw mixer にリミッターとバスが出る", "limiter" in out and st["buses"][1]["name"] in out, out)
daw("undo")
check("元に戻すでリミッターが消える", state()["master"]["effects"] == [], state()["master"])

# オートメーション：音量・センド・エフェクトの値を曲の途中で変える
daw("new", TMP / "auto.tkd.json", "--bpm", 60)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "auto.tkd.json")
daw("add-track", "--name", "s", "--instrument", "sine")
daw("add-notes", "--track", "s", "--notes", "A4:0:8")
daw("automation", "--track", "s", "--param", "volume", "--points", "1:1=1, 2:1=0.1")
daw("export", "wav", wav)
x, rate = load_wav(wav)
a0, a1, a2 = rms(x, rate, 0.2, 0.4), rms(x, rate, 2.0, 2.2), rms(x, rate, 5.0, 5.2)
check("音量のオートメーションでだんだん小さくなる", a0 > a1 > a2 and a2 < a0 * 0.2, (a0, a1, a2))
daw("automation", "--track", "s", "--param", "volume", "--clear")
daw("add-effect", "--track", "s", "--type", "filter")
fid = state()["tracks"][0]["effects"][0]["id"]
daw("automation", "--track", "s", "--param", f"{fid}.cutoff", "--points", "1:1=20000, 1:3=20000, 2:1=100")
daw("export", "wav", wav)
x, rate = load_wav(wav)
b0, b1 = rms(x, rate, 0.5, 1.0), rms(x, rate, 5.0, 5.5)
check("フィルターの周波数を下げていくと 440Hz が消えていく", b1 < b0 * 0.1, (b0, b1))
bus = state()["buses"][0]["name"]
daw("automation", "--track", "s", "--param", f"send:{bus}", "--points", "1:1=0, 2:1=1")
check("センドはバスの名前でも書ける", any(a["param"].startswith("send:b") for a in state()["automations"]), state()["automations"])
r = daw("automation", "--track", "s", "--param", "volume", "--points", "1:1=9", ok=False)
check("範囲外の値はエラー", r.returncode == 1, r.stderr)
daw("remove-effect", fid)
check("エフェクトを外すとそのオートメーションも消える", all(not a["param"].startswith(fid) for a in state()["automations"]), state()["automations"])
out = daw("automation-list").stdout
check("daw automation-list に出る", "send:" in out, out)

# 録音・音声のクリップ
import wave as _wave, json as _json
src = Path(tempfile.mkdtemp(prefix="daw_src_")) / "tone.wav"   # 曲のフォルダの外
_r = 44100
_x = (np.sin(2 * np.pi * 440 * np.arange(_r * 3) / _r) * 0.5 * 32767).astype(np.int16)
with _wave.open(str(src), "wb") as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(_r); w.writeframes(_x.tobytes())
daw("new", TMP / "rec.tkd.json", "--bpm", 60)
ENV["TEKUTEKU_PROJECT"] = str(TMP / "rec.tkd.json")
daw("import-audio", "--file", src, "--at", "2:1")
st = state()
c = st["tracks"][0]["clips"][0]
check("音声を読み込むとオーディオトラックと曲のフォルダの写しができる", st["tracks"][0]["instrument"] == "audio" and (TMP / "rec.files" / "tone.wav").exists() and abs(c["length"] - 3) < 0.01, c)
daw("split-clip", "--clip", c["id"], "--at", "2:2")
daw("set-clip", "--clip", c["id"], "--gain", "-6")
daw("export", "wav", wav)
x, rate = load_wav(wav)
g1, g2, g0 = rms(x, rate, 4.3, 4.7), rms(x, rate, 5.3, 5.7), rms(x, rate, 2.0, 3.5)
check("音声は置いた位置から鳴り、音量 -6 dB で半分になる", g0 < 0.001 and abs(g1 / g2 - 0.5) < 0.03, (g0, g1, g2))
right = state()["tracks"][0]["clips"][1]
check("分けた後ろのクリップは音声の 1 秒目から", abs(right.get("offset", 0) - 1) < 0.001, right)
daw("trim-clip", "--clip", right["id"], "--start", "2:3")
right = state()["tracks"][0]["clips"][1]
check("左端を詰めると音声の位置もずらす", abs(right.get("offset", 0) - 2) < 0.001 and right["start"] == 6, right)
daw("import-audio", "--file", src, "--track", "tone", "--at", "1:4", "--replace")
cl = state()["tracks"][0]["clips"]
check("上書きで重なった部分を切る", len(cl) == 2 and cl[0]["start"] == 3 and cl[1]["start"] == 6 and abs(cl[1].get("offset", 0) - 2) < 0.001 and cl[0]["length"] == 3, cl)
r = daw("add-notes", "--track", "tone", "--notes", "C4:0:1", ok=False)
check("オーディオトラックに音は置けない", r.returncode == 1, r.stderr)
daw("add-track", "--name", "p", "--instrument", "piano")
daw("op", _json.dumps({"op": "recordNotes", "track": "p", "notes": [{"pitch": 60, "start": 0.02, "length": 0.9, "velocity": 90}, {"pitch": 64, "start": 1.01, "length": 0.5, "velocity": 70}]}))
notes = [n for c in state()["tracks"][1]["clips"] for n in c["notes"]]
check("鍵盤の録音で音が入る（置いた人はあなた）", len(notes) == 2 and all(n["by"] == "user" for n in notes), notes)
out = daw("devices").stdout
check("daw devices が動く", len(out.splitlines()) >= 3, out)

# ---- プロジェクトのフォルダ ----
pdir = TMP / "projects"
daw("new", "曲A", "--dir", str(pdir), "--bpm", "90")
pa = pdir / "曲A" / "曲A.tkdaw"
check("プロジェクトのフォルダができる（曲・録音・書き出し）", pa.exists() and (pdir / "曲A" / "録音").is_dir() and (pdir / "曲A" / "書き出し").is_dir(), list((pdir / "曲A").iterdir()) if (pdir / "曲A").exists() else None)
ENV["TEKUTEKU_PROJECT"] = str(pa)
daw("import-audio", "--file", src, "--at", "1:1")
check("読み込んだ音は「録音」に入る", (pdir / "曲A" / "録音" / Path(src).name).exists())
daw("save-as", "曲B", "--dir", str(pdir))
pb = pdir / "曲B" / "曲B.tkdaw"
check("別名で保存で丸ごと写る", pb.exists() and (pdir / "曲B" / "録音" / Path(src).name).exists())
check("別名の曲の題が新しい名前になる", json.loads(pb.read_text(encoding="utf-8"))["title"] == "曲B")
out = daw("projects").stdout
check("最近のプロジェクトに出る（新しい順）", out.index("曲B") < out.index("曲A"), out)
# 0.1.0 までの曲（曲名.tkd.json）のフォルダも開ける
old = pdir / "古い曲"
old.mkdir()
shutil.copy(pa, old / "古い曲.tkd.json")
ENV["TEKUTEKU_PROJECT"] = str(old / "古い曲.tkd.json")
daw("add-track", "--name", "前の形", "--instrument", "piano")
check("0.1.0 までの .tkd.json も開いて、名前を変えずに保存する", any(t["name"] == "前の形" for t in state()["tracks"]) and not list(old.glob("*.tkdaw")), list(old.iterdir()))
ENV["TEKUTEKU_PROJECT"] = str(pb)
r = daw("new", "曲A", "--dir", str(pdir), ok=False)
check("同じ名前のプロジェクトはエラー", r.returncode == 1, r.stderr)
r = daw("new", "a:b", "--dir", str(pdir), ok=False)
check("使えない文字の名前はエラー", r.returncode == 1, r.stderr)

# ---- 入出力：MIDI の読み込み・MP3・トラックごと・MCP ----
ENV["TEKUTEKU_PROJECT"] = str(TMP / "io_src.tkd.json")
daw("new", TMP / "io_src.tkd.json", "--bpm", "96")
daw("time-sig", "3/4")
daw("add-track", "--name", "メロ", "--instrument", "piano")
daw("add-notes", "--track", "メロ", "--melody", "C4/1 E4/0.5 G4/1.5", "--at", "1:1")
daw("add-track", "--name", "リズム", "--instrument", "drums")
daw("drums", "--track", "リズム", "--kick", "x..x..", "--snare", "...x..")
daw("add-marker", "--name", "サビ", "--at", "2:1")
daw("export", "midi", TMP / "io.mid")
src_state = state()
ENV["TEKUTEKU_PROJECT"] = str(TMP / "io_dst.tkd.json")
daw("new", TMP / "io_dst.tkd.json")
daw("import-midi", TMP / "io.mid")
st = state()
def flat(s):
    return sorted((t["name"], n["pitch"], round(c["start"] + n["start"], 3), round(n["length"], 3)) for t in s["tracks"] for c in s["tracks"][0:0] or t["clips"] for n in c["notes"])
check("MIDI の読み込み：音がもとと同じ", flat(st) == flat(src_state), (len(flat(st)), len(flat(src_state))))
check("MIDI の読み込み：テンポ・拍子・マーカー（日本語の名前）", st["bpm"] == 96 and st["timeSig"] == [3, 4] and [m["name"] for m in st["markers"]] == ["サビ"], (st["bpm"], st["timeSig"], st["markers"]))
check("MIDI の読み込み：音色（ピアノ・ドラム）", [t["instrument"] for t in st["tracks"]] == ["piano", "drums"], [t["instrument"] for t in st["tracks"]])
daw("export", "mp3", TMP / "io.mp3")
mp3 = (TMP / "io.mp3").read_bytes()
check("MP3 に書き出せる", len(mp3) > 2000 and (mp3[:3] == b"ID3" or mp3[0] == 0xFF), len(mp3))
daw("export", "stems", TMP / "stems")
stems = sorted((TMP / "stems").glob("*.wav"))
daw("export", "wav", TMP / "io_full.wav")
def rd(path):
    with wave.open(str(path)) as w:
        return w.getnframes(), w.readframes(w.getnframes())
nf, full = rd(TMP / "io_full.wav")
check("トラックごと：2本・同じ長さ", len(stems) == 2 and all(rd(x)[0] == nf for x in stems), [x.name for x in stems])
mcp = subprocess.run([str(DAW), "mcp"], env=ENV, capture_output=True, text=True, encoding="utf-8", input="\n".join(json.dumps(m, ensure_ascii=False) for m in [
    {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18"}},
    {"jsonrpc": "2.0", "method": "notifications/initialized"},
    {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
    {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "daw", "arguments": {"args": ["add-notes", "--track", "メロ", "--melody", "A4/1", "--at", "3:1"]}}},
    {"jsonrpc": "2.0", "id": 4, "method": "tools/call", "params": {"name": "daw", "arguments": {"args": ["remove-track", "--track", "ない"]}}},
]) + "\n", timeout=60)
res = [json.loads(l) for l in mcp.stdout.splitlines() if l.strip()]
check("MCP：初期化と道具の一覧", len(res) == 4 and [t["name"] for t in res[1]["result"]["tools"]] == ["daw", "screenshot"], mcp.stdout[:300])
check("MCP：コマンドが動き、エラーはエラーで返る", res[2]["result"]["isError"] is False and res[3]["result"]["isError"] is True and any(n["pitch"] == 69 for c in track(state(), "メロ")["clips"] for n in c["notes"]), res[2:])

print()
print("すべて OK" if not failures else f"NG {len(failures)}件: {', '.join(failures)}")
sys.exit(1 if failures else 0)
