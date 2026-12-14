using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
#if DAW_VELOPACK
        // インストール・更新・アンインストールのときに Velopack が呼ぶ。ふつうの起動ではすぐ戻る
        // インストール・更新のたびに曲のファイル（.tkdaw）をこのアプリに関連付け、アンインストールで外す
        Velopack.VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => FileAssociation.Register())
            .OnAfterUpdateFastCallback(_ => FileAssociation.Register())
            .OnBeforeUninstallFastCallback(_ => FileAssociation.Unregister())
            .Run();
#endif
        Settings.ApplyLanguage();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // どの窓も言語に合った文字で描く（英語などで「\」が「¥」にならないように。Loc.UiFont）
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => ((Window)s).FontFamily = new System.Windows.Media.FontFamily(Loc.UiFont)));
        try
        {
            // 開くプロジェクト：引数で指定（曲のファイルをダブルクリックしたときもここに来る）。無ければ最初の画面で選ぶ
            string? path = args.Length > 0 ? Path.GetFullPath(args[0]) : null;
            if (path != null && OpenInRunningApp(path)) return;
            path ??= StartWindow.Show();
            if (path == null) return;
            app.ShutdownMode = ShutdownMode.OnLastWindowClose;
            app.Run(new MainWindow(path));
        }
        catch (DawException e)
        {
            MessageBox.Show(e.Message, Loc.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// アプリがもう開いていれば、その窓で曲を開いてもらう（2つ目のアプリは立ち上げない）。
    /// 開いているアプリが無ければ false。
    /// </summary>
    static bool OpenInRunningApp(string path)
    {
        // プロキシを探しに行くと最初の通信が何秒も待つことがあるので使わない（相手は同じ PC のアプリ）
        using var c = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        c.DefaultRequestHeaders.Add("X-Tekuteku", "1");
        try { c.GetStringAsync($"http://localhost:{ApiServer.Port}/ping").GetAwaiter().GetResult(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }   // 開いているアプリは無い
        try
        {
            AllowSetForegroundWindow(-1);   // 開いているアプリが窓を前に出せるように
            var res = c.PostAsync($"http://localhost:{ApiServer.Port}/open",
                new StringContent(new JsonObject { ["path"] = path }.ToJsonString(), Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            if (!res.IsSuccessStatusCode)
            {
                string msg = (JsonNode.Parse(res.Content.ReadAsStringAsync().GetAwaiter().GetResult()) as JsonObject)?["error"]?.ToString() ?? res.StatusCode.ToString();
                MessageBox.Show(Loc.T("err.openFailed", path, msg), Loc.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        // 0.1.0 のアプリは曲を開くときに返事の途中で受け口を閉じる。届いてはいるので、2つ目は立ち上げない
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
        return true;
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
