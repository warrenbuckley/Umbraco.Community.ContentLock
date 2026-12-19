using System.Reflection;
using System.Runtime.ExceptionServices;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;

namespace ContentLock.Tests.Integration;

/// <summary>
/// Holds one request at its next <see cref="IUserService.GetAsync(Guid)"/> call until the test releases it.
/// ContentLockService looks up the lock holder's name after reading the lock and before acting on it, so this
/// lets a test make other requests run inside that gap, every time. Only the request that armed it is held.
/// </summary>
public sealed class UserLookupPause
{
    private static readonly AsyncLocal<UserLookupPause?> Armed = new();
    private int _taken;

    /// <summary>Completes when the armed request is waiting at its user lookup.</summary>
    public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Complete this to let the held request carry on.</summary>
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Holds the next user lookup made by the current request (async flow).</summary>
    public void ArmForThisRequest() => Armed.Value = this;

    internal static UserLookupPause? TakeArmed()
    {
        var pause = Armed.Value;
        return pause is not null && Interlocked.Exchange(ref pause._taken, 1) == 0 ? pause : null;
    }
}

/// <summary>Wraps the site's <see cref="IUserService"/> so <see cref="UserLookupPause"/> can hold a lookup.</summary>
public class PausableUserServiceProxy : DispatchProxy
{
    private IUserService _inner = null!;

    public static IUserService Wrap(IUserService inner)
    {
        var proxy = Create<IUserService, PausableUserServiceProxy>();
        ((PausableUserServiceProxy)(object)proxy)._inner = inner;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method is { Name: nameof(IUserService.GetAsync) } && args is [Guid] && UserLookupPause.TakeArmed() is { } pause)
        {
            return PauseThenAsync(method, args, pause);
        }

        return Call(method!, args);
    }

    private async Task<IUser?> PauseThenAsync(MethodInfo method, object?[] args, UserLookupPause pause)
    {
        pause.Paused.TrySetResult();
        await pause.Release.Task;
        return await (Task<IUser?>)Call(method, args)!;
    }

    private object? Call(MethodInfo method, object?[]? args)
    {
        try
        {
            return method.Invoke(_inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }
}
