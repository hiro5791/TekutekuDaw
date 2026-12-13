"""テスト用の小さな SoundFont（.sf2）を作る。ダウンロードせずに SoundFont の読み込みと演奏を確かめるため。

音色：
  0:0   Test Sine    … A4（440Hz）のサイン波をループ。離したあと約0.25秒で消える
  0:1   Test Muffled … 同じ波形を 500Hz 前後のフィルターで丸めたもの
  128:0 Test Kit     … C2〜D2 に雑音（ドラム）。ループしない

  python tests/make_test_sf2.py <出力先.sf2>
"""
import math
import struct
import sys


def chunk(cid, data):
    pad = b"\0" if len(data) % 2 else b""
    return cid.encode() + struct.pack("<I", len(data)) + data + pad


def lst(kind, *chunks):
    body = kind.encode() + b"".join(chunks)
    return b"LIST" + struct.pack("<I", len(body)) + body


def name20(s):
    return s.encode()[:19].ljust(20, b"\0")


def build():
    rate = 44000                        # 440Hz がちょうど100サンプルで1周する
    sine = [int(12000 * math.sin(2 * math.pi * i / 100)) for i in range(4400)]
    import random
    rnd = random.Random(1)
    noise = [int(14000 * (rnd.random() * 2 - 1) * math.exp(-i / 3000)) for i in range(8800)]
    pad = [0] * 46
    data = sine + pad + noise + pad
    smpl = struct.pack(f"<{len(data)}h", *data)
    s0, e0 = 0, len(sine)
    s1, e1 = len(sine) + 46, len(sine) + 46 + len(noise)

    shdr = b""
    shdr += name20("sine") + struct.pack("<IIIIIBbHH", s0, e0, s0, e0, rate, 69, 0, 0, 1)
    shdr += name20("noise") + struct.pack("<IIIIIBbHH", s1, e1, s1, e1 - 1, rate, 60, 0, 0, 1)
    shdr += name20("EOS") + struct.pack("<IIIIIBbHH", 0, 0, 0, 0, 0, 0, 0, 0, 0)

    def gen(oper, amount):
        return struct.pack("<Hh", oper, amount)

    def rng(oper, lo, hi):
        return struct.pack("<HBB", oper, lo, hi)

    # 楽器：0=sine（ループ・余韻）、1=sine（フィルター）、2=kit
    igens = [
        [gen(54, 1), gen(38, -2400), gen(53, 0)],
        [gen(54, 1), gen(38, -2400), gen(8, 7700), gen(53, 0)],     # 8.176*2^(7700/1200) ≒ 690Hz
        [rng(43, 36, 38), gen(54, 0), gen(53, 1)],
    ]
    inst, ibag, igen = b"", b"", b""
    gi = 0
    for k, gens in enumerate(igens):
        inst += name20(f"inst{k}") + struct.pack("<H", k)
        ibag += struct.pack("<HH", gi, 0)
        for g in gens:
            igen += g
            gi += 1
    inst += name20("EOI") + struct.pack("<H", len(igens))
    ibag += struct.pack("<HH", gi, 0)
    igen += struct.pack("<HH", 0, 0)

    presets = [("Test Sine", 0, 0, 0), ("Test Muffled", 1, 0, 1), ("Test Kit", 0, 128, 2)]
    phdr, pbag, pgen = b"", b"", b""
    for k, (nm, pr, bank, ins) in enumerate(presets):
        phdr += name20(nm) + struct.pack("<HHHIII", pr, bank, k, 0, 0, 0)
        pbag += struct.pack("<HH", k, 0)
        pgen += gen(41, ins)
    phdr += name20("EOP") + struct.pack("<HHHIII", 0, 0, len(presets), 0, 0, 0)
    pbag += struct.pack("<HH", len(presets), 0)
    pgen += struct.pack("<HH", 0, 0)
    mod = b"\0" * 10

    info = lst("INFO", chunk("ifil", struct.pack("<HH", 2, 1)), chunk("isng", b"EMU8000\0"), chunk("INAM", b"Tekuteku test\0"))
    sdta = lst("sdta", chunk("smpl", smpl))
    pdta = lst("pdta", chunk("phdr", phdr), chunk("pbag", pbag), chunk("pmod", mod), chunk("pgen", pgen),
               chunk("inst", inst), chunk("ibag", ibag), chunk("imod", mod), chunk("igen", igen), chunk("shdr", shdr))
    body = b"sfbk" + info + sdta + pdta
    return b"RIFF" + struct.pack("<I", len(body)) + body


if __name__ == "__main__":
    out = sys.argv[1] if len(sys.argv) > 1 else "test.sf2"
    with open(out, "wb") as f:
        f.write(build())
    print(out)
