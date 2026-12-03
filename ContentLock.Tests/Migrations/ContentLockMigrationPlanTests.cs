using ContentLock.Migrations;
using FluentAssertions;
using NSubstitute;
using Umbraco.Cms.Core.Migrations;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Migrations;
using Umbraco.Cms.Infrastructure.Migrations.Upgrade;
using Xunit;

namespace ContentLock.Tests.Migrations;

public class ContentLockMigrationPlanTests
{
    [Fact]
    public void Plan_FinalState()
    {
        var plan = new ContentLockMigrationPlan();

        plan.Validate();
        plan.Name.Should().Be("Umbraco.Community.ContentLock");
        plan.FinalState.Should().Be("ContentLock.AddUserPermissionToAdmins");
    }

    [Theory]
    [InlineData("ContentLock.AddIsAutoLockColumn")]
    [InlineData("ContentLock.AddAutoLockActivityColumns")]
    [InlineData("ContentLock.FromANewerVersion")]
    public async Task Upgrade_FromAStepAnotherVersionSaved_RunsEveryStepAgain(string savedState)
        => (await UpgradeStartStateAsync(new ContentLockMigrationPlan(), savedState)).Should().Be(string.Empty);

    internal static async Task<string> UpgradeStartStateAsync(MigrationPlan plan, string savedState)
    {
        var keyValues = Substitute.For<IKeyValueService>();
        keyValues.GetValue($"Umbraco.Core.Upgrader.State+{plan.Name}").Returns(savedState);
        var executor = Substitute.For<IMigrationPlanExecutor>();
        executor.ExecutePlanAsync(plan, Arg.Any<string>())
            .Returns(call => new ExecutedMigrationPlan(plan, call.ArgAt<string>(1), plan.FinalState, true, []));

        await new Upgrader(plan).ExecuteAsync(executor, Substitute.For<ICoreScopeProvider>(), keyValues);

        return (string)executor.ReceivedCalls().Single().GetArguments()[1]!;
    }
}
