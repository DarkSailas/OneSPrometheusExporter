using FluentAssertions;
using OneSPrometheusExporter.Core;
using Xunit;

namespace OneSPrometheusExporter.Tests;

public sealed class OneSOptionsTests
{
    [Fact]
    public void OneSOptions_DefaultValues_AreSensible()
    {
        var options = new OneSOptions();

        options.RacPath.Should().Be("auto");
        options.RasHost.Should().Be("localhost");
        options.RasPort.Should().Be(1545);
        options.Prefix.Should().Be("ones_");
        options.CompatibilityMode.Should().BeTrue();
        options.TimeoutSeconds.Should().Be(15);
        options.CacheTtlSeconds.Should().Be(10);
    }
}
