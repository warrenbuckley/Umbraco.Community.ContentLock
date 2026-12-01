namespace ContentLock.Options;

public class ContentLockOptions
{
    public const string ConfigName = "ContentLock";

    /// <summary>Showing the number and names of other online backoffice users.</summary>
    public OnlineUsersOptions OnlineUsers { get; set; } = new();

    /// <summary>WebRTC audio calls between backoffice users.</summary>
    public WebRTCOptions WebRTC { get; set; } = new();

    /// <summary>Automatically locking a node while a user is editing it.</summary>
    public AutoLockOptions AutoLock { get; set; } = new();

    /// <summary>Log level of the SignalR JavaScript client; only applied after a backoffice page reload.</summary>
    public string SignalRClientLogLevel { get; set; } = "Info";

    public class OnlineUsersOptions
    {
        /// <summary>Show the number and names of other online backoffice users.</summary>
        public bool Enable { get; set; } = true;

        /// <summary>Sounds played when a user logs in or out.</summary>
        public SoundsOptions Sounds { get; set; } = new();

        public class SoundsOptions
        {
            /// <summary>Play a sound when a user logs in or out of the backoffice.</summary>
            public bool Enable { get; set; } = true;

            /// <summary>Login sound; a relative path or an absolute URL.</summary>
            public string LoginSound { get; set; } = "/App_Plugins/ContentLock/sounds/login.mp3";

            /// <summary>Logout sound; a relative path or an absolute URL.</summary>
            public string LogoutSound { get; set; } = "/App_Plugins/ContentLock/sounds/logout.mp3";
        }
    }

    public record AutoLockOptions
    {
        /// <summary>Lock a node automatically when a user starts editing it. Reactively applied without restart.</summary>
        public bool Enable { get; set; }

        /// <summary>Seconds of editing inactivity after which an auto-lock is released.</summary>
        public int InactivityTimeoutSeconds { get; set; } = 300;

        /// <summary>How often (seconds) the client refreshes its auto-lock; keep below <see cref="InactivityTimeoutSeconds"/>.</summary>
        public int HeartbeatSeconds { get; set; } = 60;

        /// <summary>How often (seconds) inactive auto-locks are released. Reactively applied without restart.</summary>
        public int InactivityCheckSeconds { get; set; } = 15;
    }

    public class WebRTCOptions
    {
        /// <summary>Enable audio calls; when off the Call button is hidden. Reactively applied without restart.</summary>
        public bool Enable { get; set; } = true;

        /// <summary>STUN server URLs for ICE candidate gathering; defaults to free public Google and Cloudflare servers.</summary>
        public string[] StunServers { get; set; } =
        [
            "stun:stun.l.google.com:19302",
            "stun:stun.cloudflare.com:3478"
        ];

        /// <summary>Dynamic TURN credentials. Changing <c>Provider</c> needs a restart; credential values are reactive.</summary>
        public TurnServerProviderOptions TurnServer { get; set; } = new();

        public class TurnServerProviderOptions
        {
            /// <summary>"None" (STUN only, default), "Cloudflare", "Twilio" or "Metered". Changing it needs a restart.</summary>
            public string Provider { get; set; } = "None";

            public CloudflareOptions Cloudflare { get; set; } = new();
            public TwilioOptions Twilio { get; set; } = new();
            public MeteredOptions Metered { get; set; } = new();

            public class CloudflareOptions
            {
                /// <summary>TURN Key ID from Cloudflare Realtime dashboard.</summary>
                public string KeyId { get; set; } = "";

                /// <summary>API Token with TURN key permissions.</summary>
                public string ApiToken { get; set; } = "";

                /// <summary>Token lifetime in seconds. Maximum 86400 (24 hours).</summary>
                public int Ttl { get; set; } = 86400;
            }

            public class TwilioOptions
            {
                /// <summary>Twilio Account SID.</summary>
                public string AccountSid { get; set; } = "";

                /// <summary>Twilio Auth Token.</summary>
                public string AuthToken { get; set; } = "";

                /// <summary>Token lifetime in seconds.</summary>
                public int Ttl { get; set; } = 86400;
            }

            public class MeteredOptions
            {
                /// <summary>Metered app subdomain, e.g. "myapp" for myapp.metered.live (https://www.metered.ca/tools/openrelay/).</summary>
                public string AppName { get; set; } = "";

                /// <summary>API key from the Metered dashboard.</summary>
                public string ApiKey { get; set; } = "";

                /// <summary>Seconds to cache the returned credentials, which Metered keeps valid for 24 hours.</summary>
                public int CacheTtlSeconds { get; set; } = 82800; // 23 hours
            }
        }

        /// <summary>Seconds to ring before the call times out; applies from the next call without restart.</summary>
        public int RingTimeoutSeconds { get; set; } = 20;

        /// <summary>Sounds played during calls.</summary>
        public SoundsOptions Sounds { get; set; } = new();

        public class SoundsOptions
        {
            /// <summary>Played for the callee while a call rings; a relative path or an absolute URL. Reactively applied.</summary>
            public string RingSound { get; set; } = "/App_Plugins/ContentLock/sounds/ringtone.mp3";

            /// <summary>Played for the caller while waiting for an answer; a relative path or an absolute URL. Reactively applied.</summary>
            public string RingbackSound { get; set; } = "/App_Plugins/ContentLock/sounds/ringtone.mp3";
        }

    }
}
