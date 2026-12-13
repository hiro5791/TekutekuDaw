using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tekuteku.Daw;

public class HistoryEntry
{
    public string By { get; set; } = "user";
    public string Text { get; set; } = "";
    public string Time { get; set; } = "";
    /// <summary>取り消し用：この操作の前（やり直し用の列では後）の曲データ。</summary>
    public string Snapshot { get; set; } = "";
}

class HistoryFile
{
    public List<HistoryEntry> Undo { get; set; } = [];
    public List<HistoryEntry> Redo { get; set; } = [];
}

/// <summary>
/// 1つのプロジェクトファイルを開いて編集する窓口。
/// 画面からの編集も Claude からの編集も、すべて Apply を通る。変更のたびに保存し、履歴に残す。
/// </summary>
public class Session
{
    const int MaxHistory = 200;

    public string FilePath { get; }
    public Project Project { get; private set; }
    List<HistoryEntry> _undo = [];
    List<HistoryEntry> _redo = [];

    public event Action? Changed;
    public IReadOnlyList<HistoryEntry> History => _undo;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    string HistoryPath => FilePath + ".history";

    Session(string path, Project p) { FilePath = Path.GetFullPath(path); Project = p; }

    public static Session Open(string path)
    {
        var s = new Session(path, ProjectIO.Load(path));
        if (File.Exists(s.HistoryPath))
        {
            try
            {
                var h = JsonSerializer.Deserialize<HistoryFile>(File.ReadAllText(s.HistoryPath), ProjectIO.Options);
                if (h != null) { s._undo = h.Undo; s._redo = h.Redo; }
            }
            catch (JsonException) { /* 履歴が壊れていても曲は開く */ }
        }
        return s;
    }

    public static Session Create(string path, string title, double bpm = 120, bool withTrack = false)
    {
        if (File.Exists(path)) throw new DawException(Loc.T("err.exists", path));
        var p = new Project { Title = title, Bpm = bpm };
        if (withTrack) p.Tracks.Add(new Track { Id = p.NewId("t"), Name = Loc.T("track.melody"), Instrument = "lead" });
        var s = new Session(path, p);
        s.Save();
        return s;
    }

    void Save()
    {
        ProjectIO.Save(Project, FilePath);
        var h = new HistoryFile { Undo = _undo, Redo = _redo };
        File.WriteAllText(HistoryPath, JsonSerializer.Serialize(h, new JsonSerializerOptions(ProjectIO.Options) { WriteIndented = false }));
    }

    static string Now => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>操作を1つ実行する。戻り値は何をしたかの説明。</summary>
    public string Apply(JsonObject op, string by)
    {
        op = (JsonObject)JsonNode.Parse(op.ToJsonString())!;   // 数値の型をそろえる
        string before = ProjectIO.ToJson(Project, false);
        string text;
        try { text = Execute(op, by); }
        catch { Project = ProjectIO.FromJson(before); throw; }
        _undo.Add(new HistoryEntry { By = by, Text = text, Time = Now, Snapshot = before });
        if (_undo.Count > MaxHistory) _undo.RemoveAt(0);
        _redo.Clear();
        Save();
        Changed?.Invoke();
        return text;
    }

    public string Undo()
    {
        if (_undo.Count == 0) throw new DawException(Loc.T("err.nothingToUndo"));
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        string current = ProjectIO.ToJson(Project, false);
        Project = ProjectIO.FromJson(e.Snapshot);
        _redo.Add(new HistoryEntry { By = e.By, Text = e.Text, Time = e.Time, Snapshot = current });
        Save();
        Changed?.Invoke();
        return Loc.T("op.undo", e.Text);
    }

    public string Redo()
    {
        if (_redo.Count == 0) throw new DawException(Loc.T("err.nothingToRedo"));
        var e = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        string current = ProjectIO.ToJson(Project, false);
        Project = ProjectIO.FromJson(e.Snapshot);
        _undo.Add(new HistoryEntry { By = e.By, Text = e.Text, Time = e.Time, Snapshot = current });
        Save();
        Changed?.Invoke();
        return Loc.T("op.redo", e.Text);
    }

