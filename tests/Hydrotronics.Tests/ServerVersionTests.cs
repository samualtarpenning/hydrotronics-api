using System.Reflection;
using Hydrotronics.Application.Status;

namespace Hydrotronics.Tests;

public class ServerVersionTests
{
    [Theory]
    [InlineData("4.1.2+commitsha", "v4.1.2")]
    [InlineData("4.1.2+abc123def", "v4.1.2")]
    [InlineData("v4.1.2+commitsha", "v4.1.2")]
    [InlineData("V4.1.2", "v4.1.2")]
    [InlineData("4.1.2", "v4.1.2")]
    [InlineData("v4.1.2", "v4.1.2")]
    [InlineData("1.0.0", "v1.0.0")]
    [InlineData("  4.1.2+sha  ", "v4.1.2")]
    [InlineData("1.2.3-rc.1+sha", "v1.2.3-rc.1")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("+commitsha", "")]
    [InlineData(null, "")]
    [InlineData("not-a-version", "not-a-version")]
    [InlineData("not-a-version+sha", "not-a-version")]
    public void NormalizeStripsBuildMetadataAndPrefixesSemver(string? raw, string expected)
        => Assert.Equal(expected, ServerVersion.Normalize(raw));

    [Fact]
    public void CurrentMatchesTheAssemblyInformationalVersionWithoutBuildMetadata()
    {
        var raw = typeof(ServerVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.Equal(ServerVersion.Normalize(raw), ServerVersion.Current);
        Assert.DoesNotContain("+", ServerVersion.Current);
        Assert.Matches(@"^v\d+\.\d+\.\d+", ServerVersion.Current);
    }
}
