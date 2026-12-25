using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace ParvazDM.Presentation.Localization;

/// <summary>
/// Live-switchable UI texts. Bind to the properties with OneWay bindings; switching language raises
/// PropertyChanged with an empty name, which refreshes every binding without restarting the app.
/// </summary>
public sealed partial class Strings : INotifyPropertyChanged
{
    public const string Persian = "fa";
    public const string English = "en";

    private readonly string _folder;
    private Dictionary<string, string> _current = new(StringComparer.Ordinal);
    private Dictionary<string, string> _fallback = new(StringComparer.Ordinal);

    public Strings(string folder, string language)
    {
        _folder = folder;
        _fallback = Load(English);
        SetLanguage(language);
    }

    /// <summary>Folder of the JSON files next to the executable.</summary>
    public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, "Strings");

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public string Language { get; private set; } = Persian;
    public bool IsRtl => Language == Persian;
    public CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

    /// <summary>Font family used by the UI: Vazirmatn for Persian, Segoe UI Variable for English.</summary>
    public string FontFamilyName => IsRtl ? "ms-appx:///Assets/Fonts/Vazirmatn-Variable.ttf#Vazirmatn" : "Segoe UI Variable Text";

    public IReadOnlyCollection<string> Keys => _fallback.Keys;

    public void SetLanguage(string language)
    {
        string lang = language == English ? English : Persian;
        _current = lang == English ? _fallback : Load(lang);
        Language = lang;
        Culture = CultureInfo.GetCultureInfo(lang == Persian ? "fa-IR" : "en-US");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) =>
        _current.TryGetValue(key, out var v) ? v : _fallback.TryGetValue(key, out var f) ? f : key;

    /// <summary>Format a template with arguments; numbers inside the result are shown with Persian digits in Persian.</summary>
    public string Format(string key, params object?[] args)
    {
        string text = string.Format(CultureInfo.InvariantCulture, Get(key), args);
        return Formatter.LocalizeDigits(text, IsRtl);
    }

    public IReadOnlyDictionary<string, string> LoadRaw(string language) => Load(language);

    private Dictionary<string, string> Load(string language)
    {
        string path = Path.Combine(_folder, language + ".json");
        if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);
        var dict = JsonSerializer.Deserialize(stream, StringsJsonContext.Default.DictionaryStringString);
        return dict is null ? new(StringComparer.Ordinal) : new Dictionary<string, string>(dict, StringComparer.Ordinal);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class StringsJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
