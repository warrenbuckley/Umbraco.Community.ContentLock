using ContentLock.AutoLock;
using ContentLock.Migrations;
using NSubstitute;
using Umbraco.Cms.Infrastructure.Migrations;
using Umbraco.Cms.Infrastructure.Migrations.Notifications;
using Xunit;

namespace ContentLock.Tests.AutoLock;

public class AutoLockMigrationNotificationHandlerTests
{
    private readonly IAutoLockRepository _repository = Substitute.For<IAutoLockRepository>();

    private static MigrationPlansExecutedNotification Executed(MigrationPlan plan) => new([new ExecutedMigrationPlan
    {
        Plan = plan, InitialState = "", FinalState = "", Successful = true, CompletedTransitions = [],
    }]);

    [Fact]
    public void ContentLockPlanExecuted_RechecksTheAutoLockColumns()
    {
        new AutoLockMigrationNotificationHandler(_repository).Handle(Executed(new ContentLockMigrationPlan()));

        _repository.Received(1).RecheckAutoLockColumns();
    }

    [Fact]
    public void OtherPlanExecuted_DoesNothing()
    {
        new AutoLockMigrationNotificationHandler(_repository).Handle(Executed(new MigrationPlan("Other")));

        _repository.DidNotReceive().RecheckAutoLockColumns();
    }
}
