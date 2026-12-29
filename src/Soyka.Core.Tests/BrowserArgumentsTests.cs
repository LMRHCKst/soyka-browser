using Soyka.Core.Security;
using Xunit;

namespace Soyka.Core.Tests;

public class BrowserArgumentsTests
{
    [Fact]
    public void Build_WithoutBlocking_KeepsOnlyForceDarkFlag()
    {
        var args = BrowserArguments.Build(false);

        Assert.Equal("--disable-features=WebContentsForceDark", args);
        Assert.DoesNotContain("--test-third-party-cookie-phaseout", args);
        Assert.Equal(BrowserArguments.DisableForceDark, args);
    }

    [Fact]
    public void Build_WithBlocking_AddsThirdPartyCookieFlag()
    {
        var args = BrowserArguments.Build(true);

        Assert.Contains("--disable-features=WebContentsForceDark", args);
        Assert.Contains("--test-third-party-cookie-phaseout", args);
        Assert.Equal(BrowserArguments.DisableForceDark + " " + BrowserArguments.BlockThirdPartyCookies, args);
    }

    [Fact]
    public void Build_WithBlocking_DoesNotDuplicateOrGlueArguments()
    {
        var tokens = BrowserArguments.Build(true)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, tokens.Length);
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Single(tokens, t => t.StartsWith("--disable-features=", StringComparison.Ordinal));
        Assert.Single(tokens, t => t == BrowserArguments.BlockThirdPartyCookies);
        Assert.Equal(1, CountOccurrences(BrowserArguments.Build(true), BrowserArguments.BlockThirdPartyCookies));
        Assert.Equal(1, CountOccurrences(BrowserArguments.Build(true), BrowserArguments.DisableForceDark));
    }

    [Fact]
    public void Build_ProducesCleanString_ForBothModes()
    {
        foreach (var block in new[] { false, true })
        {
            var args = BrowserArguments.Build(block);

            Assert.False(string.IsNullOrWhiteSpace(args));
            Assert.Equal(args.Trim(), args);
            Assert.DoesNotContain("  ", args);
            Assert.All(args.Split(' '), token => Assert.StartsWith("--", token));
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
