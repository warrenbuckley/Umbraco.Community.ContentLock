using ContentLock.Notifications;
using ContentLock.Services;

using Microsoft.Extensions.DependencyInjection;

using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace ContentLock.Composers;

public class ContentLockNotificationComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.Services.AddScoped<ContentLockEnforcer>();

        builder.AddNotificationHandler<ContentSortingNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentSavingNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentPublishingNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentUnpublishingNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentMovingNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentRollingBackNotification, LockedContentNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentMovingToRecycleBinNotification, ContentMovingToRecycleBinHandler>();
        builder.AddNotificationAsyncHandler<ContentDeletingNotification, ContentDeletingNotificationHandler>();

        builder.AddNotificationHandler<ContentPublishingNotification, ContentPublishedNotificationHandler>();
        builder.AddNotificationAsyncHandler<ContentPublishedNotification, ContentPublishedNotificationHandler>();

        // So enforcement can recognise work a user started, and scheduled publishing, when there is no HTTP request
        Decorate<ILongRunningOperationService>(
            builder.Services,
            _ => true,
            (provider, inner) => ActivatorUtilities.CreateInstance<UserAwareLongRunningOperationService>(provider, inner));
        Decorate<IDistributedBackgroundJob>(
            builder.Services,
            descriptor => descriptor.ImplementationType?.Name == ScheduledPublishingJobProxy.JobTypeName,
            (_, inner) => ScheduledPublishingJobProxy.Wrap(inner));
    }

    /// <summary>Wraps the last matching registration of a service, keeping its position and lifetime.</summary>
    private static void Decorate<TService>(
        IServiceCollection services, Func<ServiceDescriptor, bool> matches, Func<IServiceProvider, TService, TService> wrap)
        where TService : class
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var registered = services[i];
            if (registered.ServiceType != typeof(TService) || registered.IsKeyedService || matches(registered) is false)
            {
                continue;
            }

            services[i] = new ServiceDescriptor(
                typeof(TService),
                provider => wrap(provider, (TService)(registered.ImplementationInstance
                    ?? registered.ImplementationFactory?.Invoke(provider)
                    ?? ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!))),
                registered.Lifetime);
            return;
        }
    }
}
