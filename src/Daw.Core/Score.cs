using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml;

namespace Tekuteku.Daw;

// 楽譜（五線譜）。曲のデータから小節・音符・休符を組み立て、MusicXML で書き出し、画面と印刷に描く。
// 2026-12-19 ゆか「楽譜で書き出す機能を足してください」「楽譜を表示する機能も足して下さい」。
// 単位は4分音符＝24。音の位置と長さは、32分音符・各種の3連符の刻みに合わせる。ピアノなどは大譜表、重なる音は2声部、強弱も書く。ドラムはドラム譜で書く。

public enum ClefKind { Treble, Bass, Percussion }

public sealed class ScoreNote
{
    public int Midi, Step, Alter, Octave;   // Step：C=0 D=1 … B=6（ドラムは五線の上の位置）
    public bool TieStart, TieStop;
    /// <summary>付ける臨時記号（null は付けない。-1 フラット、0 ナチュラル、1 シャープ）</summary>
    public int? Accidental;
    /// <summary>× の形の符頭（ハイハット・シンバルなど）</summary>
    public bool XHead;
    /// <summary>奏法（staccato・accent・tenuto）。音の最初の部分にだけ付ける</summary>
    public string? Art;
    public int Diatonic => Octave * 7 + Step;
}

public sealed class ScoreEvent
{
    public int Start, Dur;       // 小節の頭からの位置と長さ（4分音符＝24）
    public int Type;             // 点の無い長さ（32分音符いくつ分か）：32 全・16 2分・8 4分・4 8分・2 16分・1 32分
    public bool Dot;
    public bool FullBar;         // 小節まるごとの休符
    public int Voice = 1;        // 声部：1 上（符幹が上）、2 下（符幹が下）
    /// <summary>3連符のまとまり（0 は3連符でない。同じ番号が1つのまとまり）</summary>
    public int Tuplet;
    public bool TupletStart, TupletStop;
    /// <summary>スラーの始まりと終わり</summary>
    public bool SlurStart, SlurStop;
    public List<ScoreNote> Notes = [];
    public string? Art => Notes.Select(n => n.Art).FirstOrDefault(a => a != null);
    public bool IsRest => Notes.Count == 0;
}

public sealed class ScoreMeasure
{
    public int Bar;              // 1 から
    public double StartBeat;
    public int Num, Den, Len;    // Len：小節の長さ（4分音符＝24）
    public bool NewTime;
    public List<ScoreEvent> Events = [];
    /// <summary>この小節で変わる強弱（pp・p・mp・mf・f・ff）と、その位置</summary>
    public string? Dynamic;
    public int DynamicPos;
    /// <summary>ペダルの印（小節の頭からの位置、1 踏む・0 離す・2 踏み直す）</summary>
    public List<(int Pos, int Kind)> Pedals = [];
    public bool TwoVoices => Events.Any(e => e.Voice == 2);
}

public sealed class ScorePart
{
    public string Name = "";
    public ClefKind Clef;
    public bool Drums => Clef == ClefKind.Percussion;
    /// <summary>大譜表の上の段なら 1、下の段なら 2、1段だけなら 0</summary>
    public int Staff;
    public List<ScoreMeasure> Measures = [];
}

public sealed class Score
{
    /// <summary>4分音符の長さ。32分音符（3）と3連符（16分の3連＝4、8分の3連＝8、4分の3連＝16、2分の3連＝32）を整数で表せる。</summary>
    public const int Div = 24;

    public string Title = "";
    public int Fifths;
    public bool Minor;
    public double Bpm;
    /// <summary>小節ごとの調（転調があれば途中で変わる）</summary>
    public List<(int Fifths, bool Minor)> Keys = [];
    public bool NewKey(int mi) => mi > 0 && mi < Keys.Count && Keys[mi].Fifths != Keys[mi - 1].Fifths;
    public List<ScorePart> Parts = [];
    /// <summary>小節ごとのコード（小節の頭からの位置、名前）</summary>
    public List<List<(int Pos, string Name)>> Chords = [];
    /// <summary>小節の頭のマーカー</summary>
    public List<string?> Markers = [];
    /// <summary>小節ごとのテンポの変化（位置、BPM）</summary>
    public List<List<(int Pos, double Bpm)>> Tempos = [];
    public int MeasureCount => Parts.Count > 0 ? Parts[0].Measures.Count : 0;

    static int Exact(double beat) => (int)Math.Round(beat * Div);

    /// <summary>楽譜にするトラック：オーディオ以外の、音のあるトラック（ドラムはドラム譜で書く）。</summary>
    public static List<Track> ScoreTracks(Project p)
    {
        var list = p.Tracks.Where(t => !t.IsAudio && t.Placed().Any()).ToList();
        if (list.Count == 0 && p.Tracks.FirstOrDefault(t => !t.IsAudio && !t.IsDrums) is { } first) list.Add(first);
        return list;
    }

    public static Score Build(Project p)
    {
        var s = new Score { Title = p.Title, Bpm = p.Bpm };
        (s.Fifths, s.Minor) = KeyFifths(p.Key);
        var tracks = ScoreTracks(p);
        double end = Math.Max(p.NotesEnd, p.Chords.Count > 0 ? p.Chords.Max(c => c.Start + c.Length) : 0);
        var bars = p.Bars(Math.Max(end - 1e-6, 0)).ToList();
        if (bars.Count == 0) bars = p.Bars(0).ToList();

        foreach (var b in bars)
        {
            int bs = Exact(b.Start), len = Len(b);
            s.Keys.Add(KeyFifths(p.KeyAt(b.Start)));
            s.Chords.Add(p.Chords.Where(c => Exact(c.Start) >= bs && Exact(c.Start) < bs + len).OrderBy(c => c.Start)
                .Select(c => (Exact(c.Start) - bs, c.Name)).ToList());
            s.Markers.Add(p.Markers.Where(m => Exact(m.Start) == bs).Select(m => m.Name).FirstOrDefault());
            s.Tempos.Add(p.Tempos.Where(t => Exact(t.Beat) >= bs && Exact(t.Beat) < bs + len && t.Beat > 1e-9).OrderBy(t => t.Beat)
                .Select(t => (Exact(t.Beat) - bs, t.Bpm)).ToList());
        }
        var chords = p.Chords.Select(c => (S: Exact(c.Start), E: Exact(c.Start + c.Length), c.Name)).ToList();
        var fifths = s.Keys.Select(k => k.Fifths).ToArray();
        foreach (var t in tracks) s.Parts.AddRange(BuildTrack(t, bars, fifths, chords));
        if (s.Parts.Count == 0) s.Parts.AddRange(BuildTrack(new Track { Name = "" }, bars, fifths, chords));
        return s;
    }

    static int Len(BarInfo b) => Math.Max(1, (int)Math.Round(b.Length * Div));

    /// <summary>刻みの区間。G：刻み（4分音符＝24）、Glen：3連符のまとまりの長さ（0 は3連符でない）。</summary>
    readonly record struct Region(int S, int E, int G, int Glen);

    const double Tol = 0.5;   // ぴったり合うとみなすずれ（4分音符＝24 で 0.5、約50分の1拍）

    static bool Fits(IEnumerable<double> us, double unit) => us.All(u => Math.Abs(u - Math.Round(u / unit) * unit) <= Tol);

    /// <summary>
    /// 刻みを決める。まず、2拍・4拍に3つの3連符（4分の3連・2分の3連）がぴったり合う所を探し、残りは拍ごとに、
    /// 16分音符・8分の3連・16分の3連・32分音符のうち、どの音もぴったり合ういちばん粗い刻みを選ぶ。
    /// どれにもぴったり合わない拍（鍵盤で録った少しずれた音など）は16分音符に寄せる。
    /// </summary>
    static List<Region> Regions(List<double> points, List<BarInfo> bars)
    {
        var us = points.Select(x => x * Div).OrderBy(u => u).ToArray();
        IEnumerable<double> Inside(int a, int z) => us.Where(u => u > a + Tol && u < z - Tol).Select(u => u - a);
        var r = new List<Region>();
        foreach (var b in bars)
        {
            int bs = Exact(b.Start), be = bs + Len(b);
            var claimed = new List<Region>();
            if (b.Den <= 4)
                foreach (int span in new[] { 4, 2 })
                    for (int a = bs; a + span * Div <= be; a += Div)
                    {
                        int z = a + span * Div;
                        if (claimed.Any(c => c.S < z && a < c.E)) continue;
                        var ins = Inside(a, z).ToList();
                        int unit = span * Div / 3;
                        if (ins.Count == 0 || !Fits(ins, unit) || Fits(ins, 3)) continue;
                        claimed.Add(new Region(a, z, unit, span * Div));
                    }
            for (int a = bs; a < be; a += Div)
            {
                int z = Math.Min(a + Div, be);
                if (claimed.Any(c => c.S <= a && a < c.E)) continue;
                var ins = Inside(a, z).ToList();
                Region reg = ins.Count == 0 || Fits(ins, 6) ? new(a, z, 6, 0)
                    : z - a == Div && Fits(ins, 8) ? new(a, z, 8, Div)
                    : z - a == Div && Fits(ins, 4) ? new(a, z, 4, Div / 2)
                    : Fits(ins, 3) ? new(a, z, 3, 0)
                    : new(a, z, 6, 0);
                claimed.Add(reg);
            }
            r.AddRange(claimed.OrderBy(c => c.S));
        }
        return r;
    }

    static Region RegionAt(List<Region> rs, int u)
    {
        foreach (var r in rs) if (u >= r.S && u < r.E) return r;
        return rs.Count > 0 && u >= rs[^1].E ? new Region(rs[^1].E, int.MaxValue, 6, 0) : new Region(0, int.MaxValue, 6, 0);
    }

    static int Snap(List<Region> rs, double beat)
    {
        double u = beat * Div;
        var r = RegionAt(rs, (int)Math.Floor(u + Tol));
        return r.S + (int)Math.Round((u - r.S) / r.G) * r.G;
    }

    static readonly int[] DrumFeet = [35, 36, 44];

