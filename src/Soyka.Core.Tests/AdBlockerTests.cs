using Soyka.Core.Filtering;
using Xunit;

namespace Soyka.Core.Tests;

public class AdBlockerTests
{
    private static AdBlocker Load(string text)
    {
        var blocker = new AdBlocker();
        blocker.LoadFromText(text);
        return blocker;
    }

    [Fact]
    public void BlocksAnchoredDomain()
    {
        var blocker = Load("||ads.example.com^");
        Assert.True(blocker.IsBlocked(new Uri("https://ads.example.com/banner.js"), "site.ru", RequestKind.Script));
        Assert.False(blocker.IsBlocked(new Uri("https://example.com/page"), "site.ru", RequestKind.Document));
    }

    [Fact]
    public void HonorsExceptionRule()
    {
        var blocker = Load("||ads.example.com^\n@@||ads.example.com^");
        Assert.False(blocker.IsBlocked(new Uri("https://ads.example.com/banner.js"), "site.ru", RequestKind.Script));
    }

    [Fact]
    public void SkipsRulesWithUnknownOptions()
    {
        // именно это правило раньше блокировало все скрипты на Яндексе
        var blocker = Load(@"/^https?:\/\/.*\.(jpg|jpeg|gif|png|svg|ico|js|txt|css)/$popup,from=a.com|b.com");
        Assert.False(blocker.IsBlocked(new Uri("https://yastatic.net/react/react.js"), "ya.ru", RequestKind.Script));
        Assert.True(blocker.SkippedCount > 0);
    }

    [Fact]
    public void SkipsPopupOnlyRules()
    {
        var blocker = Load("||tracker.test^$popup");
        Assert.False(blocker.IsBlocked(new Uri("https://tracker.test/pixel.png"), "site.ru", RequestKind.Image));
    }

    [Fact]
    public void ParsesHostsFormat()
    {
        var blocker = Load("0.0.0.0 tracker.test");
        Assert.True(blocker.IsBlocked(new Uri("https://tracker.test/a.gif"), "site.ru", RequestKind.Image));
    }

    [Fact]
    public void DomainOptionLimitsRule()
    {
        var blocker = Load("||ads.test^$domain=site.ru");
        Assert.True(blocker.IsBlocked(new Uri("https://ads.test/x.js"), "site.ru", RequestKind.Script));
        Assert.False(blocker.IsBlocked(new Uri("https://ads.test/x.js"), "other.ru", RequestKind.Script));
    }

    [Fact]
    public void ThirdPartyOnlyRespectsDocumentHost()
    {
        var blocker = Load("||track.test^$third-party");
        Assert.True(blocker.IsBlocked(new Uri("https://track.test/x.js"), "site.ru", RequestKind.Script));
        Assert.False(blocker.IsBlocked(new Uri("https://track.test/x.js"), "track.test", RequestKind.Script));
    }

    [Fact]
    public void HostOnlyModeSkipsGenericRules()
    {
        var blocker = Load("||ads.test^$script\n/ad-banner.");
        Assert.True(blocker.IsBlocked(new Uri("https://ads.test/x.js"), "site.ru", RequestKind.Script, hostRulesOnly: true));
        Assert.False(blocker.IsBlocked(new Uri("https://site.ru/ad-banner.js"), "site.ru", RequestKind.Script, hostRulesOnly: true));
    }

    [Fact]
    public void CosmeticRulesAreCollectedForDomain()
    {
        var blocker = Load("site.ru##.ad-banner\n##.generic-ad");
        var css = blocker.CosmeticCss("site.ru");
        Assert.Contains(".ad-banner", css);
        Assert.Contains(".generic-ad", css);
    }

    [Fact]
    public void CosmeticTildeExcludesHostAndSubdomains()
    {
        var blocker = Load("~site.ru##.ad-banner\n##.generic-ad");
        var onSite = blocker.CosmeticCss("site.ru");
        Assert.DoesNotContain(".ad-banner", onSite);
        Assert.Contains(".generic-ad", onSite);

        Assert.DoesNotContain(".ad-banner", blocker.CosmeticCss("sub.site.ru"));
        Assert.Contains(".ad-banner", blocker.CosmeticCss("other.ru"));
    }

    [Fact]
    public void TokenRuleMatchesTokenInHost()
    {
        var blocker = Load("adserver");
        Assert.True(blocker.IsBlocked(
            new Uri("https://adserver.example.com/x.js"), "site.ru", RequestKind.Script));
        Assert.False(blocker.IsBlocked(
            new Uri("https://other.example.com/x.js"), "site.ru", RequestKind.Script));
    }
}
