using ContentLock.Migrations;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Umbraco.Cms.Infrastructure.Migrations;
using Xunit;

namespace ContentLock.Tests.Migrations;

public class ContentLockMigrationPlanTests
{
    [Fact]
    public void Plan_FinalState()
    {
        var plan = new ContentLockMigrationPlan(NullLogger<ContentLockMigrationPlan>.Instance);

        plan.Validate();
        plan.Name.Should().Be("Umbraco.Community.ContentLock");
        plan.FinalState.Should().Be("ContentLock.AddUserPermissionToAdmins");
    }

    [Theory]
    [InlineData("ContentLock.AddIsAutoLockColumn")]
    [InlineData("ContentLock.AddAutoLockActivityColumns")]
    public void Plan_TakesEarlierAutoLockStatesBackToTheOriginalFinalState(string state)
    {
        var transition = new ContentLockMigrationPlan(NullLogger<ContentLockMigrationPlan>.Instance).Transitions[state]!;

        transition.TargetState.Should().Be("ContentLock.AddUserPermissionToAdmins");
        transition.MigrationType.Should().Be(typeof(NoopMigration));
    }

    [Fact]
    public void UnknownState_LogsAWarningInsteadOfFailingTheBoot()
    {
        var logger = Substitute.For<ILogger<ContentLockMigrationPlan>>();

        new ContentLockMigrationPlan(logger).Invoking(plan => plan.ThrowOnUnknownInitialState("ContentLock.FromANewerVersion")).Should().NotThrow();
        logger.Received(1).Log(LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<Arg.AnyType>(), Arg.Any<Exception?>(), Arg.Any<Func<Arg.AnyType, Exception?, string>>());
    }
}
