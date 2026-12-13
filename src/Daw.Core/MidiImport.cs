using System.IO;
using NAudio.Midi;

namespace Tekuteku.Daw;

/// <summary>標準 MIDI ファイルを読む。位置はすべて拍（4分音符＝1）。</summary>
public static class MidiReader
{
    public record MidiNote(int Pitch, double Start, double Length, int Velocity);
    public record Part(string Name, string Instrument, bool Drums, List<MidiNote> Notes);
    public record Song(List<Part> Parts, List<(double Beat, double Bpm)> Tempos, List<(double Beat, int Num, int Den)> TimeSigs, List<(double Beat, string Name)> Markers, double End);

    public static Song Read(string path)
    {
        MidiFile mf;
        try { mf = new MidiFile(path, false); }
        catch (Exception e) when (e is FormatException or IOException or InvalidDataException or ArgumentException or EndOfStreamException)
        {
            throw new DawException(Loc.T("err.midiRead", Path.GetFileName(path), e.Message));
        }
        double ppq = mf.DeltaTicksPerQuarterNote;
        if (ppq <= 0) throw new DawException(Loc.T("err.midiRead", Path.GetFileName(path), "SMPTE"));
        double B(long tick) => Math.Round(tick / ppq * 960) / 960;   // 1/960 拍にそろえる

        var tempos = new List<(double, double)>();
        var sigs = new List<(double, int, int)>();
        var markers = new List<(double, string)>();
        var parts = new List<Part>();
        double end = 0;

        for (int ti = 0; ti < mf.Tracks; ti++)
        {
            string? trackName = null;
            // チャンネルごとに分ける（フォーマット0の曲は1本に全部の楽器が入っている）
            var byCh = new SortedDictionary<int, (List<MidiNote> Notes, int Program)>();
            foreach (var ev in mf.Events[ti])
            {
                switch (ev)
                {
                    case TempoEvent te when te.MicrosecondsPerQuarterNote > 0:
                        tempos.Add((B(te.AbsoluteTime), Math.Round(60_000_000.0 / te.MicrosecondsPerQuarterNote, 2)));
                        break;
                    case TimeSignatureEvent ts:
                        sigs.Add((B(ts.AbsoluteTime), ts.Numerator, 1 << ts.Denominator));
                        break;
                    case TextEvent tx when tx.MetaEventType == MetaEventType.SequenceTrackName:
                        trackName ??= Decode(tx.Data).Trim();
                        break;
                    case TextEvent tx when tx.MetaEventType is MetaEventType.Marker or MetaEventType.CuePoint && Decode(tx.Data).Trim().Length > 0:
                        markers.Add((B(tx.AbsoluteTime), Decode(tx.Data).Trim()));
                        break;
                    case PatchChangeEvent pc:
                        if (!byCh.TryGetValue(pc.Channel, out var cur)) cur = ([], -1);
                        if (cur.Program < 0) byCh[pc.Channel] = (cur.Notes, pc.Patch);
                        break;
                    case NoteOnEvent on when on.Velocity > 0 && on.OffEvent != null:
                    {
                        if (!byCh.TryGetValue(on.Channel, out var c)) byCh[on.Channel] = c = ([], -1);
                        double s = B(on.AbsoluteTime), e = B(on.OffEvent.AbsoluteTime);
                        double len = Math.Max(e - s, 1 / 32.0);
                        c.Notes.Add(new MidiNote(on.NoteNumber, s, len, Math.Clamp(on.Velocity, 1, 127)));
                        end = Math.Max(end, s + len);
                        break;
                    }
                }
            }
            foreach (var (ch, (chNotes, program)) in byCh)
            {
                if (chNotes.Count == 0) continue;
                var notes = chNotes;
                bool drums = ch == 10;   // NAudio のチャンネルは1から数える
                string inst = drums ? "drums" : Instrument(Math.Max(program, 0));
                string name = trackName is { Length: > 0 } ? trackName : drums ? Loc.T("track.drums") : Loc.T("track.midi", parts.Count + 1);
                if (byCh.Count(x => x.Value.Notes.Count > 0) > 1 && trackName is { Length: > 0 }) name = $"{trackName} {ch}";
                if (drums) notes = notes.Select(n => n with { Pitch = DrumPitch(n.Pitch) }).ToList();
                parts.Add(new Part(name, inst, drums, notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch).ToList()));
            }
        }
        if (parts.Count == 0) throw new DawException(Loc.T("err.midiEmpty", Path.GetFileName(path)));
        return new Song(parts,
            tempos.GroupBy(t => t.Item1).Select(g => g.Last()).OrderBy(t => t.Item1).ToList(),
            sigs.GroupBy(t => t.Item1).Select(g => g.Last()).OrderBy(t => t.Item1).ToList(),
            markers.OrderBy(m => m.Item1).ToList(), end);
    }

    /// <summary>MIDI の文字：UTF-8 として読めればそれ、読めなければ Shift-JIS（日本の古い MIDI に多い）。</summary>
    static string Decode(byte[] data)
    {
        try { return new System.Text.UTF8Encoding(false, true).GetString(data); }
        catch (System.Text.DecoderFallbackException) { }
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(932, System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback).GetString(data);
        }
        catch (Exception e) when (e is System.Text.DecoderFallbackException or ArgumentException or NotSupportedException) { }
        return System.Text.Encoding.Latin1.GetString(data);
    }

    /// <summary>General MIDI の音色番号から、近い内蔵の音色を選ぶ。</summary>
    public static string Instrument(int program) => program switch
    {
        <= 3 => "piano",
        <= 7 => "epiano",
        <= 15 => "bell",
        <= 23 => "organ",
        <= 31 => "pluck",
        <= 37 => "bass",
        <= 39 => "subbass",
        <= 55 => "strings",
        <= 63 => "brass",
        <= 79 => "lead",
        <= 87 => "lead",
        <= 95 => "pad",
        _ => "pad",
    };

    /// <summary>ドラムの番号を、内蔵のドラムにある音へ寄せる。</summary>
    public static int DrumPitch(int p) => p switch
    {
        35 or 36 => 36,
        37 => 37,
        38 or 40 => 38,
        39 => 39,
        42 or 44 => 42,
        46 => 46,
        41 or 43 => 43,
        45 or 47 => 47,
        48 or 50 => 50,
        49 or 52 or 55 or 57 => 49,
        51 or 53 or 59 => 51,
        _ => p < 36 ? 36 : 42,
    };
}
