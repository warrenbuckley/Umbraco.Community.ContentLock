using System.Reflection;
using System.Text.Json;
using ContentLock.Options;
using FluentAssertions;
using Xunit;

namespace ContentLock.Tests.Options;

/// <summary>
/// <see cref="ContentLockClientOptions"/> is what the SignalR hub sends to every backoffice user,
/// so it must carry the settings the browser needs and nothing server-only (such as TURN provider credentials).
/// </summary>
public class ContentLockClientOptionsTests
{
    private const string CloudflareKeyId = "cf-key-id-value";
    private const string CloudflareApiToken = "cf-api-token-secret";
    private const string TwilioAccountSid = "twilio-account-sid-value";
    private const string TwilioAuthToken = "twilio-auth-token-secret";
    private const string MeteredAppName = "metered-app-name-value";
    private const string MeteredApiKey = "metered-api-key-secret";

    // SignalR's JSON hub protocol serializes with camelCase System.Text.Json defaults
    private static readonly JsonSerializerOptions SignalRJson = new(JsonSerializerDefaults.Web);

    internal static ContentLockOptions CreateOptionsWithTurnCredentials()
    {
        var options = new ContentLockOptions();
        options.WebRTC.TurnServer.Provider = "Cloudflare";
        options.WebRTC.TurnServer.Cloudflare.KeyId = CloudflareKeyId;
        options.WebRTC.TurnServer.Cloudflare.ApiToken = CloudflareApiToken;
        options.WebRTC.TurnServer.Twilio.AccountSid = TwilioAccountSid;
        options.WebRTC.TurnServer.Twilio.AuthToken = TwilioAuthToken;
        options.WebRTC.TurnServer.Metered.AppName = MeteredAppName;
        options.WebRTC.TurnServer.Metered.ApiKey = MeteredApiKey;
        return options;
    }

    internal static IEnumerable<string> TurnProviderValues() =>
    [
        CloudflareKeyId, CloudflareApiToken, TwilioAccountSid, TwilioAuthToken, MeteredAppName, MeteredApiKey,
    ];

    [Fact]
    public void From_SerializedForSignalR_ContainsNoTurnProviderSettings()
    {
        var json = JsonSerializer.Serialize(
            ContentLockClientOptions.From(CreateOptionsWithTurnCredentials()), SignalRJson);

        foreach (var value in TurnProviderValues())
        {
            json.Should().NotContain(value);
        }
        json.Should().NotContainEquivalentOf("turnServer");
    }

    [Fact]
    public void From_CopiesEverySettingTheClientUses()
    {
        var options = new ContentLockOptions { SignalRClientLogLevel = "Debug" };
        options.OnlineUsers.Enable = false;
        options.OnlineUsers.Sounds.Enable = false;
        options.OnlineUsers.Sounds.LoginSound = "/in.mp3";
        options.OnlineUsers.Sounds.LogoutSound = "/out.mp3";
        options.WebRTC.Enable = false;
        options.WebRTC.StunServers = ["stun:example.test:3478"];
        options.WebRTC.RingTimeoutSeconds = 42;
        options.WebRTC.Sounds.RingSound = "/ring.mp3";
        options.WebRTC.Sounds.RingbackSound = "/ringback.mp3";

        var client = ContentLockClientOptions.From(options);

        client.SignalRClientLogLevel.Should().Be("Debug");
        client.OnlineUsers.Enable.Should().BeFalse();
        client.OnlineUsers.Sounds.Enable.Should().BeFalse();
        client.OnlineUsers.Sounds.LoginSound.Should().Be("/in.mp3");
        client.OnlineUsers.Sounds.LogoutSound.Should().Be("/out.mp3");
        client.WebRTC.Enable.Should().BeFalse();
        client.WebRTC.StunServers.Should().Equal("stun:example.test:3478");
        client.WebRTC.RingTimeoutSeconds.Should().Be(42);
        client.WebRTC.Sounds.RingSound.Should().Be("/ring.mp3");
        client.WebRTC.Sounds.RingbackSound.Should().Be("/ringback.mp3");
    }

    [Fact]
    public void From_SerializedForSignalR_KeepsTheJsonShapeTheClientExpects()
    {
        using var json = JsonDocument.Parse(
            JsonSerializer.Serialize(ContentLockClientOptions.From(new ContentLockOptions()), SignalRJson));
        var root = json.RootElement;

        root.GetProperty("signalRClientLogLevel").GetString().Should().Be("Info");
        root.GetProperty("onlineUsers").GetProperty("enable").GetBoolean().Should().BeTrue();
        root.GetProperty("onlineUsers").GetProperty("sounds").GetProperty("loginSound").GetString().Should().NotBeEmpty();
        root.GetProperty("webRTC").GetProperty("enable").GetBoolean().Should().BeTrue();
        root.GetProperty("webRTC").GetProperty("stunServers").GetArrayLength().Should().BeGreaterThan(0);
        root.GetProperty("webRTC").GetProperty("ringTimeoutSeconds").GetInt32().Should().Be(20);
        root.GetProperty("webRTC").GetProperty("sounds").GetProperty("ringSound").GetString().Should().NotBeEmpty();
    }

    [Fact]
    public void ClientOptions_HasNoPropertiesThatLookLikeSecrets()
    {
        // Guards the allowlist: a future property named like a credential should be a deliberate, reviewed choice
        string[] secretWords = ["token", "secret", "password", "apikey", "sid", "credential", "keyid"];

        var names = AllPropertyNames(typeof(ContentLockClientOptions)).ToList();

        names.Should().NotBeEmpty();
        names.Should().NotContain(name => secretWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    private static IEnumerable<string> AllPropertyNames(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            yield return property.Name;
            if (property.PropertyType.IsClass && property.PropertyType != typeof(string) && !property.PropertyType.IsArray)
            {
                foreach (var nested in AllPropertyNames(property.PropertyType))
                {
                    yield return $"{property.Name}.{nested}";
                }
            }
        }
    }
}
