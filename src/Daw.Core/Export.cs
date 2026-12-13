using System.IO;
using System.Text;

namespace Tekuteku.Daw;

public static class WavWriter
{
    /// <summary>16ビット・ステレオの WAV を書く。</summary>
    public static void Write(string path, float[] interleaved, int sampleRate = Synth.SampleRate)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = interleaved.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(sampleRate); w.Write(sampleRate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (float f in interleaved) w.Write((short)Math.Round(Math.Clamp(f, -1f, 1f) * 32767));
    }
}

public static class MidiWriter
{
    const int Ppq = 480;

    /// <summary>標準 MIDI ファイル（フォーマット1）を書く。</summary>
    public static void Write(string path, Project p)
    {
        var chunks = new List<byte[]>();

        var meta = new MemoryStream();
        Meta(meta, 0, 0x03, Encoding.UTF8.GetBytes(p.Title));
        int us = (int)Math.Round(60_000_000 / p.Bpm);
        Meta(meta, 0, 0x51, [(byte)(us >> 16), (byte)(us >> 8), (byte)us]);
        Meta(meta, 0, 0x58, [(byte)p.TimeSig[0], (byte)Math.Log2(p.TimeSig[1]), 24, 8]);
        Meta(meta, 0, 0x2F, []);
        chunks.Add(meta.ToArray());

        int nextCh = 0;
        foreach (var t in p.Tracks)
        {
            int ch;
            if (t.Instrument == "drums") ch = 9;
            else { ch = nextCh % 16; if (ch == 9) ch = ++nextCh % 16; nextCh++; }

            var ms = new MemoryStream();
            Meta(ms, 0, 0x03, Encoding.UTF8.GetBytes(t.Name));
            if (ch != 9)
            {
                int program = t.Instrument switch { "piano" => 0, "bass" => 33, "pad" => 88, "sine" => 79, _ => 80 };
                VarLen(ms, 0); ms.WriteByte((byte)(0xC0 | ch)); ms.WriteByte((byte)program);
            }
            // (時刻, 0=オフ 1=オン, 高さ, 強さ)。同じ時刻ではオフを先に出す
            var ev = new List<(int tick, int on, int pitch, int vel)>();
            foreach (var n in t.Notes)
            {
                int s = (int)Math.Round(n.Start * Ppq), e = Math.Max(s + 1, (int)Math.Round(n.End * Ppq));
                ev.Add((s, 1, n.Pitch, n.Velocity));
                ev.Add((e, 0, n.Pitch, 0));
            }
            int last = 0;
            foreach (var (tick, on, pitch, vel) in ev.OrderBy(x => x.tick).ThenBy(x => x.on))
            {
                VarLen(ms, tick - last); last = tick;
                ms.WriteByte((byte)((on == 1 ? 0x90 : 0x80) | ch)); ms.WriteByte((byte)pitch); ms.WriteByte((byte)vel);
            }
            Meta(ms, 0, 0x2F, []);
            chunks.Add(ms.ToArray());
        }

        using var w = new BinaryWriter(File.Create(path));
        w.Write("MThd"u8); Be32(w, 6); Be16(w, 1); Be16(w, chunks.Count); Be16(w, Ppq);
        foreach (var c in chunks) { w.Write("MTrk"u8); Be32(w, c.Length); w.Write(c); }
    }

    static void Be32(BinaryWriter w, int v) => w.Write([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
    static void Be16(BinaryWriter w, int v) => w.Write([(byte)(v >> 8), (byte)v]);

    static void VarLen(Stream s, int v)
    {
        var stack = new Stack<byte>();
        stack.Push((byte)(v & 0x7F));
        while ((v >>= 7) > 0) stack.Push((byte)((v & 0x7F) | 0x80));
        foreach (byte b in stack) s.WriteByte(b);
    }

    static void Meta(Stream s, int delta, byte type, byte[] data)
    {
        VarLen(s, delta); s.WriteByte(0xFF); s.WriteByte(type); VarLen(s, data.Length); s.Write(data);
    }
}
