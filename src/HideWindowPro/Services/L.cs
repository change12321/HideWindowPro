using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace HideWindowPro.Services;

/// <summary>Translated application text. Chinese source strings are the fallback for missing entries.</summary>
internal static class L
{
    public const string Chinese = "zh-CN";
    public const string English = "en-US";
    public const string Russian = "ru-RU";

    private static readonly Lazy<Dictionary<string, string>> UiResources = new(() => Read("UiResources"));
    private static readonly Lazy<Dictionary<string, string>> EnglishText = new(() => Read(English));
    private static readonly Lazy<Dictionary<string, string>> RussianText = new(() => Read(Russian));
    private static Dictionary<string, string>? _translations;
    private static ResourceDictionary? _resources;

    public static string Current { get; private set; } = Chinese;

    public static string Normalize(string? language) => language switch
    {
        English => English,
        Russian => Russian,
        _ => Chinese,
    };

    public static string LanguageName(string? language) => Normalize(language) switch
    {
        English => "English",
        Russian => "Русский",
        _ => "简体中文",
    };

    public static string T(string source) => _translations?.GetValueOrDefault(source) ?? source;

    public static string F(FormattableString text) =>
        string.Format(CultureInfo.GetCultureInfo(Current), T(text.Format), text.GetArguments());

    public static void Apply(string? language)
    {
        var next = Normalize(language);
        if (next == Current && _resources != null) return;
        Current = next;
        _translations = next switch
        {
            English => EnglishText.Value,
            Russian => RussianText.Value,
            _ => null,
        };

        if (Application.Current is not { } app) return;
        var dictionary = new ResourceDictionary();
        foreach (var (key, source) in UiResources.Value)
            dictionary.Add(key, T(source));

        var merged = app.Resources.MergedDictionaries;
        int index = _resources == null ? -1 : merged.IndexOf(_resources);
        if (index >= 0) merged[index] = dictionary;
        else merged.Add(dictionary);
        _resources = dictionary;
    }

    private static Dictionary<string, string> Read(string name)
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"HideWindowPro.Localization.{name}.json")
            ?? throw new InvalidDataException($"Missing language resource: {name}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Empty language resource: {name}");
    }
}
