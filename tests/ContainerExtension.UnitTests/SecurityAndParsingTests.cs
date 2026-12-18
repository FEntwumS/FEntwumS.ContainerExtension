using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using ContainerExtension;
using ContainerExtension.Services.Docker;
using ContainerExtension.Validations;
using Docker.DotNet.Models;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Daemon-free coverage for the SSRF/identifier guards, release-tag parsing, disk-usage accounting,
/// settings resolution, and bind/image validation reached through InternalsVisibleTo and reflection.
/// </summary>
public sealed class SecurityAndParsingTests
{
    private const BindingFlags StaticNonPublic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly Type RegistryClientType =
        typeof(ContainerExtension.Registry.RegistryClient);

    private static MethodInfo RegistryMethod(string name)
    {
        var m = RegistryClientType.GetMethod(name, StaticNonPublic);
        Assert.NotNull(m);
        return m!;
    }

    // -- RegistryClient.IsLoopbackRegistry -------------------------------

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.0.1:5000", true)]   // Port is stripped before the check.
    // A bare "::1" is truncated at its leading colon by the host:port split (the literal "::1" arm is
    // therefore only reachable for inputs that never contain a colon), so it is not classified loopback.
    [InlineData("::1", false)]
    [InlineData("127.0.0.1.evil.com", false)] // Documented prefix-bypass guard.
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void IsLoopbackRegistry_ClassifiesHostsCorrectly(string host, bool expected)
    {
        var result = (bool)RegistryMethod("IsLoopbackRegistry").Invoke(null, new object[] { host })!;
        Assert.Equal(expected, result);
    }

    // -- RegistryClient.IsDisallowedAddress ------------------------------

    [Theory]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.15.0.1", false)]      // Just below the RFC1918 /12 block.
    [InlineData("172.32.0.1", false)]      // Just above the RFC1918 /12 block.
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.10.20", true)]    // Link-local.
    [InlineData("100.64.0.1", true)]       // CGNAT.
    [InlineData("100.127.255.255", true)]  // CGNAT upper bound.
    [InlineData("100.63.0.1", false)]      // Just below CGNAT.
    [InlineData("100.128.0.1", false)]     // Just above CGNAT.
    [InlineData("127.0.0.1", true)]        // Loopback.
    [InlineData("8.8.8.8", false)]         // Public.
    [InlineData("fe80::1", true)]          // IPv6 link-local.
    [InlineData("fc00::1", true)]          // IPv6 unique-local.
    [InlineData("2606:4700:4700::1111", false)] // Public IPv6.
    public void IsDisallowedAddress_FlagsInternalRanges(string address, bool expected)
    {
        var ip = IPAddress.Parse(address);
        var result = (bool)RegistryMethod("IsDisallowedAddress").Invoke(null, new object[] { ip })!;
        Assert.Equal(expected, result);
    }

    // -- RegistryClient.IsValidRegistryIdentifier ------------------------

