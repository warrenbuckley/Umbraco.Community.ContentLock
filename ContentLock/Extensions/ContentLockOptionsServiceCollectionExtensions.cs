using ContentLock.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Umbraco.Extensions;

public static class ContentLockOptionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ContentLockOptions"/>, bound to the <c>ContentLock</c> configuration section.
    /// </summary>
    public static IServiceCollection AddContentLockOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<ContentLockOptions>()
            // The configuration binder adds array items to an array that already has values, so binding
            // StunServers onto its defaults would add the configured servers to the default ones instead of
            // replacing them. Start from an empty list, bind, then fall back to the defaults if none are configured.
            .Configure(options => options.WebRTC.StunServers = [])
            .Bind(configuration.GetSection(ContentLockOptions.ConfigName))
            .PostConfigure(options =>
            {
                // Ignore blank entries (e.g. an empty environment variable) and repeated servers
                var configured = options.WebRTC.StunServers
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .Select(url => url.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                options.WebRTC.StunServers = configured.Length > 0
                    ? configured
                    : [.. ContentLockOptions.WebRTCOptions.DefaultStunServers];
            });

        return services;
    }
}
