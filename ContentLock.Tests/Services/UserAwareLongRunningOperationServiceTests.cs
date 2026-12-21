using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Services;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Services.OperationStatus;
using Xunit;

namespace ContentLock.Tests.Services;

public class UserAwareLongRunningOperationServiceTests : IDisposable
{
    private readonly Guid _userKey = Guid.NewGuid();
    private readonly IBackOfficeSecurityAccessor _security = Substitute.For<IBackOfficeSecurityAccessor>();
    private readonly IContentLockHubEvents _usersTabs = Substitute.For<IContentLockHubEvents>();
    private readonly UserAwareLongRunningOperationService _service;
    private Func<CancellationToken, Task<string>> _enqueued = null!;

    public UserAwareLongRunningOperationServiceTests()
    {
        _security.BackOfficeSecurity!.CurrentUser!.Key.Returns(_userKey);

        ContentLockHub.ConnectedUsers[_userKey] = ["tab 1", "tab 2"];
        var hub = Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>();
        hub.Clients.Clients(Arg.Is<IReadOnlyList<string>>(x => x.Order().SequenceEqual(new[] { "tab 1", "tab 2" }))).Returns(_usersTabs);

        var inner = Substitute.For<ILongRunningOperationService>();
        inner.RunAsync(Arg.Any<string>(), Arg.Do<Func<CancellationToken, Task<string>>>(x => _enqueued = x), Arg.Any<bool>(), Arg.Any<bool>())
            .Returns(Attempt.SucceedWithStatus(LongRunningOperationEnqueueStatus.Success, Guid.NewGuid()));

        _service = new UserAwareLongRunningOperationService(
            inner, _security, hub, NullLogger<UserAwareLongRunningOperationService>.Instance);
    }

    public void Dispose() => ContentLockHub.ConnectedUsers.TryRemove(_userKey, out _);

    [Fact]
    public async Task The_operation_knows_who_started_it_and_reports_skipped_pages_once_to_all_their_tabs()
    {
        var skipped = new ContentLockOverviewItem
        {
            Key = Guid.NewGuid(), NodeName = "About", ContentType = "page", CheckedOutBy = "Emma", CheckedOutByKey = Guid.NewGuid(),
        };
        await _service.RunAsync("test", _ =>
        {
            var operation = BackgroundOperationContext.CurrentUserOperation!;
            operation.UserKey.Should().Be(_userKey);
            operation.BlockedBy.AddRange([skipped, skipped]);
            return Task.FromResult("result");
        });

        // Runs later, after the request (and its user) has gone
        _security.BackOfficeSecurity.Returns((IBackOfficeSecurity?)null);
        (await _enqueued(CancellationToken.None)).Should().Be("result");

        await _usersTabs.Received(1).ReceiveSkippedLockedPages(Arg.Is<List<ContentLockOverviewItem>>(x => x.Single() == skipped));
        BackgroundOperationContext.CurrentUserOperation.Should().BeNull();
    }

    [Fact]
    public async Task Nothing_is_reported_when_no_pages_were_skipped()
    {
        await _service.RunAsync("test", _ => Task.FromResult("result"));

        await _enqueued(CancellationToken.None);

        await _usersTabs.DidNotReceiveWithAnyArgs().ReceiveSkippedLockedPages(default!);
    }

    [Fact]
    public async Task An_operation_started_by_code_has_no_user()
    {
        _security.BackOfficeSecurity.Returns((IBackOfficeSecurity?)null);
        await _service.RunAsync("test", _ => Task.FromResult($"{BackgroundOperationContext.CurrentUserOperation is null}"));

        (await _enqueued(CancellationToken.None)).Should().Be("True");
    }
}
