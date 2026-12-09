using Tracker.Services;

namespace Tracker.Tests;

public sealed class UpdateTests
{
    [Theory]
    [InlineData("1.0.0+0f1e2d3c", "0f1e2d3c")]
    [InlineData("1.0.0+0f1e2d3c ", "0f1e2d3c")]
    [InlineData("1.0.0", null)]
    [InlineData("1.0.0+", null)]
    [InlineData("1.0.0+unknown", null)]
    [InlineData(null, null)]
    public void Reads_commit_from_informational_version(string? version, string? expected) =>
        Assert.Equal(expected, UpdateService.CommitFromInformationalVersion(version));

    [Theory]
    [InlineData("aaa111", "bbb222", true)]   // new deploy
    [InlineData("aaa111", "aaa111", false)]  // same deploy
    [InlineData("aaa111", "AAA111", false)]  // case doesn't matter
    [InlineData("aaa111", "unknown", false)] // build couldn't read git
    [InlineData("aaa111", null, false)]      // no version.json (local dev)
    [InlineData(null, "bbb222", false)]      // running build has no commit
    public void Detects_a_new_deployment(string? running, string? deployed, bool expected) =>
        Assert.Equal(expected, UpdateService.IsNewDeployment(running, deployed));
}
