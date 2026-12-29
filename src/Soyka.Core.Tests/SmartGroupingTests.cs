using Soyka.Core.Tabs;
using Xunit;

namespace Soyka.Core.Tests;

public class SmartGroupingTests
{
    [Theory]
    [InlineData("https://example.com/a", "example.com")]
    [InlineData("https://www.example.com/a?b=1", "example.com")]
    [InlineData("http://WWW.YA.RU/news", "ya.ru")]
    [InlineData("https://sub.example.com/", "sub.example.com")]
    [InlineData("file:///C:/test.html", "")]
    [InlineData("about:blank", "")]
    [InlineData("", "")]
    [InlineData("not a url", "")]
    public void NormalizesHosts(string url, string expected)
    {
        Assert.Equal(expected, SmartGrouping.NormalizeHost(url));
    }

    [Fact]
    public void ColorForHostIsStableAndWithinPalette()
    {
        var palette = new[] { "#1", "#2", "#3", "#4", "#5", "#6" };
        var first = SmartGrouping.ColorForHost("example.com", palette);
        var second = SmartGrouping.ColorForHost("EXAMPLE.COM", palette);
        Assert.Equal(first, second);
        Assert.Contains(first, palette);
        Assert.NotEmpty(SmartGrouping.ColorForHost("ya.ru", palette));
        Assert.Equal("", SmartGrouping.ColorForHost("example.com", Array.Empty<string>()));
    }
}
