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

    static int Tick(double beat) => (int)Math.Round(beat * Ppq);

    /// <summary>標準 MIDI ファイル（フォーマット1）を書く。テンポ・拍子・マーカーの変化も入れる。</summary>
    public static void Write(string path, Project p)
    {
        var chunks = new List<byte[]>();

        // 1本目：曲名・テンポ・拍子・マーカー
        var meta = new List<(int tick, int order, byte type, byte[] data)>
        {
            (0, 0, 0x03, Encoding.UTF8.GetBytes(p.Title)),
        };
        void AddTempo(double beat, double bpm)
        {
            int us = (int)Math.Round(60_000_000 / bpm);
            meta.Add((Tick(beat), 1, 0x51, [(byte)(us >> 16), (byte)(us >> 8), (byte)us]));
        }
        AddTempo(0, p.Bpm);
        foreach (var t in p.Tempos) AddTempo(t.Beat, t.Bpm);
        int prevNum = 0, prevDen = 0;
        foreach (var b in p.Bars(Math.Max(p.LengthBeats, p.NotesEnd)))
        {
            if (b.Num == prevNum && b.Den == prevDen) continue;
            meta.Add((Tick(b.Start), 1, 0x58, [(byte)b.Num, (byte)Math.Log2(b.Den), 24, 8]));
            prevNum = b.Num; prevDen = b.Den;
        }
        foreach (var m in p.Markers) meta.Add((Tick(m.Start), 2, 0x06, Encoding.UTF8.GetBytes(m.Name)));
        var ms0 = new MemoryStream();
        int last0 = 0;
        foreach (var (tick, _, type, data) in meta.OrderBy(x => x.tick).ThenBy(x => x.order))
        {
            Meta(ms0, tick - last0, type, data);
            last0 = tick;
        }
        Meta(ms0, 0, 0x2F, []);
        chunks.Add(ms0.ToArray());

        int nextCh = 0;
        foreach (var t in p.Tracks)
        {
            int ch;
            if (t.IsDrums) ch = 9;
            else { ch = nextCh % 16; if (ch == 9) ch = ++nextCh % 16; nextCh++; }

            var ms = new MemoryStream();
            Meta(ms, 0, 0x03, Encoding.UTF8.GetBytes(t.Name));
            if (ch != 9)
            {
                // General MIDI の音色番号（SoundFont はその番号とバンクをそのまま）
                int program = t.Instrument switch
                {
                    "sf2" => t.Source?.Preset ?? 0,
                    "piano" => 0, "epiano" => 4, "organ" => 16, "pluck" => 25, "bass" => 33, "subbass" => 38,
                    "strings" => 48, "brass" => 61, "pad" => 88, "bell" => 14, "sine" => 79, "sample" => 0, _ => 80,
                };
                if (t.Instrument == "sf2" && (t.Source?.Bank ?? 0) is > 0 and < 128)
                {
                    VarLen(ms, 0); ms.WriteByte((byte)(0xB0 | ch)); ms.WriteByte(0); ms.WriteByte((byte)t.Source!.Bank);
                }
                VarLen(ms, 0); ms.WriteByte((byte)(0xC0 | ch)); ms.WriteByte((byte)Math.Clamp(program, 0, 127));
            }
            // (時刻, 0=オフ 1=オン, 高さ, 強さ)。同じ時刻ではオフを先に出す
            var ev = new List<(int tick, int on, int pitch, int vel)>();
            foreach (var n in t.Sounding(pedal: false))
            {
                int s = Tick(n.Start), e = Math.Max(s + 1, Tick(n.Start + n.Length));
                ev.Add((s, 1, n.Pitch, n.Velocity));
                ev.Add((e, 0, n.Pitch, 0));
            }
            // ペダルはコントロールチェンジ64（踏む 127・離す 0）。on=-1 で表し、同じ時刻では音より先に離す
            foreach (var r in t.Pedal ?? [])
            {
                ev.Add((Tick(r.Start), 2, 64, 127));
                ev.Add((Tick(r.End), -1, 64, 0));
            }
            int last = 0;
            foreach (var (tick, on, pitch, vel) in ev.OrderBy(x => x.tick).ThenBy(x => x.on))
            {
                VarLen(ms, tick - last); last = tick;
                byte status = (byte)((on is -1 or 2 ? 0xB0 : on == 1 ? 0x90 : 0x80) | ch);
                ms.WriteByte(status); ms.WriteByte((byte)pitch); ms.WriteByte((byte)vel);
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

/// <summary>音のファイルを書く。拡張子で形式を選ぶ（.wav／.mp3）。</summary>
public static class AudioWriter
{
    public static readonly int[] Bitrates = [128, 192, 256, 320];

    public static void Write(string path, float[] interleaved, int bitrate = 192)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        if (Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase)) WriteMp3(path, interleaved, bitrate);
        else WavWriter.Write(path, interleaved);
    }

    /// <summary>Windows に入っている MP3 のエンコーダー（Media Foundation）で書く。</summary>
    static void WriteMp3(string path, float[] interleaved, int bitrate)
    {
        var pcm = new byte[interleaved.Length * 2];
        for (int i = 0; i < interleaved.Length; i++)
        {
            short v = (short)Math.Round(Math.Clamp(interleaved[i], -1f, 1f) * 32767);
            pcm[2 * i] = (byte)v; pcm[2 * i + 1] = (byte)(v >> 8);
        }
        try
        {
            NAudio.MediaFoundation.MediaFoundationApi.Startup();
            using var src = new NAudio.Wave.RawSourceWaveStream(new MemoryStream(pcm), new NAudio.Wave.WaveFormat(Synth.SampleRate, 16, 2));
            NAudio.Wave.MediaFoundationEncoder.EncodeToMp3(src, path, bitrate * 1000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            throw new DawException(Loc.T("err.mp3", e.Message));
        }
    }
}

/// <summary>トラックごとの書き出し（ステム）。どのファイルも同じ長さで、頭がそろう。</summary>
public static class StemExport
{
    /// <summary>書いたファイルのパスを返す。ミュートしているトラックは書かない。</summary>
    public static List<string> Write(Project p, string dir, string ext, int bitrate = 192)
    {
        Directory.CreateDirectory(dir);
        var paths = new List<string>();
        var tracks = p.Tracks.Where(t => !t.Mute).ToList();
        int len = Synth.Render(p).Length;   // 曲全体の書き出しと同じ長さにそろえる（後ろの無音を切った長さ）
        for (int i = 0; i < tracks.Count; i++)
        {
            var q = ProjectIO.FromJson(ProjectIO.ToJson(p, false));
            q.BaseDir = p.BaseDir;
            foreach (var t in q.Tracks) { t.Solo = false; t.Mute = t.Id != tracks[i].Id; }
            string name = string.Concat(tracks[i].Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string path = Path.Combine(dir, $"{i + 1:00} {name}{ext}");
            var buf = Synth.Render(q, trim: false);
            AudioWriter.Write(path, buf.Length > len ? buf[..len] : buf, bitrate);
            paths.Add(path);
        }
        return paths;
    }
}
