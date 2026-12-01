using ContentLock.Interfaces;
using ContentLock.Options;
using ContentLock.TurnProviders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace ContentLock.Composers;

/// <summary>Registers the TURN credential provider chosen in WebRTC.TurnServer.Provider; changing it needs a restart.</summary>
public class ContentLockTurnComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.AddMemoryCache();
        builder.Services.AddHttpClient("Cloudflare");
        builder.Services.AddHttpClient("Twilio");
        builder.Services.AddHttpClient("Metered");

        var provider = (builder.Config.GetSection(ContentLockOptions.ConfigName).Get<ContentLockOptions>() ?? new()).WebRTC.TurnServer.Provider ?? "None";

        switch (provider.ToLowerInvariant())
        {
            case "cloudflare":
                builder.Services.AddSingleton<ITurnCredentialProvider, CloudflareTurnCredentialProvider>();
                break;
            case "twilio":
                builder.Services.AddSingleton<ITurnCredentialProvider, TwilioTurnCredentialProvider>();
                break;
            case "metered":
                builder.Services.AddSingleton<ITurnCredentialProvider, MeteredTurnCredentialProvider>();
                break;
            // "None" and unknown values register nothing; the TURN controller then returns no servers
        }
    }
}
