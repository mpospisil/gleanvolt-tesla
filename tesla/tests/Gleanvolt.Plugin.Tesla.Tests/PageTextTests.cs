using System.Collections;
using System.Globalization;

using Gleanvolt.Plugin.Tesla.Resources;

namespace Gleanvolt.Plugin.Tesla.Tests;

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

}
