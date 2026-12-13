using System.IO;
using System.Windows;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Settings.ApplyLanguage();
        // 開くプロジェクト：引数で指定。無ければ「ドキュメント\Tekuteku DAW」の最初の曲
        string path = args.Length > 0
            ? args[0]
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Tekuteku DAW", Loc.T("app.firstSong") + ".tkd.json");
        var app = new Application();
        try
        {
            app.Run(new MainWindow(path));
        }
        catch (DawException e)
        {
            MessageBox.Show(e.Message, Loc.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
