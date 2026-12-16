using System.Collections;
using System.Globalization;

using Gleanvolt.Tesla.Link.Resources;

namespace Gleanvolt.Tesla.Link.Tests;

public class LinkTextTests
{
    [Fact]
    public void Every_link_text_has_a_Czech_translation()
    {
        var czech = LinkText.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo("cs"), true, false);
        Assert.NotNull(czech); // a missing Czech satellite assembly fails here, readably
        var keys = LinkText.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<DictionaryEntry>().Select(entry => (string)entry.Key).ToList();
        Assert.NotEmpty(keys);
        Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(czech.GetString(key)), key));
    }
}
