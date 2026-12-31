using System.Diagnostics;
using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The user a container runs as. A rootful runtime gets the host uid:gid, so output files belong to the host user. A
/// rootless runtime gets root ("0:0"), which its user namespace maps to the invoking host user; the image's own user
/// would map to a subordinate host id that cannot write to the mounted project. Windows keeps the image's default user.
/// The runs go to a stand-in daemon and use the shared telemetry log, so they run in the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class ContainerUserTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_ContainerUser", Guid.NewGuid().ToString("N"));

    public ContainerUserTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
    }

    public void Dispose()
    {
        try
        {
            ContainerTelemetry.Shutdown();
            if (Directory.Exists(_telemetryDir))
            {
                Directory.Delete(_telemetryDir, true);
            }
        }
        catch { /* best effort */ }
    }

    private static string? UserFor(string? uid, string? gid, bool isRootless)
    {
        var command = new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = "/workspace/dir",
            CommandArguments = new List<ICommandArgument> { new TestCommandArgument("-q") }
        };

        return DockerCommandBuilder.BuildContainerParameters(
            "img", command, null!, uid, gid, (_, _) => { }, isRootless: isRootless).User;
    }

    [Theory]
    [InlineData("501", "20")]
    [InlineData("1000", "1000")]
    [InlineData(null, null)]
    public void RootlessRuntime_RunsAsRoot_WhateverTheHostIds(string? uid, string? gid)
    {
        var user = UserFor(uid, gid, isRootless: true);

        if (OperatingSystem.IsWindows())
        {
            Assert.Null(user);
        }
        else
        {
            Assert.Equal("0:0", user);
        }
    }

    [Theory]
    [InlineData("501", "20")]
    [InlineData("1000", "1000")]
    public void RootfulRuntime_RunsAsTheHostIds(string uid, string gid)
    {
        var user = UserFor(uid, gid, isRootless: false);

        if (OperatingSystem.IsWindows())
        {
            Assert.Null(user);
        }
        else
        {
            Assert.Equal($"{uid}:{gid}", user);
        }
    }

    [Fact]
    public void RootfulRuntime_WithoutHostIds_KeepsTheImageUser()
    {
        Assert.Null(UserFor(null, null, isRootless: false));
    }

    // Only the engine knows whether it is rootless and how many processors it has, and nothing has asked it before the
    // first run of a session.
    [Theory]
    [InlineData("name=rootless", true)]
    [InlineData("name=cgroupns", false)]
    public async Task FirstRun_IsBuiltForTheEngine(string securityOption, bool runsAsRoot)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.SystemInfo = $"{{\"NCPU\":2,\"SecurityOptions\":[\"name=seccomp,profile=default\",\"{securityOption}\"]}}";
        daemon.OnImageInspect = () => { };
        var request = "";
        daemon.OnContainerCreate = body => request = body;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.CpuLimitSetting, 8.0);
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        var command = new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [new TestCommandArgument("-V")]
        };

        await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);

        var root = $"\"User\":\"{DockerCommandBuilder.RootlessContainerUser}\"";
        Assert.Equal(runsAsRoot && !OperatingSystem.IsWindows(), request.Contains(root, StringComparison.Ordinal));
        Assert.Contains("\"NanoCpus\":2000000000", request, StringComparison.Ordinal);
    }

    [Fact]
    public void IsRootless_ReadsTheRootlessSecurityOption()
    {
        var info = new SystemInfoResponse
        {
            SecurityOptions = new List<string> { "name=seccomp,profile=builtin", "name=rootless", "name=cgroupns" },
        };

        Assert.True(DockerConnectionProvider.IsRootless(info));
    }

    [Fact]
    public void IsRootless_IsFalseForARootfulRuntime()
    {
        var info = new SystemInfoResponse
        {
            SecurityOptions = new List<string> { "name=seccomp,profile=builtin", "name=cgroupns" },
        };

        Assert.False(DockerConnectionProvider.IsRootless(info));
    }

    // Some engines stall /info while everything a run needs works. The first run waits for it until its time is up; the
    // next one asks again but goes on without the answer. An engine that was slow only once is known to the run after it.
    [Fact]
    public async Task RunsAfterAStalledInfo_AskAgainWithoutWaiting()
    {
        using var testEnded = new ManualResetEventSlim();
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.RunsContainers = true;
        daemon.OnImageInspect = () => { };
        daemon.OnSystemInfo = () => testEnded.Wait(TimeSpan.FromSeconds(60));
        daemon.SystemInfo = "{\"NCPU\":2,\"SecurityOptions\":[\"name=rootless\"]}";
        var created = "";
        daemon.OnContainerCreate = body => created = body;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        async Task<bool> RunAsync() => (await strategy.ExecuteAsync(new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [new TestCommandArgument("-V")]
        }, TestContext.Current.CancellationToken)).success;

        Assert.True(await RunAsync());
        var second = Stopwatch.StartNew();
        Assert.True(await RunAsync());
        Assert.InRange(second.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4));
        Assert.Equal(2, daemon.Paths.Count(path => path.EndsWith("/info", StringComparison.Ordinal)));

        // The engine answers the question of the second run now, after that run has ended, and a run soon has the answer.
        testEnded.Set();
        const string rootless = "\"User\":\"0:0\"";
        for (var i = 0; i < 20 && !created.Contains(rootless, StringComparison.Ordinal); i++)
        {
            Assert.True(await RunAsync());
        }
        Assert.Equal(!OperatingSystem.IsWindows(), created.Contains(rootless, StringComparison.Ordinal));
    }

    [Fact]
    public void IsRootless_IsFalseWithoutSystemInfo()
    {
        Assert.False(DockerConnectionProvider.IsRootless(null));
        Assert.False(DockerConnectionProvider.IsRootless(new SystemInfoResponse()));
    }
}
