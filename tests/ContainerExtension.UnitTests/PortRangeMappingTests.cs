using System;
using System.Collections.Generic;
using ContainerExtension;
using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A port range given with <c>-p</c> in the Extra Container Labels publishes what it names: every port of the range,
/// at most 1024, and nothing when the host and container ranges differ in length.
/// </summary>
public sealed class PortRangeMappingTests
{
    private static CreateContainerParameters Build(string extraLabels, List<string> log)
    {
        var settings = new MockSettingsService();
        settings.SetSettingValue(ContainerExtensionModule.ExtraFlagsSetting, extraLabels);
        var command = new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = "/workspace/dir",
            CommandArguments = new List<ICommandArgument>()
        };
        return DockerCommandBuilder.BuildContainerParameters("img", command, settings, null, null, (_, line) => log.Add(line));
    }

    [Fact]
    public void RangeWithinTheLimit_PublishesEveryPort()
    {
        var parameters = Build("-p 8000-8009:9000-9009", []);

        Assert.Equal(10, parameters.HostConfig.PortBindings.Count);
        Assert.Equal("8009", parameters.HostConfig.PortBindings["9009/tcp"][0].HostPort);
    }

    [Fact]
    public void RangeOverTheLimit_PublishesExactly1024Ports()
    {
        var log = new List<string>();

        var parameters = Build("-p 8000-9100:8000-9100", log);

        Assert.Equal(1024, parameters.HostConfig.PortBindings.Count);
        Assert.Equal(1024, parameters.ExposedPorts.Count);
        Assert.True(parameters.HostConfig.PortBindings.ContainsKey("9023/tcp"));
        Assert.False(parameters.HostConfig.PortBindings.ContainsKey("9024/tcp"));
        Assert.Contains(log, line => line.Contains("exceeds 1024 ports", StringComparison.Ordinal));
    }

    [Fact]
    public void RangesOfUnequalLength_AreRejectedWithAWarning()
    {
        var log = new List<string>();

        var parameters = Build("-p 8000-8010:9000-9005", log);

        Assert.Empty(parameters.HostConfig.PortBindings);
        Assert.Contains(log, line => line.Contains("'8000-8010:9000-9005'", StringComparison.Ordinal)
            && line.Contains("differ in length", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("80a-90:80-90")]
    [InlineData("8o00-8010:8000-8010")]
    [InlineData("80-90:80-9x")]
    public void RangeWithANonNumericPart_IsRejectedWithAWarning(string mapping)
    {
        var log = new List<string>();

        var parameters = Build($"-p {mapping}", log);

        Assert.Empty(parameters.HostConfig.PortBindings);
        Assert.Empty(parameters.ExposedPorts);
        Assert.Single(log, line => line.Contains("port-range", StringComparison.Ordinal)
            && line.Contains($"'{mapping}'", StringComparison.Ordinal));
    }

    // A range quoted with spaces around its numbers was accepted before the numbers were parsed strictly; a saved
    // setting of that form keeps publishing the same ports.
    [Theory]
    [InlineData("\"8000 - 8002:8000 - 8002\"")]
    [InlineData("\" 8000-8002 : 8000-8002 \"")]
    [InlineData("\"8000\t-\t8002:8000-8002\"")]
    public void RangeWithSpacesAroundItsNumbers_PublishesTheSamePorts(string mapping)
    {
        var log = new List<string>();

        var spaced = Build($"-p {mapping}", log);
        var plain = Build("-p 8000-8002:8000-8002", []);

        Assert.DoesNotContain(log, line => line.Contains("Warning", StringComparison.Ordinal));
        Assert.Equal(plain.HostConfig.PortBindings.Keys.Order(StringComparer.Ordinal), spaced.HostConfig.PortBindings.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(3, spaced.HostConfig.PortBindings.Count);
        Assert.Equal("8002", spaced.HostConfig.PortBindings["8002/tcp"][0].HostPort);
    }

    // The single-port form accepts digits only; a range takes the same numbers, so a sign is refused in it too.
    [Theory]
    [InlineData("\"+80-+90:80-90\"")]
    [InlineData("\"80-90:+80-90\"")]
    public void RangeWithASign_IsRejectedWithAWarning(string mapping)
    {
        var log = new List<string>();

        var parameters = Build($"-p {mapping}", log);

        Assert.Empty(parameters.HostConfig.PortBindings);
        Assert.Contains(log, line => line.Contains("port-range", StringComparison.Ordinal));
    }
}
