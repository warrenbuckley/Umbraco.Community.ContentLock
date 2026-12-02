using ContentLock.AutoLock;
using ContentLock.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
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
    public void AutoLockPlanExecuted_RechecksTheAutoLockColumns()
    {
        new AutoLockMigrationNotificationHandler(_repository).Handle(Executed(new AutoLockMigrationPlan(NullLogger<AutoLockMigrationPlan>.Instance)));

        _repository.Received(1).RecheckAutoLockColumns();
    }

    [Fact]
    public void OtherPlanExecuted_DoesNothing()
    {
        var handler = new AutoLockMigrationNotificationHandler(_repository);

        handler.Handle(Executed(new MigrationPlan("Other")));
        handler.Handle(Executed(new ContentLockMigrationPlan(NullLogger<ContentLockMigrationPlan>.Instance)));

        _repository.DidNotReceive().RecheckAutoLockColumns();
    }
}
