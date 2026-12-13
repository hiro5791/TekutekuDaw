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
    const string ApiBase = "http://localhost:8765";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    static List<string> _pos = [];
    static Dictionary<string, string> _opt = [];
    static string? _appProject;      // アプリが開いているプロジェクト（開いていなければ null）
    static string? _project;         // 対象のプロジェクト
    static bool ViaApp => _appProject != null && SamePath(_appProject, _project);

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Parse(args);
        Settings.ApplyLanguage(Opt("lang"));
        Http.DefaultRequestHeaders.Add("X-Tekuteku", "1");
        try
        {
            Run();
            return 0;
        }
        catch (DawException e)
        {
            Console.Error.WriteLine(Loc.T("cli.error", e.Message));
            return 1;
        }
        catch (Exception e) when (e is IOException or JsonException or HttpRequestException or UnauthorizedAccessException)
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
    static string Need(string k) => Opt(k) ?? throw new DawException(Loc.T("cli.missingArg", "--" + k));
    static string Arg(int i, string name) => _pos.Count > i ? _pos[i] : throw new DawException(Loc.T("cli.missingArg", name));
    static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
        ? d : throw new DawException(Loc.T("err.number", s));
    static double OptD(string k, double def) => Opt(k) is { } s ? D(s) : def;
    static string By => Opt("by") ?? "claude";

    static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    static void Run()
    {
        string cmd = _pos.Count > 0 ? _pos[0] : "help";
        if (cmd is "help" or "--help" or "-h") { Console.WriteLine(Loc.T("cli.help")); return; }

        if (cmd == "new")
        {
            string path = Arg(1, "<path>");
            Session.Create(path, Opt("title") ?? Path.GetFileName(path).Split('.')[0], OptD("bpm", 120));
            Console.WriteLine(Loc.T("cli.created", Path.GetFullPath(path)));
            return;
        }

        _appProject = PingApp();
        _project = Opt("project") ?? Environment.GetEnvironmentVariable("TEKUTEKU_PROJECT") ?? _appProject
            ?? throw new DawException(Loc.T("cli.noProject"));

        switch (cmd)
        {
            case "state": PrintState(GetProject()); break;
            case "json": Console.WriteLine(ProjectIO.ToJson(GetProject())); break;
            case "history": PrintHistory(); break;

            case "add-track":
                Op(new JsonObject { ["op"] = "addTrack", ["name"] = Opt("name"), ["instrument"] = Opt("instrument") });
                break;
            case "remove-track":
                Op(new JsonObject { ["op"] = "removeTrack", ["track"] = Need("track") });
                break;
            case "set-track":
            {
                var o = new JsonObject { ["op"] = "setTrack", ["track"] = Need("track") };
                foreach (string k in new[] { "name", "instrument", "volume", "pan", "mute" })
                    if (Opt(k) is { } v) o[k] = v;
                Op(o);
                break;
            }
            case "add-notes":
            {
                var notes = new JsonArray();
                int vel = (int)OptD("velocity", 100);
                if (Opt("melody") is { } melody) ParseMelody(melody, OptD("at", 0), vel, notes);
                if (Opt("notes") is { } list) ParseNotes(list, vel, notes);
                if (notes.Count == 0) throw new DawException(Loc.T("cli.missingArg", "--melody / --notes"));
                Op(new JsonObject { ["op"] = "addNotes", ["track"] = Need("track"), ["notes"] = notes });
                break;
            }
            case "add-chord":
                Op(new JsonObject
                {
                    ["op"] = "addChord", ["track"] = Need("track"), ["chord"] = Need("chord"),
                    ["start"] = OptD("at", 0), ["length"] = OptD("length", 4),
                    ["octave"] = OptD("octave", 3), ["velocity"] = OptD("velocity", 80),
                });
                break;
            case "update-note":
            {
                var o = new JsonObject { ["op"] = "updateNote", ["track"] = Need("track"), ["id"] = Need("id") };
                foreach (string k in new[] { "pitch", "start", "length", "velocity" })
                    if (Opt(k) is { } v) o[k] = v;
                Op(o);
                break;
            }
            case "remove-notes":
            {
                var o = new JsonObject { ["op"] = "removeNotes", ["track"] = Need("track") };
                if (Opt("ids") is { } ids) o["ids"] = new JsonArray([.. ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => (JsonNode)x)]);
                if (Opt("from") is { } f) o["from"] = D(f);
                if (Opt("to") is { } t) o["to"] = D(t);
                Op(o);
                break;
            }
            case "clear-track":
                Op(new JsonObject { ["op"] = "clearTrack", ["track"] = Need("track") });
                break;
            case "tempo":
                Op(new JsonObject { ["op"] = "setTempo", ["bpm"] = D(Arg(1, "<bpm>")) });
                break;
            case "title":
                Op(new JsonObject { ["op"] = "setTitle", ["title"] = Arg(1, "<title>") });
                break;
            case "op":
                Op(JsonNode.Parse(Arg(1, "<json>")) as JsonObject ?? throw new DawException(Loc.T("cli.missingArg", "<json>")));
                break;

            case "undo":
                Done(ViaApp ? Post("/undo", new JsonObject())["message"]!.ToString() : Session.Open(_project).Undo());
                break;
            case "redo":
                Done(ViaApp ? Post("/redo", new JsonObject())["message"]!.ToString() : Session.Open(_project).Redo());
                break;

            case "play": Play(); break;
            case "stop":
                RequireApp();
                Post("/stop", new JsonObject());
                Console.WriteLine(Loc.T("cli.stopped"));
                break;
            case "status":
                RequireApp();
                Console.WriteLine(Post("/status", new JsonObject()).ToJsonString(ProjectIO.Options));
                break;
            case "language":
                RequireApp();
                Console.WriteLine(Post("/language", new JsonObject { ["language"] = Arg(1, "<code>") })["message"]);
                break;
            case "select":
                RequireApp();
                Console.WriteLine(Post("/select", new JsonObject { ["track"] = Need("track") })["message"]);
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
    static Project GetProject() => ProjectIO.Load(_project!);

    // ---- 入力の書き方 ----

    /// <summary>"C4/1 D4/0.5 -/1" のように、音と長さを順に並べる。- は休み。</summary>
    static void ParseMelody(string text, double at, int vel, JsonArray notes)
    {
        double pos = at;
        foreach (string tok in text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] a = tok.Split('/', ':', '*');
            if (a.Length > 2 || a[0].Length == 0) throw new DawException(Loc.T("cli.melodyToken", tok));
            double len = a.Length == 2 ? D(a[1]) : 1;
            if (a[0] is not ("-" or "r" or "R"))
                notes.Add(new JsonObject { ["pitch"] = Pitch.Parse(a[0]), ["start"] = pos, ["length"] = len, ["velocity"] = vel });
            pos += len;
        }
    }

    /// <summary>"C4:0:1,E4:1:1:90" のように、高さ:開始:長さ[:強さ] を並べる。</summary>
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
        Console.WriteLine(Loc.T("st.header", p.Title, Loc.N(p.Bpm), p.TimeSig[0], p.TimeSig[1], p.Key));
        if (p.Tracks.Count == 0) { Console.WriteLine(Loc.T("st.noTracks")); return; }
        for (int i = 0; i < p.Tracks.Count; i++)
        {
            var t = p.Tracks[i];
            Console.WriteLine(Loc.T("st.track", i + 1, t.Name, t.Instrument, Loc.N(t.Volume), Loc.N(t.Pan), t.Notes.Count,
                t.Mute ? Loc.T("st.muted") : ""));
            foreach (var n in t.Notes)
                Console.WriteLine(Loc.T("st.note", n.Id, Pitch.Name(n.Pitch), n.Pitch, Loc.N(n.Start), Loc.N(n.Length), n.Velocity, n.By));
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
        double from = OptD("from", 0);
        if (ViaApp)
        {
            var r = Post("/play", new JsonObject { ["from"] = from });
            Console.WriteLine(Loc.T("cli.playing", r["seconds"]) + " " + Loc.T("cli.viaApp"));
            return;
        }
        using var player = new Player();
        using var done = new ManualResetEventSlim();
        player.Stopped += done.Set;
        player.Play(GetProject(), from);
        Console.WriteLine(Loc.T("cli.playingLocal", Loc.N(player.DurationSec)));
        done.Wait(TimeSpan.FromSeconds(player.DurationSec + 3));
        if (player.LastError != null) throw new DawException(player.LastError);
    }

    static void Export()
    {
        string kind = Arg(1, "wav|midi|png");
        string path = Path.GetFullPath(Arg(2, "<path>"));
        var p = GetProject();
        switch (kind)
        {
            case "wav": WavWriter.Write(path, Synth.Render(p)); break;
            case "midi" or "mid": MidiWriter.Write(path, p); break;
            case "png": PianoRollPainter.ExportPng(p, Opt("track") is { } t ? p.FindTrack(t) : null, path); break;
            default: throw new DawException(Loc.T("cli.exportKind"));
        }
        Console.WriteLine(Loc.T("msg.exported", path));
    }
}
