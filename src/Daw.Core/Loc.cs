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
    /// <summary>録音の前に鳴らすカウントの小節数</summary>
    public int CountIn { get; set; } = 1;
    /// <summary>録音のずれの補正（ミリ秒）。録った音が遅れて置かれるときに増やす</summary>
    public int LatencyMs { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tekuteku DAW", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), ProjectIO.Options) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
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
