using ContentLock.Models.Backoffice;

namespace ContentLock.Services;

/// <summary>
/// What the current code is running as when there is no HTTP request, so lock enforcement can tell work a backoffice user
/// started, scheduled publishing and other background code apart.
/// </summary>
/// <remarks>Flows with async calls, but only within the operation that set it.</remarks>
internal static class BackgroundOperationContext
{
    private static readonly AsyncLocal<UserOperation?> _userOperation = new();
    private static readonly AsyncLocal<bool> _isScheduledPublishing = new();

    /// <summary>The background operation a backoffice user started (such as publish with descendants), if any.</summary>
    public static UserOperation? CurrentUserOperation
    {
        get => _userOperation.Value;
        set => _userOperation.Value = value;
    }

    /// <summary>Whether Umbraco's scheduled publishing job is running.</summary>
    public static bool IsScheduledPublishing
    {
        get => _isScheduledPublishing.Value;
        set => _isScheduledPublishing.Value = value;
    }

    internal sealed record UserOperation(Guid UserKey)
    {
        /// <summary>The locks that stopped part of the operation. There is no HTTP response to report them in.</summary>
        public List<ContentLockOverviewItem> BlockedBy { get; } = [];
    }
}
