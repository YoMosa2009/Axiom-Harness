using Axiom.Core.Platform.Sandbox;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The text of the Mac's sandbox rules. The last rule that fits decides, so their order is what counts.</summary>
public sealed class MacProfileTests
{
    private static readonly SandboxPolicy Policy = new(["/Users/a/proj", "/private/tmp/axc-1", "/Users/a/Library/Caches/x"], ["/Users/a/.gitconfig"], "/Users/a", "/Users/a/Library/Application Support/Axiom")
    {
        Closed = ["/Users/a/.ssh", "/Users/a/.config/gh"],
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatStaysShutIsShutAfterWhatAYesOpens(bool everything)
    {
        string text = MacSandbox.Profile(everything ? Policy with { Open = true } : Policy with { Extra = ["/Users/a"] }, "/private/tmp/axc-1-never");
        int opened = text.IndexOf(everything ? "(allow file-read* file-write* (subpath \"/\"))" : "(allow file-read* file-write* (subpath \"/Users/a\"))", StringComparison.Ordinal);
        int shut = text.IndexOf("(deny file-read* file-write* (subpath \"/Users/a/Library/Application Support/Axiom\") (subpath \"/Users/a/.ssh\") (subpath \"/Users/a/.config/gh\"))", StringComparison.Ordinal);
        Assert.InRange(opened, 1, shut);
        Assert.True(text.IndexOf("(deny file-write* (literal \"/private/tmp/axc-1-never\"))", StringComparison.Ordinal) > opened);
        string kept = text.Split('\n').First(line => line.StartsWith("(deny file-write-unlink", StringComparison.Ordinal));
        Assert.Contains("(literal \"/Users/a/Library/Application Support\")", kept);
        Assert.Contains("(literal \"/Users/a/.config\")", kept);
        Assert.DoesNotContain("(remote unix-socket (subpath \"/\"))", text);
        Assert.DoesNotContain("(remote unix-socket (subpath \"/Users/a\"))", text);
    }

    [Fact]
    public void WithoutAYesNothingMoreIsOpen()
    {
        string text = MacSandbox.Profile(Policy);
        Assert.DoesNotContain("(allow file-read* file-write* (subpath \"/\"))", text);
        Assert.DoesNotContain("(allow file-read* file-write* (subpath \"/Users/a\"))", text);
    }
}
