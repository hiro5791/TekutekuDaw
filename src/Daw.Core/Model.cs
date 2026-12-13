using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tekuteku.Daw;

/// <summary>利用者に見せるエラー（文面は日本語）。</summary>
public class DawException(string message) : Exception(message);

public class Note
{
    public string Id { get; set; } = "";
    public int Pitch { get; set; }
    /// <summary>開始位置（拍。4分音符＝1）</summary>
    public double Start { get; set; }
    public double Length { get; set; } = 1;
    public int Velocity { get; set; } = 100;
    /// <summary>置いた人。"user" か "claude"</summary>
    public string By { get; set; } = "user";
    [JsonIgnore] public double End => Start + Length;
}

public class Track
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Instrument { get; set; } = "lead";
    public double Volume { get; set; } = 0.8;
    public double Pan { get; set; }
    public bool Mute { get; set; }
    public List<Note> Notes { get; set; } = [];
}

public class Project
{
    public int Format { get; set; } = 1;
    public string Title { get; set; } = "";
    public double Bpm { get; set; } = 120;
    public int[] TimeSig { get; set; } = [4, 4];
    public string Key { get; set; } = "C";
    public int NextId { get; set; } = 1;
    public List<Track> Tracks { get; set; } = [];

    public string NewId(string prefix) => prefix + NextId++;

    [JsonIgnore]
    public double LengthBeats => Tracks.SelectMany(t => t.Notes).Select(n => n.End).DefaultIfEmpty(0).Max();

    /// <summary>ID・名前・番号（1始まり）のどれかでトラックを探す。</summary>
    public Track FindTrack(string? key)
    {
        if (string.IsNullOrEmpty(key)) throw new DawException(Loc.T("err.trackRequired"));
        var t = Tracks.FirstOrDefault(x => x.Id == key) ?? Tracks.FirstOrDefault(x => x.Name == key);
        if (t == null && int.TryParse(key, out int i) && i >= 1 && i <= Tracks.Count) t = Tracks[i - 1];
        return t ?? throw new DawException(Loc.T("err.trackNotFound", key));
    }
}

public static class ProjectIO
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static string ToJson(Project p, bool pretty = true)
    {
        if (!pretty) return JsonSerializer.Serialize(p, Compact);
        string s = JsonSerializer.Serialize(p, Options);
        // 入れ子のないオブジェクト・配列（音1つなど）は1行にまとめて、人が読みやすくする
        s = Regex.Replace(s, @"\{[^{}\[\]]*\}|\[[^{}\[\]]*\]", m => Regex.Replace(m.Value, @"\s*\n\s*", " "));
        return s;
    }

    public static Project FromJson(string json) =>
        JsonSerializer.Deserialize<Project>(json, Options) ?? throw new DawException(Loc.T("err.projectUnreadable"));

    public static Project Load(string path)
    {
        if (!File.Exists(path)) throw new DawException(Loc.T("err.projectMissing", path));
        return FromJson(File.ReadAllText(path));
    }

    public static void Save(Project p, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson(p));
        File.Move(tmp, path, true);
    }
}

public static class Pitch
{
    static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>中央のドは C4（MIDI 60）。</summary>
    public static string Name(int midi) => Names[midi % 12] + (midi / 12 - 1);
    public static bool IsBlack(int midi) => (midi % 12) is 1 or 3 or 6 or 8 or 10;

    public static int PitchClass(string letter, string accidental)
    {
        int pc = "C D EF G A B".IndexOf(char.ToUpperInvariant(letter[0]));
        if (pc < 0) throw new DawException(Loc.T("err.noteName", letter));
        if (accidental is "#" or "♯") pc++;
        if (accidental is "b" or "♭") pc--;
        return pc;
    }

    public static int Parse(string s)
    {
        s = s.Trim();
        if (int.TryParse(s, out int n)) return Check(n);
        var m = Regex.Match(s, @"^([A-Ga-g])([#b♯♭]?)(-?\d)$");
        if (!m.Success) throw new DawException(Loc.T("err.noteName", s));
        return Check(PitchClass(m.Groups[1].Value, m.Groups[2].Value) + (int.Parse(m.Groups[3].Value) + 1) * 12);
    }

    static int Check(int n) => n is >= 0 and <= 127 ? n : throw new DawException(Loc.T("err.pitchRange"));

    public static int FromNode(JsonNode? node)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue(out int i)) return Check(i);
            if (v.TryGetValue(out double d)) return Check((int)Math.Round(d));
            if (v.TryGetValue(out string? s) && s != null) return Parse(s);
        }
        throw new DawException(Loc.T("err.missing", "pitch"));
    }
}

public static class Chords
{
    static readonly Dictionary<string, int[]> Qualities = new()
    {
        [""] = [0, 4, 7], ["M"] = [0, 4, 7], ["m"] = [0, 3, 7],
        ["7"] = [0, 4, 7, 10], ["M7"] = [0, 4, 7, 11], ["maj7"] = [0, 4, 7, 11], ["m7"] = [0, 3, 7, 10],
        ["dim"] = [0, 3, 6], ["dim7"] = [0, 3, 6, 9], ["m7b5"] = [0, 3, 6, 10], ["aug"] = [0, 4, 8],
        ["sus4"] = [0, 5, 7], ["sus2"] = [0, 2, 7], ["6"] = [0, 4, 7, 9], ["m6"] = [0, 3, 7, 9],
        ["add9"] = [0, 4, 7, 14], ["9"] = [0, 4, 7, 10, 14], ["m9"] = [0, 3, 7, 10, 14], ["M9"] = [0, 4, 7, 11, 14],
        ["7sus4"] = [0, 5, 7, 10],
    };

    /// <summary>コード名（C、Am7、F/A など）を音の高さの並びにする。</summary>
    public static List<int> Pitches(string chord, int octave = 3)
    {
        var m = Regex.Match(chord.Trim(), @"^([A-G])([#b♯♭]?)([^/]*)(?:/([A-G])([#b♯♭]?))?$");
        if (!m.Success || !Qualities.TryGetValue(m.Groups[3].Value, out var iv))
            throw new DawException(Loc.T("err.chordName", chord));
        int root = (octave + 1) * 12 + Pitch.PitchClass(m.Groups[1].Value, m.Groups[2].Value);
        var list = iv.Select(i => root + i).ToList();
        if (m.Groups[4].Success)
        {
            int bass = (octave + 1) * 12 + Pitch.PitchClass(m.Groups[4].Value, m.Groups[5].Value);
            while (bass >= root) bass -= 12;
            list.Insert(0, bass);
        }
        return list;
    }
}

static class J
{
    public static string? Str(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out string? s)) return s;
        return v.ToJsonString();
    }

    public static double? Num(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        throw new DawException(Loc.T("err.number", k));
    }

    public static bool? Bool(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out bool b)) return b;
        if (v.TryGetValue(out string? s)) return s is "true" or "1" or "on";
        return null;
    }
}
