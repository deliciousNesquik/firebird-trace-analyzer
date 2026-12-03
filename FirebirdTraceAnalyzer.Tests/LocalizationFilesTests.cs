using System.Text.Json;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Страж словарей локализации: JSON обязан парситься, наборы ключей EN и RU — совпадать.
/// Появилось после того, как скриптовая правка i18n оставила висячую запятую — словарь
/// перестал парситься, и Loc.Tr по всему приложению вернулся к сырым ключам.
/// </summary>
public sealed class LocalizationFilesTests
{
    private static string Path(string lang) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "i18n", $"{lang}.json");

    private static Dictionary<string, string> Load(string lang)
    {
        var json = File.ReadAllText(Path(lang));
        var doc = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
            ?? throw new InvalidOperationException($"{lang}.json не десериализовался");
        return doc;
    }

    [Fact]
    public void BothDictionaries_ParseAsJson()
    {
        Assert.NotEmpty(Load("en"));
        Assert.NotEmpty(Load("ru"));
    }

    [Fact]
    public void EnAndRu_HaveIdenticalKeySets()
    {
        var en = Load("en").Keys.ToHashSet();
        var ru = Load("ru").Keys.ToHashSet();
        Assert.True(en.SetEquals(ru),
            $"Разница ключей EN\\RU: [{string.Join(", ", en.Except(ru).Take(10))}]; " +
            $"RU\\EN: [{string.Join(", ", ru.Except(en).Take(10))}]");
    }

    [Fact]
    public void Values_AreNotEmpty()
    {
        foreach (var (lang, dict) in new[] { ("en", Load("en")), ("ru", Load("ru")) })
        {
            var empty = dict.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            Assert.True(empty.Count == 0, $"{lang}: пустые значения у {string.Join(", ", empty.Take(10))}");
        }
    }
}
