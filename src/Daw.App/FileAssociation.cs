#if DAW_VELOPACK
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Tekuteku.Daw;

namespace Tekuteku.Daw.App;

/// <summary>
/// インストーラー版で、曲のファイル（.tkdaw）をダブルクリックしたらこのアプリで開くようにする。
/// 管理者の権限が要らないよう、いまのユーザーの分（HKCU\Software\Classes）にだけ書く。
/// Store 版は AppxManifest.xml、ポータブル版は関連付けない（PC に何も書かない約束のため）。
/// </summary>
static class FileAssociation
{
    const string ProgId = "TekutekuDaw.Song";
    const string Classes = @"Software\Classes\";

    public static void Register()
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException();
            using (var k = Registry.CurrentUser.CreateSubKey(Classes + ProgId))
            {
                k.SetValue("", "Tekuteku DAW song");
                using (var icon = k.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
                using (var cmd = k.CreateSubKey(@"shell\open\command")) cmd.SetValue("", $"\"{exe}\" \"%1\"");
            }
            using (var ext = Registry.CurrentUser.CreateSubKey(Classes + Session.FileExt))
            {
                ext.SetValue("", ProgId);
                using var list = ext.CreateSubKey("OpenWithProgids");
                list.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }
            Changed();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException or InvalidOperationException) { }
    }

    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId, false);
            using (var ext = Registry.CurrentUser.OpenSubKey(Classes + Session.FileExt, true))
            {
                if (ext != null && ext.GetValue("") as string == ProgId) ext.SetValue("", "");
                using var list = ext?.OpenSubKey("OpenWithProgids", true);
                list?.DeleteValue(ProgId, false);
            }
            Changed();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>エクスプローラーに関連付けが変わったことを知らせる（アイコンを描き直してもらう）</summary>
    static void Changed() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
#endif
