using SurabilityLauncher.Core;
using Xunit;

namespace SurabilityLauncher.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void DefaultManifestUrl_PointsAtRepoMain() =>
        Assert.Equal("https://raw.githubusercontent.com/mfsuada/surability-launcher/main/manifest/surability.json", AppInfo.DefaultManifestUrl);
}
