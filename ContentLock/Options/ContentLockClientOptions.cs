namespace ContentLock.Options;

/// <summary>
/// The subset of <see cref="ContentLockOptions"/> that is sent to backoffice clients over SignalR.
/// </summary>
/// <remarks>
/// This is an explicit allowlist: only add settings the browser needs, and never secrets.
/// Server-only settings, such as the TURN provider credentials in
/// <see cref="ContentLockOptions.WebRTCOptions.TurnServer"/>, must stay on the server.
/// Property names match the client's <c>ContentLockOptions</c> TypeScript interface.
/// </remarks>
public sealed class ContentLockClientOptions
{
    public required OnlineUsersClientOptions OnlineUsers { get; init; }

    public required WebRTCClientOptions WebRTC { get; init; }

    public required string SignalRClientLogLevel { get; init; }

    public static ContentLockClientOptions From(ContentLockOptions options) => new()
    {
        SignalRClientLogLevel = options.SignalRClientLogLevel,
        OnlineUsers = new OnlineUsersClientOptions
        {
            Enable = options.OnlineUsers.Enable,
            Sounds = new OnlineUsersSoundsClientOptions
            {
                Enable = options.OnlineUsers.Sounds.Enable,
                LoginSound = options.OnlineUsers.Sounds.LoginSound,
                LogoutSound = options.OnlineUsers.Sounds.LogoutSound,
            },
        },
        WebRTC = new WebRTCClientOptions
        {
            Enable = options.WebRTC.Enable,
            StunServers = [.. options.WebRTC.StunServers],
            RingTimeoutSeconds = options.WebRTC.RingTimeoutSeconds,
            Sounds = new WebRTCSoundsClientOptions
            {
                RingSound = options.WebRTC.Sounds.RingSound,
                RingbackSound = options.WebRTC.Sounds.RingbackSound,
            },
        },
    };

    public sealed class OnlineUsersClientOptions
    {
        public required bool Enable { get; init; }
        public required OnlineUsersSoundsClientOptions Sounds { get; init; }
    }

    public sealed class OnlineUsersSoundsClientOptions
    {
        public required bool Enable { get; init; }
        public required string LoginSound { get; init; }
        public required string LogoutSound { get; init; }
    }

    public sealed class WebRTCClientOptions
    {
        public required bool Enable { get; init; }
        public required string[] StunServers { get; init; }
        public required int RingTimeoutSeconds { get; init; }
        public required WebRTCSoundsClientOptions Sounds { get; init; }
    }

    public sealed class WebRTCSoundsClientOptions
    {
        public required string RingSound { get; init; }
        public required string RingbackSound { get; init; }
    }
}