    string Execute(JsonObject o, string by)
    {
        var p = Project;
        string kind = J.Str(o, "op") ?? throw new DawException(Loc.T("err.missing", "op"));
        switch (kind)
        {
            case "addTrack":
            {
                string name = J.Str(o, "name") ?? Loc.T("track.default", p.Tracks.Count + 1);
                if (p.Tracks.Any(t => t.Name == name)) throw new DawException(Loc.T("err.trackExists", name));
                string inst = J.Str(o, "instrument") ?? "lead";
                CheckInstrument(inst);
                p.Tracks.Add(new Track { Id = p.NewId("t"), Name = name, Instrument = inst });
                return Loc.T("op.addTrack", name);
            }
            case "removeTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                p.Tracks.Remove(t);
                return Loc.T("op.removeTrack", t.Name);
            }
            case "setTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                var changes = new List<string>();
                if (J.Str(o, "name") is { } name)
                {
                    if (p.Tracks.Any(x => x != t && x.Name == name)) throw new DawException(Loc.T("err.trackExists", name));
                    changes.Add(Loc.T("chg.name", name)); t.Name = name;
                }
                if (J.Str(o, "instrument") is { } inst) { CheckInstrument(inst); t.Instrument = inst; changes.Add(Loc.T("chg.instrument", Synth.DisplayName(inst))); }
                if (J.Num(o, "volume") is { } vol) { t.Volume = Math.Clamp(vol, 0, 1.5); changes.Add(Loc.T("chg.volume", Loc.N(t.Volume))); }
                if (J.Num(o, "pan") is { } pan) { t.Pan = Math.Clamp(pan, -1, 1); changes.Add(Loc.T("chg.pan", Loc.N(t.Pan))); }
                if (J.Bool(o, "mute") is { } mute) { t.Mute = mute; changes.Add(Loc.T(mute ? "chg.mute" : "chg.unmute")); }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                return Loc.T("op.setTrack", t.Name, string.Join(", ", changes));
            }
            case "addNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                if (o["notes"] is not JsonArray arr || arr.Count == 0) throw new DawException(Loc.T("err.missing", "notes"));
                foreach (var item in arr)
                {
                    if (item is not JsonObject n) throw new DawException(Loc.T("err.missing", "notes"));
                    AddNote(t, Pitch.FromNode(n["pitch"]),
                        J.Num(n, "start") ?? throw new DawException(Loc.T("err.missing", "start")),
                        J.Num(n, "length") ?? 1, (int)(J.Num(n, "velocity") ?? 100), by);
                }
                return Loc.T("op.addNotes", t.Name, arr.Count);
            }
            case "addChord":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string chord = J.Str(o, "chord") ?? throw new DawException(Loc.T("err.missing", "chord"));
                double start = J.Num(o, "start") ?? 0, length = J.Num(o, "length") ?? 4;
                foreach (int pitch in Chords.Pitches(chord, (int)(J.Num(o, "octave") ?? 3)))
                    AddNote(t, pitch, start, length, (int)(J.Num(o, "velocity") ?? 80), by);
                return Loc.T("op.addChord", t.Name, chord, Loc.N(start));
            }
            case "updateNote":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string id = J.Str(o, "id") ?? throw new DawException(Loc.T("err.missing", "id"));
                var n = t.Notes.FirstOrDefault(x => x.Id == id) ?? throw new DawException(Loc.T("err.noteNotFound", id));
                if (o["pitch"] != null) n.Pitch = Pitch.FromNode(o["pitch"]);
                if (J.Num(o, "start") is { } s) n.Start = s;
                if (J.Num(o, "length") is { } l) n.Length = l;
                if (J.Num(o, "velocity") is { } v) n.Velocity = (int)v;
                Validate(n);
                Sort(t);
                return Loc.T("op.updateNote", t.Name, Pitch.Name(n.Pitch), Loc.N(n.Start));
            }
            case "removeNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                int count;
                if (o["ids"] is JsonArray ids)
                {
                    var set = ids.Select(x => x?.ToString()).ToHashSet();
                    count = t.Notes.RemoveAll(n => set.Contains(n.Id));
                }
                else
                {
                    double from = J.Num(o, "from") ?? throw new DawException(Loc.T("err.idsOrRange"));
                    double to = J.Num(o, "to") ?? double.MaxValue;
                    count = t.Notes.RemoveAll(n => n.Start >= from && n.Start < to);
                }
                if (count == 0) throw new DawException(Loc.T("err.noMatch"));
                return Loc.T("op.removeNotes", t.Name, count);
            }
            case "clearTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                int count = t.Notes.Count;
                t.Notes.Clear();
                return Loc.T("op.clearTrack", t.Name, count);
            }
            case "setTempo":
            {
                double bpm = J.Num(o, "bpm") ?? throw new DawException(Loc.T("err.missing", "bpm"));
                if (bpm is < 20 or > 400) throw new DawException(Loc.T("err.tempoRange"));
                p.Bpm = bpm;
                return Loc.T("op.setTempo", Loc.N(bpm));
            }
            case "setTitle":
            {
                p.Title = J.Str(o, "title") ?? throw new DawException(Loc.T("err.missing", "title"));
                return Loc.T("op.setTitle", p.Title);
            }
            default:
                throw new DawException(Loc.T("err.unknownOp", kind));
        }
    }

    static void CheckInstrument(string inst)
    {
        if (!Synth.Instruments.Contains(inst))
            throw new DawException(Loc.T("err.instrument", inst, string.Join(", ", Synth.Instruments)));
    }

    void AddNote(Track t, int pitch, double start, double length, int velocity, string by)
    {
        var n = new Note { Id = Project.NewId("n"), Pitch = pitch, Start = start, Length = length, Velocity = velocity, By = by };
        Validate(n);
        t.Notes.Add(n);
        Sort(t);
    }

    static void Validate(Note n)
    {
        if (n.Pitch is < 0 or > 127) throw new DawException(Loc.T("err.pitchRange"));
        if (n.Start < 0) throw new DawException(Loc.T("err.startRange"));
        if (n.Length <= 0) throw new DawException(Loc.T("err.lengthRange"));
        if (n.Velocity is < 1 or > 127) throw new DawException(Loc.T("err.velocityRange"));
    }

    static void Sort(Track t) => t.Notes = [.. t.Notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch)];
}
