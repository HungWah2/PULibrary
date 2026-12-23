using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace PULibrary.Services;

public sealed class LocaleStore
{
    public const string DefaultCulture = "en";
    public const string TraditionalChinese = "zh-TW";
    public const string CookieName = "jy_locale";

    public static readonly IReadOnlyList<string> SupportedCultures = new[] { DefaultCulture, TraditionalChinese };

    private readonly Dictionary<string, Dictionary<string, string>> _translations = new(StringComparer.OrdinalIgnoreCase);

    public LocaleStore(IWebHostEnvironment env) : this(env.ContentRootPath)
    {
    }

    public LocaleStore(string contentRootPath)
    {
        foreach (var culture in SupportedCultures)
        {
            _translations[culture] = LoadLocaleFile(contentRootPath, culture);
        }
    }

    public static string NormalizeCulture(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return DefaultCulture;
        }

        string trimmed = culture.Trim();
        if (string.Equals(trimmed, TraditionalChinese, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "zh-Hant", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "zh-Hant-TW", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "zh", StringComparison.OrdinalIgnoreCase))
        {
            return TraditionalChinese;
        }

        return DefaultCulture;
    }

    public string GetString(string culture, string key)
    {
        string normalized = NormalizeCulture(culture);

        if (_translations.TryGetValue(normalized, out var dict)
            && dict.TryGetValue(key, out var value)
            && !string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (!string.Equals(normalized, DefaultCulture, StringComparison.OrdinalIgnoreCase)
            && _translations.TryGetValue(DefaultCulture, out var fallbackDict)
            && fallbackDict.TryGetValue(key, out var fallbackValue)
            && !string.IsNullOrEmpty(fallbackValue))
        {
            return fallbackValue;
        }

        return key;
    }

    public IReadOnlyCollection<string> GetAllKeys(string culture)
    {
        string normalized = NormalizeCulture(culture);
        return _translations.TryGetValue(normalized, out var dict)
            ? dict.Keys.ToList()
            : Array.Empty<string>();
    }

    public IReadOnlyDictionary<string, string> GetDictionary(string culture)
    {
        string normalized = NormalizeCulture(culture);
        return _translations.TryGetValue(normalized, out var dict)
            ? dict
            : new Dictionary<string, string>();
    }

    private static Dictionary<string, string> LoadLocaleFile(string contentRootPath, string culture)
    {
        // Only allow strictly normalized culture file names
        string safeFileName = $"{NormalizeCulture(culture)}.json";
        string primaryPath = Path.Combine(contentRootPath, "Locales", safeFileName);
        string fallbackPath = Path.Combine(AppContext.BaseDirectory, "Locales", safeFileName);

        string resolvedPath = File.Exists(primaryPath) ? primaryPath : fallbackPath;
        if (!File.Exists(resolvedPath))
        {
            throw new FileNotFoundException($"Locale file '{safeFileName}' was not found.", resolvedPath);
        }

        string json = File.ReadAllText(resolvedPath);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }
}

public interface ILocaleService
{
    string CurrentCulture { get; }
    bool IsTraditionalChinese { get; }
    string this[string key] { get; }
    string Format(string key, params object?[] args);
    string TranslateRole(string? roleName);
    string TranslateStatus(string? status);
    string TranslateCondition(string? condition);
    string TranslateBookLanguage(string? language);
}

public sealed class LocaleService : ILocaleService
{
    private static readonly Lazy<LocaleStore> FallbackStore = new(() => new LocaleStore(AppContext.BaseDirectory));
    private static readonly Lazy<ILocaleService> FallbackEnglish = new(() => new FixedLocaleService(FallbackStore.Value, LocaleStore.DefaultCulture));

    public static ILocaleService DefaultEnglish => FallbackEnglish.Value;

    private readonly LocaleStore _store;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public LocaleService(LocaleStore store, IHttpContextAccessor httpContextAccessor)
    {
        _store = store;
        _httpContextAccessor = httpContextAccessor;
    }

    public string CurrentCulture
    {
        get
        {
            var cookie = _httpContextAccessor.HttpContext?.Request.Cookies[LocaleStore.CookieName];
            if (!string.IsNullOrWhiteSpace(cookie))
            {
                return LocaleStore.NormalizeCulture(cookie);
            }

            return LocaleStore.NormalizeCulture(CultureInfo.CurrentUICulture.Name);
        }
    }

    public bool IsTraditionalChinese => string.Equals(CurrentCulture, LocaleStore.TraditionalChinese, StringComparison.OrdinalIgnoreCase);

    public string this[string key] => _store.GetString(CurrentCulture, key);

    public string Format(string key, params object?[] args)
    {
        string template = this[key];
        var cultureInfo = IsTraditionalChinese ? new CultureInfo("zh-TW") : new CultureInfo("en-US");
        return string.Format(cultureInfo, template, args);
    }

    public string TranslateRole(string? roleName) => TranslateByPrefix(this, "Role.", roleName);
    public string TranslateStatus(string? status) => TranslateByPrefix(this, "Status.", status);
    public string TranslateCondition(string? condition) => TranslateByPrefix(this, "Condition.", condition);
    public string TranslateBookLanguage(string? language) => TranslateByPrefix(this, "Language.", language);

    internal static string TranslateByPrefix(ILocaleService service, string prefix, string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return string.Empty;
        }

        string trimmed = rawValue.Trim();
        string key = $"{prefix}{trimmed}";
        string translated = service[key];
        return string.Equals(translated, key, StringComparison.Ordinal) ? trimmed : translated;
    }

    private sealed class FixedLocaleService : ILocaleService
    {
        private readonly LocaleStore _store;
        public string CurrentCulture { get; }
        public bool IsTraditionalChinese => string.Equals(CurrentCulture, LocaleStore.TraditionalChinese, StringComparison.OrdinalIgnoreCase);

        public FixedLocaleService(LocaleStore store, string culture)
        {
            _store = store;
            CurrentCulture = LocaleStore.NormalizeCulture(culture);
        }

        public string this[string key] => _store.GetString(CurrentCulture, key);

        public string Format(string key, params object?[] args)
        {
            var cultureInfo = IsTraditionalChinese ? new CultureInfo("zh-TW") : new CultureInfo("en-US");
            return string.Format(cultureInfo, this[key], args);
        }

        public string TranslateRole(string? roleName) => TranslateByPrefix(this, "Role.", roleName);
        public string TranslateStatus(string? status) => TranslateByPrefix(this, "Status.", status);
        public string TranslateCondition(string? condition) => TranslateByPrefix(this, "Condition.", condition);
        public string TranslateBookLanguage(string? language) => TranslateByPrefix(this, "Language.", language);
    }
}
