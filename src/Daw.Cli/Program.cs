using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tekuteku.Daw;

namespace Tekuteku.Daw.Cli;

/// <summary>
/// 画面を使わずに曲を操作するコマンド。Claude はこれを呼ぶ。
/// アプリが同じプロジェクトを開いていればアプリに頼み（画面にすぐ出る）、
/// 開いていなければプロジェクトファイルを直接書き換える。
/// </summary>
static class Program
{
    static readonly string ApiBase = "http://localhost:" +
        (int.TryParse(Environment.GetEnvironmentVariable("TEKUTEKU_PORT"), out int p) && p is > 0 and < 65536 ? p : 8765);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static readonly List<string> _pos = [];
    static readonly Dictionary<string, string> _opt = [];
    static string? _appProject;      // アプリが開いているプロジェクト（開いていなければ null）
    static string? _project;         // 対象のプロジェクト
    static Project? _loaded;
    static bool ViaApp => _appProject != null && SamePath(_appProject, _project);

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "mcp") return Tekuteku.Daw.Cli.Mcp.Run();   // Claude 用の MCP サーバー
        Console.OutputEncoding = new UTF8Encoding(false);
        Parse(args);
        Settings.ApplyLanguage(Opt("lang"));
        Http.DefaultRequestHeaders.Add("X-Tekuteku", "1");
        try
        {
            Run();
            return 0;
        }
        catch (Exception e) when (e is DawException or IOException or JsonException or HttpRequestException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(Loc.T("cli.error", e.Message));
            return 1;
        }
    }

    static void Parse(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--") && args[i].Length > 2)
            {
                string k = args[i][2..];
                if (i + 1 < args.Length && !(args[i + 1].StartsWith("--") && args[i + 1].Length > 2)) _opt[k] = args[++i];
                else _opt[k] = "true";
            }
            else _pos.Add(args[i]);
        }
    }

    static string? Opt(string k) => _opt.GetValueOrDefault(k);
    static bool Has(string k) => _opt.ContainsKey(k);
    static string Need(string k) => Opt(k) ?? throw new DawException(Loc.T("cli.missingArg", "--" + k));
    static string Arg(int i, string name) => _pos.Count > i ? _pos[i] : throw new DawException(Loc.T("cli.missingArg", name));
    static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
        ? d : throw new DawException(Loc.T("err.number", s));
    static double OptD(string k, double def) => Opt(k) is { } s ? D(s) : def;
    static bool OnOff(string v) => v.Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";
    static string By => Opt("by") ?? "claude";

    /// <summary>位置（拍の数か「小節:拍」）を、そのまま操作に渡せる形にする。</summary>
    static JsonNode PosNode(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? JsonValue.Create(d) : JsonValue.Create(s);

    static JsonNode? OptPos(string k) => Opt(k) is { } s ? PosNode(s) : null;
    static JsonNode NeedPos(string k) => PosNode(Need(k));

    /// <summary>位置を拍の数にする（「小節:拍」はプロジェクトの拍子で計算する）。</summary>
    static double PosNum(string s) => s.Contains(':') ? GetProject().ParsePos(s) : D(s);

    /// <summary>--length（拍）か --bars（小節の数）から長さを決める。</summary>
    static double? LengthOpt(double start)
    {
        if (Opt("length") is { } l) return D(l);
        if (Opt("bars") is { } b)
        {
            var p = GetProject();
            int bars = (int)D(b);
            var first = p.BarAt(start);
            return p.BarStart(first.Bar + bars) - first.Start;
        }
        return null;
    }

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    static void Run()
    {
        string cmd = _pos.Count > 0 ? _pos[0] : "help";
        if (cmd is "help" or "--help" or "-h") { Console.WriteLine(Loc.T("cli.help")); return; }

        if (cmd == "new")
        {
            string path = Arg(1, "<name>");
            if (Session.IsProjectFile(path))
            {
                // ファイルだけの曲（前からの形）
                Session.Create(path, Opt("title") ?? Path.GetFileName(path).Split('.')[0], OptD("bpm", 120));
                Console.WriteLine(Loc.T("cli.created", Path.GetFullPath(path)));
            }
            else
            {
                var s = Session.CreateProject(Path.GetFullPath(Opt("dir") ?? Session.DefaultDir), path, OptD("bpm", 120));
                Settings.AddRecent(s.FilePath);
                Console.WriteLine(Loc.T("cli.created", s.FilePath));
            }
            return;
        }
        if (cmd == "projects")
        {
            foreach (var p in Settings.Load().RecentExisting()) Console.WriteLine($"{Path.GetFileName(p).Split('.')[0]}  {p}");
            return;
        }
        if (cmd == "open")
        {
            string path = Path.GetFullPath(Arg(1, "<project>"));
            if (Directory.Exists(path)) path = Session.FindProjectIn(path) ?? throw new DawException(Loc.T("err.fileMissing", path));
            if (PingApp() == null) throw new DawException(Loc.T("cli.appOnly"));
            Console.WriteLine(Post("/open", new JsonObject { ["path"] = path })["message"]);
            return;
        }

        if (cmd is "soundfont-list" or "sounds" or "effects")
        {
            if (cmd == "sounds") PrintSounds(); else if (cmd == "effects") PrintEffects(); else ListSoundFont();
            return;
        }

        _appProject = PingApp();
        _project = Opt("project") ?? Environment.GetEnvironmentVariable("TEKUTEKU_PROJECT") ?? _appProject
            ?? (cmd is "devices" or "metronome" or "rec-settings" ? "" : throw new DawException(Loc.T("cli.noProject")));

        switch (cmd)
        {
            case "state": PrintState(GetProject()); break;
            case "json": Console.WriteLine(ProjectIO.ToJson(GetProject())); break;
            case "history": PrintHistory(); break;

            // トラック
            case "add-track":
                Op(new() { ["op"] = "addTrack", ["name"] = Opt("name"), ["instrument"] = Has("audio") ? "audio" : Opt("instrument") });
                break;
            case "duplicate-track":
                Op(new() { ["op"] = "duplicateTrack", ["track"] = Need("track"), ["name"] = Opt("name") });
                break;
            case "remove-track":
                Op(new() { ["op"] = "removeTrack", ["track"] = Need("track") });
                break;
            case "move-track":
                Op(new() { ["op"] = "moveTrack", ["track"] = Need("track"), ["index"] = D(Need("to")) });
                break;
            case "set-track":
            {
                var o = new JsonObject { ["op"] = "setTrack", ["track"] = Need("track") };
                foreach (string k in new[] { "name", "instrument", "volume", "pan", "mute", "solo" })
                    if (Opt(k) is { } v) o[k] = v;
                Op(o);
                break;
            }

            // ミキサー
            case "mixer": PrintMixer(GetProject()); break;
            case "add-effect":
            {
                var o = new JsonObject { ["op"] = "addEffect", ["type"] = Need("type") };
                Target(o);
                if (Opt("index") is { } ix) o["index"] = D(ix);
                var prm = FxParams(Need("type"));
                if (prm.Count > 0) o["params"] = prm;
                Op(o);
                break;
            }
            case "set-effect":
            {
                string id = Arg(1, "<effect>");
                var (_, fx, _) = GetProject().FindEffect(id);
                var o = new JsonObject { ["op"] = "setEffect", ["effect"] = id };
                if (Has("bypass")) o["bypass"] = Opt("bypass") != "false";
                if (Has("on")) o["bypass"] = false;
                var prm = FxParams(fx.Type);
                if (prm.Count > 0) o["params"] = prm;
                Op(o);
                break;
            }
            case "remove-effect": Op(new JsonObject { ["op"] = "removeEffect", ["effect"] = Arg(1, "<effect>") }); break;
            case "move-effect": Op(new JsonObject { ["op"] = "moveEffect", ["effect"] = Arg(1, "<effect>"), ["index"] = D(Need("to")) }); break;
            case "add-bus":
            {
                var o = new JsonObject { ["op"] = "addBus" };
                if (Opt("name") is { } n) o["name"] = n;
                if (Opt("type") is { } ty) o["type"] = ty;
                Op(o);
                break;
            }
            case "set-bus":
            {
                var o = new JsonObject { ["op"] = "setBus", ["bus"] = Need("bus") };
                foreach (string k in new[] { "name", "volume", "pan", "mute" })
                    if (Opt(k) is { } v) o[k] = v;
                if (Has("unmute")) o["mute"] = false;
                Op(o);
                break;
            }
            case "remove-bus": Op(new JsonObject { ["op"] = "removeBus", ["bus"] = Need("bus") }); break;
            case "send": Op(new JsonObject { ["op"] = "setSend", ["track"] = Need("track"), ["bus"] = Need("bus"), ["level"] = D(Need("level")) }); break;
            case "automation":
            {
                var o = new JsonObject { ["op"] = "setAutomation", ["param"] = Need("param") };
                Target(o);
                var pts = new JsonArray();
                if (!Has("clear"))
                    foreach (string part in Need("points").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = part.Split('=', 2);
                        if (kv.Length != 2) throw new DawException(Loc.T("err.autoPoint", part));
                        pts.Add(new JsonObject { ["at"] = PosNode(kv[0]), ["value"] = D(kv[1]) });
                    }
                o["points"] = pts;
                Op(o);
                break;
            }
            case "automation-list":
            {
                var p = GetProject();
                foreach (var a in p.Automations)
                {
                    string label = p.AutoParams(a.Owner).FirstOrDefault(x => x.Param == a.Param)?.Label ?? a.Param;
                    Console.WriteLine($"{p.OwnerName(a.Owner)}  {a.Param}  ({label})");
                    Console.WriteLine("    " + string.Join("  ", a.Points.Select(x => $"{p.FormatPos(x.Beat)}={Loc.N(x.Value)}")));
                }
                break;
            }
            case "master": Op(new JsonObject { ["op"] = "setMaster", ["volume"] = D(Need("volume")) }); break;

            // 音色
            case "sound":
            {
                var o = new JsonObject { ["op"] = "setSound", ["track"] = Need("track") };
                if (Has("show")) { PrintSound(GetProject().FindTrack(Need("track"))); break; }
                if (Has("reset")) o["reset"] = true;
                if (Opt("wave") is { } w) o["wave"] = w;
                if (Opt("wave2") is { } w2) o["wave2"] = w2;
                var prm = new JsonObject();
                foreach (var (k, v) in _opt)
                {
                    if (k is "track" or "reset" or "wave" or "wave2" or "project" or "lang" or "by") continue;
                    var info = Params.Find(k.Replace("-", "")) ?? throw new DawException(Loc.T("err.soundParam", k, string.Join(" ", Params.All.Select(x => x.Name))));
                    prm[info.Name] = v is "preset" or "default" ? null : D(v);
                }
                if (prm.Count > 0) o["params"] = prm;
                Op(o);
                break;
            }
            case "sample":
            {
                var o = new JsonObject
                {
                    ["op"] = "setSample", ["track"] = Need("track"), ["file"] = Path.GetFullPath(Need("file")),
                    ["oneShot"] = Has("oneshot"), ["loop"] = Has("loop"), ["add"] = Has("add"),
                };
                if (Opt("keys") is { } keys) o["keys"] = keys;
                if (Opt("root") is { } root) o["root"] = root;
                if (Opt("tune") is { } tune) o["tune"] = D(tune);
                if (Opt("release") is { } rel) o["release"] = D(rel);
                if (Has("drums")) o["drums"] = Opt("drums") != "false";
                Op(o);
                break;
            }
            case "soundfont":
            {
                var o = new JsonObject { ["op"] = "setSoundFont", ["track"] = Need("track") };
                if (Opt("file") is { } f) o["file"] = File.Exists(f) ? Path.GetFullPath(f) : f;
                if (Opt("preset") is { } pr) o["preset"] = D(pr);
                if (Opt("bank") is { } bk) o["bank"] = D(bk);
                if (Opt("name") is { } nm) o["name"] = nm;
                if (Has("drums")) o["drums"] = Opt("drums") != "false";
                Op(o);
                break;
            }
            // 音
            case "add-notes":
            {
                var notes = new JsonArray();
                int vel = (int)OptD("velocity", 100);
                if (Opt("melody") is { } melody) ParseMelody(melody, Opt("at") is { } at ? PosNum(at) : 0, vel, notes);
                if (Opt("notes") is { } list) ParseNotes(list, vel, notes);
                if (notes.Count == 0) throw new DawException(Loc.T("cli.missingArg", "--melody / --notes"));
                Op(new() { ["op"] = "addNotes", ["track"] = Need("track"), ["notes"] = notes });
                break;
            }
            case "add-chord":
                Op(new()
                {
                    ["op"] = "addChord", ["track"] = Need("track"), ["chord"] = Need("chord"),
                    ["start"] = OptPos("at") ?? 0, ["length"] = OptD("length", 4),
                    ["octave"] = OptD("octave", 3), ["velocity"] = OptD("velocity", 80),
                });
                break;
            case "update-note":
            {
                var o = new JsonObject { ["op"] = "updateNote", ["id"] = Need("id") };
                foreach (string k in new[] { "pitch", "length", "velocity", "art" })
                    if (Opt(k) is { } v) o[k] = v;
                if (Opt("slur") is { } sl) o["slur"] = OnOff(sl);
                if ((OptPos("start") ?? OptPos("at")) is { } s) o["start"] = s;
                Op(o);
                break;
            }
            case "note-style":
            {
                var o = Selection(new() { ["op"] = "setNoteStyle", ["track"] = Need("track") });
                if (Opt("art") is { } art) o["art"] = art;
                if (Opt("slur") is { } sl) o["slur"] = OnOff(sl);
                Op(o);
                break;
            }
            case "pedal":
            {
                var o = new JsonObject { ["op"] = "pedal", ["track"] = Need("track") };
                if (OptPos("down") is { } d) o["down"] = d;
                else if (OptPos("up") is { } u) o["up"] = u;
                else if (Has("bars")) o["bars"] = true;
                else if (Has("clear")) o["clear"] = true;
                Op(o);
                break;
            }
            case "remove-notes":
                Op(Selection(new() { ["op"] = "removeNotes", ["track"] = Need("track") }));
                break;
            case "clear-track":
                Op(new() { ["op"] = "clearTrack", ["track"] = Need("track") });
                break;
            case "transpose":
                Op(Selection(new() { ["op"] = "updateNotes", ["track"] = Need("track"), ["transpose"] = D(Need("semitones")) }));
                break;
            case "velocity":
                Op(Selection(new() { ["op"] = "updateNotes", ["track"] = Need("track"), ["velocity"] = D(Need("value")) }));
                break;
            case "set-length":
                Op(Selection(new() { ["op"] = "updateNotes", ["track"] = Need("track"), ["length"] = D(Need("value")) }));
                break;
            case "shift":
                Op(Selection(new() { ["op"] = "updateNotes", ["track"] = Need("track"), ["shift"] = D(Need("beats")) }));
                break;
            case "quantize":
                Op(Selection(new()
                {
                    ["op"] = "quantize", ["track"] = Need("track"), ["grid"] = OptD("grid", 0.25),
                    ["strength"] = OptD("strength", 1), ["ends"] = Has("ends"),
                }));
                break;
            case "drums":
            {
                var rows = new JsonObject();
                foreach (var (k, v) in _opt)
                    if (Drums.IsAlias(k)) rows[k] = v;
                if (Opt("row") is { } row)   // --row "36=x...x..." のように番号や音名で指定もできる
                    foreach (string part in row.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string[] kv = part.Split('=', 2);
                        if (kv.Length == 2) rows[kv[0].Trim()] = kv[1];
                    }
                if (rows.Count == 0) throw new DawException(Loc.T("cli.missingArg", "--kick / --snare / --hh ..."));
                Op(new()
                {
                    ["op"] = "drumPattern", ["track"] = Need("track"), ["start"] = OptPos("at") ?? 0,
                    ["step"] = OptD("step", 0.25), ["repeat"] = OptD("repeat", 1), ["keep"] = Has("keep"), ["rows"] = rows,
                });
                break;
            }

            // クリップ
            case "add-clip":
            {
                double start = PosNum(Need("at"));
                Op(new() { ["op"] = "addClip", ["track"] = Need("track"), ["start"] = start, ["length"] = LengthOpt(start), ["name"] = Opt("name") });
                break;
            }
            case "move-clip":
                Op(new() { ["op"] = "moveClip", ["clip"] = Need("clip"), ["start"] = OptPos("at"), ["track"] = Opt("track") });
                break;
            case "resize-clip":
            {
                var (_, c) = GetProject().FindClip(Need("clip"));
                Op(new() { ["op"] = "resizeClip", ["clip"] = c.Id, ["length"] = LengthOpt(c.Start) ?? throw new DawException(Loc.T("cli.missingArg", "--length / --bars")) });
                break;
            }
            case "duplicate-clip":
                Op(new() { ["op"] = "duplicateClip", ["clip"] = Need("clip"), ["start"] = OptPos("at"), ["track"] = Opt("track"), ["count"] = OptD("count", 1) });
                break;
            case "split-clip":
                Op(new() { ["op"] = "splitClip", ["clip"] = Need("clip"), ["at"] = NeedPos("at") });
                break;
            case "import-audio":
            {
                var o = new JsonObject { ["op"] = "addAudio", ["file"] = Path.GetFullPath(Opt("file") ?? Arg(1, "<file>")), ["start"] = OptPos("at") ?? 0 };
                if (Opt("track") is { } t) o["track"] = t;
                if (Opt("offset") is { } off) o["offset"] = D(off);
                if (Has("replace")) o["replace"] = true;
                Op(o);
                break;
            }
            case "import-midi":
            {
                var o = new JsonObject { ["op"] = "importMidi", ["file"] = Path.GetFullPath(Opt("file") ?? Arg(1, "<file>")), ["at"] = OptPos("at") };
                if (Opt("tempo") is { } tp) o["tempo"] = tp is "true" or "on" or "yes" or "1";
                Op(o);
                break;
            }
            case "trim-clip":
            {
                var o = new JsonObject { ["op"] = "trimClip", ["clip"] = Need("clip") };
                if (OptPos("start") is { } st) o["start"] = st;
                if (OptPos("end") is { } en) o["end"] = en;
                Op(o);
                break;
            }
            case "set-clip":
            {
                var o = new JsonObject { ["op"] = "setClip", ["clip"] = Need("clip") };
                if (Opt("name") is { } nm) o["name"] = nm;
                foreach (var (opt, key) in new[] { ("gain", "gain"), ("fade-in", "fadeIn"), ("fade-out", "fadeOut"), ("offset", "offset"), ("length", "length") })
                    if (Opt(opt) is { } v) o[key] = D(v);
                Op(o);
                break;
            }
            case "record":
            {
                RequireApp();
                var o = new JsonObject();
                if (OptPos("from") is { } f) o["from"] = f;
                if (Opt("track") is { } t) o["track"] = t;
                if (Opt("seconds") is { } sec) o["seconds"] = D(sec);
                if (Opt("bars") is { } bars) o["bars"] = D(bars);
                Console.WriteLine(Post("/record", o)["message"]);
                break;
            }
            case "save-as":
            {
                string name = Arg(1, "<name>");
                string dir = Path.GetFullPath(Opt("dir") ?? Session.DefaultDir);
                if (ViaApp) { Console.WriteLine(Post("/save-as", new JsonObject { ["name"] = name, ["dir"] = dir })["message"]); break; }
                string path = Session.Open(_project!).SaveAs(dir, name);
                Settings.AddRecent(path);
                Console.WriteLine(Loc.T("cli.created", path));
                break;
            }
            case "record-stop":
                RequireApp();
                Console.WriteLine(Post("/record/stop", [])["message"]);
                break;
            case "devices":
            {
                var st = Settings.Load();
                var mics = Devices.AudioInputs();
                var midis = Devices.MidiInputs();
                Console.WriteLine(Loc.T("ui.mic"));
                if (mics.Count == 0) Console.WriteLine("  " + Loc.T("ui.noDevice"));
                for (int i = 0; i < mics.Count; i++) Console.WriteLine($"  {(i == Devices.Pick(mics, st.AudioInput) ? "*" : " ")}{i + 1}. {mics[i]}");
                Console.WriteLine(Loc.T("ui.midiKeyboard"));
                if (midis.Count == 0) Console.WriteLine("  " + Loc.T("ui.noDevice"));
                for (int i = 0; i < midis.Count; i++) Console.WriteLine($"  {(i == Devices.Pick(midis, st.MidiInput) ? "*" : " ")}{i + 1}. {midis[i]}");
                Console.WriteLine($"{Loc.T("ui.countIn")}: {st.CountIn}  {Loc.T("ui.metronome")}: {(st.Metronome ? "on" : "off")} ({st.MetroSound}, {st.MetroVolume})  {Loc.T("ui.latency")}: {st.LatencyMs}");
                break;
            }
            case "metronome":
            case "rec-settings":
            {
                var o = new JsonObject();
                if (_pos.Count > 1 && _pos[0] == "metronome") o["metronome"] = _pos[1] is "on" or "true" or "1";
                if (Opt("metronome") is { } me) o["metronome"] = me is "on" or "true" or "1";
                if (Opt("input") is { } inp) o["input"] = inp;
                if (Opt("midi") is { } mi) o["midi"] = mi;
                if (Opt("count-in") is { } ci) o["countIn"] = D(ci);
                if (Opt("latency") is { } la) o["latency"] = D(la);
                if (Opt("metro-sound") is { } msd) o["metroSound"] = msd;
                if (Opt("metro-volume") is { } mvo) o["metroVolume"] = D(mvo);
                if (o.Count == 0) throw new DawException(Loc.T("cli.missingArg", "--input --midi --count-in --latency --metronome --metro-sound --metro-volume"));
                if (_appProject != null) { Console.WriteLine(Post("/rec-settings", o)["message"] + " " + Loc.T("cli.viaApp")); break; }
                var st = Settings.Load();
                var ch = new List<string>();
                if (o["input"] is { } i2) ch.Add(st.AudioInput = PickDevice(Devices.AudioInputs(), i2.ToString()));
                if (o["midi"] is { } m2) ch.Add(st.MidiInput = PickDevice(Devices.MidiInputs(), m2.ToString()));
                if (o["countIn"] is { } c2) { st.CountIn = Math.Clamp((int)c2.GetValue<double>(), 0, 4); ch.Add($"{Loc.T("ui.countIn")} {st.CountIn}"); }
                if (o["latency"] is { } l2) { st.LatencyMs = Math.Clamp((int)l2.GetValue<double>(), -500, 1000); ch.Add($"{Loc.T("ui.latency")} {st.LatencyMs}"); }
                if (o["metronome"] is { } e2) { st.Metronome = e2.GetValue<bool>(); ch.Add(Loc.T(st.Metronome ? "msg.metronomeOn" : "msg.metronomeOff")); }
                if (o["metroSound"] is { } s2) { st.MetroSound = Player.PickMetroSound(s2.ToString()); ch.Add($"{Loc.T("ui.metroSound")} {Loc.T("ui.metro." + st.MetroSound)}"); }
                if (o["metroVolume"] is { } v2) { st.MetroVolume = Math.Clamp((int)v2.GetValue<double>(), 0, 100); ch.Add($"{Loc.T("ui.metroVolume")} {st.MetroVolume}"); }
                st.Save();
                Console.WriteLine(string.Join(", ", ch));
                break;
            }
            case "remove-clip":
                Op(new() { ["op"] = "removeClip", ["clip"] = Need("clip") });
                break;
            case "loop-clip":
            {
                var o = new JsonObject { ["op"] = "setClip", ["clip"] = Need("clip") };
                if (Has("off")) o["loop"] = 0;
                if (Opt("loop") is { } lp) o["loop"] = D(lp);
                if (Opt("repeat") is { } rep) o["repeat"] = D(rep);
                if (o.Count == 2) o["repeat"] = 2;
                Op(o);
                break;
            }
            case "rename-clip":
                Op(new() { ["op"] = "setClip", ["clip"] = Need("clip"), ["name"] = Need("name") });
                break;

            // 範囲
            case "copy-range":
                Op(new() { ["op"] = "copyRange", ["from"] = NeedPos("from"), ["to"] = NeedPos("to"), ["dest"] = NeedPos("dest"), ["track"] = Opt("track") });
                break;
            case "clear-range":
                Op(new() { ["op"] = "clearRange", ["from"] = NeedPos("from"), ["to"] = NeedPos("to"), ["track"] = Opt("track") });
                break;

            // マーカー
            case "add-marker":
                Op(new() { ["op"] = "addMarker", ["name"] = Need("name"), ["start"] = NeedPos("at") });
                break;
            case "set-marker":
                Op(new() { ["op"] = "setMarker", ["marker"] = Need("marker"), ["name"] = Opt("name"), ["start"] = OptPos("at") });
                break;
            case "remove-marker":
                Op(new() { ["op"] = "removeMarker", ["marker"] = Need("marker") });
                break;

            // コードトラック
            case "chord":
                Op(new() { ["op"] = "setChord", ["chord"] = Need("chord"), ["start"] = NeedPos("at"), ["length"] = Opt("length") is { } l ? D(l) : null });
                break;
            case "chords":
            {
                var names = new JsonArray([.. Arg(1, "\"C G Am F\"").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => (JsonNode)n)]);
                Op(new() { ["op"] = "setChords", ["chords"] = names, ["start"] = OptPos("at") ?? 0, ["each"] = Opt("each") is { } e ? D(e) : null });
                break;
            }
            case "remove-chord":
                Op(new() { ["op"] = "removeChord", ["at"] = NeedPos("at") });
                break;
            case "chords-to-track":
                Op(new()
                {
                    ["op"] = "chordsToTrack", ["track"] = Need("track"), ["style"] = Opt("style") ?? "block",
                    ["octave"] = Opt("octave") is { } oc ? D(oc) : null, ["velocity"] = Opt("velocity") is { } cv ? D(cv) : null,
                    ["from"] = OptPos("from"), ["to"] = OptPos("to"), ["replace"] = Has("replace"),
                });
                break;

            // 曲全体
            case "tempo":
                Op(new() { ["op"] = "setTempo", ["bpm"] = D(Arg(1, "<bpm>")), ["at"] = OptPos("at") });
                break;
            case "remove-tempo":
                Op(new() { ["op"] = "removeTempo", ["at"] = NeedPos("at") });
                break;
            case "time-sig":
            {
                string[] a = Arg(1, "<4/4>").Split('/');
                if (a.Length != 2) throw new DawException(Loc.T("err.timeSig", _pos[1]));
                Op(new() { ["op"] = "setTimeSig", ["num"] = D(a[0]), ["den"] = D(a[1]), ["bar"] = OptD("bar", 1) });
                break;
            }
            case "remove-time-sig":
                Op(new() { ["op"] = "removeTimeSig", ["bar"] = D(Need("bar")) });
                break;
            case "key":
                Op(new() { ["op"] = "setKey", ["key"] = Arg(1, "<key>"), ["bar"] = OptD("bar", 1) });
                break;
            case "insert-bars":
                Op(new() { ["op"] = "insertBars", ["bar"] = D(Need("bar")), ["count"] = D(Opt("count") ?? "1") });
                break;
            case "remove-bars":
                Op(new() { ["op"] = "removeBars", ["bar"] = D(Need("bar")), ["count"] = D(Opt("count") ?? "1") });
                break;
            case "remove-key":
                Op(new() { ["op"] = "removeKey", ["bar"] = D(Need("bar")) });
                break;
            case "title":
                Op(new() { ["op"] = "setTitle", ["title"] = Arg(1, "<title>") });
                break;
            case "op":
                Op(JsonNode.Parse(Arg(1, "<json>")) as JsonObject ?? throw new DawException(Loc.T("cli.missingArg", "<json>")));
                break;

            case "undo":
                Done(ViaApp ? Post("/undo", [])["message"]!.ToString() : Session.Open(_project).Undo());
                break;
            case "redo":
                Done(ViaApp ? Post("/redo", [])["message"]!.ToString() : Session.Open(_project).Redo());
                break;

            // 再生・画面
            case "play": Play(); break;
            case "stop":
                RequireApp();
                Post("/stop", []);
                Console.WriteLine(Loc.T("cli.stopped"));
                break;
            case "status":
                RequireApp();
                Console.WriteLine(Post("/status", []).ToJsonString(ProjectIO.Options));
                break;
            case "language":
                RequireApp();
                Console.WriteLine(Post("/language", new JsonObject { ["language"] = Arg(1, "<code>") })["message"]);
                break;
            case "select":
                RequireApp();
                Console.WriteLine(Post("/select", new JsonObject { ["track"] = Need("track") })["message"]);
                break;
            case "view":
            {
                RequireApp();
                var o = new JsonObject { ["view"] = Arg(1, "arrange|roll|mixer|score") };
                if (OptPos("at") is { } at) o["at"] = at;
                if (Opt("track") is { } tr) o["track"] = tr;
                Console.WriteLine(Post("/view", o)["message"]);
                break;
            }
            case "cursor":
                RequireApp();
                Console.WriteLine(Post("/cursor", new JsonObject { ["at"] = PosNode(Arg(1, "<position>")) })["message"]);
                break;
            case "screenshot":
            {
                RequireApp();
                string path = Path.GetFullPath(Arg(1, "<path>"));
                Post("/screenshot", new JsonObject { ["path"] = path });
                Console.WriteLine(Loc.T("msg.exported", path));
                break;
            }
            case "export": Export(); break;

            default:
                throw new DawException(Loc.T("cli.unknownCommand", cmd));
        }
    }

    /// <summary>--ids、または --from・--to（と --pitch）で対象の音を選ぶ。</summary>
    static JsonObject Selection(JsonObject o)
    {
        if (Opt("ids") is { } ids)
            o["ids"] = new JsonArray([.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)x)]);
        if (OptPos("from") is { } f) o["from"] = f;
        if (OptPos("to") is { } t) o["to"] = t;
        if (Opt("pitch") is { } p) o["pitch"] = p;
        return o;
    }

    // ---- アプリとのやりとり ----

    static string? PingApp()
    {
        try
        {
            using var c = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
            c.DefaultRequestHeaders.Add("X-Tekuteku", "1");
            var o = JsonNode.Parse(c.GetStringAsync(ApiBase + "/ping").GetAwaiter().GetResult());
            return o?["project"]?.ToString();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    static JsonObject Post(string path, JsonObject body)
    {
        var res = Http.PostAsync(ApiBase + path, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
        var o = JsonNode.Parse(res.Content.ReadAsStringAsync().GetAwaiter().GetResult()) as JsonObject ?? [];
        if (!res.IsSuccessStatusCode) throw new DawException(o["error"]?.ToString() ?? res.StatusCode.ToString());
        return o;
    }

    static string PickDevice(List<string> list, string key)
    {
        if (int.TryParse(key, out int n) && n >= 1 && n <= list.Count) return list[n - 1];
        return list.FirstOrDefault(x => x.Contains(key, StringComparison.OrdinalIgnoreCase))
            ?? throw new DawException(Loc.T("err.noDevice", key, list.Count == 0 ? "-" : string.Join(" / ", list)));
    }

    static void RequireApp()
    {
        if (!ViaApp) throw new DawException(Loc.T("cli.appOnly"));
    }

    static void Done(string message) => Console.WriteLine(message + " " + Loc.T(ViaApp ? "cli.viaApp" : "cli.viaFile"));

    static void Op(JsonObject op)
    {
        foreach (var k in op.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) op.Remove(k);
        if (ViaApp)
        {
            op["by"] = By;
            Done(Post("/op", op)["message"]!.ToString());
        }
        else Done(Session.Open(_project!).Apply(op, By));
    }

    /// <summary>アプリは変更のたびに保存するので、ファイルがいつも最新。</summary>
    static Project GetProject() => _loaded ??= ProjectIO.Load(_project!);

    // ---- 入力の書き方 ----

    /// <summary>"C4/1 D4/0.5 -/1" のように、音と長さを順に並べる。- は休み。</summary>
    static void ParseMelody(string text, double at, int vel, JsonArray notes)
    {
        double pos = at;
        foreach (string tok in text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] a = tok.Split('/', '*');
            if (a.Length > 2 || a[0].Length == 0) throw new DawException(Loc.T("cli.melodyToken", tok));
            double len = a.Length == 2 ? D(a[1]) : 1;
            if (a[0] is not ("-" or "r" or "R"))
                notes.Add(new JsonObject { ["pitch"] = Pitch.Parse(a[0]), ["start"] = pos, ["length"] = len, ["velocity"] = vel });
            pos += len;
        }
    }

    /// <summary>"C4:0:1,E4:1:1" のように、高さ:開始（拍）:長さ[:強さ] を並べる。</summary>
    static void ParseNotes(string text, int vel, JsonArray notes)
    {
        foreach (string tok in text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] a = tok.Split(':');
            if (a.Length is < 2 or > 4) throw new DawException(Loc.T("cli.noteToken", tok));
            notes.Add(new JsonObject
            {
                ["pitch"] = Pitch.Parse(a[0]), ["start"] = D(a[1]),
                ["length"] = a.Length > 2 ? D(a[2]) : 1, ["velocity"] = a.Length > 3 ? (int)D(a[3]) : vel,
            });
        }
    }

    // ---- 表示 ----

    static void PrintState(Project p)
    {
        string F(double b) => p.FormatPos(b);
        Console.WriteLine(Loc.T("st.header", p.Title, Loc.N(p.Bpm), p.TimeSig[0], p.TimeSig[1], p.Key));
        if (p.Tempos.Count > 0)
            Console.WriteLine(Loc.T("st.tempos", string.Join(", ", p.Tempos.Select(t => $"{F(t.Beat)} ♩={Loc.N(t.Bpm)}"))));
        if (p.TimeSigs.Count > 0)
            Console.WriteLine(Loc.T("st.timeSigs", string.Join(", ", p.TimeSigs.Select(t => Loc.T("st.timeSigItem", t.Bar, t.Num, t.Den)))));
        if (p.KeyChanges.Count > 0)
            Console.WriteLine(Loc.T("st.keys", string.Join(", ", p.KeyChanges.Select(k => $"{F(p.BarStart(k.Bar))} {k.Key}"))));
        if (p.Markers.Count > 0)
            Console.WriteLine(Loc.T("st.markers", string.Join(", ", p.Markers.Select(m => $"{m.Name} {F(m.Start)}"))));
        if (p.Chords.Count > 0)
            Console.WriteLine(Loc.T("st.chords", string.Join("  ", p.Chords.Select(c => $"{F(c.Start)} {c.Name}({Loc.N(c.Length)})"))));
        if (p.Tracks.Count == 0) { Console.WriteLine(Loc.T("st.noTracks")); return; }
        bool full = !Has("brief");
        for (int i = 0; i < p.Tracks.Count; i++)
        {
            var t = p.Tracks[i];
            string flags = (t.Mute ? Loc.T("st.muted") : "") + (t.Solo ? Loc.T("st.solo") : "");
            Console.WriteLine(Loc.T("st.track", i + 1, t.Name, SoundLabel(t), Loc.N(t.Volume), Loc.N(t.Pan), t.Clips.Sum(c => c.Notes.Count), flags));
            foreach (var c in t.Clips)
            {
                string loop = c.Loop > 0 ? Loc.T("st.loop", Loc.N(c.Loop)) : "";
                if (c.IsAudio)
                    loop = $"  ♪ {c.Audio}" + (c.Offset != 0 ? $" offset={Loc.N(Math.Round(c.Offset, 3))}s" : "") + (c.Gain != 0 ? $" gain={Loc.N(c.Gain)}dB" : "")
                        + (c.FadeIn > 0 ? $" fadeIn={Loc.N(c.FadeIn)}s" : "") + (c.FadeOut > 0 ? $" fadeOut={Loc.N(c.FadeOut)}s" : "");
                if (c == t.Clips[0] && t.Pedal is { Count: > 0 } ped)
                    Console.WriteLine("    " + Loc.T("st.pedal", string.Join(", ", ped.Select(r => $"{F(r.Start)}–{F(r.End)}"))));
                Console.WriteLine(Loc.T("st.clip", c.Id, c.Name.Length > 0 ? $" 「{c.Name}」" : "", F(c.Start), F(c.End), Loc.N(c.Length), loop));
                if (!full) continue;
                foreach (var n in c.Notes)
                {
                    string name = t.IsDrums ? Drums.Name(n.Pitch) : Pitch.Name(n.Pitch);
                    Console.WriteLine(Loc.T("st.note", n.Id, name, n.Pitch, F(c.Start + n.Start), Loc.N(n.Length), n.Velocity, n.By)
                        + (n.Art != null ? " " + n.Art : "") + (n.Slur ? " slur" : ""));
                }
            }
        }
    }

    /// <summary>state に出す音色（内蔵の名前、SoundFont の音色、サンプルのファイル、調整した項目）。</summary>
    static string SoundLabel(Track t)
    {
        var src = t.Source;
        string s = t.Instrument switch
        {
            "sf2" when src != null => $"sf2 {src.Bank}:{src.Preset} {src.Name} ({Path.GetFileName(src.File)})",
            "sample" when src?.Zones != null => "sample " + string.Join(", ", src.Zones.Select(z =>
                Path.GetFileName(z.File) + (z.Lo == 0 && z.Hi == 127 ? "" : z.Lo == z.Hi ? $"@{Pitch.Name(z.Lo)}" : $"@{Pitch.Name(z.Lo)}-{Pitch.Name(z.Hi)}")
                + (z.OneShot ? " oneshot" : "") + (z.Loop ? " loop" : ""))),
            _ => t.Instrument,
        };
        if (t.Sound is { } sp && t.Instrument is not ("sf2" or "sample" or "drums"))
        {
            var parts = Params.All.Where(p => p.Get(sp) != null).Select(p => $"{p.Name}={Loc.N(p.Get(sp)!.Value)}").ToList();
            if (sp.Wave != null) parts.Insert(0, "wave=" + sp.Wave);
            if (sp.Wave2 != null) parts.Insert(0, "wave2=" + sp.Wave2);
            s += " {" + string.Join(" ", parts) + "}";
        }
        return s;
    }

    static void ListSoundFont()
    {
        string f = Arg(1, "<file.sf2>");
        string path = File.Exists(f) ? f : Path.Combine(Session.SoundFontDir, f.EndsWith(".sf2", StringComparison.OrdinalIgnoreCase) ? f : f + ".sf2");
        var sf = SoundFont.Load(path);
        string? find = Opt("find");
        foreach (var pr in sf.Presets)
            if (find == null || pr.Name.Contains(find, StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"{pr.Bank,3}:{pr.Preset,-3}  {pr.Name}");
    }

    static readonly HashSet<string> NotFxParam = ["project", "lang", "by", "track", "bus", "master", "type", "index", "bypass", "on", "to", "name"];

    /// <summary>--track・--bus・--master のどれかを操作に入れる。</summary>
    static void Target(JsonObject o)
    {
        if (Has("master")) o["master"] = true;
        else if (Opt("bus") is { } b) o["bus"] = b;
        else o["track"] = Need("track");
    }

    /// <summary>エフェクトの項目（--mix 0.3 など）を集める。default と書くと既定に戻す。</summary>
    static JsonObject FxParams(string type)
    {
        var ft = FxTypes.Find(type) ?? throw new DawException(Loc.T("err.fxType", type, string.Join(" ", FxTypes.All.Select(t => t.Name))));
        var prm = new JsonObject();
        foreach (var (k, v) in _opt)
        {
            if (NotFxParam.Contains(k)) continue;
            var info = ft.Param(k) ?? throw new DawException(Loc.T("err.fxParam", k, Loc.T("fx." + ft.Name), string.Join(" ", ft.Params.Select(x => x.Name))));
            prm[info.Name] = v is "default" or "preset" ? null : FxTypes.ParseValue(info, v);
        }
        return prm;
    }

    static string FxLine(Effect e)
    {
        var ft = FxTypes.Find(e.Type);
        string ps = ft == null ? "" : string.Join(" ", ft.Params.Where(x => e.Params.ContainsKey(x.Name)).Select(x => $"{x.Name}={FxTypes.Format(x, e.Params[x.Name])}"));
        return $"[{e.Id}] {e.Type}{(e.Bypass ? " (" + Loc.T("mix.bypassed") + ")" : "")}{(ps.Length > 0 ? "  " + ps : "")}";
    }

    static void PrintMixer(Project p)
    {
        static string Db(double v) => v <= 0 ? "-∞ dB" : $"{20 * Math.Log10(v):+0.0;-0.0;0.0} dB";
        foreach (var t in p.Tracks)
        {
            string flags = (t.Mute ? " M" : "") + (t.Solo ? " S" : "");
            Console.WriteLine($"{Loc.T("mix.track")}「{t.Name}」 {Loc.T("mix.volume")} {Loc.N(t.Volume)} ({Db(t.Volume)})  {Loc.T("mix.pan")} {Loc.N(t.Pan)}{flags}");
            foreach (var e in t.Effects) Console.WriteLine("    " + FxLine(e));
            foreach (var (bid, lvl) in t.Sends)
                Console.WriteLine($"    → {p.Buses.FirstOrDefault(b => b.Id == bid)?.Name ?? bid} {Loc.N(lvl)}");
        }
        foreach (var b in p.Buses)
        {
            Console.WriteLine($"{Loc.T("mix.bus")}「{b.Name}」({b.Id}) {Loc.T("mix.volume")} {Loc.N(b.Volume)} ({Db(b.Volume)})  {Loc.T("mix.pan")} {Loc.N(b.Pan)}{(b.Mute ? " M" : "")}");
            foreach (var e in b.Effects) Console.WriteLine("    " + FxLine(e));
        }
        Console.WriteLine($"{Loc.T("mix.master")} {Loc.T("mix.volume")} {Loc.N(p.Master.Volume)} ({Db(p.Master.Volume)})");
        foreach (var e in p.Master.Effects) Console.WriteLine("    " + FxLine(e));
    }

    static void PrintEffects()
    {
        foreach (var ft in FxTypes.All)
        {
            Console.WriteLine($"{ft.Name}  {Loc.T("fx." + ft.Name)}");
            foreach (var x in ft.Params)
            {
                string range = x.Choices != null ? string.Join(" | ", x.Choices) : $"{Loc.N(x.Min)}〜{Loc.N(x.Max)}";
                Console.WriteLine($"  --{x.Name,-10} {range,-16} {Loc.T("cli.default")} {FxTypes.Format(x, x.Default),-10} {Loc.T("fxp." + x.Name)}");
            }
        }
    }

    static void PrintSounds()
    {
        Console.WriteLine(Loc.T("cli.soundsBuiltin"));
        foreach (string i in Synth.Instruments) Console.WriteLine($"  {i,-9} {Synth.DisplayName(i)}");
        Console.WriteLine(Loc.T("cli.soundsParams"));
        Console.WriteLine("  wave, wave2: " + string.Join(" ", Params.Waves));
        foreach (var p in Params.All) Console.WriteLine($"  {p.Name,-12} {Loc.N(p.Min)}〜{Loc.N(p.Max)}  {Loc.T("param." + p.Name)}");
        Console.WriteLine(Loc.T("cli.soundsFonts", Session.SoundFontDir));
        if (Directory.Exists(Session.SoundFontDir))
            foreach (string f in Directory.GetFiles(Session.SoundFontDir, "*.sf2")) Console.WriteLine("  " + Path.GetFileName(f));
    }

    static void PrintSound(Track t)
    {
        Console.WriteLine($"{t.Name}: {SoundLabel(t)}");
        if (!Presets.Map.TryGetValue(t.Instrument, out var pre)) return;
        var eff = pre.With(t.Sound);
        Console.WriteLine($"  wave={eff.Wave} wave2={eff.Wave2}");
        foreach (var p in Params.All)
        {
            bool changed = t.Sound != null && p.Get(t.Sound) != null;
            Console.WriteLine($"  {p.Name,-12} {Loc.N(Math.Round(p.Get(eff) ?? 0, 4)),-8}{(changed ? " *" : "")}");
        }
    }

    static void PrintHistory()
    {
        var h = Session.Open(_project!).History;
        if (h.Count == 0) { Console.WriteLine(Loc.T("st.historyEmpty")); return; }
        foreach (var e in h)
            Console.WriteLine($"{e.Time}  {Loc.T(e.By == "claude" ? "who.claude" : "who.user")}  {e.Text}");
    }

    // ---- 再生と書き出し ----

    static void Play()
    {
        if (ViaApp)
        {
            var body = new JsonObject();
            if (OptPos("from") is { } f) body["from"] = f;
            var r = Post("/play", body);
            Console.WriteLine(Loc.T("cli.playing", r["seconds"]) + " " + Loc.T("cli.viaApp"));
            return;
        }
        using var player = new Player();
        using var done = new ManualResetEventSlim();
        player.Stopped += done.Set;
        player.Play(GetProject(), Opt("from") is { } from ? PosNum(from) : 0);
        Console.WriteLine(Loc.T("cli.playingLocal", Loc.N(Math.Round(player.DurationSec, 1))));
        done.Wait(TimeSpan.FromSeconds(player.DurationSec + 3));
        if (player.LastError != null) throw new DawException(player.LastError);
    }

    static void Export()
    {
        string kind = Arg(1, "wav|mp3|stems|midi|musicxml|score|png|arrange");
        string path = Path.GetFullPath(Arg(2, "<path>"));
        var p = GetProject();
        int bitrate = (int)OptD("bitrate", 192);
        if (!AudioWriter.Bitrates.Contains(bitrate)) throw new DawException(Loc.T("err.bitrate", string.Join(", ", AudioWriter.Bitrates)));
        // --from・--to：その範囲だけを書き出す（wav・mp3）
        float[] Audio() => Opt("from") != null || Opt("to") != null
            ? Synth.RenderRange(p, Opt("from") is { } f2 ? PosNum(f2) : 0, Opt("to") is { } t2 ? PosNum(t2) : throw new DawException(Loc.T("cli.missingArg", "--to")))
            : Synth.Render(p);
        switch (kind)
        {
            case "wav": AudioWriter.Write(Path.ChangeExtension(path, ".wav"), Audio()); path = Path.ChangeExtension(path, ".wav"); break;
            case "mp3": path = Path.ChangeExtension(path, ".mp3"); AudioWriter.Write(path, Audio(), bitrate); break;
            case "stems":
                foreach (var f in StemExport.Write(p, path, Has("mp3") ? ".mp3" : ".wav", bitrate)) Console.WriteLine(Loc.T("msg.exported", f));
                return;
            case "midi" or "mid": MidiWriter.Write(path, p); break;
            case "musicxml" or "xml": path = Path.ChangeExtension(path, ".musicxml"); MusicXmlWriter.Write(path, p); break;
            case "score": ScoreLayout.ExportPng(p, path); break;
            case "png": PianoRollPainter.ExportPng(p, Opt("track") is { } t ? p.FindTrack(t) : null, path); break;
            case "arrange": ArrangePainter.ExportPng(p, path); break;
            default: throw new DawException(Loc.T("cli.exportKind"));
        }
        Console.WriteLine(Loc.T("msg.exported", path));
    }
}