    [Theory]
    [InlineData("", true)]                 // Empty is permitted per contract.
    [InlineData("ns/repo", true)]
    [InlineData("library", true)]
    [InlineData("My.Repo-1_0", true)]
    [InlineData("a/b/c", true)]
    [InlineData("ns//repo", false)]        // Empty segment.
    [InlineData("./repo", false)]          // "." segment.
    [InlineData("../repo", false)]         // ".." segment.
    [InlineData("ns/repo:tag", false)]     // ':' is outside the allowed set.
    [InlineData("ns repo", false)]         // Whitespace is outside the allowed set.
    [InlineData("ns@repo", false)]
    public void IsValidRegistryIdentifier_EnforcesSegmentAndCharsetRules(string input, bool expected)
    {
        var result = (bool)RegistryMethod("IsValidRegistryIdentifier").Invoke(null, new object[] { input })!;
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsValidRegistryIdentifier_RejectsOver255Characters()
    {
        var tooLong = new string('a', 256);
        var result = (bool)RegistryMethod("IsValidRegistryIdentifier").Invoke(null, new object[] { tooLong })!;
        Assert.False(result);
    }

    // -- GitHubReleaseClient.IsValidReleaseTag ---------------------------

    [Theory]
    [InlineData("2025-06-27", true)]
    [InlineData("2024-13-45", false)]      // Structurally valid but impossible date.
    [InlineData("2025-02-30", false)]      // Impossible day.
    [InlineData("2025-6-27", false)]       // Wrong length.
    [InlineData("2025-06-27-", false)]     // Wrong length.
    [InlineData("2025/06/27", false)]      // Missing dashes at the separator positions.
    [InlineData("20a5-06-27", false)]      // Non-digit in a digit position.
    [InlineData("latest", false)]
    public void IsValidReleaseTag_ValidatesDateShape(string tag, bool expected)
    {
        var type = typeof(ContainerExtensionModule).Assembly.GetType("ContainerExtension.Services.GitHubReleaseClient");
        Assert.NotNull(type);
        var method = type!.GetMethod("IsValidReleaseTag", StaticNonPublic);
        Assert.NotNull(method);
        var result = (bool)method!.Invoke(null, new object[] { tag })!;
        Assert.Equal(expected, result);
    }

    // -- DockerImageManager.ComputeDiskUsage -----------------------------

    private static ImagesListResponse Image(string id, long size, params string[] repoTags) =>
        new() { ID = id, Size = size, RepoTags = new List<string>(repoTags) };

    [Fact]
    public void ComputeDiskUsage_NullOrEmpty_ReturnsZeros()
    {
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal((0, 0L, 0L), DockerImageManager.ComputeDiskUsage(null, ct));
        Assert.Equal((0, 0L, 0L), DockerImageManager.ComputeDiskUsage(Array.Empty<ImagesListResponse>(), ct));
    }

    [Fact]
    public void ComputeDiskUsage_SingleTagged_NotReclaimable()
    {
        var result = DockerImageManager.ComputeDiskUsage(
            new[] { Image("sha256:a", 1000, "repo:tag") }, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1000L, 0L), result);
    }