    /// <summary>トラック1本を、1段（または大譜表の2段）の楽譜にする。</summary>
    static List<ScorePart> BuildTrack(Track t, List<BarInfo> bars, int[] fifths, List<(int S, int E, string Name)> chords)
    {
        bool drums = t.IsDrums;
        var raw = t.Placed().Select(n => (S: n.Start, E: n.End, P: n.Pitch, V: n.Velocity, A: n.Note.Art, L: n.Note.Slur)).ToList();
        if (drums)
        {
            // ドラムは打った瞬間が大事なので、同じ声部（手・足）で次に打つまで（長くても次の拍の頭まで）の長さで書く
            raw = raw.Select(n =>
            {
                bool foot = DrumFeet.Contains(n.P);
                double next = raw.Where(o => DrumFeet.Contains(o.P) == foot && o.S > n.S + 1e-6).Select(o => o.S).DefaultIfEmpty(double.MaxValue).Min();
                return (n.S, Math.Min(next, Math.Floor(n.S + 1e-6) + 1), n.P, n.V, n.A, n.L);
            }).ToList();
        }
        var regions = Regions(raw.SelectMany(n => new[] { n.S, n.E }).ToList(), bars);

        // 音を刻みに合わせ、同じ高さで重なる音はつなげる
        var iv = new List<(int S, int E, int P, int V, string? A, bool L)>();
        foreach (var grp in raw.GroupBy(n => n.P))
        {
            var list = grp.Select(n => { int a = Snap(regions, n.S); int z = Snap(regions, n.E); return (S: a, E: Math.Max(a + 3, z), n.V, n.A, n.L); }).OrderBy(x => x.S).ToList();
            int cs = -1, ce = -1, cv = 0; string? ca = null; bool cl = false;
            foreach (var (a, b, v, art, sl) in list)
            {
                if (cs >= 0 && a < ce) { ce = Math.Max(ce, b); cl |= sl; continue; }
                if (cs >= 0) iv.Add((cs, ce, grp.Key, cv, ca, cl));
                cs = a; ce = b; cv = v; ca = art; cl = sl;
            }
            if (cs >= 0) iv.Add((cs, ce, grp.Key, cv, ca, cl));
        }
        // 次の音に少しだけかかっている音（なめらかに弾いて録った音など）は、次の音の頭で切る
        if (!drums)
            for (int i = 0; i < iv.Count; i++)
            {
                var a = iv[i];
                var nexts = iv.Where(b => b.S > a.S && b.S < a.E).Select(b => b.S).ToList();
                if (nexts.Count == 0) continue;
                int cut = nexts.Min();
                if (a.E - cut <= Math.Max(6, (a.E - a.S) / 4)) iv[i] = (a.S, cut, a.P, a.V, a.A, a.L);
            }

        var parts = new List<ScorePart>();
        if (drums)
            parts.Add(BuildStaff(t.Name, ClefKind.Percussion, 0, iv, bars, regions, fifths, chords, true));
        else
        {
            // 音域が広く、真ん中のドより上と下の両方に音が多いトラック（ピアノの両手など）は大譜表（2段）で書く
            int hi = iv.Count(x => x.P >= 60), lo = iv.Count - hi;
            bool grand = iv.Count > 0 && hi >= Math.Max(1, iv.Count * 0.15) && lo >= Math.Max(1, iv.Count * 0.15) && iv.Max(x => x.P) - iv.Min(x => x.P) >= 19;
            if (grand)
            {
                parts.Add(BuildStaff(t.Name, ClefKind.Treble, 1, iv.Where(x => x.P >= 60).ToList(), bars, regions, fifths, chords, false));
                parts.Add(BuildStaff("", ClefKind.Bass, 2, iv.Where(x => x.P < 60).ToList(), bars, regions, fifths, chords, false));
            }
            else
            {
                var clef = iv.Count > 0 && iv.Average(x => x.P) < 57 ? ClefKind.Bass : ClefKind.Treble;
                parts.Add(BuildStaff(t.Name, clef, 0, iv, bars, regions, fifths, chords, false));
            }
        }
        // ペダル：踏む所・離す所・踏み直す所を、いちばん下の段に書く
        if (!drums && t.Pedal is { Count: > 0 } ped)
        {
            var low = parts[^1];
            var rs = ped.OrderBy(r => r.Start).Select(r => (S: Snap(regions, r.Start), E: Snap(regions, r.End))).Where(r => r.E > r.S).ToList();
            var marks = new List<(int Pos, int Kind)>();
            for (int i = 0; i < rs.Count; i++)
            {
                bool change = i > 0 && rs[i - 1].E == rs[i].S;
                marks.Add((rs[i].S, change ? 2 : 1));
                if (!(i + 1 < rs.Count && rs[i + 1].S == rs[i].E)) marks.Add((rs[i].E, 0));
            }
            foreach (var (pos, kind) in marks)
            {
                var m = low.Measures.FirstOrDefault(x => pos >= Exact(x.StartBeat) && pos < Exact(x.StartBeat) + x.Len)
                    ?? (low.Measures.Count > 0 && pos == Exact(low.Measures[^1].StartBeat) + low.Measures[^1].Len ? low.Measures[^1] : null);
                m?.Pedals.Add((pos - Exact(m.StartBeat), kind));
            }
        }
        // 強弱：小節ごとに、その小節で鳴らし始める音の強さ（中央の値）から決め、前の小節と変わったら書く
        var dynSource = parts[0];
        string? prev = null;
        foreach (var m in dynSource.Measures)
        {
            int bs = Exact(m.StartBeat);
            var vs = iv.Where(x => x.S >= bs && x.S < bs + m.Len).OrderBy(x => x.S).ToList();
            if (vs.Count == 0) continue;
            var sorted = vs.Select(x => x.V).OrderBy(v => v).ToList();
            string lv = DynamicName(sorted[sorted.Count / 2]);
            if (lv == prev) continue;
            m.Dynamic = lv; m.DynamicPos = vs[0].S - bs; prev = lv;
        }
        return parts;
    }

    static readonly (string Name, int Vel)[] DynLevels = [("pp", 33), ("p", 49), ("mp", 64), ("mf", 80), ("f", 96), ("ff", 112)];
    public static string DynamicName(int vel) => DynLevels.OrderBy(d => Math.Abs(d.Vel - vel)).First().Name;
    public static int DynamicVelocity(string name) => DynLevels.First(d => d.Name == name).Vel;

    static ScorePart BuildStaff(string name, ClefKind clef, int staff, List<(int S, int E, int P, int V, string? A, bool L)> notes, List<BarInfo> bars,
        List<Region> regions, int[] fifths, List<(int S, int E, string Name)> chords, bool drums)
    {
        var part = new ScorePart { Name = name, Clef = clef, Staff = staff };
        // 声部に分ける：同時に始まり同時に終わる音は和音としてまとめ、長さの違う音が重なるときは下の声部に回す
        var v1 = new List<VNote>();
        var v2 = new List<VNote>();
        if (drums)
            foreach (var n in notes) (DrumFeet.Contains(n.P) ? v2 : v1).Add(new(n.S, n.E, n.P, n.A, n.L));
        else
        {
            var groups = notes.GroupBy(n => (n.S, n.E)).Select(g => (g.Key.S, g.Key.E, Top: g.Max(x => x.P), Ns: g.ToList()))
                .OrderBy(g => g.S).ThenByDescending(g => g.Top).ToList();
            int e1 = int.MinValue, e2 = int.MinValue;
            foreach (var g in groups)
            {
                var vs = g.Ns.Select(x => new VNote(x.S, x.E, x.P, x.A, x.L));
                if (g.S >= e1) { v1.AddRange(vs); e1 = g.E; }
                else if (g.S >= e2) { v2.AddRange(vs); e2 = g.E; }
                else { v1.AddRange(vs); e1 = Math.Max(e1, g.E); }
            }
            if (v2.Count > 0 && v2.Average(x => x.P) > v1.Average(x => x.P)) (v1, v2) = (v2, v1);
        }
        var slur1 = SlurMarks(v1);
        var slur2 = SlurMarks(v2);

        int prevNum = 0, prevDen = 0, tupletId = 0;
        for (int bi = 0; bi < bars.Count; bi++)
        {
            var b = bars[bi];
            int fifthsHere = fifths[bi];
            int bs = Exact(b.Start), len = Len(b), be = bs + len;
            var m = new ScoreMeasure { Bar = b.Bar, StartBeat = b.Start, Num = b.Num, Den = b.Den, Len = len, NewTime = b.Num != prevNum || b.Den != prevDen };
            prevNum = b.Num; prevDen = b.Den;
            AddVoice(m, v1, 1, bs, be, regions, fifthsHere, chords, drums, true, slur1);
            if (v2.Any(x => x.S < be && x.E > bs)) AddVoice(m, v2, 2, bs, be, regions, fifthsHere, chords, drums, false, slur2);
            // 3連符のまとまりに通し番号を振り、始まりと終わりの印を付ける
            foreach (var grp in m.Events.Where(e => e.Tuplet != 0).GroupBy(e => (e.Voice, e.Tuplet)).ToList())
            {
                tupletId++;
                foreach (var e in grp) e.Tuplet = tupletId;
                grp.First().TupletStart = true;
                grp.Last().TupletStop = true;
            }
            if (!drums) MarkAccidentals(m, fifthsHere);
            part.Measures.Add(m);
        }
        return part;
    }

    /// <summary>声部の中の音（位置・終わり・高さ・奏法・スラー）。</summary>
    readonly record struct VNote(int S, int E, int P, string? A, bool L);

    /// <summary>スラーの始まりと終わりの位置。スラーの付いた音から、次に鳴らし始める音までを1本の弧でつなぐ（続けて付いていれば1本にまとめる）。</summary>
    static (HashSet<int> Starts, HashSet<int> Stops) SlurMarks(List<VNote> v)
    {
        var onsets = v.Select(x => x.S).Distinct().OrderBy(x => x).ToList();
        var slur = onsets.Select(o => v.Any(x => x.S == o && x.L)).ToList();
        var starts = new HashSet<int>();
        var stops = new HashSet<int>();
        int i = 0;
        while (i < onsets.Count)
        {
            if (!slur[i]) { i++; continue; }
            int j = i;
            while (j + 1 < onsets.Count && slur[j + 1]) j++;
            int stop = j + 1 < onsets.Count ? j + 1 : j;
            if (stop > i) { starts.Add(onsets[i]); stops.Add(onsets[stop]); }
            i = Math.Max(stop, i + 1);
        }
        return (starts, stops);
    }

