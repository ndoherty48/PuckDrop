using PuckDrop.Web.Display;
using Xunit;

namespace PuckDrop.Web.Tests;

public class AppVersionTests
{
    private const string Sha = "58e49cd0123456789abcdef0123456789abcdef0";

    [Theory]
    [InlineData("1.0.0+" + Sha, Sha)]
    [InlineData("1.0.0-beta.1+" + Sha, Sha)]
    [InlineData("1.0.0", null)]
    [InlineData("1.0.0+", null)]
    [InlineData("1.0.0+abc", null)]
    [InlineData("1.0.0+local-build", null)]
    [InlineData(null, null)]
    public void ParseCommitSha_ReadsTheShaAfterThePlus(string? informationalVersion, string? expected) =>
        Assert.Equal(expected, AppVersion.ParseCommitSha(informationalVersion));

    [Fact]
    public void ShortShaAndUrl_UseSevenCharacters_AndTheFullSha()
    {
        Assert.Equal("58e49cd", AppVersion.ShortSha(Sha));
        Assert.Equal($"https://github.com/ndoherty48/PuckDrop/commit/{Sha}", AppVersion.CommitUrl(Sha));
    }
}
