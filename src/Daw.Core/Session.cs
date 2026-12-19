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
    const double Eps = 1e-6;

    public string FilePath { get; }
    Project _project = null!;
    public Project Project
    {
        get => _project;
        private set { _project = value; _project.BaseDir = Path.GetDirectoryName(FilePath); }
    }
    public string BaseDir => Path.GetDirectoryName(FilePath)!;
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
        if (withTrack) p.Tracks.Add(new Track { Id = p.NewId("t"), Name = Loc.T("track.melody"), Instrument = "piano" });
        // 最初からリバーブとディレイのバスを用意しておく（センドで送るだけで使える）
        p.Buses.Add(new Bus { Id = p.NewId("b"), Name = Loc.T("bus.reverb"), Effects = [new Effect { Id = p.NewId("f"), Type = "reverb", Params = { ["mix"] = 1 } }] });
        p.Buses.Add(new Bus { Id = p.NewId("b"), Name = Loc.T("bus.delay"), Effects = [new Effect { Id = p.NewId("f"), Type = "delay", Params = { ["mix"] = 1 } }] });
        var s = new Session(path, p);
        s.Save();
        return s;
    }

    /// <summary>曲のファイルの拡張子。Windows でダブルクリックして開けるよう、てくてく作曲だけの名前にしている（中身は JSON）。</summary>
    public const string FileExt = ".tkdaw";
    /// <summary>0.1.0 までの曲のファイルの拡張子。今も開けて、そのままの名前で保存する。</summary>
    public const string OldFileExt = ".tkd.json";
    /// <summary>開く窓のファイルの種類の指定（新しい形と前の形の両方）</summary>
    public const string FileFilter = "*" + FileExt + ";*" + OldFileExt;

    /// <summary>曲のファイルの名前か（新しい形か前の形）</summary>
    public static bool IsProjectFile(string path) =>
        path.EndsWith(FileExt, StringComparison.OrdinalIgnoreCase) || path.EndsWith(OldFileExt, StringComparison.OrdinalIgnoreCase);

    /// <summary>フォルダの中の曲のファイル。新しい形を先に探し、無ければ前の形。</summary>
    public static string? FindProjectIn(string dir) =>
        Directory.GetFiles(dir, "*" + FileExt).FirstOrDefault() ?? Directory.GetFiles(dir, "*" + OldFileExt).FirstOrDefault();

    /// <summary>
    /// プロジェクトをフォルダで作る：親フォルダ\曲名\曲名.tkdaw と、録音・書き出しのフォルダ。
    /// </summary>
    public static Session CreateProject(string parentDir, string name, double bpm = 120, bool withTrack = false)
    {
        name = name.Trim();
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new DawException(Loc.T("err.projectName", name));
        string dir = Path.Combine(parentDir, name);
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new DawException(Loc.T("err.exists", dir));
        Directory.CreateDirectory(dir);
        var s = Create(Path.Combine(dir, name + FileExt), name, bpm, withTrack);
        s.Project.AudioDir = Loc.T("dir.audio");
        s.Project.ExportDir = Loc.T("dir.export");
        Directory.CreateDirectory(Path.Combine(dir, s.Project.AudioDir));
        Directory.CreateDirectory(Path.Combine(dir, s.Project.ExportDir));
        s.Save();
        return s;
    }

    /// <summary>プロジェクトが自分のフォルダを持っているか（古い形は曲のファイルとフォルダが並んでいるだけ）</summary>
    public bool IsFolderProject => Project.AudioDir != null;

    /// <summary>録音・読み込んだ音声を入れるフォルダ。</summary>
    public string AudioDir => Path.Combine(BaseDir, Project.AudioDir ?? Path.GetFileName(FilePath).Split('.')[0] + ".files");

    /// <summary>書き出しの最初のフォルダ。</summary>
    public string ExportDir => Project.ExportDir != null ? Path.Combine(BaseDir, Project.ExportDir) : BaseDir;

    public string Name => Path.GetFileName(FilePath).Split('.')[0];

    /// <summary>
    /// 別名で保存：プロジェクトを丸ごと 親フォルダ\新しい名前 に写す。戻り値は新しい曲のファイル。
    /// 古い形の曲は、曲のファイルと音声のフォルダだけを写して、フォルダの形にする。
    /// </summary>
    public string SaveAs(string parentDir, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new DawException(Loc.T("err.projectName", newName));
        string dir = Path.Combine(parentDir, newName);
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()) throw new DawException(Loc.T("err.exists", dir));
        if (IsFolderProject && Path.GetFullPath(dir).StartsWith(Path.GetFullPath(BaseDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new DawException(Loc.T("err.saveInside"));
        Directory.CreateDirectory(dir);
        var p = ProjectIO.FromJson(ProjectIO.ToJson(Project, false));
        if (IsFolderProject)
        {
            CopyDir(BaseDir, dir, skip: f => Path.GetFullPath(f).Equals(FilePath, StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(f).Equals(HistoryPath, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            if (Directory.Exists(AudioDir)) CopyDir(AudioDir, Path.Combine(dir, Path.GetFileName(AudioDir)), _ => false);
            p.AudioDir = Path.GetFileName(AudioDir);
            p.ExportDir = Loc.T("dir.export");
            Directory.CreateDirectory(Path.Combine(dir, p.AudioDir));
            Directory.CreateDirectory(Path.Combine(dir, p.ExportDir));
        }
        if (p.Title == Name || p.Title.Length == 0) p.Title = newName;
        string path = Path.Combine(dir, newName + FileExt);
        ProjectIO.Save(p, path);
        if (File.Exists(HistoryPath)) File.Copy(HistoryPath, path + ".history");
        return path;
    }

    static void CopyDir(string from, string to, Func<string, bool> skip)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from))
            if (!skip(f)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)), skip);
    }

    /// <summary>
    /// プロジェクトを置く最初の場所：ドキュメント\Tekuteku DAW。
    /// TEKUTEKU_DOCUMENTS があればドキュメントの代わりにそれを使う（マニュアルや記事の画面を、
    /// 撮る人のユーザー名が写らない場所で撮るため。テストで本物のドキュメントを汚さないためにも使える）。
    /// </summary>
    public static string DefaultDir => Path.Combine(DocumentsDir, "Tekuteku DAW");

    static string DocumentsDir =>
        Environment.GetEnvironmentVariable("TEKUTEKU_DOCUMENTS") is { Length: > 0 } d ? d
        : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    void Save()
    {
        ProjectIO.Save(Project, FilePath);
        var h = new HistoryFile { Undo = _undo, Redo = _redo };
        File.WriteAllText(HistoryPath, JsonSerializer.Serialize(h, new JsonSerializerOptions(ProjectIO.Options) { WriteIndented = false }));
    }

    /// <summary>元に戻す・やり直すでは、ループの範囲はいまのまま残す。</summary>
    Project WithLoop(Project p) { p.Loop = Project.Loop; return p; }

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

    /// <summary>ループの範囲を曲に保存する（変更の履歴には残さない）。</summary>
    public void SetLoop(double start, double end, bool on)
    {
        Project.Loop = end > start ? new LoopRange { Start = start, End = end, On = on } : null;
        Save();
    }

    public string Undo()
    {
        if (_undo.Count == 0) throw new DawException(Loc.T("err.nothingToUndo"));
        var e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        string current = ProjectIO.ToJson(Project, false);
        Project = WithLoop(ProjectIO.FromJson(e.Snapshot));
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
        Project = WithLoop(ProjectIO.FromJson(e.Snapshot));
        _undo.Add(new HistoryEntry { By = e.By, Text = e.Text, Time = e.Time, Snapshot = current });
        Save();
        Changed?.Invoke();
        return Loc.T("op.redo", e.Text);
    }

    // ---- 値の読み取り ----

    static DawException Missing(string k) => new(Loc.T("err.missing", k));

    /// <summary>位置を読む。数（拍）か「小節:拍」の文字列。</summary>
    double? Pos(JsonObject o, string k)
    {
        if (o[k] is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out string? s) && s != null) return Project.ParsePos(s);
        throw new DawException(Loc.T("err.position", v.ToJsonString()));
    }

    double NeedPos(JsonObject o, string k) => Pos(o, k) ?? throw Missing(k);

    string P(double beat) => Project.FormatPos(beat);

    // ---- 操作 ----

    string Execute(JsonObject o, string by)
    {
        var p = Project;
        string kind = J.Str(o, "op") ?? throw Missing("op");
        switch (kind)
        {
            // トラック
            case "addTrack":
            {
                string name = J.Str(o, "name") ?? Loc.T("track.default", p.Tracks.Count + 1);
                if (p.Tracks.Any(t => t.Name == name)) throw new DawException(Loc.T("err.trackExists", name));
                string inst = J.Str(o, "instrument") ?? "piano";
                CheckInstrument(inst);
                p.Tracks.Add(new Track { Id = p.NewId("t"), Name = name, Instrument = inst });
                return Loc.T("op.addTrack", name);
            }
            case "duplicateTrack":
            {
                // トラックを音色・エフェクト・センド・ペダル・オートメーションごと写し、すぐ下に置く（2026-12-19 ゆか「A の4つを足して」）
                var t = p.FindTrack(J.Str(o, "track"));
                var copy = JsonSerializer.Deserialize<Track>(JsonSerializer.Serialize(t, ProjectIO.Options), ProjectIO.Options)!;
                copy.Id = p.NewId("t");
                string name = J.Str(o, "name") ?? "";
                if (name.Length == 0)
                    for (int k = 2; ; k++) { name = $"{t.Name} {k}"; if (!p.Tracks.Any(x => x.Name == name)) break; }
                else if (p.Tracks.Any(x => x.Name == name)) throw new DawException(Loc.T("err.trackExists", name));
                copy.Name = name;
                copy.Solo = false;
                foreach (var c in copy.Clips) { c.Id = p.NewId("c"); foreach (var n in c.Notes) n.Id = p.NewId("n"); }
                var fxMap = new Dictionary<string, string>();
                foreach (var e in copy.Effects) { string id = p.NewId("f"); fxMap[e.Id] = id; e.Id = id; }
                foreach (var a in p.Automations.Where(a => a.Owner == t.Id).ToList())
                {
                    var ac = JsonSerializer.Deserialize<Automation>(JsonSerializer.Serialize(a, ProjectIO.Options), ProjectIO.Options)!;
                    ac.Owner = copy.Id;
                    int dot = ac.Param.IndexOf('.');
                    if (dot > 0 && fxMap.TryGetValue(ac.Param[..dot], out var nid)) ac.Param = nid + ac.Param[dot..];
                    p.Automations.Add(ac);
                }
                p.Tracks.Insert(p.Tracks.IndexOf(t) + 1, copy);
                return Loc.T("op.duplicateTrack", t.Name, name);
            }
            case "removeTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                p.Tracks.Remove(t);
                p.Automations.RemoveAll(a => a.Owner == t.Id);
                return Loc.T("op.removeTrack", t.Name);
            }
            case "moveTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                int idx = Math.Clamp((int)(J.Num(o, "index") ?? throw Missing("index")), 1, p.Tracks.Count);
                p.Tracks.Remove(t);
                p.Tracks.Insert(idx - 1, t);
                return Loc.T("op.moveTrack", t.Name, idx);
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
                if (J.Str(o, "instrument") is { } inst)
                {
                    // sample・sf2 には、そのファイルが設定済みのときだけ戻せる（新しく設定するのは setSample・setSoundFont）
                    if (inst is "sample" or "sf2") { if (t.Source?.Kind != inst) throw new DawException(Loc.T("err.noSource")); }
                    else CheckInstrument(inst);
                    if ((inst == "audio") != t.IsAudio && t.Clips.Count > 0) throw new DawException(Loc.T("err.trackKind", t.Name));
                    t.Instrument = inst;
                    changes.Add(Loc.T("chg.instrument", Synth.TrackSoundName(t)));
                }
                if (J.Num(o, "volume") is { } vol) { t.Volume = Math.Clamp(vol, 0, 1.5); changes.Add(Loc.T("chg.volume", Loc.N(t.Volume))); }
                if (J.Num(o, "pan") is { } pan) { t.Pan = Math.Clamp(pan, -1, 1); changes.Add(Loc.T("chg.pan", Loc.N(t.Pan))); }
                if (J.Bool(o, "mute") is { } mute) { t.Mute = mute; changes.Add(Loc.T(mute ? "chg.mute" : "chg.unmute")); }
                if (J.Bool(o, "solo") is { } solo) { t.Solo = solo; changes.Add(Loc.T(solo ? "chg.solo" : "chg.unsolo")); }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                return Loc.T("op.setTrack", t.Name, string.Join(", ", changes));
            }

            // 音
            case "addNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                if (o["notes"] is not JsonArray arr || arr.Count == 0) throw Missing("notes");
                foreach (var item in arr)
                {
                    if (item is not JsonObject n) throw Missing("notes");
                    var placed = PlaceNote(t, Pitch.FromNode(n["pitch"]), NeedPos(n, "start"),
                        J.Num(n, "length") ?? 1, (int)(J.Num(n, "velocity") ?? 100), by);
                    if (J.Str(n, "art") is { } art) placed.Art = ArtOf(art);
                    if (J.Bool(n, "slur") is { } sl) placed.Slur = sl;
                }
                return Loc.T("op.addNotes", t.Name, arr.Count);
            }
            case "addChord":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string chord = J.Str(o, "chord") ?? throw Missing("chord");
                double start = Pos(o, "start") ?? 0, length = J.Num(o, "length") ?? 4;
                foreach (int pitch in Chords.Pitches(chord, (int)(J.Num(o, "octave") ?? 3)))
                    PlaceNote(t, pitch, start, length, (int)(J.Num(o, "velocity") ?? 80), by);
                return Loc.T("op.addChord", t.Name, chord, P(start));
            }
            case "updateNote":
            {
                var (t, c, n) = p.FindNote(J.Str(o, "id"));
                if (o["pitch"] != null) n.Pitch = Pitch.FromNode(o["pitch"]);
                if (J.Num(o, "length") is { } l) n.Length = l;
                if (J.Num(o, "velocity") is { } v) n.Velocity = (int)Math.Round(v);
                if (J.Str(o, "art") is { } art) n.Art = ArtOf(art);
                if (J.Bool(o, "slur") is { } sl) n.Slur = sl;
                Validate(n);
                if (Pos(o, "start") is { } s) MoveNote(t, c, n, s);
                var (_, c2, _) = p.FindNote(n.Id);
                return Loc.T("op.updateNote", t.Name, Pitch.Name(n.Pitch), P(c2.Start + n.Start));
            }
            case "updateNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                var sel = Select(t, o);
                if (sel.Count == 0) throw new DawException(Loc.T("err.noMatch"));
                var changes = new List<string>();
                if (J.Num(o, "transpose") is { } tr)
                {
                    foreach (var (_, n, _) in sel) { n.Pitch += (int)Math.Round(tr); Validate(n); }
                    changes.Add(Loc.T("chg.transpose", (tr > 0 ? "+" : "") + Loc.N(Math.Round(tr))));
                }
                if (J.Num(o, "velocity") is { } v)
                {
                    foreach (var (_, n, _) in sel) { n.Velocity = (int)Math.Round(v); Validate(n); }
                    changes.Add(Loc.T("chg.velocity", Loc.N(Math.Round(v))));
                }
                if (J.Num(o, "length") is { } len)
                {
                    foreach (var (_, n, _) in sel) { n.Length = len; Validate(n); }
                    changes.Add(Loc.T("chg.length", Loc.N(len)));
                }
                if (J.Num(o, "shift") is { } sh)
                {
                    foreach (var (c, n, abs) in sel) MoveNote(t, c, n, abs + sh);
                    changes.Add(Loc.T("chg.shift", (sh > 0 ? "+" : "") + Loc.N(sh)));
                }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                return Loc.T("op.updateNotes", t.Name, sel.Count, string.Join(", ", changes));
            }
            case "setNoteStyle":
            {
                // 奏法・スラーを変える（ids で選ぶ。track があれば from・to・pitch でも選べる）
                var notes = new List<Note>();
                if (o["track"] != null) notes.AddRange(Select(p.FindTrack(J.Str(o, "track")), o).Select(x => x.Note));
                else if (o["ids"] is JsonArray ids) foreach (var id in ids) notes.Add(p.FindNote(id?.ToString()).Note);
                else throw Missing("ids");
                if (notes.Count == 0) throw new DawException(Loc.T("err.noMatch"));
                string? art = J.Str(o, "art");
                bool? slur = J.Bool(o, "slur");
                if (art == null && slur == null) throw new DawException(Loc.T("err.noChanges"));
                string? a = art != null ? ArtOf(art) : null;
                foreach (var n in notes)
                {
                    if (art != null) n.Art = a;
                    if (slur is bool b) n.Slur = b;
                }
                return Loc.T("op.noteStyle", notes.Count);
            }
            case "pedal":
            {
                // ペダル：down（この位置で踏む。踏んでいる途中なら踏み直す）・up（この位置で離す）・bars（小節ごとに踏む）・clear（すべて外す）
                var t = p.FindTrack(J.Str(o, "track"));
                if (t.IsAudio) throw new DawException(Loc.T("err.audioTrack", t.Name));
                var list = t.Pedal ?? [];
                double last = t.Placed().Select(n => n.End).DefaultIfEmpty(0).Max();
                if (J.Bool(o, "clear") == true) list.Clear();
                else if (J.Bool(o, "bars") == true)
                {
                    list.Clear();
                    foreach (var b in p.Bars(Math.Max(0, last - Eps)))
                        if (t.Placed().Any(n => n.Start < b.End - Eps && n.End > b.Start + Eps))
                            list.Add(new PedalRange { Start = b.Start, End = Math.Min(b.End, Math.Max(last, b.Start + Eps)) });
                }
                else if (Pos(o, "down") is { } d)
                {
                    d = Math.Max(0, d);
                    if (list.FirstOrDefault(r => r.Start < d - Eps && d < r.End - Eps) is { } inside)
                    {
                        list.Add(new PedalRange { Start = d, End = inside.End });
                        inside.End = d;
                    }
                    else if (!list.Any(r => Math.Abs(r.Start - d) < Eps))
                    {
                        double next = list.Where(r => r.Start > d + Eps).Select(r => r.Start).DefaultIfEmpty(double.MaxValue).Min();
                        double end = Math.Min(next, Math.Max(last, p.CeilBar(d + Eps)));
                        list.Add(new PedalRange { Start = d, End = end });
                    }
                }
                else if (Pos(o, "up") is { } u)
                {
                    var r = list.FirstOrDefault(r => r.Start < u - Eps && u <= r.End + Eps) ?? throw new DawException(Loc.T("err.noPedalAt", P(u)));
                    r.End = u;
                }
                else throw Missing("down");
                list.Sort((a, b) => a.Start.CompareTo(b.Start));
                t.Pedal = list.Count > 0 ? list : null;
                return Loc.T("op.pedal", t.Name, list.Count);
            }
            case "setVelocities":
            {
                if (o["velocities"] is not JsonObject map || map.Count == 0) throw Missing("velocities");
                foreach (var (id, val) in map)
                {
                    var (_, _, n) = p.FindNote(id);
                    n.Velocity = (int)Math.Round(J.ToNum(val, "velocity"));
                    Validate(n);
                }
                return Loc.T("op.setVelocities", map.Count);
            }
            case "removeNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                var sel = Select(t, o);
                if (sel.Count == 0) throw new DawException(Loc.T("err.noMatch"));
                foreach (var (c, n, _) in sel) c.Notes.Remove(n);
                return Loc.T("op.removeNotes", t.Name, sel.Count);
            }
            case "clearTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                int count = t.Clips.Sum(c => c.Notes.Count);
                t.Clips.Clear();
                return Loc.T("op.clearTrack", t.Name, count);
            }
            case "quantize":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                double grid = J.Num(o, "grid") ?? 0.25;
                if (grid <= 0) throw new DawException(Loc.T("err.grid"));
                double strength = Math.Clamp(J.Num(o, "strength") ?? 1, 0, 1);
                bool ends = J.Bool(o, "ends") ?? false;
                var sel = Select(t, o);
                if (sel.Count == 0) throw new DawException(Loc.T("err.noMatch"));
                foreach (var (c, n, abs) in sel)
                {
                    double ns = abs + (Math.Round(abs / grid) * grid - abs) * strength;
                    if (ends)
                    {
                        double e = abs + n.Length, ne = e + (Math.Round(e / grid) * grid - e) * strength;
                        n.Length = Math.Max(grid / 4, ne - ns);
                    }
                    MoveNote(t, c, n, Math.Max(0, ns));
                }
                return Loc.T("op.quantize", t.Name, sel.Count, Loc.N(grid));
            }
            case "drumPattern":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                double start = Pos(o, "start") ?? 0, step = J.Num(o, "step") ?? 0.25;
                int repeat = Math.Max(1, (int)(J.Num(o, "repeat") ?? 1));
                if (step <= 0) throw new DawException(Loc.T("err.grid"));
                if (o["rows"] is not JsonObject rows || rows.Count == 0) throw Missing("rows");
                var parsed = new List<(int pitch, string pattern)>();
                foreach (var (key, val) in rows)
                {
                    string pat = new([.. (val?.ToString() ?? "").Where(ch => ch is not (' ' or '|'))]);
                    if (pat.Length == 0 || pat.Any(ch => ch is not ('x' or 'X' or 'o' or '.' or '-' or '_')))
                        throw new DawException(Loc.T("err.drumPattern", val?.ToString() ?? ""));
                    parsed.Add((Drums.Parse(key), pat));
                }
                double span = parsed.Max(r => r.pattern.Length) * step;
                double end = start + span * repeat;
                if (!(J.Bool(o, "keep") ?? false))
                    foreach (var (pitch, _) in parsed) RemoveWhere(t, start, end, n => n.Pitch == pitch);
                int added = 0;
                for (int r = 0; r < repeat; r++)
                    foreach (var (pitch, pat) in parsed)
                        for (int i = 0; i < pat.Length; i++)
                        {
                            int vel = pat[i] switch { 'X' => 120, 'x' => 100, 'o' => 60, _ => 0 };
                            if (vel == 0) continue;
                            double abs = start + r * span + i * step;
                            if (t.Placed().Any(n => n.Pitch == pitch && Math.Abs(n.Start - abs) < Eps)) continue;
                            PlaceNote(t, pitch, abs, step, vel, by);
                            added++;
                        }
                return Loc.T("op.drumPattern", t.Name, added, P(start));
            }

            // クリップ
            case "addClip":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                if (t.IsAudio) throw new DawException(Loc.T("err.audioTrack", t.Name));
                double start = NeedPos(o, "start");
                double len = J.Num(o, "length") ?? p.BarAt(start).Length;
                var c = new Clip { Id = p.NewId("c"), Name = J.Str(o, "name") ?? "", Start = start, Length = len };
                ValidateClip(c);
                CheckOverlap(t, c);
                t.Clips.Add(c);
                SortClips(t);
                return Loc.T("op.addClip", t.Name, P(start), Loc.N(len));
            }
            case "moveClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                var dest = o["track"] != null ? p.FindTrack(J.Str(o, "track")) : t;
                if (dest.IsAudio != c.IsAudio) throw new DawException(Loc.T("err.clipKind", dest.Name));
                c.Start = Pos(o, "start") ?? c.Start;
                ValidateClip(c);
                t.Clips.Remove(c);
                CheckOverlap(dest, c);
                dest.Clips.Add(c);
                SortClips(dest);
                return Loc.T("op.moveClip", c.Id, dest.Name, P(c.Start));
            }
            case "resizeClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                c.Length = J.Num(o, "length") ?? throw Missing("length");
                ValidateClip(c);
                CheckOverlap(t, c);
                return Loc.T("op.resizeClip", c.Id, Loc.N(c.Length));
            }
            case "duplicateClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                var dest = o["track"] != null ? p.FindTrack(J.Str(o, "track")) : t;
                if (dest.IsAudio != c.IsAudio) throw new DawException(Loc.T("err.clipKind", dest.Name));
                int count = Math.Max(1, (int)(J.Num(o, "count") ?? 1));
                double at = Pos(o, "start") ?? c.End;
                for (int k = 0; k < count; k++)
                {
                    var copy = CloneClip(c);
                    copy.Start = at + k * c.Length;
                    ValidateClip(copy);
                    CheckOverlap(dest, copy);
                    dest.Clips.Add(copy);
                }
                SortClips(dest);
                return Loc.T("op.duplicateClip", c.Id, count, P(at));
            }
            case "moveClips":
            {
                // いくつかのクリップをまとめて動かす（copy なら写す）。shift は拍、trackShift はトラックの段の数
                var ids = (o["clips"] as JsonArray ?? throw Missing("clips")).Select(x => x?.ToString() ?? "").ToList();
                double shift = J.Num(o, "shift") ?? 0;
                int tshift = (int)(J.Num(o, "trackShift") ?? 0);
                bool copy = o["copy"]?.GetValue<bool>() == true;
                var items = ids.Select(id => p.FindClip(id)).ToList();
                if (items.Count == 0) throw Missing("clips");
                var moves = new List<(Track From, Clip Clip, Track To)>();
                foreach (var (t, c) in items)
                {
                    int ti = p.Tracks.IndexOf(t) + tshift;
                    if (ti < 0 || ti >= p.Tracks.Count) throw new DawException(Loc.T("err.trackShift"));
                    var dest = p.Tracks[ti];
                    if (dest.IsAudio != c.IsAudio) throw new DawException(Loc.T("err.clipKind", dest.Name));
                    moves.Add((t, c, dest));
                }
                var placed = new List<(Track, Clip)>();
                foreach (var (from, c, _) in moves) if (!copy) from.Clips.Remove(c);
                foreach (var (_, c, dest) in moves)
                {
                    var m = copy ? CloneClip(c) : c;
                    m.Start = c.Start + shift;
                    ValidateClip(m);
                    placed.Add((dest, m));
                }
                foreach (var (dest, m) in placed) { CheckOverlap(dest, m); dest.Clips.Add(m); }
                foreach (var t in placed.Select(x => x.Item1).Distinct()) SortClips(t);
                return Loc.T(copy ? "op.copyClips" : "op.moveClips", placed.Count);
            }
            case "pasteClips":
            {
                // 写しておいたクリップ（中身ごと）を、start から貼る。track は一番上のクリップを置くトラック
                var arr = o["items"] as JsonArray ?? throw Missing("items");
                double start = NeedPos(o, "start");
                var top = p.FindTrack(J.Str(o, "track"));
                int baseIdx = p.Tracks.IndexOf(top);
                var placed = new List<(Track, Clip)>();
                foreach (var it in arr.OfType<JsonObject>())
                {
                    int ti = baseIdx + (int)(J.Num(it, "row") ?? 0);
                    if (ti < 0 || ti >= p.Tracks.Count) throw new DawException(Loc.T("err.trackShift"));
                    var dest = p.Tracks[ti];
                    var src = JsonSerializer.Deserialize<Clip>(it["clip"]?.ToJsonString() ?? throw Missing("clip"), ProjectIO.Options)!;
                    if (dest.IsAudio != src.IsAudio) throw new DawException(Loc.T("err.clipKind", dest.Name));
                    var c = CloneClip(src);
                    c.Start = start + (J.Num(it, "offset") ?? 0);
                    ValidateClip(c);
                    CheckOverlap(dest, c);
                    dest.Clips.Add(c);
                    placed.Add((dest, c));
                }
                foreach (var t in placed.Select(x => x.Item1).Distinct()) SortClips(t);
                return Loc.T("op.pasteClips", placed.Count, P(start));
            }
            case "removeClips":
            {
                var ids = (o["clips"] as JsonArray ?? throw Missing("clips")).Select(x => x?.ToString() ?? "").ToList();
                foreach (var id in ids) { var (t, c) = p.FindClip(id); t.Clips.Remove(c); }
                return Loc.T("op.removeClips", ids.Count);
            }
            case "splitClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                double at = NeedPos(o, "at");
                if (at <= c.Start + Eps || at >= c.End - Eps) throw new DawException(Loc.T("err.splitOutside", P(at)));
                SplitAt(t, c, at);
                return Loc.T("op.splitClip", c.Id, P(at));
            }
            case "addAudio":
            {
                string stored = ImportFile(J.Str(o, "file") ?? throw Missing("file"));
                var au = AudioCache.Load(Synth.Resolve(BaseDir, stored));
                string baseName = Path.GetFileNameWithoutExtension(stored);
                Track t;
                if (o["track"] != null)
                {
                    t = p.FindTrack(J.Str(o, "track"));
                    if (!t.IsAudio) throw new DawException(Loc.T("err.notAudioTrack", t.Name));
                }
                else
                {
                    string name = baseName;
                    for (int k = 2; p.Tracks.Any(x => x.Name == name); k++) name = $"{baseName} {k}";
                    t = new Track { Id = p.NewId("t"), Name = name, Instrument = "audio" };
                    p.Tracks.Add(t);
                }
                double start = Pos(o, "start") ?? 0;
                double offset = J.Num(o, "offset") ?? 0;
                double sec = au.L.Length / (double)au.Rate - offset;
                if (sec <= 0.01) throw new DawException(Loc.T("err.audioShort"));
                var tm = new TempoMap(p);
                double len = J.Num(o, "length") ?? tm.Beat(tm.Seconds(Math.Max(0, start)) + sec) - start;
                var c = new Clip { Id = p.NewId("c"), Name = J.Str(o, "name") ?? baseName, Start = start, Length = len, Audio = stored, Offset = offset };
                ValidateClip(c);
                if (J.Bool(o, "replace") == true) CutAudio(t, c.Start, c.End);
                CheckOverlap(t, c);
                t.Clips.Add(c);
                SortClips(t);
                return Loc.T("op.addAudio", t.Name, P(c.Start), Loc.N(Math.Round(sec, 2)));
            }
            case "trimClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                double ns = Pos(o, "start") ?? c.Start, ne = Pos(o, "end") ?? c.End;
                if (ne <= ns + Eps) throw new DawException(Loc.T("err.lengthRange"));
                if (ns < -Eps) throw new DawException(Loc.T("err.startRange"));
                double d = ns - c.Start;
                if (c.IsAudio)
                {
                    var tm = new TempoMap(p);
                    c.Offset += tm.Seconds(Math.Max(0, ns)) - tm.Seconds(c.Start);
                }
                else if (Math.Abs(d) > Eps)
                {
                    Materialize(c);
                    c.Notes.RemoveAll(n => n.Start < d - Eps);
                    foreach (var n in c.Notes) n.Start -= d;
                }
                c.Start = ns; c.Length = ne - ns;
                ValidateClip(c);
                CheckOverlap(t, c);
                return Loc.T("op.trimClip", c.Id, P(c.Start), P(c.End));
            }
            case "importMidi":
            {
                string file = J.Str(o, "file") ?? throw Missing("file");
                if (!File.Exists(file)) throw new DawException(Loc.T("err.fileMissing", file));
                var song = MidiReader.Read(file);
                double at = Pos(o, "at") ?? 0;
                if (at < 0) throw new DawException(Loc.T("err.startRange"));
                bool withTempo = J.Bool(o, "tempo") ?? !p.Tracks.Any(t => t.Clips.Count > 0);
                if (withTempo)
                {
                    foreach (var (beat, bpm) in song.Tempos)
                    {
                        double bp = Math.Clamp(bpm, 20, 400), b = at + beat;
                        if (b <= Eps) p.Bpm = bp;
                        else { p.Tempos.RemoveAll(x => Math.Abs(x.Beat - b) < Eps); p.Tempos.Add(new TempoChange { Beat = b, Bpm = bp }); }
                    }
                    p.Tempos.Sort((x, y) => x.Beat.CompareTo(y.Beat));
                    foreach (var (beat, num, den) in song.TimeSigs)
                    {
                        if (num is < 1 or > 32 || den is not (1 or 2 or 4 or 8 or 16 or 32)) continue;
                        var bar = p.BarAt(at + beat);
                        int idx = at + beat - bar.Start > bar.Length / 2 ? bar.Bar + 1 : bar.Bar;
                        if (idx <= 1) p.TimeSig = [num, den];
                        else { p.TimeSigs.RemoveAll(x => x.Bar == idx); p.TimeSigs.Add(new TimeSigChange { Bar = idx, Num = num, Den = den }); }
                        p.TimeSigs.Sort((x, y) => x.Bar.CompareTo(y.Bar));
                    }
                    foreach (var (beat, name) in song.Markers)
                    {
                        string n = name;
                        for (int k = 2; p.Markers.Any(m => m.Name == n); k++) n = $"{name} {k}";
                        p.Markers.Add(new Marker { Id = p.NewId("m"), Name = n, Start = at + beat });
                    }
                    p.Markers.Sort((x, y) => x.Start.CompareTo(y.Start));
                }
                // クリップは小節の切れ目まで
                var last = p.BarAt(at + Math.Max(song.End, 1e-3) - 1e-6);
                double len = last.Start + last.Length - at;
                int count = 0;
                foreach (var part in song.Parts)
                {
                    string name = part.Name;
                    for (int k = 2; p.Tracks.Any(t => t.Name == name); k++) name = $"{part.Name} {k}";
                    var t = new Track { Id = p.NewId("t"), Name = name, Instrument = part.Instrument };
                    var c = new Clip { Id = p.NewId("c"), Name = name, Start = at, Length = len };
                    foreach (var n in part.Notes)
                        c.Notes.Add(new Note { Id = p.NewId("n"), Pitch = Math.Clamp(n.Pitch, 0, 127), Start = n.Start, Length = n.Length, Velocity = n.Velocity, By = by });
                    t.Clips.Add(c);
                    p.Tracks.Add(t);
                    count += c.Notes.Count;
                }
                return Loc.T("op.importMidi", Path.GetFileName(file), song.Parts.Count, count);
            }
            case "recordNotes":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                if (o["notes"] is not JsonArray arr) throw Missing("notes");
                if (J.Bool(o, "replace") == true && Pos(o, "from") is { } rf && Pos(o, "to") is { } rt) RemoveWhere(t, rf, rt, _ => true);
                foreach (var item in arr)
                {
                    if (item is not JsonObject n) throw Missing("notes");
                    PlaceNote(t, Pitch.FromNode(n["pitch"]), NeedPos(n, "start"), Math.Max(1 / 32.0, J.Num(n, "length") ?? 0.25),
                        Math.Clamp((int)(J.Num(n, "velocity") ?? 100), 1, 127), "user");
                }
                return Loc.T("op.recordNotes", t.Name, arr.Count);
            }
            case "removeClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                t.Clips.Remove(c);
                return Loc.T("op.removeClip", c.Id, t.Name);
            }
            case "setClip":
            {
                var (t, c) = p.FindClip(J.Str(o, "clip"));
                var changes = new List<string>();
                if (J.Str(o, "name") is { } name) { c.Name = name; changes.Add(Loc.T("chg.name", name)); }
                if (c.IsAudio && (o["loop"] != null || o["repeat"] != null)) throw new DawException(Loc.T("err.audioLoop"));
                if (!c.IsAudio && (o["gain"] != null || o["fadeIn"] != null || o["fadeOut"] != null || o["offset"] != null))
                    throw new DawException(Loc.T("err.notAudioClip", c.Id));
                if (J.Num(o, "gain") is { } gain) { c.Gain = Math.Clamp(gain, -60, 24); changes.Add(Loc.T("chg.gain", Loc.N(c.Gain))); }
                if (J.Num(o, "fadeIn") is { } fi) { c.FadeIn = Math.Max(0, fi); changes.Add(Loc.T("chg.fadeIn", Loc.N(c.FadeIn))); }
                if (J.Num(o, "fadeOut") is { } fo) { c.FadeOut = Math.Max(0, fo); changes.Add(Loc.T("chg.fadeOut", Loc.N(c.FadeOut))); }
                if (J.Num(o, "offset") is { } off) { c.Offset = off; changes.Add(Loc.T("chg.offset", Loc.N(off))); }
                if (J.Num(o, "loop") is { } lp)
                {
                    if (lp <= 0) { Materialize(c); changes.Add(Loc.T("chg.loopOff")); }
                    else { c.Loop = lp; changes.Add(Loc.T("chg.loop", Loc.N(lp))); }
                }
                if (J.Num(o, "repeat") is { } rep)
                {
                    if (rep < 1) throw new DawException(Loc.T("err.repeat"));
                    if (c.Loop <= 0) c.Loop = c.Length;
                    c.Length = c.Loop * Math.Round(rep);
                    changes.Add(Loc.T("chg.repeat", Loc.N(Math.Round(rep))));
                }
                if (J.Num(o, "length") is { } len) { c.Length = len; changes.Add(Loc.T("chg.length", Loc.N(len))); }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                ValidateClip(c);
                CheckOverlap(t, c);
                return Loc.T("op.setClip", c.Id, string.Join(", ", changes));
            }

            // 範囲
            case "copyRange":
            {
                double from = NeedPos(o, "from"), to = NeedPos(o, "to"), dest = NeedPos(o, "dest");
                if (to <= from + Eps) throw new DawException(Loc.T("err.range"));
                if (dest < 0) throw new DawException(Loc.T("err.startRange"));
                var tracks = o["track"] != null ? [p.FindTrack(J.Str(o, "track"))] : p.Tracks.ToList();
                int count = 0;
                foreach (var t in tracks)
                {
                    var src = t.Placed().Where(n => n.Start >= from - Eps && n.Start < to - Eps).ToList();
                    if (src.Count == 0) continue;
                    double dEnd = dest + (to - from);
                    if (!t.Clips.Any(c => c.Start < dEnd - Eps && dest < c.End - Eps))
                    {
                        t.Clips.Add(new Clip { Id = p.NewId("c"), Start = dest, Length = to - from });
                        SortClips(t);
                    }
                    foreach (var n in src)
                    {
                        var placed = PlaceNote(t, n.Pitch, dest + n.Start - from, n.Length, n.Velocity, n.Note.By);
                        placed.Art = n.Note.Art; placed.Slur = n.Note.Slur;
                        count++;
                    }
                }
                if (o["track"] == null)
                    foreach (var ch in p.Chords.Where(c => c.Start >= from - Eps && c.Start < to - Eps).ToList())
                        SetChord(dest + ch.Start - from, Math.Min(ch.Length, to - ch.Start), ch.Name);
                return Loc.T("op.copyRange", P(from), P(to), P(dest), count);
            }
            case "clearRange":
            {
                double from = NeedPos(o, "from"), to = NeedPos(o, "to");
                if (to <= from + Eps) throw new DawException(Loc.T("err.range"));
                var tracks = o["track"] != null ? [p.FindTrack(J.Str(o, "track"))] : p.Tracks.ToList();
                int count = 0;
                foreach (var t in tracks)
                {
                    count += RemoveWhere(t, from, to, _ => true);
                    CutAudio(t, from, to);
                    t.Clips.RemoveAll(c => c.Notes.Count == 0 && c.Start >= from - Eps && c.End <= to + Eps);
                }
                if (o["track"] == null) p.Chords.RemoveAll(c => c.Start >= from - Eps && c.Start < to - Eps);
                return Loc.T("op.clearRange", P(from), P(to), count);
            }

            // マーカー
            case "addMarker":
            {
                string name = J.Str(o, "name") ?? throw Missing("name");
                if (p.Markers.Any(m => m.Name == name)) throw new DawException(Loc.T("err.markerExists", name));
                double start = NeedPos(o, "start");
                if (start < 0) throw new DawException(Loc.T("err.startRange"));
                p.Markers.Add(new Marker { Id = p.NewId("m"), Name = name, Start = start });
                p.Markers.Sort((a, b) => a.Start.CompareTo(b.Start));
                return Loc.T("op.addMarker", name, P(start));
            }
            case "setMarker":
            {
                var m = p.FindMarker(J.Str(o, "marker"));
                var changes = new List<string>();
                if (J.Str(o, "name") is { } name)
                {
                    if (p.Markers.Any(x => x != m && x.Name == name)) throw new DawException(Loc.T("err.markerExists", name));
                    m.Name = name; changes.Add(Loc.T("chg.name", name));
                }
                if (Pos(o, "start") is { } s)
                {
                    if (s < 0) throw new DawException(Loc.T("err.startRange"));
                    m.Start = s; changes.Add(Loc.T("chg.position", P(s)));
                }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                p.Markers.Sort((a, b) => a.Start.CompareTo(b.Start));
                return Loc.T("op.setMarker", m.Name, string.Join(", ", changes));
            }
            case "removeMarker":
            {
                var m = p.FindMarker(J.Str(o, "marker"));
                p.Markers.Remove(m);
                return Loc.T("op.removeMarker", m.Name);
            }

            // コードトラック
            case "setChord":
            {
                string name = J.Str(o, "chord") ?? throw Missing("chord");
                Chords.Pitches(name);
                double start = NeedPos(o, "start");
                double len = J.Num(o, "length") ?? p.BarAt(start).End - start;
                SetChord(start, len, name);
                return Loc.T("op.setChord", name, P(start));
            }
            case "setChords":
            {
                if (o["chords"] is not JsonArray names || names.Count == 0) throw Missing("chords");
                double start = Pos(o, "start") ?? 0, pos = start;
                double? each = J.Num(o, "each");
                foreach (var nd in names)
                {
                    string name = nd?.ToString() ?? "";
                    double len = each ?? p.BarAt(pos).End - pos;
                    if (name is not ("-" or "")) { Chords.Pitches(name); SetChord(pos, len, name); }
                    pos += len;
                }
                return Loc.T("op.setChords", string.Join(" ", names.Select(n => n?.ToString())), P(start));
            }
            case "removeChord":
            {
                double at = NeedPos(o, "at");
                var ch = p.ChordAt(at) ?? throw new DawException(Loc.T("err.noChordAt", P(at)));
                p.Chords.Remove(ch);
                return Loc.T("op.removeChord", ch.Name, P(ch.Start));
            }
            case "chordsToTrack":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string style = J.Str(o, "style") ?? "block";
                if (!Chords.Styles.Contains(style)) throw new DawException(Loc.T("err.style", style, string.Join(" ", Chords.Styles)));
                int octave = (int)(J.Num(o, "octave") ?? (style.StartsWith("bass") ? 2 : 3));
                int vel = (int)(J.Num(o, "velocity") ?? 80);
                double from = Pos(o, "from") ?? 0, to = Pos(o, "to") ?? double.MaxValue;
                var list = p.Chords.Where(c => c.Start >= from - Eps && c.Start < to - Eps).ToList();
                if (list.Count == 0) throw new DawException(Loc.T("err.noChords"));
                if (J.Bool(o, "replace") ?? false)
                    foreach (var ch in list) RemoveWhere(t, ch.Start, ch.End, _ => true);
                int before = t.Clips.Sum(c => c.Notes.Count);
                foreach (var ch in list)
                {
                    var ps = Chords.Pitches(ch.Name, octave);
                    switch (style)
                    {
                        case "block":
                            foreach (int pt in ps) PlaceNote(t, pt, ch.Start, ch.Length, vel, by);
                            break;
                        case "beat":
                            for (double b = ch.Start; b < ch.End - Eps; b += 1)
                                foreach (int pt in ps) PlaceNote(t, pt, b, Math.Min(1, ch.End - b), vel, by);
                            break;
                        case "arp":
                        {
                            int i = 0;
                            for (double b = ch.Start; b < ch.End - Eps; b += 0.5, i++)
                                PlaceNote(t, ps[i % ps.Count], b, Math.Min(0.5, ch.End - b), vel, by);
                            break;
                        }
                        case "bass":
                            PlaceNote(t, ps[0], ch.Start, ch.Length, vel, by);
                            break;
                        case "bass8":
                            for (double b = ch.Start; b < ch.End - Eps; b += 0.5)
                                PlaceNote(t, ps[0], b, Math.Min(0.5, ch.End - b), vel, by);
                            break;
                    }
                }
                return Loc.T("op.chordsToTrack", t.Name, t.Clips.Sum(c => c.Notes.Count) - before, Loc.T("style." + style));
            }

            // 曲全体
            case "setTempo":
            {
                double bpm = J.Num(o, "bpm") ?? throw Missing("bpm");
                if (bpm is < 20 or > 400) throw new DawException(Loc.T("err.tempoRange"));
                double at = Pos(o, "at") ?? 0;
                if (at <= Eps) { p.Bpm = bpm; return Loc.T("op.setTempo", Loc.N(bpm)); }
                p.Tempos.RemoveAll(x => Math.Abs(x.Beat - at) < Eps);
                p.Tempos.Add(new TempoChange { Beat = at, Bpm = bpm });
                p.Tempos.Sort((a, b) => a.Beat.CompareTo(b.Beat));
                return Loc.T("op.setTempoAt", Loc.N(bpm), P(at));
            }
            case "removeTempo":
            {
                double at = NeedPos(o, "at");
                if (p.Tempos.RemoveAll(x => Math.Abs(x.Beat - at) < Eps) == 0) throw new DawException(Loc.T("err.noTempoAt", P(at)));
                return Loc.T("op.removeTempo", P(at));
            }
            case "setTimeSig":
            {
                int bar = (int)(J.Num(o, "bar") ?? 1);
                int num = (int)(J.Num(o, "num") ?? throw Missing("num")), den = (int)(J.Num(o, "den") ?? throw Missing("den"));
                if (num is < 1 or > 32 || den is not (1 or 2 or 4 or 8 or 16 or 32)) throw new DawException(Loc.T("err.timeSig", $"{num}/{den}"));
                if (bar < 1) throw new DawException(Loc.T("err.barRange"));
                if (bar == 1) p.TimeSig = [num, den];
                else
                {
                    p.TimeSigs.RemoveAll(x => x.Bar == bar);
                    p.TimeSigs.Add(new TimeSigChange { Bar = bar, Num = num, Den = den });
                    p.TimeSigs.Sort((a, b) => a.Bar.CompareTo(b.Bar));
                }
                return Loc.T("op.setTimeSig", num, den, bar);
            }
            case "removeTimeSig":
            {
                int bar = (int)(J.Num(o, "bar") ?? throw Missing("bar"));
                if (p.TimeSigs.RemoveAll(x => x.Bar == bar) == 0) throw new DawException(Loc.T("err.noTimeSigAt", bar));
                return Loc.T("op.removeTimeSig", bar);
            }
            case "setKey":
            {
                string key = Scales.Normalize(J.Str(o, "key") ?? throw Missing("key"));
                int bar = (int)(J.Num(o, "bar") ?? 1);
                if (bar < 1) throw new DawException(Loc.T("err.barRange"));
                if (bar == 1) { p.Key = key; return Loc.T("op.setKey", p.Key); }
                p.KeyChanges.RemoveAll(x => x.Bar == bar);
                p.KeyChanges.Add(new KeyChange { Bar = bar, Key = key });
                p.KeyChanges.Sort((a, b) => a.Bar.CompareTo(b.Bar));
                return Loc.T("op.setKeyAt", key, bar);
            }
            case "insertBars":
                return ShiftBars((int)(J.Num(o, "bar") ?? throw Missing("bar")), (int)(J.Num(o, "count") ?? 1), true);
            case "removeBars":
                return ShiftBars((int)(J.Num(o, "bar") ?? throw Missing("bar")), (int)(J.Num(o, "count") ?? 1), false);
            case "removeKey":
            {
                int bar = (int)(J.Num(o, "bar") ?? throw Missing("bar"));
                if (p.KeyChanges.RemoveAll(x => x.Bar == bar) == 0) throw new DawException(Loc.T("err.noKeyAt", bar));
                return Loc.T("op.removeKey", bar);
            }
            case "setTitle":
            {
                p.Title = J.Str(o, "title") ?? throw Missing("title");
                return Loc.T("op.setTitle", p.Title);
            }
            // 音色
            case "setSound":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                if (t.Instrument is "drums" or "sample" or "sf2") throw new DawException(Loc.T("err.soundSynthOnly"));
                var changes = new List<string>();
                if (J.Bool(o, "reset") == true) { t.Sound = null; changes.Add(Loc.T("chg.soundReset")); }
                var sp = t.Sound ?? new SoundParams();
                foreach (string w in new[] { "wave", "wave2" })
                    if (J.Str(o, w) is { } wv)
                    {
                        if (!Params.Waves.Contains(wv)) throw new DawException(Loc.T("err.wave", wv, string.Join(" ", Params.Waves)));
                        if (w == "wave") sp.Wave = wv; else sp.Wave2 = wv;
                        changes.Add($"{w}={wv}");
                    }
                if (o["params"] is JsonObject prm)
                    foreach (var (name, val) in prm)
                    {
                        var info = Params.Find(name) ?? throw new DawException(Loc.T("err.soundParam", name, string.Join(" ", Params.All.Select(x => x.Name))));
                        if (val == null) { info.Set(sp, null); changes.Add($"{info.Name}=" + Loc.T("chg.preset")); continue; }
                        double v = J.ToNum(val, info.Name);
                        if (v < info.Min || v > info.Max) throw new DawException(Loc.T("err.paramRange", info.Name, Loc.N(info.Min), Loc.N(info.Max)));
                        info.Set(sp, v);
                        changes.Add($"{info.Name}={Loc.N(v)}");
                    }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                t.Sound = sp.IsEmpty ? null : sp;
                return Loc.T("op.setSound", t.Name, string.Join(", ", changes));
            }
            case "setSample":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string file = J.Str(o, "file") ?? throw Missing("file");
                string stored = ImportFile(file);
                AudioCache.Load(Synth.Resolve(BaseDir, stored));   // 読めるか確かめる
                var z = new SampleZone
                {
                    File = stored,
                    Root = o["root"] is JsonNode rn ? NotePitch(rn) : 60,
                    OneShot = J.Bool(o, "oneShot") ?? false,
                    Loop = J.Bool(o, "loop") ?? false,
                    Tune = J.Num(o, "tune") ?? 0,
                };
                if (o["keys"] is JsonNode keys)
                {
                    string ks = keys.ToString();
                    string[] parts = ks.Split('-', 2);
                    z.Lo = Pitch.Parse(parts[0]);
                    z.Hi = parts.Length > 1 ? Pitch.Parse(parts[1]) : z.Lo;
                    if (z.Hi < z.Lo) (z.Lo, z.Hi) = (z.Hi, z.Lo);
                    // 1つの鍵盤だけに割り当てるときは、その鍵盤でそのままの高さで鳴らす
                    if (o["root"] == null) z.Root = z.Lo;
                }
                bool add = J.Bool(o, "add") ?? false;
                if (!add || t.Source?.Kind != "sample") t.Source = new SoundSource { Kind = "sample", Zones = [] };
                t.Source.Zones ??= [];
                t.Source.Zones.RemoveAll(x => x.Lo >= z.Lo && x.Hi <= z.Hi);
                t.Source.Zones.Add(z);
                if (J.Bool(o, "drums") is { } dr) t.Source.Drums = dr;
                if (J.Num(o, "release") is { } rel) t.Source.Release = Math.Clamp(rel, 0.005, 10);
                t.Instrument = "sample";
                string range = z.Lo == 0 && z.Hi == 127 ? "" : z.Lo == z.Hi ? $" {Pitch.Name(z.Lo)}" : $" {Pitch.Name(z.Lo)}-{Pitch.Name(z.Hi)}";
                return Loc.T("op.setSample", t.Name, Path.GetFileName(stored) + range);
            }
            case "setSoundFont":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                string file = J.Str(o, "file") ?? (t.Source?.Kind == "sf2" ? t.Source.File : null) ?? throw Missing("file");
                string path = FindSoundFont(file);
                var sf = SoundFont.Load(path);
                Sf2Preset? pr;
                if (J.Str(o, "name") is { } nm)
                    pr = sf.Presets.FirstOrDefault(x => x.Name.Equals(nm, StringComparison.OrdinalIgnoreCase))
                        ?? sf.Presets.FirstOrDefault(x => x.Name.Contains(nm, StringComparison.OrdinalIgnoreCase))
                        ?? throw new DawException(Loc.T("err.sf2Name", nm));
                else
                {
                    int bank = (int)(J.Num(o, "bank") ?? (J.Bool(o, "drums") == true ? 128 : 0));
                    int preset = (int)(J.Num(o, "preset") ?? 0);
                    pr = sf.Find(bank, preset) ?? throw new DawException(Loc.T("err.sf2Preset", bank, preset));
                }
                t.Source = new SoundSource
                {
                    Kind = "sf2", File = StorePath(path), Bank = pr.Bank, Preset = pr.Preset, Name = pr.Name,
                    Drums = J.Bool(o, "drums") ?? pr.Bank == 128,
                };
                t.Instrument = "sf2";
                return Loc.T("op.setSoundFont", t.Name, pr.Name, pr.Bank, pr.Preset);
            }

            // ミキサー
            case "addEffect":
            {
                var (chain, owner, isBus) = Chain(p, o);
                string type = J.Str(o, "type") ?? throw Missing("type");
                var ft = FxTypes.Find(type) ?? throw new DawException(Loc.T("err.fxType", type, string.Join(" ", FxTypes.All.Select(t => t.Name))));
                var e = new Effect { Id = p.NewId("f"), Type = ft.Name };
                // バスに差すリバーブ・ディレイ・コーラスは、元の音を混ぜない（トラックの音はそのまま別に鳴っているため）
                if (isBus && ft.Name is "reverb" or "delay" or "chorus") e.Params["mix"] = 1;
                SetParams(e, o["params"] as JsonObject, null);
                int idx = J.Num(o, "index") is { } ix ? Math.Clamp((int)ix - 1, 0, chain.Count) : chain.Count;
                chain.Insert(idx, e);
                return Loc.T("op.addEffect", owner, Loc.T("fx." + ft.Name), e.Id);
            }
            case "setEffect":
            {
                var (_, e, owner) = p.FindEffect(J.Str(o, "effect"));
                var changes = new List<string>();
                SetParams(e, o["params"] as JsonObject, changes);
                if (J.Bool(o, "bypass") is { } bp) { e.Bypass = bp; changes.Add(Loc.T(bp ? "chg.bypass" : "chg.unbypass")); }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                return Loc.T("op.setEffect", owner, Loc.T("fx." + e.Type), string.Join(", ", changes));
            }
            case "removeEffect":
            {
                var (chain, e, owner) = p.FindEffect(J.Str(o, "effect"));
                chain.Remove(e);
                p.Automations.RemoveAll(a => a.Param.StartsWith(e.Id + "."));
                return Loc.T("op.removeEffect", owner, Loc.T("fx." + e.Type));
            }
            case "moveEffect":
            {
                var (chain, e, owner) = p.FindEffect(J.Str(o, "effect"));
                int idx = Math.Clamp((int)(J.Num(o, "index") ?? throw Missing("index")), 1, chain.Count);
                chain.Remove(e);
                chain.Insert(idx - 1, e);
                return Loc.T("op.moveEffect", owner, Loc.T("fx." + e.Type), idx);
            }
            case "addBus":
            {
                string name = J.Str(o, "name") ?? Loc.T("bus.default", p.Buses.Count + 1);
                if (p.Buses.Any(b => b.Name == name)) throw new DawException(Loc.T("err.busExists", name));
                var bus = new Bus { Id = p.NewId("b"), Name = name };
                if (J.Str(o, "type") is { } type)
                {
                    var ft = FxTypes.Find(type) ?? throw new DawException(Loc.T("err.fxType", type, string.Join(" ", FxTypes.All.Select(t => t.Name))));
                    var e = new Effect { Id = p.NewId("f"), Type = ft.Name };
                    if (ft.Name is "reverb" or "delay" or "chorus") e.Params["mix"] = 1;
                    bus.Effects.Add(e);
                }
                p.Buses.Add(bus);
                return Loc.T("op.addBus", name);
            }
            case "setBus":
            {
                var bus = p.FindBus(J.Str(o, "bus"));
                var changes = new List<string>();
                if (J.Str(o, "name") is { } name)
                {
                    if (p.Buses.Any(x => x != bus && x.Name == name)) throw new DawException(Loc.T("err.busExists", name));
                    changes.Add(Loc.T("chg.name", name)); bus.Name = name;
                }
                if (J.Num(o, "volume") is { } vol) { bus.Volume = Math.Clamp(vol, 0, 1.5); changes.Add(Loc.T("chg.volume", Loc.N(bus.Volume))); }
                if (J.Num(o, "pan") is { } pan) { bus.Pan = Math.Clamp(pan, -1, 1); changes.Add(Loc.T("chg.pan", Loc.N(bus.Pan))); }
                if (J.Bool(o, "mute") is { } mute) { bus.Mute = mute; changes.Add(Loc.T(mute ? "chg.mute" : "chg.unmute")); }
                if (changes.Count == 0) throw new DawException(Loc.T("err.noChanges"));
                return Loc.T("op.setBus", bus.Name, string.Join(", ", changes));
            }
            case "removeBus":
            {
                var bus = p.FindBus(J.Str(o, "bus"));
                p.Buses.Remove(bus);
                foreach (var t in p.Tracks) t.Sends.Remove(bus.Id);
                p.Automations.RemoveAll(a => a.Owner == bus.Id || a.Param == "send:" + bus.Id);
                return Loc.T("op.removeBus", bus.Name);
            }
            case "setSend":
            {
                var t = p.FindTrack(J.Str(o, "track"));
                var bus = p.FindBus(J.Str(o, "bus"));
                double lvl = Math.Clamp(J.Num(o, "level") ?? throw Missing("level"), 0, 1.5);
                if (lvl <= 0) t.Sends.Remove(bus.Id); else t.Sends[bus.Id] = lvl;
                return Loc.T("op.setSend", t.Name, bus.Name, Loc.N(lvl));
            }
            case "setAutomation":
            {
                string owner = J.Bool(o, "master") == true ? "master" : J.Str(o, "bus") is { } bk ? p.FindBus(bk).Id : p.FindTrack(J.Str(o, "track")).Id;
                string param = p.NormalizeParam(J.Str(o, "param") ?? throw Missing("param"));
                var info = p.AutoParams(owner).FirstOrDefault(x => x.Param == param)
                    ?? throw new DawException(Loc.T("err.autoParam", param, string.Join(" ", p.AutoParams(owner).Select(x => x.Param))));
                p.Automations.RemoveAll(a => a.Owner == owner && a.Param == param);
                var pts = new List<AutoPoint>();
                if (o["points"] is JsonArray arr)
                    foreach (var item in arr)
                    {
                        if (item is not JsonObject po) throw Missing("points");
                        double beat = NeedPos(po, "at");
                        double v = J.Num(po, "value") ?? throw Missing("value");
                        if (v < info.Min - 1e-9 || v > info.Max + 1e-9) throw new DawException(Loc.T("err.paramRange", info.Label, Loc.N(info.Min), Loc.N(info.Max)));
                        pts.Add(new AutoPoint { Beat = Math.Max(0, beat), Value = v });
                    }
                pts = pts.OrderBy(x => x.Beat).ToList();
                string who = p.OwnerName(owner);
                if (pts.Count == 0) return Loc.T("op.clearAutomation", who, info.Label);
                p.Automations.Add(new Automation { Owner = owner, Param = param, Points = pts });
                return Loc.T("op.setAutomation", who, info.Label, string.Join(" → ", pts.Select(x => $"{P(x.Beat)}={Loc.N(x.Value)}")));
            }
            case "setMaster":
            {
                double vol = Math.Clamp(J.Num(o, "volume") ?? throw Missing("volume"), 0, 1.5);
                p.Master.Volume = vol;
                return Loc.T("op.setMaster", Loc.N(vol));
            }

            default:
                throw new DawException(Loc.T("err.unknownOp", kind));
        }
    }

    // ---- 下請け ----

    /// <summary>エフェクトを差す先：track・bus・master のどれか。</summary>
    static (List<Effect> Chain, string Owner, bool IsBus) Chain(Project p, JsonObject o)
    {
        if (J.Bool(o, "master") == true) return (p.Master.Effects, Loc.T("mix.master"), true);
        if (J.Str(o, "bus") is { } b) { var bus = p.FindBus(b); return (bus.Effects, bus.Name, true); }
        var t = p.FindTrack(J.Str(o, "track"));
        return (t.Effects, t.Name, false);
    }

    static void SetParams(Effect e, JsonObject? prm, List<string>? changes)
    {
        if (prm == null) return;
        var ft = FxTypes.Find(e.Type)!;
        foreach (var (name, val) in prm)
        {
            var info = ft.Param(name) ?? throw new DawException(Loc.T("err.fxParam", name, Loc.T("fx." + ft.Name), string.Join(" ", ft.Params.Select(x => x.Name))));
            if (val == null) { e.Params.Remove(info.Name); changes?.Add($"{info.Name}=" + FxTypes.Format(info, info.Default)); continue; }
            double v = val is JsonValue jv && jv.TryGetValue(out string? str) ? FxTypes.ParseValue(info, str) : J.ToNum(val, info.Name);
            if (v < info.Min - 1e-9 || v > info.Max + 1e-9) throw new DawException(Loc.T("err.paramRange", info.Name, Loc.N(info.Min), Loc.N(info.Max)));
            if (info.Choices != null) v = Math.Round(v);
            if (Math.Abs(v - info.Default) < 1e-9) e.Params.Remove(info.Name); else e.Params[info.Name] = v;
            changes?.Add($"{info.Name}=" + FxTypes.Format(info, v));
        }
    }

    /// <summary>曲のフォルダの中なら相対パス、外なら絶対パスで覚える。</summary>
    string StorePath(string full)
    {
        string rel = Path.GetRelativePath(BaseDir, full);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? full : rel.Replace('\\', '/');
    }

    /// <summary>サンプルや音声のファイルをプロジェクトの「録音」（前の版の曲は隣の「曲名.files」）に写して、曲と一緒に持ち運べるようにする。</summary>
    string ImportFile(string file)
    {
        string src = Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(Environment.CurrentDirectory, file));
        if (!File.Exists(src))
        {
            string inSong = Synth.Resolve(BaseDir, file);
            if (File.Exists(inSong)) return StorePath(inSong);
            throw new DawException(Loc.T("err.fileMissing", file));
        }
        if (!Path.GetRelativePath(BaseDir, src).StartsWith("..")) return StorePath(src);
        string dir = AudioDir;
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, Path.GetFileName(src));
        if (!File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(src).Length) File.Copy(src, dest, true);
        return StorePath(dest);
    }

    /// <summary>SoundFont を探す：そのままのパス、曲のフォルダ、ドキュメント\Tekuteku DAW\SoundFonts の順。</summary>
    public string FindSoundFont(string file)
    {
        foreach (string c in new[] { file, Synth.Resolve(BaseDir, file), Path.Combine(SoundFontDir, file), Path.Combine(SoundFontDir, file + ".sf2") })
            if (File.Exists(c)) return Path.GetFullPath(c);
        throw new DawException(Loc.T("err.fileMissing", file));
    }

    public static string SoundFontDir => Path.Combine(DocumentsDir, "Tekuteku DAW", "SoundFonts");

    static int NotePitch(JsonNode n) => n is JsonValue v && v.TryGetValue(out double d) ? (int)d : Pitch.Parse(n.ToString());

    static void CheckInstrument(string inst)
    {
        if (inst == "audio") return;
        if (!Synth.Instruments.Contains(inst))
            throw new DawException(Loc.T("err.instrument", inst, string.Join(", ", Synth.Instruments)));
    }

    static void Validate(Note n)
    {
        if (n.Pitch is < 0 or > 127) throw new DawException(Loc.T("err.pitchRange"));
        if (n.Length <= 0) throw new DawException(Loc.T("err.lengthRange"));
        if (n.Velocity is < 1 or > 127) throw new DawException(Loc.T("err.velocityRange"));
    }

    static void ValidateClip(Clip c)
    {
        if (c.Start < -Eps) throw new DawException(Loc.T("err.startRange"));
        if (c.Length <= Eps) throw new DawException(Loc.T("err.lengthRange"));
        c.Start = Math.Max(0, c.Start);
    }

    static void CheckOverlap(Track t, Clip c)
    {
        if (t.Clips.Any(x => x != c && c.Start < x.End - Eps && x.Start < c.End - Eps))
            throw new DawException(Loc.T("err.clipOverlap", t.Name));
    }

    /// <summary>音声のクリップから from〜to の部分を切り取る（録音で上書きするとき、範囲を消すとき）。</summary>
    /// <summary>クリップを at で2つに分け、右側を返す。</summary>
    Clip SplitAt(Track t, Clip c, double at)
    {
        var p = Project;
        Materialize(c);
        double cut = at - c.Start;
        var right = new Clip { Id = p.NewId("c"), Name = c.Name, Start = at, Length = c.End - at };
        if (c.IsAudio)
        {
            var tm = new TempoMap(p);
            right.Audio = c.Audio; right.Gain = c.Gain; right.FadeOut = c.FadeOut;
            right.Offset = c.Offset + tm.Seconds(at) - tm.Seconds(c.Start);
            c.FadeOut = 0;
        }
        foreach (var n in c.Notes.Where(n => n.Start >= cut - Eps).ToList())
        {
            c.Notes.Remove(n);
            n.Start -= cut;
            right.Notes.Add(n);
        }
        c.Length = cut;
        t.Clips.Add(right);
        SortClips(t);
        return right;
    }

    /// <summary>
    /// 小節を入れる（count &gt; 0）・消す（count &lt; 0 のときは -count 小節）。bar から後ろの全部
    /// （音・クリップ・コード・マーカー・テンポ・拍子・調・オートメーション・ペダル）をずらす。
    /// </summary>
    string ShiftBars(int bar, int count, bool insert)
    {
        var p = Project;
        if (bar < 1) throw new DawException(Loc.T("err.barRange"));
        if (count < 1 || count > 999) throw new DawException(Loc.T("err.barCount"));
        double B = p.BarStart(bar);
        if (insert)
        {
            foreach (var ts in p.TimeSigs) if (ts.Bar >= bar) ts.Bar += count;
            foreach (var k in p.KeyChanges) if (k.Bar >= bar) k.Bar += count;
            double L = p.BarStart(bar + count) - B;
            foreach (var t in p.Tracks)
            {
                foreach (var c in t.Clips.Where(c => c.Start < B - Eps && c.End > B + Eps).ToList()) SplitAt(t, c, B);
                foreach (var c in t.Clips) if (c.Start >= B - Eps) c.Start += L;
                if (t.Pedal != null)
                {
                    foreach (var r in t.Pedal.Where(r => r.Start < B - Eps && r.End > B + Eps).ToList())
                    {
                        t.Pedal.Add(new PedalRange { Start = B, End = r.End });
                        r.End = B;
                    }
                    foreach (var r in t.Pedal) if (r.Start >= B - Eps) { r.Start += L; r.End += L; }
                    t.Pedal.Sort((a, b) => a.Start.CompareTo(b.Start));
                }
            }
            foreach (var ch in p.Chords.Where(c => c.Start < B - Eps && c.End > B + Eps).ToList())
            {
                p.Chords.Add(new ChordEvent { Id = p.NewId("k"), Name = ch.Name, Start = B, Length = ch.End - B });
                ch.Length = B - ch.Start;
            }
            foreach (var ch in p.Chords) if (ch.Start >= B - Eps) ch.Start += L;
            p.Chords.Sort((a, b) => a.Start.CompareTo(b.Start));
            foreach (var m in p.Markers) if (m.Start >= B - Eps) m.Start += L;
            foreach (var tc in p.Tempos) if (tc.Beat >= B - Eps && tc.Beat > Eps) tc.Beat += L;
            foreach (var a in p.Automations) foreach (var pt in a.Points) if (pt.Beat >= B - Eps) pt.Beat += L;
            if (p.Loop is { } lp) { if (lp.Start >= B - Eps) lp.Start += L; if (lp.End > B + Eps) lp.End += L; }
            return Loc.T("op.insertBars", bar, count);
        }
        else
        {
            double E = p.BarStart(bar + count), L = E - B;
            // 消す範囲の後ろの拍子・調・テンポを覚えておき、詰めたあとも同じになるようにする
            var sigE = p.BarAt(E);
            string keyE = p.KeyAt(E);
            double bpmE = new TempoMap(p).BpmAt(E);
            bool beyond = p.LengthBeats > E + Eps || p.NotesEnd > E + Eps;
            double F(double x) => x < B ? x : x < E ? B : x - L;
            foreach (var t in p.Tracks)
            {
                foreach (var c in t.Clips.Where(c => c.Start < B - Eps && c.End > B + Eps).ToList()) SplitAt(t, c, B);
                foreach (var c in t.Clips.Where(c => c.Start < E - Eps && c.End > E + Eps).ToList()) SplitAt(t, c, E);
                t.Clips.RemoveAll(c => c.Start >= B - Eps && c.End <= E + Eps);
                foreach (var c in t.Clips) if (c.Start >= E - Eps) c.Start -= L;
                SortClips(t);
                if (t.Pedal != null)
                {
                    foreach (var r in t.Pedal) { r.Start = F(r.Start); r.End = F(r.End); }
                    t.Pedal.RemoveAll(r => r.End - r.Start < Eps);
                    if (t.Pedal.Count == 0) t.Pedal = null;
                }
            }
            foreach (var ch in p.Chords) { double s0 = F(ch.Start), e0 = F(ch.End); ch.Start = s0; ch.Length = e0 - s0; }
            p.Chords.RemoveAll(c => c.Length < Eps);
            if (p.Loop is { } lp) { lp.Start = F(lp.Start); lp.End = F(lp.End); if (lp.End - lp.Start < Eps) p.Loop = null; }
            p.Markers.RemoveAll(m => m.Start >= B - Eps && m.Start < E - Eps);
            foreach (var m in p.Markers) if (m.Start >= E - Eps) m.Start -= L;
            foreach (var a in p.Automations)
            {
                bool inside = a.Points.Any(x => x.Beat >= B - Eps && x.Beat < E - Eps);
                double vE = a.At(E);
                a.Points.RemoveAll(x => x.Beat >= B - Eps && x.Beat < E - Eps);
                foreach (var pt in a.Points) if (pt.Beat >= E - Eps) pt.Beat -= L;
                if (inside) { a.Points.Add(new AutoPoint { Beat = B, Value = vE }); a.Points = [.. a.Points.OrderBy(x => x.Beat)]; }
            }
            p.Tempos.RemoveAll(t => t.Beat >= B - Eps && t.Beat < E - Eps);
            foreach (var t in p.Tempos) if (t.Beat >= E - Eps) t.Beat -= L;
            p.TimeSigs.RemoveAll(t => t.Bar >= bar && t.Bar < bar + count);
            foreach (var t in p.TimeSigs) if (t.Bar >= bar + count) t.Bar -= count;
            p.KeyChanges.RemoveAll(k => k.Bar >= bar && k.Bar < bar + count);
            foreach (var k in p.KeyChanges) if (k.Bar >= bar + count) k.Bar -= count;
            if (beyond)
            {
                if (Math.Abs(new TempoMap(p).BpmAt(B) - bpmE) > 1e-6 && !p.Tempos.Any(t => Math.Abs(t.Beat - B) < Eps))
                {
                    if (B < Eps) p.Bpm = bpmE; else { p.Tempos.Add(new TempoChange { Beat = B, Bpm = bpmE }); p.Tempos.Sort((a, b) => a.Beat.CompareTo(b.Beat)); }
                }
                var now = p.BarAt(B);
                if ((now.Num != sigE.Num || now.Den != sigE.Den) && !p.TimeSigs.Any(t => t.Bar == bar))
                {
                    if (bar == 1) p.TimeSig = [sigE.Num, sigE.Den];
                    else { p.TimeSigs.Add(new TimeSigChange { Bar = bar, Num = sigE.Num, Den = sigE.Den }); p.TimeSigs.Sort((a, b) => a.Bar.CompareTo(b.Bar)); }
                }
                if (p.KeyAt(B) != keyE && !p.KeyChanges.Any(k => k.Bar == bar))
                {
                    if (bar == 1) p.Key = keyE;
                    else { p.KeyChanges.Add(new KeyChange { Bar = bar, Key = keyE }); p.KeyChanges.Sort((a, b) => a.Bar.CompareTo(b.Bar)); }
                }
            }
            return Loc.T("op.removeBars", bar, count);
        }
    }

    void CutAudio(Track t, double from, double to)
    {
        var tm = new TempoMap(Project);
        foreach (var c in t.Clips.Where(c => c.IsAudio && c.Start < to - Eps && from < c.End - Eps).ToList())
        {
            if (c.Start >= from - Eps && c.End <= to + Eps) { t.Clips.Remove(c); continue; }
            if (c.Start < from - Eps && c.End > to + Eps)
            {
                var right = CloneClip(c);
                right.Start = to; right.Length = c.End - to; right.FadeIn = 0;
                right.Offset = c.Offset + tm.Seconds(to) - tm.Seconds(c.Start);
                c.Length = from - c.Start; c.FadeOut = 0;
                t.Clips.Add(right);
            }
            else if (c.Start < from - Eps) { c.Length = from - c.Start; c.FadeOut = 0; }
            else
            {
                c.Offset += tm.Seconds(to) - tm.Seconds(c.Start);
                c.Length = c.End - to; c.Start = to; c.FadeIn = 0;
            }
        }
        SortClips(t);
    }

    static void SortClips(Track t) => t.Clips.Sort((a, b) => a.Start.CompareTo(b.Start));
    static void SortNotes(Clip c) => c.Notes = [.. c.Notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch)];

    static double RelIn(Clip c, double abs)
    {
        double rel = abs - c.Start;
        if (c.Loop > 0) rel %= c.Loop;
        return Math.Max(0, rel);
    }

    /// <summary>その位置に音を入れるクリップを探す。無ければ作り、足りなければ延ばす。</summary>
    Clip ClipFor(Track t, double abs, double length)
    {
        var p = Project;
        var c = t.Clips.LastOrDefault(x => abs >= x.Start - Eps && abs < x.End - Eps);
        if (c == null)
        {
            var prev = t.Clips.Where(x => x.End <= abs + Eps).OrderBy(x => x.End).LastOrDefault();
            double barStart = p.FloorBar(abs);
            if (prev != null && prev.Loop <= 0 && prev.End >= barStart - Eps) c = prev;   // 直前のクリップを延ばす
            else
            {
                c = new Clip { Id = p.NewId("c"), Start = Math.Max(barStart, prev?.End ?? 0), Length = 0 };
                t.Clips.Add(c);
            }
        }
        else if (c.Loop > 0 || abs + length <= c.End + Eps) return c;

        double end = p.CeilBar(abs + Math.Max(length, Eps));
        var next = t.Clips.Where(x => x != c && x.Start > abs - Eps).OrderBy(x => x.Start).FirstOrDefault();
        if (next != null) end = Math.Min(end, next.Start);
        c.Length = Math.Max(c.Length, end - c.Start);
        SortClips(t);
        return c;
    }

    /// <summary>奏法の名前を確かめる（"none" や空は奏法なし）。</summary>
    static string? ArtOf(string art)
    {
        art = art.Trim().ToLowerInvariant();
        if (art is "" or "none") return null;
        return Note.Arts.Contains(art) ? art : throw new DawException(Loc.T("err.art"));
    }

    Note PlaceNote(Track t, int pitch, double abs, double length, int vel, string by)
    {
        if (t.IsAudio) throw new DawException(Loc.T("err.audioTrack", t.Name));
        if (abs < -Eps) throw new DawException(Loc.T("err.startRange"));
        abs = Math.Max(0, abs);
        var n = new Note { Id = Project.NewId("n"), Pitch = pitch, Length = length, Velocity = vel, By = by };
        Validate(n);
        var c = ClipFor(t, abs, length);
        n.Start = RelIn(c, abs);
        c.Notes.Add(n);
        SortNotes(c);
        return n;
    }

    /// <summary>音を曲の中の別の位置へ動かす。クリップの外へ出たら、そこのクリップへ移す。</summary>
    void MoveNote(Track t, Clip c, Note n, double abs)
    {
        if (abs < -Eps) throw new DawException(Loc.T("err.startRange"));
        abs = Math.Max(0, abs);
        double rel = abs - c.Start;
        if (rel >= -Eps && rel < c.SourceLength - Eps)
        {
            n.Start = Math.Max(0, rel);
            SortNotes(c);
            return;
        }
        c.Notes.Remove(n);
        var target = ClipFor(t, abs, n.Length);
        n.Start = RelIn(target, abs);
        target.Notes.Add(n);
        SortNotes(target);
    }

    /// <summary>ループを実際の音に置き換える（ループを外しても聞こえ方が変わらない）。</summary>
    void Materialize(Clip c)
    {
        if (c.Loop <= 0) return;
        var notes = new List<Note>();
        foreach (var (n, rel, len, ghost) in c.Expand())
        {
            if (!ghost) { n.Start = rel; notes.Add(n); continue; }
            notes.Add(new Note { Id = Project.NewId("n"), Pitch = n.Pitch, Start = rel, Length = len, Velocity = n.Velocity, By = n.By, Art = n.Art, Slur = n.Slur });
        }
        c.Notes = [.. notes.OrderBy(n => n.Start).ThenBy(n => n.Pitch)];
        c.Loop = 0;
    }

    int RemoveWhere(Track t, double from, double to, Func<Note, bool> pred)
    {
        foreach (var c in t.Clips.Where(c => c.Loop > 0 && c.Start < to - Eps && from < c.End - Eps)) Materialize(c);
        int count = 0;
        foreach (var c in t.Clips)
            count += c.Notes.RemoveAll(n => c.Start + n.Start >= from - Eps && c.Start + n.Start < to - Eps && pred(n));
        return count;
    }

    Clip CloneClip(Clip c) => new()
    {
        Id = Project.NewId("c"), Name = c.Name, Start = c.Start, Length = c.Length, Loop = c.Loop,
        Audio = c.Audio, Offset = c.Offset, Gain = c.Gain, FadeIn = c.FadeIn, FadeOut = c.FadeOut,
        Notes = [.. c.Notes.Select(n => new Note { Id = Project.NewId("n"), Pitch = n.Pitch, Start = n.Start, Length = n.Length, Velocity = n.Velocity, By = n.By, Art = n.Art, Slur = n.Slur })],
    };

    /// <summary>ids、または from・to（と pitch）で音を選ぶ。ループの繰り返しは含めない。</summary>
    List<(Clip Clip, Note Note, double Abs)> Select(Track t, JsonObject o)
    {
        IEnumerable<PlacedNote> src = t.Sources();
        if (o["ids"] is JsonArray ids)
        {
            var set = ids.Select(x => x?.ToString()).ToHashSet();
            src = src.Where(n => set.Contains(n.Note.Id));
        }
        else
        {
            double from = Pos(o, "from") ?? 0, to = Pos(o, "to") ?? double.MaxValue;
            src = src.Where(n => n.Start >= from - Eps && n.Start < to - Eps);
        }
        if (o["pitch"] != null)
        {
            int pitch = Pitch.FromNode(o["pitch"]);
            src = src.Where(n => n.Pitch == pitch);
        }
        return [.. src.Select(n => (n.Clip, n.Note, n.Start))];
    }

    /// <summary>コードトラックにコードを置く。重なるコードは削るか消す。</summary>
    void SetChord(double start, double len, string name)
    {
        if (start < -Eps) throw new DawException(Loc.T("err.startRange"));
        if (len <= Eps) throw new DawException(Loc.T("err.lengthRange"));
        double end = start + len;
        var p = Project;
        foreach (var ch in p.Chords.ToList())
        {
            if (ch.End <= start + Eps || ch.Start >= end - Eps) continue;
            if (ch.Start >= start - Eps && ch.End <= end + Eps) p.Chords.Remove(ch);
            else if (ch.Start < start)
            {
                if (ch.End > end + Eps)   // 新しいコードが真ん中に入る：後ろを分ける
                    p.Chords.Add(new ChordEvent { Id = p.NewId("k"), Name = ch.Name, Start = end, Length = ch.End - end });
                ch.Length = start - ch.Start;
            }
            else { ch.Length = ch.End - end; ch.Start = end; }
        }
        p.Chords.Add(new ChordEvent { Id = p.NewId("k"), Name = name, Start = Math.Max(0, start), Length = len });
        p.Chords.Sort((a, b) => a.Start.CompareTo(b.Start));
    }
}