    static void AddVoice(ScoreMeasure m, List<VNote> iv, int voice, int bs, int be, List<Region> regions, int fifths,
        List<(int S, int E, string Name)> chords, bool drums, bool fillEmpty, (HashSet<int> Starts, HashSet<int> Stops) slurs)
    {
        int len = be - bs;
        // 区切り：小節の頭と終わり、この小節にかかる音の始まりと終わり
        var cuts = new SortedSet<int> { bs, be };
        foreach (var (a, e, _, _, _) in iv)
        {
            if (a > bs && a < be) cuts.Add(a);
            if (e > bs && e < be) cuts.Add(e);
        }
        var pts = cuts.ToList();
        var segs = new List<(int A, int B, List<(int P, bool TStop, bool TStart, string? Art)> N)>();
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            int a = pts[i], z = pts[i + 1];
            var n = iv.Where(x => x.S <= a && x.E >= z).OrderBy(x => x.P).Select(x => (P: x.P, TStop: x.S < a, TStart: x.E > z, Art: x.A)).ToList();
            if (n.Count == 0 && segs.Count > 0 && segs[^1].N.Count == 0) segs[^1] = (segs[^1].A, z, segs[^1].N);
            else segs.Add((a, z, n));
        }
        if (segs.Count == 1 && segs[0].N.Count == 0)
        {
            if (fillEmpty) m.Events.Add(new ScoreEvent { Start = 0, Dur = len, Type = 32, FullBar = true, Voice = voice });
            return;
        }
        int beat = BeatUnit(m.Num, m.Den);
        foreach (var (a, z, n) in segs)
        {
            var pieces = Split(a, z - a, bs, regions, beat);
            for (int k = 0; k < pieces.Count; k++)
            {
                var pc = pieces[k];
                var ev = new ScoreEvent { Start = pc.Pos - bs, Dur = pc.Dur, Type = pc.Type, Dot = pc.Dot, Tuplet = pc.Tup, Voice = voice };
                if (k == 0 && n.Any(x => !x.TStop))
                {
                    ev.SlurStart = slurs.Starts.Contains(a);
                    ev.SlurStop = slurs.Stops.Contains(a);
                }
                foreach (var (pitch, tstop, tstart, art) in n)
                {
                    // ドラムで次の拍にかかった残りは書かない（休符にする）
                    if (drums && k > 0) continue;
                    var note = new ScoreNote
                    {
                        Midi = pitch,
                        TieStop = !drums && (k > 0 || tstop), TieStart = !drums && (k < pieces.Count - 1 || tstart),
                        Art = k == 0 && !tstop ? art : null,
                    };
                    if (drums) (note.Step, note.Octave, note.XHead) = DrumPlace(pitch);
                    else
                    {
                        int at = pc.Pos;
                        string? chord = chords.Where(c => c.S <= at && at < c.E).Select(c => c.Name).LastOrDefault();
                        int? next = iv.Where(x => x.S >= z && x.S < z + 2 * Div).OrderBy(x => x.S).ThenByDescending(x => x.P).Select(x => (int?)x.P).FirstOrDefault();
                        (note.Step, note.Alter, note.Octave) = Spell(pitch, fifths, chord, n.Count == 1 ? next : null);
                    }
                    if (!ev.Notes.Any(x => x.Diatonic == note.Diatonic && x.XHead == note.XHead)) ev.Notes.Add(note);
                }
                m.Events.Add(ev);
            }
        }
    }

    /// <summary>ドラムの音（General MIDI の番号）を、ドラム譜の五線の位置と符頭の形にする（ト音記号の五線の位置で表す）。</summary>
    public static (int Step, int Octave, bool X) DrumPlace(int midi) => midi switch
    {
        35 or 36 => (3, 4, false),                  // バスドラム：F4
        37 => (0, 5, true),                         // リム（サイドスティック）：C5 の ×
        38 or 40 => (0, 5, false),                  // スネア：C5
        39 => (1, 5, true),                         // クラップ：D5 の ×
        41 => (4, 4, false),                        // ロー・フロアタム：G4
        43 => (5, 4, false),                        // ハイ・フロアタム：A4
        45 => (6, 4, false),                        // ロータム：B4
        47 => (1, 5, false),                        // ロー・ミッドタム：D5
        48 => (2, 5, false),                        // ハイ・ミッドタム：E5
        50 => (3, 5, false),                        // ハイタム：F5
        42 or 46 => (4, 5, true),                   // ハイハット：G5 の ×
        44 => (1, 4, true),                         // ペダルのハイハット：D4 の ×
        49 or 57 => (5, 5, true),                   // クラッシュ：A5 の ×
        52 => (6, 5, true),                         // チャイナ：B5 の ×
        55 => (0, 6, true),                         // スプラッシュ：C6 の ×
        51 or 59 => (3, 5, true),                   // ライド：F5 の ×
        53 => (2, 5, true),                         // ライドのベル：E5 の ×
        54 => (6, 5, true),                         // タンバリン：B5 の ×
        56 => (2, 5, true),                         // カウベル：E5 の ×
        58 or 69 or 70 or 73 or 74 or 75 or 80 or 81 => (1, 6, true),   // そのほかの小物：D6 の ×
        60 or 62 or 65 or 67 or 76 or 78 => (4, 5, false),               // 高い打楽器（ボンゴ・コンガ・ティンバレスなど）：G5
        61 or 63 or 64 or 66 or 68 or 77 or 79 => (2, 5, false),         // 低い打楽器：E5
        71 or 72 => (0, 6, false),                  // ホイッスル：C6
        _ => (2, 4, false),
    };

    /// <summary>ドラムの音の名前（MusicXML の楽器名）。</summary>
    public static string DrumInstrumentName(int midi) => midi switch
    {
        35 => "Acoustic Bass Drum", 36 => "Bass Drum", 37 => "Side Stick", 38 => "Snare", 39 => "Hand Clap", 40 => "Electric Snare",
        41 => "Low Floor Tom", 42 => "Closed Hi-Hat", 43 => "High Floor Tom", 44 => "Pedal Hi-Hat", 45 => "Low Tom", 46 => "Open Hi-Hat",
        47 => "Low-Mid Tom", 48 => "Hi-Mid Tom", 49 => "Crash Cymbal", 50 => "High Tom", 51 => "Ride Cymbal", 52 => "Chinese Cymbal",
        53 => "Ride Bell", 54 => "Tambourine", 55 => "Splash Cymbal", 56 => "Cowbell", 57 => "Crash Cymbal 2", 59 => "Ride Cymbal 2",
        _ => $"Percussion {midi}",
    };

    /// <summary>連桁でまとめる長さ（4分音符＝24）。8分の6拍子などは付点4分で1拍。</summary>
    public static int BeatUnit(int num, int den) => den == 8 && num % 3 == 0 && num > 3 ? 36 : Math.Max(1, 96 / den);

    static readonly (int V, int Type, bool Dot)[] Values =
        [(96, 32, false), (72, 16, true), (48, 16, false), (36, 8, true), (24, 8, false), (18, 4, true), (12, 4, false), (9, 2, true), (6, 2, false), (3, 1, false)];

    /// <summary>長さを書ける音符に分ける。pos は曲の頭からの位置。3連符の区間では、3連符のまとまりごとに区切る。</summary>
    static List<(int Pos, int Dur, int Type, bool Dot, int Tup)> Split(int pos, int len, int bs, List<Region> regions, int beat)
    {
        var r = new List<(int, int, int, bool, int)>();
        while (len > 0)
        {
            var reg = RegionAt(regions, pos);
            if (reg.Glen == 0)
            {
                // 普通の区間：次の3連符の区間の手前までを、書ける音符に分ける
                int lim = len;
                foreach (var t in regions)
                    if (t.Glen > 0 && t.S > pos && t.S < pos + len) { lim = t.S - pos; break; }
                int rel = pos - bs;
                // 付点の音符は、点の無い音符2つ分の区切り（ただし長くても1拍）から始まるときだけ使う（拍の裏から付点8分を始めない）
                var pick = Values.FirstOrDefault(v => v.V <= lim && rel % Math.Min(v.Type * 3 * (v.Dot ? 2 : 1), Math.Max(beat, 1)) == 0);
                if (pick.V == 0) pick = Values.FirstOrDefault(v => v.V <= lim);
                if (pick.V == 0) pick = (lim, 1, false);
                r.Add((pos, pick.V, pick.Type, pick.Dot, 0));
                pos += pick.V; len -= pick.V;
            }
            else
            {
                int gs = reg.S + (pos - reg.S) / reg.Glen * reg.Glen, glen = reg.Glen, g = reg.G;
                int lim = Math.Min(len, gs + glen - pos);
                if (pos == gs && lim == glen)
                    r.Add((pos, glen, glen / 3, false, 0));          // まとまり全体なら3連符にしない（8分の3連3つ分＝4分音符）
                else
                {
                    int d = lim >= 2 * g && (pos - gs) % g == 0 ? 2 * g : Math.Min(g, lim);
                    r.Add((pos, d, Math.Max(1, d / 2), false, gs + 1));   // 3連符の音符は、実際の長さの 3/2 の音符で書く
                }
                int used = r[^1].Item2;
                pos += used; len -= used;
            }
        }
        return r;
    }

    public static (int Fifths, bool Minor) KeyFifths(string key)
    {
        int root; bool minor;
        try { (root, minor) = Scales.Parse(key); } catch (DawException) { return (0, false); }
        int major = minor ? (root + 3) % 12 : root;
        bool flat = key.Contains('b') || key.Contains('♭');
        int[] sharps = [0, 7, 2, 9, 4, 11, 6, 1], flats = [0, 5, 10, 3, 8, 1, 6, 11];
        int si = Array.IndexOf(sharps, major), fi = Array.IndexOf(flats, major);
        if (flat && fi >= 0) return (-fi, minor);
        if (si >= 0) return (si, minor);
        return (-fi, minor);
    }

    static readonly int[] SharpOrder = [3, 0, 4, 1, 5, 2, 6], FlatOrder = [6, 2, 5, 1, 4, 0, 3];

    /// <summary>調号でシャープ・フラットが付く音（C=0 … B=6 ごとの変化）。</summary>
    public static int[] KeyAlters(int fifths)
    {
        var a = new int[7];
        for (int i = 0; i < Math.Min(7, Math.Abs(fifths)); i++)
            a[fifths > 0 ? SharpOrder[i] : FlatOrder[i]] = fifths > 0 ? 1 : -1;
        return a;
    }

    public static IEnumerable<int> KeySigSteps(int fifths) => (fifths > 0 ? SharpOrder : FlatOrder).Take(Math.Min(7, Math.Abs(fifths)));

    static readonly int[] Naturals = [0, 2, 4, 5, 7, 9, 11];

    static (int Step, int Alter, int Octave) SpellAs(int midi, int step)
    {
        int pc = midi % 12, oct = midi / 12 - 1;
        int alter = pc - Naturals[step];
        if (alter > 6) alter -= 12;
        if (alter < -6) alter += 12;
        // B# は1つ下のオクターブ、C♭ は1つ上のオクターブの音名で書く
        int o = oct + (Naturals[step] + alter < 0 ? 1 : Naturals[step] + alter >= 12 ? -1 : 0);
        return (step, alter, o);
    }

    /// <summary>コードの構成音（根音からの半音の数、根音からの音名の数）。</summary>
    static List<(int Semi, int Steps)> ChordTones(string q)
    {
        bool minor = q.StartsWith('m') && !q.StartsWith("maj");
        var t = new List<(int, int)> { (0, 0) };
        if (q.Contains("sus4")) t.Add((5, 3));
        else if (q.Contains("sus2")) t.Add((2, 1));
        else t.Add((minor || q.StartsWith("dim") ? 3 : 4, 2));
        if (q.StartsWith("dim") || q.Contains("b5") || q.Contains("-5")) t.Add((6, 4));
        else if (q.StartsWith("aug") || q.Contains("#5") || q.Contains("+")) t.Add((8, 4));
        else t.Add((7, 4));
        if (q.Contains("dim7")) t.Add((9, 6));
        else if (q.Contains("M7") || q.Contains("maj7") || q.Contains("mM7") || q.Contains("M9")) t.Add((11, 6));
        else if (q.Contains('7') || q.Contains('9') || q.Contains("11") || q.Contains("13")) t.Add((10, 6));
        if (q.Contains('6')) t.Add((9, 5));
        if (q.Contains("b9")) t.Add((1, 1));
        else if (q.Contains("#9")) t.Add((3, 1));
        else if (q.Contains('9')) t.Add((2, 1));
        return t;
    }

    /// <summary>
    /// MIDI の高さを音名（C=0 … B=6）・変化・オクターブにする。調の音は調の書き方で、調に無い音は、
    /// そのときのコードの構成音ならコードに合わせて（E のコードの G# など）、そうでなければ次の音へ上がるならシャープ、下がるならフラットで書く。
    /// </summary>
    public static (int Step, int Alter, int Octave) Spell(int midi, int fifths, string? chord = null, int? next = null)
    {
        int pc = midi % 12;
        var ka = KeyAlters(fifths);
        for (int st = 0; st < 7; st++)
            if ((((Naturals[st] + ka[st]) % 12) + 12) % 12 == pc) return SpellAs(midi, st);
        if (chord != null && Regex.Match(chord.Trim(), @"^([A-G])([#b♯♭]?)([^/]*)") is { Success: true } cm)
        {
            int rs = "CDEFGAB".IndexOf(cm.Groups[1].Value[0]);
            int ra = cm.Groups[2].Value is "#" or "♯" ? 1 : cm.Groups[2].Value is "b" or "♭" ? -1 : 0;
            int rpc = ((Naturals[rs] + ra) % 12 + 12) % 12;
            foreach (var (semi, steps) in ChordTones(cm.Groups[3].Value))
                if ((rpc + semi) % 12 == pc)
                {
                    var sp = SpellAs(midi, (rs + steps) % 7);
                    if (Math.Abs(sp.Alter) <= 1) return sp;
                }
        }
        bool sharp = fifths >= 0;
        if (next is { } nx && nx > midi && nx - midi <= 2) sharp = true;
        else if (next is { } ny && ny < midi && midi - ny <= 2) sharp = false;
        else if (fifths >= 0 && (pc == 10 || pc == 3)) sharp = false;      // 手がかりが無いときは、B♭・E♭ はフラットで
        else if (fifths < 0 && pc == 6) sharp = true;                      // F# はシャープで
        // シャープなら下の音名に #、フラットなら上の音名に ♭
        int step = sharp ? Array.FindLastIndex(Naturals, n => n <= pc) : Array.FindIndex(Naturals, n => n >= pc);
        return SpellAs(midi, step);
    }

    /// <summary>小節の中で、調号やそれまでの臨時記号と違う音に臨時記号を付ける（声部をまたいで、時間の順に見る）。</summary>
    static void MarkAccidentals(ScoreMeasure m, int fifths)
    {
        var ka = KeyAlters(fifths);
        var state = new Dictionary<int, int>();
        foreach (var ev in m.Events.OrderBy(e => e.Start).ThenBy(e => e.Voice))
            foreach (var n in ev.Notes)
            {
                int cur = state.TryGetValue(n.Diatonic, out var c) ? c : ka[n.Step];
                if (n.TieStop && ev.Start == 0) { state[n.Diatonic] = n.Alter; if (cur != n.Alter) n.Accidental = n.Alter; continue; }
                if (n.TieStop) { state[n.Diatonic] = n.Alter; continue; }
                if (cur != n.Alter) n.Accidental = n.Alter;
                state[n.Diatonic] = n.Alter;
            }
    }

    public static string TypeName(int type) => type switch { 32 => "whole", 16 => "half", 8 => "quarter", 4 => "eighth", 2 => "16th", _ => "32nd" };
}

