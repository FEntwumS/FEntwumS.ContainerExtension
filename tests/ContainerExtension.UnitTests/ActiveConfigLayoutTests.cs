using System;
using System.Globalization;
using System.Linq;
using ContainerExtension;
using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

// Joins the telemetry collection: RendersEverySummaryKey constructs a DockerExecutionStrategy whose
// background initialization touches the process-global telemetry sink, so it must not run in parallel
// with the telemetry tests that reset that static state.
[Collection("TelemetryTests")]
public sealed class ActiveConfigLayoutTests
{
    // Every setting GetActiveSettingsSummary surfaces must be rendered by the Active Configuration panel;
    // a summary key missing from ActiveConfigLayout.Groups is silently hidden from the user (as the
    // privileged-mode toggle was before this became an invariant).
    [Fact]
    public void ActiveConfigPanel_RendersEverySummaryKey()
    {
        using var provider = new E2ETestServiceProvider();
        using var strategy = new DockerExecutionStrategy(provider);

        var summaryKeys = strategy.GetActiveSettingsSummary().Keys;
        var displayedKeys = ActiveConfigLayout.Groups.SelectMany(g => g.Keys).ToHashSet(StringComparer.Ordinal);

        Assert.All(summaryKeys, key =>
            Assert.True(displayedKeys.Contains(key),
                $"Setting '{key}' is emitted by GetActiveSettingsSummary but absent from ActiveConfigLayout.Groups, so it is never shown in the dashboard."));
    }

    // No container starts privileged, so the panel has no privileged mode to show.
    [Fact]
    public void ActiveConfigPanel_ShowsNoPrivilegedMode()
    {
        var displayedKeys = ActiveConfigLayout.Groups.SelectMany(g => g.Keys);

        Assert.DoesNotContain(displayedKeys, key => key.Contains("Privileged", StringComparison.OrdinalIgnoreCase));
    }

    // The CPU limit moves in steps of 0.5, so the panel shows it as set: whole cores lost the half and rounded a tie
    // to even, which turned 0.5 into "0 cores". The text is the same under every culture.
    [Theory]
    [InlineData(0.5, "0.5 cores", "en-US")]
    [InlineData(1.5, "1.5 cores", "en-US")]
    [InlineData(2.5, "2.5 cores", "en-US")]
    [InlineData(2.0, "2 cores", "en-US")]
    [InlineData(0.5, "0.5 cores", "de-DE")]
    [InlineData(1.5, "1.5 cores", "de-DE")]
    [InlineData(2.5, "2.5 cores", "de-DE")]
    [InlineData(2.0, "2 cores", "de-DE")]
    public void ActiveConfigPanel_ShowsTheCpuLimitAsSet(double cores, string expected, string culture)
    {
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.CpuLimitSetting, cores);
        using var strategy = new DockerExecutionStrategy(provider);
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(expected, strategy.GetActiveSettingsSummary()[ContainerExtensionModule.SettingsKeyCpu]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
