using ContentLock.Composers;
using ContentLock.Interfaces;
using ContentLock.Options;
using ContentLock.TurnProviders;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Umbraco.Cms.Core.DependencyInjection;
using Xunit;

namespace ContentLock.Tests.Options;

public class ContentLockOptionsTests
{
    private static IConfigurationRoot Config(string setting, string value)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"ContentLock:AutoLock:{setting}"] = value }).Build();

    private static IServiceProvider Compose(IConfiguration config)
    {
        var services = new ServiceCollection().AddLogging();
        var builder = Substitute.For<IUmbracoBuilder>();
        builder.Services.Returns(services);
        builder.Config.Returns(config);
        new ContentLockSignalRComposer().Compose(builder);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AutoLock_DefaultsOff()
    {
        var autoLock = new ContentLockOptions().AutoLock;

        autoLock.Enable.Should().BeFalse();
        autoLock.InactivityTimeoutSeconds.Should().Be(300);
        autoLock.HeartbeatSeconds.Should().Be(60);
        autoLock.InactivityCheckSeconds.Should().Be(15);
    }

    [Fact]
    public void AutoLock_BindsFromContentLockSection()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ContentLock:AutoLock:Enable"] = "true",
            ["ContentLock:AutoLock:HeartbeatSeconds"] = "20",
        }).Build();

        var options = config.GetSection(ContentLockOptions.ConfigName).Get<ContentLockOptions>()!;

        options.AutoLock.Enable.Should().BeTrue();
        options.AutoLock.HeartbeatSeconds.Should().Be(20);
        options.AutoLock.InactivityTimeoutSeconds.Should().Be(300);
    }

    [Theory]
    [InlineData("InactivityTimeoutSeconds", "5", 10)]
    [InlineData("HeartbeatSeconds", "3", 5)]
    [InlineData("InactivityCheckSeconds", "4", 5)]
    [InlineData("InactivityCheckSeconds", "0", 5)]
    [InlineData("InactivityCheckSeconds", "-5", 5)]
    [InlineData("InactivityTimeoutSeconds", "10", 10)]
    [InlineData("HeartbeatSeconds", "5", 5)]
    [InlineData("InactivityCheckSeconds", "5", 5)]
    public void AutoLock_BelowSchemaMinimum_FallsBackToTheMinimum(string setting, string value, int expected)
    {
        var autoLock = Compose(Config(setting, value)).GetRequiredService<IOptionsMonitor<ContentLockOptions>>().CurrentValue.AutoLock;

        typeof(ContentLockOptions.AutoLockOptions).GetProperty(setting)!.GetValue(autoLock).Should().Be(expected);
    }

    [Fact]
    public void AutoLock_BelowSchemaMinimum_LogsAWarning()
    {
        var logger = Substitute.For<ILogger<AutoLockOptionsMinimums>>();

        new AutoLockOptionsMinimums(logger).PostConfigure(null, new ContentLockOptions { AutoLock = { HeartbeatSeconds = 3 } });

        logger.Received(1).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());
    }

    [Fact]
    public void AutoLock_HeartbeatNotBelowTheTimeout_LogsAWarningAndKeepsTheValues()
    {
        var logger = Substitute.For<ILogger<AutoLockOptionsMinimums>>();
        var options = new ContentLockOptions { AutoLock = { HeartbeatSeconds = 300, InactivityTimeoutSeconds = 300 } };

        new AutoLockOptionsMinimums(logger).PostConfigure(null, options);

        options.AutoLock.HeartbeatSeconds.Should().Be(300);
        options.AutoLock.InactivityTimeoutSeconds.Should().Be(300);
        logger.Received(1).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());
    }

    [Fact]
    public void AutoLock_WithinRange_LogsNothing()
    {
        var logger = Substitute.For<ILogger<AutoLockOptionsMinimums>>();

        new AutoLockOptionsMinimums(logger).PostConfigure(null, new ContentLockOptions());

        logger.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void AutoLock_BelowMinimumOnReload_FallsBackToTheMinimum()
    {
        var config = Config("InactivityCheckSeconds", "30");
        var monitor = Compose(config).GetRequiredService<IOptionsMonitor<ContentLockOptions>>();
        monitor.CurrentValue.AutoLock.InactivityCheckSeconds.Should().Be(30);
        ContentLockOptions? pushed = null;
        monitor.OnChange(options => pushed = options);

        config["ContentLock:AutoLock:InactivityCheckSeconds"] = "0";
        config.Reload();

        monitor.CurrentValue.AutoLock.InactivityCheckSeconds.Should().Be(5);
        pushed!.AutoLock.InactivityCheckSeconds.Should().Be(5);
    }

    [Fact]
    public void AutoLock_ValidValueOnReload_IsApplied()
    {
        var config = Config("InactivityCheckSeconds", "30");
        var monitor = Compose(config).GetRequiredService<IOptionsMonitor<ContentLockOptions>>();
        monitor.CurrentValue.AutoLock.InactivityCheckSeconds.Should().Be(30);

        config["ContentLock:AutoLock:InactivityCheckSeconds"] = "20";
        config.Reload();

        monitor.CurrentValue.AutoLock.InactivityCheckSeconds.Should().Be(20);
    }

    [Fact]
    public async Task AutoLock_InvalidValueOnReload_BroadcastsOnlyUsableOptions()
    {
        var config = Config("InactivityCheckSeconds", "30");
        var monitor = Compose(config).GetRequiredService<IOptionsMonitor<ContentLockOptions>>();
        var hubContext = Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>();
        var broadcaster = new ContentLockOptionsBroadcaster(monitor, hubContext, NullLogger<ContentLockOptionsBroadcaster>.Instance);
        await broadcaster.StartAsync(CancellationToken.None);

        config["ContentLock:AutoLock:InactivityCheckSeconds"] = "0";
        var act = () => config.Reload();

        act.Should().NotThrow();
        await hubContext.Clients.All.Received(1).ReceiveLatestOptions(Arg.Is<ContentLockOptions>(o => o.AutoLock.InactivityCheckSeconds >= 5));
    }

    [Theory]
    [InlineData("Cloudflare", typeof(CloudflareTurnCredentialProvider))]
    [InlineData("twilio", typeof(TwilioTurnCredentialProvider))]
    [InlineData("METERED", typeof(MeteredTurnCredentialProvider))]
    [InlineData("None", null)]
    [InlineData(null, null)]
    public void TurnProvider_IsChosenFromTheWebRtcTurnServerProviderSetting(string? provider, Type? expected)
    {
        var services = new ServiceCollection();
        var builder = Substitute.For<IUmbracoBuilder>();
        builder.Services.Returns(services);
        builder.Config.Returns(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ContentLock:WebRTC:TurnServer:Provider"] = provider }).Build());

        new ContentLockTurnComposer().Compose(builder);

        (services.SingleOrDefault(service => service.ServiceType == typeof(ITurnCredentialProvider))?.ImplementationType).Should().Be(expected);
    }
}
