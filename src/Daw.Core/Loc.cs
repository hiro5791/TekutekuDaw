using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Tekuteku.Daw;

/// <summary>
/// 表示する文言の辞書。23言語。文言は Strings/&lt;言語&gt;.json に置き、キーで引く。
/// 選んだ言語に無いキーは英語、それも無ければ日本語を使う。
/// </summary>
public static class Loc
{
    public static readonly (string Code, string Name)[] Languages =
    [
        ("ja", "日本語"), ("en", "English"), ("ar", "العربية"), ("cs", "Čeština"), ("de", "Deutsch"),
        ("el", "Ελληνικά"), ("es", "Español"), ("fa", "فارسی"), ("fr", "Français"), ("hu", "Magyar"),
        ("id", "Bahasa Indonesia"), ("it", "Italiano"), ("ko", "한국어"), ("pl", "Polski"), ("pt", "Português"),
        ("ro", "Română"), ("ru", "Русский"), ("th", "ไทย"), ("tr", "Türkçe"), ("uk", "Українська"),
        ("vi", "Tiếng Việt"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"),
    ];

    static readonly Dictionary<string, Dictionary<string, string>> Cache = [];
    static Dictionary<string, string> _cur = Load("ja");

    public static string Lang { get; private set; } = "ja";
    public static bool IsRtl => Lang is "ar" or "fa";

    /// <summary>
    /// 画面の文字。日本語の文字（Yu Gothic UI）は「\」を「¥」の形で描くので、日本語のとき以外は英字を Segoe UI で描き、
    /// 日本語の字（曲名など）だけ Yu Gothic UI にまかせる。
    /// </summary>
    public static string UiFont => Lang == "ja" ? "Yu Gothic UI, Segoe UI" : "Segoe UI, Yu Gothic UI";
    public static event Action? Changed;

    static Dictionary<string, string> Load(string code)
    {
        if (Cache.TryGetValue(code, out var d)) return d;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Strings.{code}.json");
        d = s == null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
        return Cache[code] = d;
    }

    public static bool IsSupported(string? code) => code != null && Languages.Any(l => l.Code == code);

    public static void SetLanguage(string code)
    {
        if (!IsSupported(code)) code = "en";
        Lang = code;
        _cur = Load(code);
        Changed?.Invoke();
    }

    /// <summary>Windows の表示言語から選ぶ。対応していなければ英語。</summary>
    public static string SystemLanguage()
    {
        var c = CultureInfo.CurrentUICulture;
        if (c.TwoLetterISOLanguageName == "zh")
            return c.Name.Contains("Hant") || c.Name.EndsWith("TW") || c.Name.EndsWith("HK") || c.Name.EndsWith("MO") ? "zh-Hant" : "zh-Hans";
        return IsSupported(c.TwoLetterISOLanguageName) ? c.TwoLetterISOLanguageName : "en";
    }

    public static string T(string key, params object?[] args)
    {
        if (!_cur.TryGetValue(key, out var s) && !Load("en").TryGetValue(key, out s) && !Load("ja").TryGetValue(key, out s))
            s = key;
        try { return args.Length == 0 ? s : string.Format(CultureInfo.InvariantCulture, s, args); }
        catch (FormatException) { return s; }
    }

    /// <summary>数値を、言語によらず同じ形（小数点はピリオド）で書く。</summary>
    public static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

/// <summary>アプリの設定（言語と録音）。%APPDATA%\Tekuteku DAW\settings.json に置く。</summary>
public class Settings
{
    public string? Language { get; set; }
    /// <summary>録音に使うマイク（機器の名前。無ければ Windows の既定）</summary>
    public string? AudioInput { get; set; }
    /// <summary>MIDI キーボード（機器の名前。無ければ最初に見つかったもの）</summary>
    public string? MidiInput { get; set; }
    /// <summary>再生・録音のときにメトロノームを鳴らす</summary>
    public bool Metronome { get; set; }
    /// <summary>メトロノームの音の種類（Player.MetroSounds のどれか）</summary>
    public string MetroSound { get; set; } = "click";
    /// <summary>メトロノームの音量（0〜100）</summary>
    public int MetroVolume { get; set; } = 80;
    /// <summary>録音の前に鳴らすカウントの小節数</summary>
    public int CountIn { get; set; } = 1;
    /// <summary>録音のずれの補正（ミリ秒）。録った音が遅れて置かれるときに増やす</summary>
    public int LatencyMs { get; set; }
    /// <summary>最近開いたプロジェクト（新しい順）</summary>
    public List<string> Recent { get; set; } = [];
    /// <summary>右の履歴の欄を出すか</summary>
    public bool ShowHistory { get; set; } = true;

    /// <summary>最近開いたものの先頭に入れて保存する。</summary>
    public static void AddRecent(string path)
    {
        var s = Load();
        path = Path.GetFullPath(path);
        s.Recent.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
        s.Recent.Insert(0, path);
        if (s.Recent.Count > 12) s.Recent.RemoveRange(12, s.Recent.Count - 12);
        s.Save(true);
    }

    /// <summary>曲ごとの、閉じたときの画面（arrange・roll・mixer）と選んでいたトラック。次に開いたときにそこから始める</summary>
    public Dictionary<string, LastView> Views { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public record LastView(string View, string? Track);

    public static LastView? GetLastView(string path) =>
        Load().Views.TryGetValue(Path.GetFullPath(path), out var v) ? v : null;

    public static void SetLastView(string path, string view, string? track)
    {
        var s = Load();
        path = Path.GetFullPath(path);
        if (s.Views.TryGetValue(path, out var old) && old == new LastView(view, track)) return;
        s.Views = new(s.Views, StringComparer.OrdinalIgnoreCase) { [path] = new LastView(view, track) };
        // 消えた曲のぶんは捨てる（増え続けないように）
        foreach (var k in s.Views.Keys.Where(k => !File.Exists(k)).ToList()) s.Views.Remove(k);
        s.Save(true);
    }

    /// <summary>最近開いたもののうち、まだあるもの。</summary>
    public List<string> RecentExisting() => Recent.Where(File.Exists).ToList();

    /// <summary>
    /// 設定ファイルの場所。TEKUTEKU_SETTINGS があればそれ（テストで本物の設定を汚さないため）。
    /// ポータブル版（exe の隣に portable.marker がある）は exe の隣の Data フォルダ。ほかは %APPDATA%\Tekuteku DAW。
    /// </summary>
    static string FilePath =>
        Environment.GetEnvironmentVariable("TEKUTEKU_SETTINGS") is { Length: > 0 } f ? f
        : IsPortable ? Path.Combine(AppContext.BaseDirectory, "Data", "settings.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tekuteku DAW", "settings.json");

    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.marker"));

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), ProjectIO.Options) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>保存する。最近開いたものは、ファイルにあるものを残す（窓ごとに古い一覧で上書きしないため）。</summary>
    public void Save() => Save(false);

    void Save(bool withRecent)
    {
        if (!withRecent) { var f = Load(); Recent = f.Recent; Views = f.Views; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, ProjectIO.Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>使う言語を決める：指定 → 環境変数 TEKUTEKU_LANG → 設定 → Windows の表示言語。</summary>
    public static void ApplyLanguage(string? requested = null)
    {
        string? code = requested ?? Environment.GetEnvironmentVariable("TEKUTEKU_LANG") ?? Load().Language;
        Loc.SetLanguage(Loc.IsSupported(code) ? code! : Loc.SystemLanguage());
    }
}
