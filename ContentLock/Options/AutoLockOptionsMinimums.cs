using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ContentLock.Options;

public sealed class AutoLockOptionsMinimums(ILogger<AutoLockOptionsMinimums> logger) : IPostConfigureOptions<ContentLockOptions>
{
    public void PostConfigure(string? name, ContentLockOptions options)
    {
        var autoLock = options.AutoLock;
        autoLock.InactivityTimeoutSeconds = AtLeast(nameof(autoLock.InactivityTimeoutSeconds), autoLock.InactivityTimeoutSeconds, 10);
        autoLock.HeartbeatSeconds = AtLeast(nameof(autoLock.HeartbeatSeconds), autoLock.HeartbeatSeconds, 5);
        autoLock.InactivityCheckSeconds = AtLeast(nameof(autoLock.InactivityCheckSeconds), autoLock.InactivityCheckSeconds, 5);

        if (autoLock.HeartbeatSeconds >= autoLock.InactivityTimeoutSeconds)
        {
            logger.LogWarning("ContentLock:AutoLock:HeartbeatSeconds ({Heartbeat}) should be less than InactivityTimeoutSeconds ({Timeout}), or auto-locks can be released while editing", autoLock.HeartbeatSeconds, autoLock.InactivityTimeoutSeconds);
        }
    }

    private int AtLeast(string setting, int value, int minimum)
    {
        if (value >= minimum)
        {
            return value;
        }

        logger.LogWarning("ContentLock:AutoLock:{Setting} is {Value}, below its minimum of {Minimum}, which is used instead", setting, value, minimum);
        return minimum;
    }
}
