using System.Reflection;

using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace ContentLock.Services;

/// <summary>
/// Wraps Umbraco's scheduled publishing job to mark the content it changes as scheduled, so a lock never cancels it.
/// Umbraco drops a scheduled publish that gets cancelled (see #197).
/// </summary>
/// <remarks>
/// A proxy rather than a class implementing the interface: Umbraco has added members with default implementations to
/// <see cref="IDistributedBackgroundJob"/> since 17.0 (which ContentLock compiles against). A class would answer those
/// itself, hiding the real job's values. A proxy forwards every member of the Umbraco version that is running.
/// </remarks>
public class ScheduledPublishingJobProxy : DispatchProxy
{
    /// <summary>The name of Umbraco's job class, which is internal.</summary>
    internal const string JobTypeName = "ScheduledPublishingJob";

    private IDistributedBackgroundJob _inner = null!;

    internal static IDistributedBackgroundJob Wrap(IDistributedBackgroundJob inner)
    {
        var proxy = Create<IDistributedBackgroundJob, ScheduledPublishingJobProxy>();
        ((ScheduledPublishingJobProxy)(object)proxy)._inner = inner;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name != nameof(IDistributedBackgroundJob.ExecuteAsync))
        {
            return InvokeInner(targetMethod, args);
        }

        // Anything the job awaits keeps the value it started with, so it can be reset as soon as the call returns
        BackgroundOperationContext.IsScheduledPublishing = true;
        try
        {
            return InvokeInner(targetMethod, args);
        }
        finally
        {
            BackgroundOperationContext.IsScheduledPublishing = false;
        }
    }

    private object? InvokeInner(MethodInfo targetMethod, object?[]? args)
        => targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
}
