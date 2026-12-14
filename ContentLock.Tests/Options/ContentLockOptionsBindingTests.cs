using ContentLock.Options;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Umbraco.Extensions;
using Xunit;

namespace ContentLock.Tests.Options;

/// <summary>
/// Binds <see cref="ContentLockOptions"/> from configuration the same way the package registers it.
/// </summary>
public class ContentLockOptionsBindingTests
{
    private static ContentLockOptions Bind(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddContentLockOptions(configuration);
        return services.BuildServiceProvider().GetRequiredService<IOptions<ContentLockOptions>>().Value;
    }

    [Fact]
    public void StunServers_WhenNotConfigured_UsesTheDefaults()
    {
        var options = Bind(new());

        options.WebRTC.StunServers.Should().Equal(ContentLockOptions.WebRTCOptions.DefaultStunServers);
    }

    [Fact]
    public void StunServers_WhenConfigured_ReplacesTheDefaults()
    {
        var options = Bind(new()
        {
            ["ContentLock:WebRTC:StunServers:0"] = "stun:stun.example.internal:3478",
        });

        options.WebRTC.StunServers.Should().Equal("stun:stun.example.internal:3478");
    }

    [Fact]
    public void StunServers_WhenConfiguredWithTheDefaultValues_AreNotDuplicated()
    {
        var options = Bind(new()
        {
            ["ContentLock:WebRTC:StunServers:0"] = "stun:stun.l.google.com:19302",
            ["ContentLock:WebRTC:StunServers:1"] = "stun:stun.cloudflare.com:3478",
        });

        options.WebRTC.StunServers.Should().Equal("stun:stun.l.google.com:19302", "stun:stun.cloudflare.com:3478");
    }

    [Fact]
    public void StunServers_WhenChangedAtRuntime_ReloadWithoutARestart()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ContentLock:WebRTC:StunServers:0"] = "stun:first.example:3478",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddContentLockOptions(configuration);
        var monitor = services.BuildServiceProvider().GetRequiredService<IOptionsMonitor<ContentLockOptions>>();
        monitor.CurrentValue.WebRTC.StunServers.Should().Equal("stun:first.example:3478");

        // Replace the configured server
        configuration["ContentLock:WebRTC:StunServers:0"] = "stun:second.example:3478";
        configuration.Reload();
        monitor.CurrentValue.WebRTC.StunServers.Should().Equal("stun:second.example:3478");

        // Clear it (as an empty environment variable would): falls back to the defaults
        configuration["ContentLock:WebRTC:StunServers:0"] = "";
        configuration.Reload();
        monitor.CurrentValue.WebRTC.StunServers.Should().Equal(ContentLockOptions.WebRTCOptions.DefaultStunServers);
    }

    [Fact]
    public void StunServers_IgnoresBlankAndRepeatedEntries()
    {
        var options = Bind(new()
        {
            ["ContentLock:WebRTC:StunServers:0"] = "stun:a.example:3478",
            ["ContentLock:WebRTC:StunServers:1"] = " ",
            ["ContentLock:WebRTC:StunServers:2"] = "STUN:A.EXAMPLE:3478",
            ["ContentLock:WebRTC:StunServers:3"] = "stun:b.example:3478",
        });

        options.WebRTC.StunServers.Should().Equal("stun:a.example:3478", "stun:b.example:3478");
    }
}
