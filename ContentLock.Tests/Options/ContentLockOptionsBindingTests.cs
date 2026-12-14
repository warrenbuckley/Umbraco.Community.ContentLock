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
}
