using ContentLock.Migrations;

using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Infrastructure.Migrations.Notifications;

namespace ContentLock.AutoLock;

public class AutoLockMigrationNotificationHandler(IAutoLockRepository repository) : INotificationHandler<MigrationPlansExecutedNotification>
{
    public void Handle(MigrationPlansExecutedNotification notification)
    {
        if (notification.ExecutedPlans.Any(executed => executed.Plan is ContentLockMigrationPlan))
        {
            repository.RecheckAutoLockColumns();
        }
    }
}