/// <summary>MusicXML（楽譜ソフトの共通の形式）で書き出す。</summary>
public static class MusicXmlWriter
{
    static readonly string[] Steps = ["C", "D", "E", "F", "G", "A", "B"];

    static string I(int v) => v.ToString(CultureInfo.InvariantCulture);

    public static void Write(string path, Project p)
    {
        var s = Score.Build(p);
        // 大譜表の2段は、MusicXML では1つのパートの2つの段にする
        var groups = new List<List<ScorePart>>();
        foreach (var part in s.Parts)
            if (part.Staff == 2 && groups.Count > 0) groups[^1].Add(part);
            else groups.Add([part]);
        var drumIds = groups.Select(g => g[0].Drums
            ? g[0].Measures.SelectMany(m => m.Events).SelectMany(e => e.Notes).Select(n => n.Midi).Distinct().OrderBy(x => x).ToList()
            : []).ToList();

        var set = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var w = XmlWriter.Create(path, set);
        w.WriteStartDocument();
        w.WriteDocType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null);
        w.WriteStartElement("score-partwise");
        w.WriteAttributeString("version", "4.0");
        w.WriteStartElement("work"); w.WriteElementString("work-title", s.Title); w.WriteEndElement();
        w.WriteStartElement("identification");
        w.WriteStartElement("encoding"); w.WriteElementString("software", "Tekuteku DAW"); w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("part-list");
        for (int gi = 0; gi < groups.Count; gi++)
        {
            w.WriteStartElement("score-part"); w.WriteAttributeString("id", $"P{gi + 1}");
            w.WriteElementString("part-name", groups[gi][0].Name);
            foreach (int d in drumIds[gi])
            {
                w.WriteStartElement("score-instrument"); w.WriteAttributeString("id", $"P{gi + 1}-I{d}");
                w.WriteElementString("instrument-name", Score.DrumInstrumentName(d));
                w.WriteEndElement();
            }
            foreach (int d in drumIds[gi])
            {
                w.WriteStartElement("midi-instrument"); w.WriteAttributeString("id", $"P{gi + 1}-I{d}");
                w.WriteElementString("midi-channel", "10");
                w.WriteElementString("midi-unpitched", I(d + 1));
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();

        for (int gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            var first = g[0];
            bool grand = g.Count == 2;
            w.WriteStartElement("part"); w.WriteAttributeString("id", $"P{gi + 1}");
            for (int mi = 0; mi < first.Measures.Count; mi++)
            {
                var m = first.Measures[mi];
                w.WriteStartElement("measure"); w.WriteAttributeString("number", I(m.Bar));
                bool newKey = !first.Drums && s.NewKey(mi);
                if (mi == 0 || m.NewTime || newKey)
                {
                    w.WriteStartElement("attributes");
                    if (mi == 0) w.WriteElementString("divisions", I(Score.Div));
                    if (mi == 0 || newKey)
                    {
                        var (kf, km) = mi < s.Keys.Count ? s.Keys[mi] : (s.Fifths, s.Minor);
                        w.WriteStartElement("key");
                        w.WriteElementString("fifths", I(first.Drums ? 0 : kf));
                        w.WriteElementString("mode", km ? "minor" : "major");
                        w.WriteEndElement();
                    }
                    if (m.NewTime)
                    {
                        w.WriteStartElement("time");
                        w.WriteElementString("beats", I(m.Num));
                        w.WriteElementString("beat-type", I(m.Den));
                        w.WriteEndElement();
                    }
                    if (mi == 0)
                    {
                        if (grand) w.WriteElementString("staves", "2");
                        for (int si = 0; si < g.Count; si++)
                        {
                            w.WriteStartElement("clef");
                            if (grand) w.WriteAttributeString("number", I(si + 1));
                            w.WriteElementString("sign", g[si].Clef switch { ClefKind.Bass => "F", ClefKind.Percussion => "percussion", _ => "G" });
                            if (!g[si].Drums) w.WriteElementString("line", g[si].Clef == ClefKind.Bass ? "4" : "2");
                            w.WriteEndElement();
                        }
                    }
                    w.WriteEndElement();
                }
                if (gi == 0)
                {
                    if (s.Markers[mi] is { } mk)
                    {
                        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
                        w.WriteStartElement("direction-type"); w.WriteElementString("rehearsal", mk); w.WriteEndElement();
                        w.WriteEndElement();
                    }
                    if (mi == 0) Tempo(w, s.Bpm, 0);
                }
                bool firstStream = true;
                for (int si = 0; si < g.Count; si++)
                {
                    var sm = g[si].Measures[mi];
                    foreach (int voice in new[] { 1, 2 })
                    {
                        var evs = sm.Events.Where(e => e.Voice == voice).OrderBy(e => e.Start).ToList();
                        if (evs.Count == 0) continue;
                        if (!firstStream)
                        {
                            w.WriteStartElement("backup"); w.WriteElementString("duration", I(sm.Len)); w.WriteEndElement();
                        }
                        int vno = (grand ? si * 4 : 0) + voice;
                        foreach (var ev in evs)
                        {
                            if (firstStream)
                            {
                                foreach (var (pos, name) in s.Chords[mi].Where(c => gi == 0 && c.Pos >= ev.Start && c.Pos < ev.Start + ev.Dur)) Harmony(w, name, pos - ev.Start);
                                foreach (var (pos, bpm) in s.Tempos[mi].Where(c => gi == 0 && c.Pos >= ev.Start && c.Pos < ev.Start + ev.Dur)) Tempo(w, bpm, pos - ev.Start);
                            }
                            if (voice == 1 && si == 0 && sm.Dynamic is { } dyn && sm.DynamicPos >= ev.Start && sm.DynamicPos < ev.Start + ev.Dur)
                                Dynamic(w, dyn, sm.DynamicPos - ev.Start, grand ? 1 : 0);
                            if (voice == 1)
                                foreach (var (pp, kind) in sm.Pedals.Where(x => x.Pos >= ev.Start && x.Pos < ev.Start + ev.Dur))
                                    Pedal(w, kind, pp - ev.Start, grand ? si + 1 : 0);
                            int staff = grand ? si + 1 : 0;
                            string? inst(ScoreNote n) => first.Drums ? $"P{gi + 1}-I{n.Midi}" : null;
                            if (ev.IsRest) { Note(w, ev, null, false, g[si].Drums, vno, staff, null, sm.TwoVoices); continue; }
                            for (int k = 0; k < ev.Notes.Count; k++) Note(w, ev, ev.Notes[k], k > 0, g[si].Drums, vno, staff, inst(ev.Notes[k]), sm.TwoVoices);
                        }
                        // 小節の終わりちょうどで離すペダル
                        if (voice == 1)
                            foreach (var (_, kind) in sm.Pedals.Where(x => x.Pos >= sm.Len)) Pedal(w, kind, 0, grand ? si + 1 : 0);
                        firstStream = false;
                    }
                }
                if (mi == first.Measures.Count - 1)
                {
                    w.WriteStartElement("barline"); w.WriteAttributeString("location", "right");
                    w.WriteElementString("bar-style", "light-heavy");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    /// <summary>ペダルの印。kind：1 踏む・0 離す・2 踏み直す（離してすぐ踏む）。</summary>
    static void Pedal(XmlWriter w, int kind, int offset, int staff)
    {
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "below");
        foreach (string type in kind == 2 ? new[] { "stop", "start" } : [kind == 1 ? "start" : "stop"])
        {
            w.WriteStartElement("direction-type");
            w.WriteStartElement("pedal"); w.WriteAttributeString("type", type); w.WriteAttributeString("line", "no"); w.WriteEndElement();
            w.WriteEndElement();
        }
        if (offset > 0) w.WriteElementString("offset", I(offset));
        if (staff > 0) w.WriteElementString("staff", I(staff));
        w.WriteStartElement("sound"); w.WriteAttributeString("damper-pedal", kind == 0 ? "no" : "yes"); w.WriteEndElement();
        w.WriteEndElement();
    }

    static void Dynamic(XmlWriter w, string name, int offset, int staff)
    {
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "below");
        w.WriteStartElement("direction-type");
        w.WriteStartElement("dynamics"); w.WriteElementString(name, ""); w.WriteEndElement();
        w.WriteEndElement();
        if (offset > 0) w.WriteElementString("offset", I(offset));
        if (staff > 0) w.WriteElementString("staff", I(staff));
        w.WriteStartElement("sound"); w.WriteAttributeString("dynamics", I((int)Math.Round(Score.DynamicVelocity(name) / 90.0 * 100))); w.WriteEndElement();
        w.WriteEndElement();
    }

    static void Tempo(XmlWriter w, double bpm, int offset)
    {
        string v = Math.Round(bpm, 2).ToString(CultureInfo.InvariantCulture);
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
        w.WriteStartElement("direction-type");
        w.WriteStartElement("metronome");
        w.WriteElementString("beat-unit", "quarter");
        w.WriteElementString("per-minute", v);
        w.WriteEndElement();
        w.WriteEndElement();
        if (offset > 0) w.WriteElementString("offset", I(offset));
        w.WriteStartElement("sound"); w.WriteAttributeString("tempo", v); w.WriteEndElement();
        w.WriteEndElement();
    }

    static void Note(XmlWriter w, ScoreEvent ev, ScoreNote? n, bool chord, bool drums, int voice, int staff, string? instrument, bool twoVoices)
    {
        w.WriteStartElement("note");
        if (chord) w.WriteElementString("chord", "");
        if (n == null)
        {
            w.WriteStartElement("rest");
            if (ev.FullBar) w.WriteAttributeString("measure", "yes");
            w.WriteEndElement();
        }
        else if (drums)
        {
            w.WriteStartElement("unpitched");
            w.WriteElementString("display-step", Steps[n.Step]);
            w.WriteElementString("display-octave", I(n.Octave));
            w.WriteEndElement();
        }
        else
        {
            w.WriteStartElement("pitch");
            w.WriteElementString("step", Steps[n.Step]);
            if (n.Alter != 0) w.WriteElementString("alter", I(n.Alter));
            w.WriteElementString("octave", I(n.Octave));
            w.WriteEndElement();
        }
        w.WriteElementString("duration", I(ev.Dur));
        if (n?.TieStop == true) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
        if (n?.TieStart == true) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
        if (instrument != null) { w.WriteStartElement("instrument"); w.WriteAttributeString("id", instrument); w.WriteEndElement(); }
        w.WriteElementString("voice", I(voice));
        if (!ev.FullBar)
        {
            w.WriteElementString("type", Score.TypeName(ev.Type));
            if (ev.Dot) w.WriteElementString("dot", "");
        }
        if (n?.Accidental is { } acc) w.WriteElementString("accidental", acc switch { 1 => "sharp", -1 => "flat", 2 => "double-sharp", -2 => "flat-flat", _ => "natural" });
        if (ev.Tuplet != 0)
        {
            w.WriteStartElement("time-modification");
            w.WriteElementString("actual-notes", "3");
            w.WriteElementString("normal-notes", "2");
            w.WriteEndElement();
        }
        if (n != null && (drums || twoVoices)) w.WriteElementString("stem", ev.Voice == 2 ? "down" : "up");
        if (n?.XHead == true) w.WriteElementString("notehead", "x");
        if (staff > 0) w.WriteElementString("staff", I(staff));
        bool tup = !chord && (ev.TupletStart || ev.TupletStop);
        bool slur = !chord && n != null && (ev.SlurStart || ev.SlurStop);
        string? art = !chord && n != null ? ev.Art : null;
        if (n != null && (n.TieStart || n.TieStop) || tup || slur || art != null)
        {
            w.WriteStartElement("notations");
            if (n?.TieStop == true) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
            if (n?.TieStart == true) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
            if (slur && ev.SlurStop) { w.WriteStartElement("slur"); w.WriteAttributeString("type", "stop"); w.WriteAttributeString("number", I(ev.Voice)); w.WriteEndElement(); }
            if (slur && ev.SlurStart) { w.WriteStartElement("slur"); w.WriteAttributeString("type", "start"); w.WriteAttributeString("number", I(ev.Voice)); w.WriteEndElement(); }
            if (art != null) { w.WriteStartElement("articulations"); w.WriteElementString(art switch { "staccato" => "staccato", "accent" => "accent", _ => "tenuto" }, ""); w.WriteEndElement(); }
            if (!chord && ev.TupletStart) { w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
            if (!chord && ev.TupletStop) { w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    static readonly Dictionary<string, string> Kinds = new()
    {
        [""] = "major", ["M"] = "major", ["m"] = "minor", ["7"] = "dominant", ["M7"] = "major-seventh", ["maj7"] = "major-seventh",
        ["m7"] = "minor-seventh", ["dim"] = "diminished", ["dim7"] = "diminished-seventh", ["m7b5"] = "half-diminished",
        ["aug"] = "augmented", ["sus4"] = "suspended-fourth", ["sus2"] = "suspended-second", ["6"] = "major-sixth",
        ["m6"] = "minor-sixth", ["add9"] = "major", ["9"] = "dominant-ninth", ["m9"] = "minor-ninth", ["M9"] = "major-ninth",
        ["7sus4"] = "dominant", ["mM7"] = "major-minor",
    };

    static void Harmony(XmlWriter w, string name, int offset)
    {
        var m = Regex.Match(name.Trim(), @"^([A-G])([#b♯♭]?)([^/]*)(?:/([A-G])([#b♯♭]?))?$");
        if (!m.Success) return;
        static string Alter(string a) => a is "#" or "♯" ? "1" : a is "b" or "♭" ? "-1" : "";
        w.WriteStartElement("harmony");
        w.WriteStartElement("root");
        w.WriteElementString("root-step", m.Groups[1].Value);
        if (Alter(m.Groups[2].Value) is { Length: > 0 } ra) w.WriteElementString("root-alter", ra);
        w.WriteEndElement();
        string q = m.Groups[3].Value;
        w.WriteStartElement("kind");
        w.WriteAttributeString("text", q);
        w.WriteString(Kinds.TryGetValue(q, out var k) ? k : "other");
        w.WriteEndElement();
        if (m.Groups[4].Success)
        {
            w.WriteStartElement("bass");
            w.WriteElementString("bass-step", m.Groups[4].Value);
            if (Alter(m.Groups[5].Value) is { Length: > 0 } ba) w.WriteElementString("bass-alter", ba);
            w.WriteEndElement();
        }
        if (offset > 0) w.WriteElementString("offset", I(offset));
        w.WriteEndElement();
    }
}

/// <summary>楽譜を描く。画面と印刷で同じものを使う。</summary>
public sealed class ScoreLayout
{
    public const double Sp = 8;                 // 五線の間隔
    const double StaffH = Sp * 4;
    const double StaffGap = 84;                 // 同じ段の五線どうしの上端の間隔
    const double SystemGap = 46;
    const double LeftPad = 16;

    public sealed class Line
    {
        public int First, Count;                // 小節の範囲
        public double Top;                      // 1本目の五線の上端
        public double Height;
        public double[] MeasureX = [];          // 各小節の左端（Count+1 個。最後は右端）
        public double HeaderW;
        public List<Dictionary<int, double>> PosX = [];   // 小節ごと：位置 → x
        public double[] Tops = [];              // パートごとの五線の上端（その段の中身に合わせて間をあける）
        public double[] DynY = [];              // パートごとの強弱記号の y
        public double[] PedY = [];              // パートごとのペダルの印の y
        public double PartsH => Tops[^1] - Tops[0] + StaffH;
    }

    public Score Score { get; }
    public double Width { get; }
    public double Height { get; private set; }
    public List<Line> Lines { get; } = [];
    readonly double _titleH;
    double _nameW;
    readonly bool _showTitle;

    static readonly Typeface Sym = new(new FontFamily("Segoe UI Symbol"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Brush Ink = Theme.B("#1F2933");
    static readonly Pen LinePen = Theme.P("#1F2933", 1), StemPen = Theme.P("#1F2933", 1.2), BarPen = Theme.P("#1F2933", 1.2),
        LedgerPen = Theme.P("#1F2933", 1.2), ThickPen = Theme.P("#1F2933", 4), TiePen = Theme.P("#1F2933", 1.3);

    public ScoreLayout(Score score, double width, bool showTitle = true)
    {
        Score = score;
        Width = Math.Max(320, width);
        _showTitle = showTitle;
        _titleH = showTitle && score.Title.Length > 0 ? 54 : 12;
        _nameW = score.Parts.Count > 1 ? score.Parts.Max(p => Text(p.Name, 12).Width + (p.Staff == 1 ? 10 : 0)) + 12 : 0;
        if (score.Parts.Any(p => p.Staff == 1)) _nameW = Math.Max(_nameW, 14);
        Layout();
    }

    /// <summary>その段で、パートの五線の上と下に出る分（加線・符幹・3連符の「3」・強弱）。</summary>
    (double Above, double Below, double BelowNoDyn) Extents(int pi, int first, int count)
    {
        var part = Score.Parts[pi];
        var ms = part.Measures.Skip(first).Take(count).ToList();
        var notes = ms.SelectMany(m => m.Events).SelectMany(e => e.Notes).ToList();
        int lowLine = part.Clef == ClefKind.Bass ? 18 : 30, highLine = part.Clef == ClefKind.Bass ? 26 : 38;
        bool two = ms.Any(m => m.TwoVoices);
        bool tup = ms.Any(m => m.Events.Any(e => e.Tuplet != 0));
        double above = notes.Count == 0 ? 0 : Math.Max(0, (notes.Max(n => n.Diatonic) - highLine) * Sp / 2) + (two || part.Drums ? 3.5 * Sp : 1.5 * Sp) + (tup ? 14 : 0);
        double below = StaffH + (notes.Count == 0 ? 0 : Math.Max(0, (lowLine - notes.Min(n => n.Diatonic)) * Sp / 2) + (two ? 3.5 * Sp : 1.5 * Sp)) + 4;
        bool dyn = ms.Any(m => m.Dynamic != null), ped = ms.Any(m => m.Pedals.Count > 0);
        bool art = ms.Any(m => m.Events.Any(e => e.Art != null || e.SlurStart || e.SlurStop));
        if (art) { above += 6; below += 6; }
        return (above, below + (dyn ? 22 : 0) + (ped ? 22 : 0), below);
    }

    static double Gap(int d) => 15 + 10.5 * Math.Sqrt(d / 6.0);

    (Dictionary<int, double> Pos, double W) MeasureContent(int mi)
    {
        var points = new SortedSet<int>();
        int len = Score.Parts[0].Measures[mi].Len;
        bool acc = false;
        foreach (var p in Score.Parts)
            foreach (var ev in p.Measures[mi].Events) { points.Add(ev.Start); acc |= ev.Notes.Any(n => n.Accidental != null); }
        foreach (var (pos, _) in Score.Chords[mi]) points.Add(pos);
        var list = points.ToList();
        var map = new Dictionary<int, double>();
        double x = 12;
        for (int i = 0; i < list.Count; i++)
        {
            int next = i + 1 < list.Count ? list[i + 1] : len;
            bool hasAcc = Score.Parts.Any(p => p.Measures[mi].Events.Any(e => e.Start == list[i] && e.Notes.Any(n => n.Accidental != null)));
            if (hasAcc) x += 9;
            map[list[i]] = x;
            double g = Gap(Math.Max(1, next - list[i]));
            if (Score.Chords[mi].Any(c => c.Pos == list[i])) g = Math.Max(g, 12 + Score.Chords[mi].First(c => c.Pos == list[i]).Name.Length * 7.5);
            x += g;
        }
        _ = acc;
        return (map, x + 4);
    }

    int FifthsAt(int mi) => mi < Score.Keys.Count ? Score.Keys[mi].Fifths : Score.Fifths;

    /// <summary>転調で消す（ナチュラルを付ける）調号の音。</summary>
    IEnumerable<int> Cancelled(int mi)
    {
        int a = FifthsAt(mi - 1), b = FifthsAt(mi);
        if (Math.Sign(a) != Math.Sign(b) || b == 0) return Score.KeySigSteps(a);
        return Math.Abs(b) < Math.Abs(a) ? Score.KeySigSteps(a).Skip(Math.Abs(b)) : [];
    }

    /// <summary>段の途中の小節の頭に足す幅（転調・拍子の変化）。</summary>
    double Extra(int mi)
    {
        double e = Score.Parts[0].Measures[mi].NewTime ? 26 : 0;
        if (Score.NewKey(mi)) e += 16 + (Cancelled(mi).Count() + Math.Abs(FifthsAt(mi))) * 9;
        return e;
    }

    double HeaderWidth(int mi, bool first)
    {
        double w = 34 + Math.Abs(FifthsAt(mi)) * 9;
        var m = Score.Parts[0].Measures[mi];
        if (first && mi == 0 || m.NewTime) w += 24;
        return w;
    }

    void Layout()
    {
        int n = Score.MeasureCount;
        var contents = Enumerable.Range(0, n).Select(MeasureContent).ToList();
        double avail = Width - LeftPad * 2;
        double y = _titleH + 28;
        int i = 0;
        while (i < n)
        {
            var line = new Line { First = i };
            line.HeaderW = HeaderWidth(i, true) + (i == 0 ? _nameW : 0);
            double used = line.HeaderW;
            int count = 0;
            while (i + count < n)
            {
                double w = contents[i + count].W + (count > 0 ? Extra(i + count) : 0);
                if (count > 0 && used + w > avail) break;
                used += w; count++;
            }
            line.Count = count;
            bool last = i + count >= n;
            double natural = used - line.HeaderW;
            double target = avail - line.HeaderW;
            double scale = last && natural < target * 0.65 ? 1 : target / natural;
            line.MeasureX = new double[count + 1];
            double x = LeftPad + line.HeaderW;
            for (int k = 0; k < count; k++)
            {
                int mi = i + k;
                line.MeasureX[k] = x;
                double extra = k > 0 ? Extra(mi) : 0;
                var map = contents[mi].Pos.ToDictionary(kv => kv.Key, kv => x + extra + kv.Value * scale);
                line.PosX.Add(map);
                x += (contents[mi].W + extra) * scale;
            }
            line.MeasureX[count] = x;
            bool chordsHere = Enumerable.Range(i, count).Any(mi => Score.Chords[mi].Count > 0 || Score.Markers[mi] != null || Score.Tempos[mi].Count > 0 || mi == 0);
            int np = Score.Parts.Count;
            var ext = Enumerable.Range(0, np).Select(pi => Extents(pi, i, count)).ToList();
            line.Top = Math.Round(y + (chordsHere ? 30 : 10) + Math.Max(0, ext[0].Above - 24));
            line.Tops = new double[np];
            line.DynY = new double[np];
            line.PedY = new double[np];
            line.Tops[0] = line.Top;
            for (int pi = 1; pi < np; pi++)
                line.Tops[pi] = Math.Round(line.Tops[pi - 1] + Math.Max(StaffGap, ext[pi - 1].Below + ext[pi].Above + 8));
            for (int pi = 0; pi < np; pi++)
            {
                line.DynY[pi] = line.Tops[pi] + ext[pi].BelowNoDyn + 2;
                bool dynHere = Score.Parts[pi].Measures.Skip(i).Take(count).Any(m => m.Dynamic != null);
                line.PedY[pi] = line.DynY[pi] + (dynHere ? 22 : 0);
            }
            line.Height = (line.Top - y) + line.PartsH + Math.Max(26, ext[^1].Below - StaffH + 8);
            y += line.Height + SystemGap;
            Lines.Add(line);
            i += count;
        }
        Height = y;
    }

    static double StaffTop(Line l, int part) => l.Tops[part];

    /// <summary>五線の中の位置（下の線から半間隔いくつ上か）を y にする。</summary>
    static double Y(double staffTop, ClefKind clef, int diatonic)
    {
        int bottomRef = clef == ClefKind.Bass ? 2 * 7 + 4 : 4 * 7 + 2;   // ト音：E4、ヘ音：G2
        return staffTop + StaffH - (diatonic - bottomRef) * Sp / 2;
    }

    /// <summary>曲の位置（拍）の x と、その段の上下。</summary>
    public (double X, double Top, double Bottom)? Locate(double beat)
    {
        foreach (var l in Lines)
            for (int k = 0; k < l.Count; k++)
            {
                var m = Score.Parts[0].Measures[l.First + k];
                double end = m.StartBeat + m.Len / (double)Score.Div;
                bool lastMeasure = l.First + k == Score.MeasureCount - 1;
                if (beat < m.StartBeat - 1e-9 || (beat >= end - 1e-9 && !lastMeasure)) continue;
                double pos = Math.Min((beat - m.StartBeat) * Score.Div, m.Len);
                var pts = l.PosX[k].OrderBy(kv => kv.Key).ToList();
                double x0 = l.MeasureX[k] + 6, p0 = 0;
                double x = l.MeasureX[k + 1];
                foreach (var (p, px) in pts.Select(kv => (kv.Key, kv.Value)))
                {
                    if (p > pos) { x = x0 + (px - x0) * (pos - p0) / Math.Max(1e-9, p - p0); break; }
                    x0 = px; p0 = p;
                    x = double.NaN;
                }
                if (double.IsNaN(x)) x = x0 + (l.MeasureX[k + 1] - 4 - x0) * (pos - p0) / Math.Max(1e-9, m.Len - p0);
                return (x, l.Top - 8, l.Top + l.PartsH + 8);
            }
        return null;
    }

    /// <summary>クリックした場所を曲の位置（拍）にする。</summary>
    public double? BeatAt(Point pt)
    {
        foreach (var l in Lines)
        {
            if (pt.Y < l.Top - 30 || pt.Y > l.Top + l.PartsH + 30) continue;
            for (int k = 0; k < l.Count; k++)
            {
                if (pt.X < l.MeasureX[k] || pt.X > l.MeasureX[k + 1]) continue;
                var m = Score.Parts[0].Measures[l.First + k];
                var best = l.PosX[k].OrderBy(kv => Math.Abs(kv.Value - pt.X)).FirstOrDefault();
                int pos = l.PosX[k].Count == 0 || pt.X < best.Value - 18 && best.Key == 0 ? 0 : best.Key;
                return m.StartBeat + pos / (double)Score.Div;
            }
        }
        return null;
    }

    FormattedText Text(string s, double size, Typeface? face = null, Brush? brush = null) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face ?? Theme.Face, size, brush ?? Ink, 1.0);

    static readonly Dictionary<string, Geometry> GlyphCache = [];

    /// <summary>記号（Segoe UI Symbol）を、形の上端と下端が top・bottom に来るように描く。x は左端、center なら中央。</summary>
    static double FitGlyph(DrawingContext dc, string s, double x, double top, double bottom, bool center = false)
    {
        if (!GlyphCache.TryGetValue(s, out var g))
        {
            var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Sym, 100, Brushes.Black, 1.0);
            g = ft.BuildGeometry(new Point(0, 0));
            g.Freeze();
            GlyphCache[s] = g;
        }
        var b = g.Bounds;
        double k = (bottom - top) / b.Height;
        double w = b.Width * k;
        var tg = new TransformGroup();
        tg.Children.Add(new TranslateTransform(-b.X, -b.Y));
        tg.Children.Add(new ScaleTransform(k, k));
        tg.Children.Add(new TranslateTransform(center ? x - w / 2 : x, top));
        dc.PushTransform(tg);
        dc.DrawGeometry(Ink, null, g);
        dc.Pop();
        return w;
    }

    public void Draw(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
        if (_showTitle && Score.Title.Length > 0)
        {
            var t = Text(Score.Title, 22, Theme.Bold);
            dc.DrawText(t, new Point((Width - t.Width) / 2, 14));
        }
        _openSlurs.Clear();
        for (int li = 0; li < Lines.Count; li++) DrawLine(dc, Lines[li], li);
    }

    /// <summary>描いている途中のスラー（パート・声部ごと）：始まりの点、上に描くか、始まった段。</summary>
    readonly Dictionary<(int Part, int Voice), (Point P, bool Above, int Line)> _openSlurs = [];
    int _lineIdx;

    void DrawSlur(DrawingContext dc, Point a, Point b, bool above)
    {
        double h = Math.Clamp(Math.Abs(b.X - a.X) * 0.12, 5, 18) * (above ? -1 : 1);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            // 真ん中が少し太い弧
            c.BeginFigure(a, true, true);
            c.BezierTo(new Point(a.X + (b.X - a.X) * 0.25, a.Y + h), new Point(a.X + (b.X - a.X) * 0.75, b.Y + h), b, true, true);
            c.BezierTo(new Point(a.X + (b.X - a.X) * 0.75, b.Y + h * 0.75), new Point(a.X + (b.X - a.X) * 0.25, a.Y + h * 0.75), a, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(Ink, Theme.P("#1F2933", 0.6), g);
    }

    /// <summary>小節の中の位置（4分音符＝24）の x。音の無い位置は前後から割り出す。</summary>
    static double XAt(Line l, int k, int pos, int len)
    {
        if (l.PosX[k].TryGetValue(pos, out var v)) return v;
        var pts = l.PosX[k].OrderBy(kv => kv.Key).ToList();
        double x0 = l.MeasureX[k] + 6, p0 = 0;
        foreach (var (p, px) in pts.Select(kv => (kv.Key, kv.Value)))
        {
            if (p > pos) return x0 + (px - x0) * (pos - p0) / Math.Max(1e-9, p - p0);
            x0 = px; p0 = p;
        }
        return x0 + (l.MeasureX[k + 1] - 6 - x0) * (pos - p0) / Math.Max(1e-9, len - p0);
    }

    void DrawLine(DrawingContext dc, Line l, int li)
    {
        _lineIdx = li;
        double left = LeftPad + (l.First == 0 ? _nameW : 0), right = l.MeasureX[l.Count];
        for (int pi = 0; pi < Score.Parts.Count; pi++)
        {
            var part = Score.Parts[pi];
            double top = StaffTop(l, pi);
            for (int k = 0; k < 5; k++) dc.DrawLine(LinePen, new Point(left, top + k * Sp + 0.5), new Point(right, top + k * Sp + 0.5));
            // 音部記号・調号・拍子
            if (part.Clef == ClefKind.Treble) FitGlyph(dc, "\U0001D11E", left + 3, top - 1.7 * Sp, top + 5.6 * Sp);
            else if (part.Clef == ClefKind.Bass) FitGlyph(dc, "\U0001D122", left + 3, top - 0.05 * Sp, top + 3.1 * Sp);
            else
            {
                dc.DrawRectangle(Ink, null, new Rect(left + 8, top + Sp, 3, 2 * Sp));
                dc.DrawRectangle(Ink, null, new Rect(left + 14, top + Sp, 3, 2 * Sp));
            }
            double x = left + 30;
            int fifths = FifthsAt(l.First);
            foreach (int st in part.Drums ? [] : Score.KeySigSteps(fifths))
            {
                int d = KeySigDiatonic(st, fifths > 0, part.Clef);
                DrawAccidental(dc, fifths > 0 ? 1 : -1, x, Y(top, part.Clef, d));
                x += 9;
            }
            var m0 = part.Measures[l.First];
            if (l.First == 0 || m0.NewTime) DrawTimeSig(dc, x + 4, top, m0.Num, m0.Den);
            if (l.First == 0 && _nameW > 0 && part.Name.Length > 0)
            {
                var nm = Text(part.Name, 12, Theme.Face, Theme.B("#3E4C59"));
                double cy = part.Staff == 1 ? (top + StaffTop(l, pi + 1) + StaffH) / 2 : top + 2 * Sp;
                dc.DrawText(nm, new Point(left - 8 - nm.Width - (part.Staff == 1 ? 10 : 0), cy - nm.Height / 2));
            }
            if (part.Staff == 1 && pi + 1 < Score.Parts.Count)
                DrawBrace(dc, left - 4, top, StaffTop(l, pi + 1) + StaffH);
        }
        // 段の左の線（パートが複数なら全部を結ぶ）
        double sysTop = StaffTop(l, 0), sysBot = StaffTop(l, Score.Parts.Count - 1) + StaffH;
        dc.DrawLine(BarPen, new Point(left, sysTop), new Point(left, sysBot));
        // 小節番号
        if (l.First > 0) dc.DrawText(Text((l.First + 1).ToString(CultureInfo.InvariantCulture), 10, Theme.Face, Theme.B("#7B8794")), new Point(left, sysTop - 16));

        for (int k = 0; k < l.Count; k++)
        {
            int mi = l.First + k;
            double mx = l.MeasureX[k], mx2 = l.MeasureX[k + 1];
            bool final = mi == Score.MeasureCount - 1;
            // 小節線
            if (final)
            {
                dc.DrawLine(BarPen, new Point(mx2 - 6, sysTop), new Point(mx2 - 6, sysBot));
                dc.DrawLine(ThickPen, new Point(mx2 - 2, sysTop), new Point(mx2 - 2, sysBot));
            }
            else
                for (int pi = 0; pi < Score.Parts.Count; pi++)
                {
                    double top = StaffTop(l, pi);
                    dc.DrawLine(BarPen, new Point(mx2, top), new Point(mx2, pi < Score.Parts.Count - 1 ? StaffTop(l, pi + 1) : top + StaffH));
                }
            // 途中の拍子の変化
            var m0 = Score.Parts[0].Measures[mi];
            double tsx = mx + 6;
            if (k > 0 && Score.NewKey(mi))
            {
                // 転調：消す調号にナチュラル、続けて新しい調号
                int nf = FifthsAt(mi), of = FifthsAt(mi - 1);
                double kx = 0;
                for (int pi = 0; pi < Score.Parts.Count; pi++)
                {
                    var part = Score.Parts[pi];
                    if (part.Drums) continue;
                    double top = StaffTop(l, pi), x = mx + 10;
                    foreach (int st in Cancelled(mi)) { DrawAccidental(dc, 0, x, Y(top, part.Clef, KeySigDiatonic(st, of > 0, part.Clef))); x += 9; }
                    foreach (int st in Score.KeySigSteps(nf)) { DrawAccidental(dc, nf > 0 ? 1 : -1, x, Y(top, part.Clef, KeySigDiatonic(st, nf > 0, part.Clef))); x += 9; }
                    kx = x - mx - 6;
                }
                tsx += kx;
            }
            if (k > 0 && m0.NewTime)
                for (int pi = 0; pi < Score.Parts.Count; pi++) DrawTimeSig(dc, tsx, StaffTop(l, pi), m0.Num, m0.Den);
            // コード・マーカー・テンポ（上の五線の上）
            double above = sysTop - 12;
            if (Score.Markers[mi] is { } mk)
            {
                var t = Text(mk, 12, Theme.Bold);
                var r = new Rect(mi == 0 ? LeftPad + _nameW : mx + 2, above - 30, t.Width + 8, t.Height + 2);
                dc.DrawRectangle(Brushes.White, Theme.P("#1F2933", 1), r);
                dc.DrawText(t, new Point(r.X + 4, r.Y + 1));
            }
            if (mi == 0)
                DrawTempo(dc, Score.Bpm, LeftPad + _nameW + 4 + (Score.Markers[0] != null ? Text(Score.Markers[0]!, 12, Theme.Bold).Width + 30 : 0), above - 30);
            foreach (var (pos, bpm) in Score.Tempos[mi])
                if (l.PosX[k].TryGetValue(pos, out var tx)) DrawTempo(dc, bpm, tx, above - 30);
            foreach (var (pos, name) in Score.Chords[mi])
                if (l.PosX[k].TryGetValue(pos, out var cx))
                    dc.DrawText(Text(name, 13, Theme.Bold), new Point(cx - 4, above - 8));

            for (int pi = 0; pi < Score.Parts.Count; pi++) DrawMeasure(dc, l, k, pi);
        }
        // 次の段へ続くスラーは、この段の右端まで描いておく
        foreach (var key in _openSlurs.Keys.ToList())
        {
            var (pt, above, line) = _openSlurs[key];
            if (line != li) continue;
            double xe = l.MeasureX[l.Count] - 2;
            if (double.IsNaN(pt.X)) pt = new Point(l.MeasureX[0] + 2, pt.Y);
            if (xe - pt.X > 4) DrawSlur(dc, pt, new Point(xe, pt.Y), above);
            _openSlurs[key] = (new Point(double.NaN, pt.Y), above, li + 1);
        }
    }

    /// <summary>大譜表の左の波かっこ。右端が x。</summary>
    static void DrawBrace(DrawingContext dc, double x, double y1, double y2)
    {
        double h = y2 - y1, mid = (y1 + y2) / 2, w = 9;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            // 外側の線（左）と内側の線（右）を往復して、真ん中が太い形にする
            c.BeginFigure(new Point(x, y1), true, true);
            c.BezierTo(new Point(x - w * 0.9, y1 + h * 0.08), new Point(x - w * 0.1, y1 + h * 0.4), new Point(x - w, mid), true, true);
            c.BezierTo(new Point(x - w * 0.1, y2 - h * 0.4), new Point(x - w * 0.9, y2 - h * 0.08), new Point(x, y2), true, true);
            c.BezierTo(new Point(x - w * 0.45, y2 - h * 0.1), new Point(x + w * 0.25, y2 - h * 0.38), new Point(x - w * 0.75, mid), true, true);
            c.BezierTo(new Point(x + w * 0.25, y1 + h * 0.38), new Point(x - w * 0.45, y1 + h * 0.1), new Point(x, y1), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(Ink, null, g);
    }

    void DrawTempo(DrawingContext dc, double bpm, double x, double y)
    {
        FitGlyph(dc, "\u2669", x, y + 1, y + 15);
        dc.DrawText(Text(" = " + Math.Round(bpm, 1).ToString(CultureInfo.InvariantCulture), 12), new Point(x + 8, y));
    }

    static int KeySigDiatonic(int step, bool sharp, ClefKind clef)
    {
        // ト音記号の位置：シャープ F5 C5 G5 D5 A4 E5 B4、フラット B4 E5 A4 D5 G4 C5 F4
        int d = sharp ? step switch { 3 => 38, 0 => 35, 4 => 39, 1 => 36, 5 => 33, 2 => 37, _ => 34 }
                      : step switch { 6 => 34, 2 => 37, 5 => 33, 1 => 36, 4 => 32, 0 => 35, _ => 31 };
        return clef == ClefKind.Bass ? d - 14 : d;
    }

    void DrawTimeSig(DrawingContext dc, double x, double top, int num, int den)
    {
        var a = Text(num.ToString(CultureInfo.InvariantCulture), 19, new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
        var b = Text(den.ToString(CultureInfo.InvariantCulture), 19, new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
        double w = Math.Max(a.Width, b.Width);
        dc.DrawText(a, new Point(x + (w - a.Width) / 2, top + Sp - a.Baseline + 6));
        dc.DrawText(b, new Point(x + (w - b.Width) / 2, top + 3 * Sp - b.Baseline + 6));
    }

    void DrawAccidental(DrawingContext dc, int alter, double x, double y)
    {
        if (alter == -1) FitGlyph(dc, "\u266D", x, y - 1.75 * Sp, y + 0.55 * Sp, true);
        else FitGlyph(dc, alter == 1 ? "\u266F" : "\u266E", x, y - 1.35 * Sp, y + 1.35 * Sp, true);
    }

    void DrawMeasure(DrawingContext dc, Line l, int k, int pi)
    {
        int mi = l.First + k;
        var part = Score.Parts[pi];
        var m = part.Measures[mi];
        double top = StaffTop(l, pi);
        bool two = m.TwoVoices;
        var v1 = m.Events.Where(e => e.Voice == 1).OrderBy(e => e.Start).ToList();
        var v2 = m.Events.Where(e => e.Voice == 2).OrderBy(e => e.Start).ToList();
        DrawVoice(dc, l, k, part, m, v1, top, two || part.Drums ? true : null, two ? -1 : 0, null, pi, 1);
        if (v2.Count > 0) DrawVoice(dc, l, k, part, m, v2, top, false, 1, v1, pi, 2);
        // ペダル（五線の下）
        foreach (var (pos, kind) in m.Pedals)
        {
            double x = XAt(l, k, Math.Min(pos, m.Len), m.Len);
            var ped = Text("Ped.", 14, new Typeface(new FontFamily("Times New Roman"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal));
            var star = Text("*", 20, new Typeface(new FontFamily("Times New Roman"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal));
            double y = l.PedY[pi];
            if (kind != 1) dc.DrawText(star, new Point(x - star.Width / 2 - (kind == 2 ? 6 : 0), y - 2));
            if (kind != 0) dc.DrawText(ped, new Point(x - 4 + (kind == 2 ? 6 : 0), y));
        }
        // 強弱（五線の下）
        if (m.Dynamic is { } dyn)
        {
            double x = l.PosX[k].TryGetValue(m.DynamicPos, out var v) ? v : l.MeasureX[k] + 10;
            var t = Text(dyn, 15, new Typeface(new FontFamily("Times New Roman"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal));
            dc.DrawText(t, new Point(x - Sp * 0.6, l.DynY[pi]));
        }
    }

    static int BeamCount(int type) => type switch { 4 => 1, 2 => 2, 1 => 3, _ => 0 };

    /// <summary>1つの声部を描く。forceUp：符幹の向き（null は音の高さで決める）。restShift：休符を上（-1）・下（1）にずらす。</summary>
    void DrawVoice(DrawingContext dc, Line l, int k, ScorePart part, ScoreMeasure m, List<ScoreEvent> evs, double top, bool? forceUp, int restShift, List<ScoreEvent>? other, int pi, int voice)
    {
        // 真ん中の線：ト音 B4、ヘ音 D3
        int mid = part.Clef == ClefKind.Bass ? 3 * 7 + 1 : 4 * 7 + 6;
        double hw = Sp * 0.62;
        var xs = evs.Select(e =>
        {
            double x = l.PosX[k].TryGetValue(e.Start, out var v) ? v : l.MeasureX[k] + 10;
            // 下の声部の音が、同じ所の上の声部の音と2度以内でぶつかるときは右にずらす
            if (other != null && !e.IsRest && other.FirstOrDefault(o => o.Start == e.Start && !o.IsRest) is { } o
                && o.Notes.Any(a => e.Notes.Any(b => Math.Abs(a.Diatonic - b.Diatonic) <= 1))) x += 2 * hw + 1;
            return x;
        }).ToList();

        // 連桁（8分・16分・32分を拍ごとにまとめる）
        int beat = Score.BeatUnit(m.Num, m.Den);
        var groups = new List<List<int>>();
        for (int i = 0; i < evs.Count; i++)
        {
            var e = evs[i];
            bool beamable = !e.IsRest && BeamCount(e.Type) > 0;
            if (beamable && groups.Count > 0 && groups[^1].Count > 0)
            {
                var prev = evs[groups[^1][^1]];
                bool sameTuplet = prev.Tuplet == e.Tuplet;
                if (prev.Start + prev.Dur == e.Start && (prev.Start / beat == e.Start / beat || sameTuplet && e.Tuplet != 0)) { groups[^1].Add(i); continue; }
            }
            groups.Add(beamable ? [i] : []);
        }
        var inBeam = new Dictionary<int, (bool Up, double StemEndY)>();
        foreach (var g in groups.Where(g => g.Count >= 2))
        {
            var all = g.SelectMany(i => evs[i].Notes).ToList();
            bool up = forceUp ?? all.Average(n => n.Diatonic) < mid;
            int maxBeams = g.Max(i => BeamCount(evs[i].Type));
            double ext = 3.5 * Sp + Math.Max(0, maxBeams - 2) * Sp * 0.8;
            double Tip(int i)
            {
                var ns = evs[i].Notes;
                return up ? Y(top, part.Clef, ns.Max(n => n.Diatonic)) - ext : Y(top, part.Clef, ns.Min(n => n.Diatonic)) + ext;
            }
            double y = up ? g.Min(Tip) : g.Max(Tip);
            if (forceUp == null) y = up ? Math.Min(y, top + 2 * Sp) : Math.Max(y, top + 2 * Sp);
            foreach (int i in g) inBeam[i] = (up, y);
            double hx(int i) => xs[i] + (up ? hw : -hw);
            double th = Sp * 0.5;
            double y1 = up ? y : y - th;
            dc.DrawRectangle(Ink, null, new Rect(hx(g[0]), y1, hx(g[^1]) - hx(g[0]) + 0.8, th));
            // 2本目（16分）・3本目（32分）
            for (int lv = 2; lv <= maxBeams; lv++)
            {
                double yl = up ? y1 + th * 1.6 * (lv - 1) : y1 - th * 1.6 * (lv - 1);
                for (int j = 0; j < g.Count; j++)
                {
                    int i = g[j];
                    if (BeamCount(evs[i].Type) < lv) continue;
                    bool prevOn = j > 0 && BeamCount(evs[g[j - 1]].Type) >= lv, nextOn = j < g.Count - 1 && BeamCount(evs[g[j + 1]].Type) >= lv;
                    if (nextOn) dc.DrawRectangle(Ink, null, new Rect(hx(i), yl, hx(g[j + 1]) - hx(i) + 0.8, th));
                    else if (!prevOn)
                    {
                        double len = Sp * 1.2;
                        double xa = j == g.Count - 1 ? hx(i) - len : hx(i);
                        dc.DrawRectangle(Ink, null, new Rect(xa, yl, len, th));
                    }
                }
            }
        }

        var topY = new double[evs.Count];
        var botY = new double[evs.Count];
        for (int i = 0; i < evs.Count; i++)
        {
            var e = evs[i];
            double x = xs[i];
            topY[i] = top + Sp; botY[i] = top + 3 * Sp;
            if (e.IsRest)
            {
                DrawRest(dc, e, e.FullBar ? (l.MeasureX[k] + l.MeasureX[k + 1]) / 2 : x, top + restShift * 2 * Sp);
                continue;
            }
            bool up; double stemEnd;
            if (inBeam.TryGetValue(i, out var b)) (up, stemEnd) = b;
            else
            {
                up = forceUp ?? e.Notes.Average(n => n.Diatonic) < mid;
                double ext = 3.5 * Sp + Math.Max(0, BeamCount(e.Type) - 2) * Sp * 0.8;
                stemEnd = up ? Y(top, part.Clef, e.Notes.Max(n => n.Diatonic)) - ext : Y(top, part.Clef, e.Notes.Min(n => n.Diatonic)) + ext;
                if (forceUp == null)
                {
                    if (up && stemEnd > top + 2 * Sp) stemEnd = top + 2 * Sp;
                    if (!up && stemEnd < top + 2 * Sp) stemEnd = top + 2 * Sp;
                }
            }
            var sorted = e.Notes.OrderBy(n => n.Diatonic).ToList();
            // 2度でぶつかる音は符頭をずらす
            var shift = new bool[sorted.Count];
            for (int j = 1; j < sorted.Count; j++)
                if (sorted[j].Diatonic - sorted[j - 1].Diatonic == 1 && !shift[j - 1]) shift[j] = true;
            int lowLine = part.Clef == ClefKind.Bass ? 18 : 30, highLine = part.Clef == ClefKind.Bass ? 26 : 38;
            for (int j = 0; j < sorted.Count; j++)
            {
                var n = sorted[j];
                double y = Y(top, part.Clef, n.Diatonic);
                double nx = x + (shift[j] ? (up ? 2 * hw : -2 * hw) : 0);
                // 加線
                if (n.Diatonic < lowLine - 1)
                    for (int d = lowLine - 2; d >= n.Diatonic; d -= 2) dc.DrawLine(LedgerPen, new Point(nx - hw - 3, Y(top, part.Clef, d) + 0.5), new Point(nx + hw + 3, Y(top, part.Clef, d) + 0.5));
                if (n.Diatonic > highLine + 1)
                    for (int d = highLine + 2; d <= n.Diatonic; d += 2) dc.DrawLine(LedgerPen, new Point(nx - hw - 3, Y(top, part.Clef, d) + 0.5), new Point(nx + hw + 3, Y(top, part.Clef, d) + 0.5));
                if (n.XHead) DrawXHead(dc, nx, y);
                else DrawHead(dc, nx, y, e.Type >= 16, e.Type == 32);
                topY[i] = Math.Min(topY[i], y - Sp); botY[i] = Math.Max(botY[i], y + Sp);
                if (n.Accidental is { } a) DrawAccidental(dc, a, x - hw - 8 - (shift.Any(s => s) && !up ? 2 * hw : 0), y);
                if (e.Dot)
                {
                    bool onLine = (n.Diatonic - lowLine) % 2 == 0;
                    dc.DrawEllipse(Ink, null, new Point(x + hw + 6 + (shift.Any(s => s) && up ? 2 * hw : 0), y - (onLine ? Sp / 2 : 0)), 1.8, 1.8);
                }
                if (n.TieStart)
                {
                    double x2 = i + 1 < evs.Count ? xs[i + 1]
                        : k + 1 < l.Count ? (l.PosX[k + 1].TryGetValue(0, out var v0) ? v0 : l.MeasureX[k + 1] + 12)
                        : l.MeasureX[l.Count] + 6;
                    DrawTie(dc, nx, y, up, x2);
                }
            }
            if (e.Type < 32)
            {
                double sx = x + (up ? hw - 0.6 : -hw + 0.6);
                double y0 = up ? Y(top, part.Clef, sorted[0].Diatonic) : Y(top, part.Clef, sorted[^1].Diatonic);
                dc.DrawLine(StemPen, new Point(sx, y0), new Point(sx, stemEnd));
                if (!inBeam.ContainsKey(i) && BeamCount(e.Type) > 0) DrawFlags(dc, sx, stemEnd, up, BeamCount(e.Type));
                topY[i] = Math.Min(topY[i], stemEnd); botY[i] = Math.Max(botY[i], stemEnd);
            }
            double hiY = Y(top, part.Clef, sorted[^1].Diatonic), loY = Y(top, part.Clef, sorted[0].Diatonic);
            bool hasStem = e.Type < 32;
            // 奏法の印：ふつうは符頭の側、2声部のときは符幹の側
            if (e.Art is { } art)
            {
                bool above = forceUp != null ? up : !up;
                double ay = above ? (up && hasStem ? stemEnd : hiY) - Sp * 1.1 : (!up && hasStem ? stemEnd : loY) + Sp * 1.1;
                // 五線の線の上に重ならないよう、五線の中なら間に寄せる
                if (ay > top - 1 && ay < top + StaffH + 1) ay = top + (Math.Round((ay - top) / Sp - 0.5) + 0.5) * Sp;
                if (art == "staccato") dc.DrawEllipse(Ink, null, new Point(x, ay), 1.9, 1.9);
                else if (art == "tenuto") dc.DrawRectangle(Ink, null, new Rect(x - Sp * 0.65, ay - 0.8, Sp * 1.3, 1.6));
                else
                {
                    var pen = Theme.P("#1F2933", 1.3);
                    dc.DrawLine(pen, new Point(x - Sp * 0.7, ay - Sp * 0.4), new Point(x + Sp * 0.7, ay));
                    dc.DrawLine(pen, new Point(x + Sp * 0.7, ay), new Point(x - Sp * 0.7, ay + Sp * 0.4));
                }
                if (above) topY[i] = Math.Min(topY[i], ay - 4); else botY[i] = Math.Max(botY[i], ay + 4);
            }
            // スラー：1声部なら符頭の側、2声部なら上の声部は上、下の声部は下
            if (e.SlurStart || e.SlurStop)
            {
                bool aboveS = forceUp != null ? voice == 1 : !up;
                Point Anchor(bool above) => above
                    ? new Point(x, (up && hasStem ? stemEnd - 3 : hiY - Sp * 0.9))
                    : new Point(x, (!up && hasStem ? stemEnd + 3 : loY + Sp * 0.9));
                var key = (pi, voice);
                if (e.SlurStop && _openSlurs.TryGetValue(key, out var open))
                {
                    var end = Anchor(open.Above);
                    var start = double.IsNaN(open.P.X) ? new Point(l.MeasureX[0] + 2, end.Y) : open.P;
                    DrawSlur(dc, start, end, open.Above);
                    _openSlurs.Remove(key);
                }
                if (e.SlurStart) _openSlurs[key] = (Anchor(aboveS), aboveS, _lineIdx);
            }
        }

        // 3連符の「3」（連桁でつながっていないときはかぎ括弧も）
        foreach (var grp in Enumerable.Range(0, evs.Count).Where(i => evs[i].Tuplet != 0).GroupBy(i => evs[i].Tuplet))
        {
            var idx = grp.ToList();
            bool beamed = idx.All(inBeam.ContainsKey) && idx.Select(i => inBeam[i].StemEndY).Distinct().Count() == 1;
            bool below = forceUp == false || beamed && idx.All(i => !inBeam[i].Up);
            double x1 = xs[idx[0]] - Sp * 0.6, x2 = xs[idx[^1]] + Sp * 0.6;
            double y = below ? idx.Max(i => botY[i]) + 4 : idx.Min(i => topY[i]) - 4;
            var t = Text("3", 11, new Typeface(new FontFamily("Times New Roman"), FontStyles.Italic, FontWeights.Bold, FontStretches.Normal));
            double cx = (x1 + x2) / 2;
            double hook = below ? -3 : 3;
            if (!beamed)
            {
                dc.DrawLine(StemPen, new Point(x1, y + hook), new Point(x1, y));
                dc.DrawLine(StemPen, new Point(x1, y), new Point(cx - t.Width / 2 - 2, y));
                dc.DrawLine(StemPen, new Point(cx + t.Width / 2 + 2, y), new Point(x2, y));
                dc.DrawLine(StemPen, new Point(x2, y), new Point(x2, y + hook));
            }
            dc.DrawText(t, new Point(cx - t.Width / 2, y - t.Height / 2 + (below ? (beamed ? 3 : 0) : (beamed ? -3 : 0))));
        }
    }

    void DrawXHead(DrawingContext dc, double x, double y)
    {
        double r = Sp * 0.5;
        var pen = Theme.P("#1F2933", 1.6);
        dc.DrawLine(pen, new Point(x - r, y - r), new Point(x + r, y + r));
        dc.DrawLine(pen, new Point(x - r, y + r), new Point(x + r, y - r));
    }

    void DrawHead(DrawingContext dc, double x, double y, bool hollow, bool whole)
    {
        double rx = Sp * 0.62, ry = Sp * 0.46;
        var geo = new EllipseGeometry(new Point(x, y), rx, ry, new RotateTransform(whole ? 0 : -20, x, y));
        if (!hollow) { dc.DrawGeometry(Ink, null, geo); return; }
        var inner = new EllipseGeometry(new Point(x, y), whole ? rx * 0.5 : rx * 0.78, whole ? ry * 0.62 : ry * 0.42, new RotateTransform(whole ? 40 : -20, x, y));
        dc.DrawGeometry(Ink, null, new CombinedGeometry(GeometryCombineMode.Exclude, geo, inner));
    }

    void DrawFlags(DrawingContext dc, double sx, double y, bool up, int count)
    {
        for (int f = 0; f < count; f++)
        {
            double yy = y + (up ? f * Sp * 0.9 : -f * Sp * 0.9);
            double dir = up ? 1 : -1;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(sx, yy), true, true);
                c.BezierTo(new Point(sx + 2, yy + dir * Sp * 1.2), new Point(sx + Sp * 1.3, yy + dir * Sp * 1.6), new Point(sx + Sp * 0.9, yy + dir * Sp * 3.0), true, true);
                c.BezierTo(new Point(sx + Sp * 1.1, yy + dir * Sp * 1.9), new Point(sx + 1, yy + dir * Sp * 1.6), new Point(sx, yy + dir * Sp * 1.2), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(Ink, null, g);
        }
    }

    void DrawRest(DrawingContext dc, ScoreEvent e, double x, double top)
    {
        int type = e.FullBar ? 32 : e.Type;
        if (type == 32) { dc.DrawRectangle(Ink, null, new Rect(x - Sp * 0.7, top + Sp, Sp * 1.4, Sp * 0.5)); }
        else if (type == 16) { dc.DrawRectangle(Ink, null, new Rect(x - Sp * 0.7, top + 2 * Sp - Sp * 0.5, Sp * 1.4, Sp * 0.5)); }
        else if (type == 8) FitGlyph(dc, "\U0001D13D", x, top + 0.5 * Sp, top + 3.5 * Sp, true);
        else if (type == 4) FitGlyph(dc, "\U0001D13E", x, top + 1.1 * Sp, top + 3.0 * Sp, true);
        else if (type == 2) FitGlyph(dc, "\U0001D13F", x, top + 1.1 * Sp, top + 4.0 * Sp, true);
        else FitGlyph(dc, "\U0001D140", x, top + 0.1 * Sp, top + 4.0 * Sp, true);
        if (e.Dot && !e.FullBar) dc.DrawEllipse(Ink, null, new Point(x + Sp * 1.1, top + 1.5 * Sp), 1.8, 1.8);
    }

    void DrawTie(DrawingContext dc, double x, double y, bool up, double x2)
    {
        double x1 = x + Sp * 0.7, xe = x2 - Sp * 0.7;
        double dir = up ? 1 : -1;     // 符幹が上なら、タイは下に
        double yy = y + dir * Sp * 0.6;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x1, yy), false, false);
            c.BezierTo(new Point(x1 + (xe - x1) * 0.25, yy + dir * Sp * 1.1), new Point(x1 + (xe - x1) * 0.75, yy + dir * Sp * 1.1), new Point(xe, yy), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, TiePen, g);
    }

    /// <summary>楽譜を画像（PNG）に書き出す。</summary>
    public static void ExportPng(Project p, string path, double width = 1100)
    {
        var lay = new ScoreLayout(Score.Build(p), width);
        Theme.Render(lay.Draw, lay.Width, lay.Height, path);
    }

    /// <summary>印刷：紙の大きさに合わせて段を並べ直し、ページに分ける。</summary>
    public static List<DrawingVisual> Pages(Score score, Size page, double margin)
    {
        var lay = new ScoreLayout(score, page.Width - margin * 2);
        var pages = new List<DrawingVisual>();
        double usable = page.Height - margin * 2;
        int li = 0;
        while (li < lay.Lines.Count || pages.Count == 0)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(margin, margin));
                double startY = li == 0 ? 0 : lay.Lines[li].Top - 40;
                double endY = startY + usable;
                int first = li;
                while (li < lay.Lines.Count && (li == first || lay.Lines[li].Top - 40 + lay.Lines[li].Height + 10 <= endY)) li++;
                double clipBottom = li < lay.Lines.Count ? lay.Lines[li].Top - 40 : lay.Height;
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, lay.Width, clipBottom - startY)));
                dc.PushTransform(new TranslateTransform(0, -startY));
                lay.Draw(dc);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            pages.Add(dv);
            if (lay.Lines.Count == 0) break;
        }
        return pages;
    }
}
