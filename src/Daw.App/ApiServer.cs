using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// Claude のコマンド（daw.exe）からの依頼を受ける窓口。この PC の中からだけつながる。
/// ウィンドウを前面に出したり、マウスやキーボードを使ったりはしない。
/// </summary>
public class ApiServer(MainWindow window)
{
    /// <summary>受け口の番号。テストでは TEKUTEKU_PORT で変えられる（ふだん使っているアプリとぶつからないように）</summary>
    public static readonly int Port = int.TryParse(Environment.GetEnvironmentVariable("TEKUTEKU_PORT"), out int p) && p is > 0 and < 65536 ? p : 8765;
    readonly HttpListener _listener = new();

    public bool Start()
    {
        try
        {
            _listener.Prefixes.Add($"http://localhost:{Port}/");
            _listener.Start();
        }
        catch (HttpListenerException) { return false; }
        _ = Task.Run(Loop);
        return true;
    }

    public void Stop()
    {
        try { if (_listener.IsListening) _listener.Stop(); }
        catch (ObjectDisposedException) { }
    }

    async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            try { Handle(ctx); }
            catch (Exception e) when (e is IOException or HttpListenerException) { }
        }
    }

    void Handle(HttpListenerContext ctx)
    {
        JsonObject result;
        int status = 200;
        try
        {
            // ブラウザで開いた Web ページからは、この独自ヘッダーを付けて送れない。ほかのページからの操作を防ぐ
            if (ctx.Request.Headers["X-Tekuteku"] != "1") throw new DawException("forbidden");
            string text = new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd();
            var body = string.IsNullOrWhiteSpace(text) ? [] : JsonNode.Parse(text) as JsonObject ?? [];
            string path = ctx.Request.Url!.AbsolutePath;
            result = window.Dispatcher.Invoke(() => window.HandleApi(path, body));
        }
        catch (Exception e) when (e is DawException or JsonException or IOException)
        {
            status = 400;
            result = new JsonObject { ["ok"] = false, ["error"] = e.Message };
        }
        byte[] bytes = Encoding.UTF8.GetBytes(result.ToJsonString());
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.Close();
        // 返事が届いてから、別の曲を開くなどをする（曲を開き直すと受け口を閉じるので、送り終わるまで少し待つ）
        if (window.Dispatcher.Invoke(window.TakeAfterApi) is { } after)
            _ = Task.Delay(300).ContinueWith(_ => window.Dispatcher.BeginInvoke(after));
    }
}
