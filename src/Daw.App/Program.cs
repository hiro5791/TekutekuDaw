using System.IO;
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
        Velopack.VelopackApp.Build().Run();
#endif
        Settings.ApplyLanguage();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            // 開くプロジェクト：引数で指定。無ければ最初の画面で選ぶ
            string? path = args.Length > 0 ? args[0] : StartWindow.Show();
            if (path == null) return;
            app.ShutdownMode = ShutdownMode.OnLastWindowClose;
            app.Run(new MainWindow(path));
        }
        catch (DawException e)
        {
            MessageBox.Show(e.Message, Loc.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
