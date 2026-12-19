using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tekuteku.Daw.Cli;

/// <summary>
/// Claude 用の MCP サーバー（標準入出力、1行に1つの JSON-RPC）。
/// 道具は2つ：daw（コマンドをそのまま実行）と screenshot（アプリの画面の画像）。
/// コマンドは daw.exe を子のプロセスで動かすので、ふだんのコマンドとまったく同じに働く。
/// </summary>
static class Mcp
{
    const string Instructions =
        "Tekuteku DAW is a music-making app. Use the `daw` tool to read and edit the song " +
        "(run [\"help\"] first for every command). Positions are beats (quarter note = 1, song start = 0) " +
        "or \"bar:beat\" (\"5:1\" = bar 5, beat 1). Middle C is C4 (60). If the app has the same project open, " +
        "changes appear on screen at once. Use `screenshot` to see the screen. Notes you add are shown in orange as Claude's.";

    static readonly JsonObject DawTool = new()
    {
        ["name"] = "daw",
        ["description"] =
            "Run one Tekuteku DAW command and return its output. Pass the words after `daw` as `args`, e.g. " +
            "[\"state\",\"--brief\"], [\"add-notes\",\"--track\",\"Melody\",\"--melody\",\"C4/1 D4/1 E4/2\",\"--at\",\"5:1\"], " +
            "[\"chords\",\"C G Am F\",\"--at\",\"1:1\"], [\"export\",\"mp3\",\"song.mp3\"]. Run [\"help\"] for the full list.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["args"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "The command and its options, one item per word." },
                ["project"] = new JsonObject { ["type"] = "string", ["description"] = "Optional path of the project file (.tkdaw, or .tkd.json from version 0.1.0). Defaults to the project open in the app." },
            },
            ["required"] = new JsonArray("args"),
        },
    };

    static readonly JsonObject ShotTool = new()
    {
        ["name"] = "screenshot",
        ["description"] = "Return an image of the Tekuteku DAW window (the app must be running). Optionally switch the view first.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["view"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("arrange", "roll", "mixer", "score"), ["description"] = "View to show before taking the image." },
                ["track"] = new JsonObject { ["type"] = "string", ["description"] = "Track to show in the piano roll." },
            },
        },
    };

    public static int Run()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        string? line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            JsonObject? req;
            try { req = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { stdout.WriteLine(Error(null, -32700, "Parse error").ToJsonString()); continue; }
            if (req == null) continue;
            var id = req["id"]?.DeepClone();
            string method = req["method"]?.ToString() ?? "";
            if (id == null) continue;   // 通知には答えない
            JsonObject res;
            try
            {
                res = method switch
                {
                    "initialize" => Result(id, new JsonObject
                    {
                        ["protocolVersion"] = req["params"]?["protocolVersion"]?.ToString() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "tekuteku-daw", ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" },
                        ["instructions"] = Instructions,
                    }),
                    "ping" => Result(id, new JsonObject()),
                    "tools/list" => Result(id, new JsonObject { ["tools"] = new JsonArray(DawTool.DeepClone(), ShotTool.DeepClone()) }),
                    "tools/call" => Result(id, Call(req["params"] as JsonObject ?? [])),
                    _ => Error(id, -32601, "Method not found: " + method),
                };
            }
            catch (Exception e) { res = Error(id, -32603, e.Message); }
            stdout.WriteLine(res.ToJsonString());
        }
        return 0;
    }

    static JsonObject Call(JsonObject p)
    {
        string name = p["name"]?.ToString() ?? "";
        var a = p["arguments"] as JsonObject ?? [];
        switch (name)
        {
            case "daw":
            {
                var args = (a["args"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToList() ?? [];
                if (args.Count == 0) return Text("args is empty. Try [\"help\"].", true);
                if (args[0] == "mcp") return Text("Not available here.", true);
                var (code, output) = Exec(args, a["project"]?.ToString());
                return Text(output.Length > 0 ? output : "(ok)", code != 0);
            }
            case "screenshot":
            {
                if (a["view"]?.ToString() is { Length: > 0 } view)
                {
                    var v = new List<string> { "view", view };
                    if (a["track"]?.ToString() is { Length: > 0 } t) { v.Add("--track"); v.Add(t); }
                    var (vc, vo) = Exec(v, null);
                    if (vc != 0) return Text(vo, true);
                }
                string png = Path.Combine(Path.GetTempPath(), $"tekuteku_mcp_{Environment.ProcessId}.png");
                var (code, output) = Exec(["screenshot", png], null);
                if (code != 0 || !File.Exists(png)) return Text(output, true);
                string data = Convert.ToBase64String(File.ReadAllBytes(png));
                File.Delete(png);
                return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["data"] = data, ["mimeType"] = "image/png" }) };
            }
            default:
                throw new InvalidOperationException("Unknown tool: " + name);
        }
    }

    static (int Code, string Output) Exec(List<string> args, string? project)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var x in args) psi.ArgumentList.Add(x);
        if (project is { Length: > 0 }) psi.Environment["TEKUTEKU_PROJECT"] = project;
        using var pr = Process.Start(psi)!;
        pr.StandardInput.Close();
        var err = pr.StandardError.ReadToEndAsync();
        string outText = pr.StandardOutput.ReadToEnd();
        if (!pr.WaitForExit(TimeSpan.FromMinutes(15))) { pr.Kill(); return (1, "Timed out."); }
        string all = (outText + err.Result).TrimEnd();
        return (pr.ExitCode, all);
    }

    static JsonObject Text(string s, bool error) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = s }),
        ["isError"] = error,
    };

    static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    static JsonObject Error(JsonNode? id, int code, string msg) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = msg } };
}
