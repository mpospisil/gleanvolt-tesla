using System.Collections;
using System.Globalization;

using Gleanvolt.Plugin.TeslaWallConnector.Resources;

namespace Gleanvolt.Plugin.TeslaWallConnector.Tests;

public class PageTextTests
{
    [Fact]
    public void Every_page_text_has_a_Czech_translation()
    {
        var czech = PageText.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo("cs"), true, false);
        Assert.NotNull(czech); // a missing Czech satellite assembly fails here, readably
        var keys = PageText.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<DictionaryEntry>().Select(entry => (string)entry.Key).ToList();
        Assert.True(keys.Count > 1, "the page's texts are not there yet");
        Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(czech.GetString(key)), key));
    }

    [Fact]
    public void A_text_is_in_the_asked_language_or_English()
    {
        Assert.Equal("yes", PageText.ResourceManager.GetString(nameof(PageText.Yes), CultureInfo.GetCultureInfo("en")));
        Assert.Equal("ano", PageText.ResourceManager.GetString(nameof(PageText.Yes), CultureInfo.GetCultureInfo("cs")));
        Assert.Equal("yes", PageText.ResourceManager.GetString(nameof(PageText.Yes), CultureInfo.GetCultureInfo("de")));
    }
}