    [Fact]
    public void ComputeDiskUsage_SingleUntagged_IsReclaimable()
    {
        var result = DockerImageManager.ComputeDiskUsage(
            new[] { Image("sha256:a", 1000) }, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1000L, 1000L), result);
    }

    [Fact]
    public void ComputeDiskUsage_DedupesById_SumsAndCountsReclaimable()
    {
        var images = new[]
        {
            Image("sha256:a", 1000, "repo:tag"),
            Image("sha256:a", 1000, "repo:tag"),   // Duplicate ID, counted once.
            Image("sha256:b", 500, "<none>:<none>"), // Dangling, reclaimable.
            Image("sha256:c", 250),                  // No RepoTags, reclaimable.
        };

        var (count, total, reclaimable) = DockerImageManager.ComputeDiskUsage(images, TestContext.Current.CancellationToken);

        Assert.Equal(3, count);
        Assert.Equal(1750L, total);
        Assert.Equal(750L, reclaimable);
    }

    // -- SettingsExtensions.SafeGetSetting -------------------------------

    [Fact]
    public void SafeGetSetting_NullService_ReturnsFallback()
    {
        ISettingsService? svc = null;
        Assert.Equal("fb", svc.SafeGetSetting("key", "fb"));
    }

    [Fact]
    public void SafeGetSetting_MissingKey_ReturnsFallback()
    {
        var svc = new MockSettingsService();
        Assert.Equal("fb", svc.SafeGetSetting("ContainerExtension_NoSuchKey", "fb"));
    }

    [Fact]
    public void SafeGetSetting_ThrowingService_ReturnsFallbackWithoutEscaping()
    {
        var svc = new ThrowingSettingsService();
        var ex = Record.Exception(() => svc.SafeGetSetting("any", "fb"));
        Assert.Null(ex);
        Assert.Equal("fb", svc.SafeGetSetting("any", "fb"));
    }

    // -- ResourceThresholdValidation advisory branch ---------------------

    [Fact]
    public void ResourceThreshold_BetweenThresholdAndTotal_PassesWithAdvisory()
    {
        // "GPU" yields the Custom resource kind, sidestepping the memory/CPU floors so the advisory
        // branch (value above threshold, at or below total) is exercised in isolation.
        var validator = new ResourceThresholdValidation(threshold: 100.0, total: 200.0, "GPU");

        var advisoryAccepted = validator.Validate(150.0, out var advisoryWarning);
        Assert.True(advisoryAccepted);
        Assert.NotNull(advisoryWarning);

        var rejected = validator.Validate(250.0, out var rejectWarning);
        Assert.False(rejected);
        Assert.NotNull(rejectWarning);

        // The advisory and the over-capacity rejection must surface distinct messages.
        Assert.NotEqual(advisoryWarning, rejectWarning);
    }

    // -- DockerContainerManager.ValidateContainerName --------------------

    private static Exception? InvokeValidateContainerName(string? name)
    {
        var method = typeof(DockerContainerManager).GetMethod("ValidateContainerName", StaticNonPublic);
        Assert.NotNull(method);
        try
        {
            method!.Invoke(null, new object?[] { name });
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException;
        }
    }

    [Theory]
    [InlineData("safe-container_name.1")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateContainerName_AcceptsSafeOrBlankNames(string? name)
    {
        Assert.Null(InvokeValidateContainerName(name));
    }

    [Theory]
    [InlineData("name;rm")]
    [InlineData("name&whoami")]
    [InlineData("name|cat")]
    [InlineData("name$VAR")]
    [InlineData("name`id`")]
    [InlineData("nameé")]   // Non-ASCII.
    [InlineData("name\nrest")]   // Control character.
    public void ValidateContainerName_RejectsShellAndNonAsciiChars(string name)
    {
        var ex = InvokeValidateContainerName(name);
        Assert.IsType<ArgumentException>(ex);
    }

    // -- DockerExecutionStrategy.ResolveImage ----------------------------

    private const string EnvImageKey = "ONEWARE_DOCKER_IMAGE";

    private static string InvokeResolveImage(DockerExecutionStrategy strategy, string toolName)
        => strategy.ResolveImage(new ToolCommand { ToolName = toolName, CommandArguments = [] }).Image;

    [Fact]
    public void ResolveImage_EnvironmentVariable_TakesPrecedenceAndTrimsCarriageReturn()
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            using var provider = new TestServiceProvider();
            var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
            settings.SetSettingValue("ContainerImage_ghdl", "from/setting:tag");
            settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "from/default:tag");
            using var strategy = new DockerExecutionStrategy(provider);

            Environment.SetEnvironmentVariable(EnvImageKey, "env/image:tag\r");
            Assert.Equal("env/image:tag", InvokeResolveImage(strategy, "ghdl"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    [Fact]
    public void ResolveImage_PerToolSetting_OverridesDefaultSetting()
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvImageKey, null);
            using var provider = new TestServiceProvider();
            var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
            settings.SetSettingValue("ContainerImage_ghdl", "pertool/image:tag");
            settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "from/default:tag");
            using var strategy = new DockerExecutionStrategy(provider);

            Assert.Equal("pertool/image:tag", InvokeResolveImage(strategy, "ghdl"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    [Fact]
    public void ResolveImage_DefaultSetting_UsedWhenNoEnvOrPerTool()
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvImageKey, null);
            using var provider = new TestServiceProvider();
            var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
            settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "from/default:tag");
            using var strategy = new DockerExecutionStrategy(provider);

            Assert.Equal("from/default:tag", InvokeResolveImage(strategy, "ghdl"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    // A tool OneWare knows gets the same fallback as one it does not.
    [Theory]
    [InlineData("unknown-tool")]
    [InlineData("nvc")]
    public void ResolveImage_FallbackImage_UsedWhenNothingResolves(string toolName)
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvImageKey, null);
            using var provider = new TestServiceProvider();
            var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
            settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "");
            using var strategy = new DockerExecutionStrategy(provider);

            Assert.Equal(ContainerExtensionModule.FallbackImage, InvokeResolveImage(strategy, toolName));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    // -- docker.image of a call and of a tool's plugin -------------------

    private const string CallImage = "call/image:tag";
    private const string PluginImage = "plugin/image:tag";

    private static ToolCommand CommandFor(string toolName, string? callImage = null) => new()
    {
        ToolName = toolName,
        CommandArguments = [],
        StrategyConfigurationOverrides = callImage == null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal) { [ContainerExtensionModule.StrategyConfigurationImageKey] = callImage }
    };

    // The plugin of "ghdl" declares pluginImage, when given; no other tool has a declared image.
    private static TestServiceProvider ProviderWith(string? perToolImage = null, string? pluginImage = null)
    {
        var provider = new TestServiceProvider
        {
            ToolService = pluginImage == null
                ? null
                : new StrategyConfigurationToolService().WithConfiguration("ghdl", ContainerExtensionModule.StrategyConfigurationImageKey, pluginImage)
        };
        var settings = (MockSettingsService)provider.GetService(typeof(ISettingsService))!;
        if (perToolImage != null)
        {
            settings.SetSettingValue("ContainerImage_ghdl", perToolImage);
        }
        settings.SetSettingValue(ContainerExtensionModule.DefaultImageSetting, "from/default:tag");
        return provider;
    }

    // Without ONEWARE_DOCKER_IMAGE, so a value set on the machine running the tests cannot decide.
    private static (string Image, string Source) ResolveWithoutEnvironmentImage(TestServiceProvider provider, ToolCommand command)
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvImageKey, null);
            using var strategy = new DockerExecutionStrategy(provider);
            return strategy.ResolveImage(command);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    [Fact]
    public void ResolveImage_CallImage_OverridesPerToolAndPluginImage()
    {
        using var provider = ProviderWith(perToolImage: "pertool/image:tag", pluginImage: PluginImage);

        var (image, source) = ResolveWithoutEnvironmentImage(provider, CommandFor("ghdl", CallImage));

        Assert.Equal(CallImage, image);
        Assert.Equal("docker.image of this call", source);
    }

    [Fact]
    public void ResolveImage_EnvironmentVariable_OverridesCallImage()
    {
        var original = Environment.GetEnvironmentVariable(EnvImageKey);
        try
        {
            Environment.SetEnvironmentVariable(EnvImageKey, "env/image:tag");
            using var provider = ProviderWith();
            using var strategy = new DockerExecutionStrategy(provider);

            Assert.Equal(("env/image:tag", "ONEWARE_DOCKER_IMAGE"), strategy.ResolveImage(CommandFor("ghdl", CallImage)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvImageKey, original);
        }
    }

    [Fact]
    public void ResolveImage_PerToolSetting_OverridesPluginImage()
    {
        using var provider = ProviderWith(perToolImage: "pertool/image:tag", pluginImage: PluginImage);

        var (image, source) = ResolveWithoutEnvironmentImage(provider, CommandFor("ghdl"));

        Assert.Equal("pertool/image:tag", image);
        Assert.Equal("ContainerImage_ghdl", source);
    }

    [Fact]
    public void ResolveImage_PluginImage_OverridesDefaultSettingAndIsTrimmed()
    {
        using var provider = ProviderWith(pluginImage: " " + PluginImage + "\r");

        var (image, source) = ResolveWithoutEnvironmentImage(provider, CommandFor("ghdl"));

        Assert.Equal(PluginImage, image);
        Assert.Equal("docker.image of tool 'ghdl'", source);
    }

    [Fact]
    public void ResolveImage_ToolWithoutPluginImage_UsesDefaultSetting()
    {
        using var provider = ProviderWith(pluginImage: PluginImage);

        var (image, source) = ResolveWithoutEnvironmentImage(provider, CommandFor("yosys"));

        Assert.Equal("from/default:tag", image);
        Assert.Equal(ContainerExtensionModule.DefaultImageSettingTitle, source);
    }

    [Theory]
    [InlineData("image; rm -rf /")]
    [InlineData("image:tag\nnext")]
    [InlineData("-entrypoint=sh")]
    public void ResolveImage_InvalidCallImage_FailsNamingTheCallButNotTheValue(string callImage)
    {
        using var provider = ProviderWith(pluginImage: PluginImage);

        var ex = Assert.Throws<DockerExecutionException>(() => { _ = ResolveWithoutEnvironmentImage(provider, CommandFor("ghdl", callImage)); });

        Assert.Contains("docker.image of this call", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(callImage, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveImage_InvalidPluginImage_FailsNamingTheTool()
    {
        using var provider = ProviderWith(pluginImage: "plugin image");

        var ex = Assert.Throws<DockerExecutionException>(() => { _ = ResolveWithoutEnvironmentImage(provider, CommandFor("ghdl")); });

        Assert.Contains("docker.image of tool 'ghdl'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PerToolImageFallback_NamesThePluginImage()
    {
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal) { [ContainerExtensionModule.StrategyConfigurationImageKey] = PluginImage };

        Assert.Equal(PluginImage, ContainerExtensionModule.PerToolImageFallback(configuration));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void PerToolImageFallback_NamesTheDefaultSettingWithoutAPluginImage(string? pluginImage)
    {
        var configuration = new Dictionary<string, string>(StringComparer.Ordinal);
        if (pluginImage != null)
        {
            configuration[ContainerExtensionModule.StrategyConfigurationImageKey] = pluginImage;
        }

        Assert.Equal(ContainerExtensionModule.DefaultImageSettingTitle, ContainerExtensionModule.PerToolImageFallback(configuration));
    }

}

// ISettingsService stub whose value lookups throw, exercising the SafeGetSetting failure path.
// All non-essential members delegate to a real MockSettingsService to keep the surface minimal.
#pragma warning disable CA1812
internal sealed class ThrowingSettingsService : ISettingsService
{
    private readonly MockSettingsService _inner = new();

    public event EventHandler<SaveEventArgs>? Saved
    {
        add { _inner.Saved += value; }
        remove { _inner.Saved -= value; }
    }

    public bool HasSetting(string key) => true;
    public T GetSettingValue<T>(string key) => throw new InvalidOperationException("setting resolution failed");
    public void SetSettingValue(string key, object value) => _inner.SetSettingValue(key, value);

    public void RegisterSettingCategory(string category, int order, string? icon) { }
    public void RegisterSettingSubCategory(string category, string subCategory, int order, string? icon) { }
    public void RegisterSettingSubCategory(string category, string subCategory) { }
    public void Register<T>(string key, T setting) { }
    public IObservable<T> Bind<T>(string key, IObservable<T> observable) => observable;
    public void RegisterTitled<T>(string category, string subCategory, string key, string title, string description, T defaultValue) { }
    public void RegisterTitledFolderPath(string category, string subCategory, string key, string title, string description, string defaultPath, string? icon, string? placeholder, Func<string, bool>? validator) { }
    public void RegisterTitledFilePath(string category, string subCategory, string key, string title, string description, string defaultPath, string? icon, string? placeholder, Func<string, bool>? validator, params Avalonia.Platform.Storage.FilePickerFileType[] fileTypes) { }
    public void RegisterTitledSlider(string category, string subCategory, string key, string title, string description, double defaultValue, double min, double max, double tick) { }
    public void RegisterTitledCombo<T>(string category, string subCategory, string key, string title, string description, T defaultValue, params T[] options) { }
    public void RegisterTitledComboSearch<T>(string category, string subCategory, string key, string title, string description, T defaultValue, params T[] options) { }
    public void RegisterTitledListBox(string category, string subCategory, string key, string title, string description, params string[] options) { }
    public void RegisterSetting(string category, string subCategory, string key, OneWare.Essentials.Models.TitledSetting setting) { }
    public void RegisterSetting(string category, string subCategory, string key, object settingModule) { }
    public void UpdateSetting(string key, OneWare.Essentials.Models.TitledSetting setting) { }
    public void RegisterCustom(string category, string subCategory, string key, OneWare.Essentials.Models.CustomSetting setting) { }
    public OneWare.Essentials.Models.Setting GetSetting(string key) => null!;
    public T[] GetComboOptions<T>(string key) => Array.Empty<T>();
    public IObservable<T> GetSettingObservable<T>(string key) => System.Reactive.Linq.Observable.Empty<T>();
    public void Load(string path) { }
    public void Save(string path, bool overrideExisting) { }
    // ISettingsService has this member from OneWare.Essentials 1.0.47 on; the double carries it already, so it
    // builds against the 1.0.45 floor and against a raised one.
    public void SaveValues(string path, IReadOnlyDictionary<string, object?> values, bool autoSave = true) { }
    public void WhenLoaded(Action action) { }
    public void Reset(string key) { }
    public void ResetAll() { }
}
#pragma warning restore CA1812
