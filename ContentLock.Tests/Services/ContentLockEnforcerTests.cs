using ContentLock.Interfaces;
using ContentLock.Models.Backoffice;
using ContentLock.Options;
using ContentLock.Services;
using ContentLock.SignalR;
using ContentLock.Tests.Notifications;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Security;
using Xunit;

namespace ContentLock.Tests.Services;

/// <summary>
/// Details of <see cref="ContentLockEnforcer"/> that need no database. Who is stopped from doing what is tested against a
/// real site in ContentLock.Tests.Integration (LockEnforcementTests).
/// </summary>
public class ContentLockEnforcerTests
{
    private readonly IContentLockService _service = Substitute.For<IContentLockService>();
    private readonly ContentLockEnforcer _enforcer;

    public ContentLockEnforcerTests()
    {
        var options = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
        options.CurrentValue.Returns(new ContentLockOptions { Enforcement = { BlockBackgroundCode = true } });
        _enforcer = new ContentLockEnforcer(
            _service,
            Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>(),
            Substitute.For<IBackOfficeSecurityAccessor>(), // nobody signed in
            options,
            NullLogger<ContentLockEnforcer>.Instance);
    }

    [Theory]
    [InlineData(1, "Can't publish: 'Page 1' is locked by Emma.")]
    [InlineData(3, "Can't publish: 'Page 1' is locked by Emma, 'Page 2' is locked by Emma, 'Page 3' is locked by Emma.")]
    [InlineData(4, "Can't publish: 'Page 1' is locked by Emma, 'Page 2' is locked by Emma, 'Page 3' is locked by Emma, and 1 more page is locked.")]
    [InlineData(500, "Can't publish: 'Page 1' is locked by Emma, 'Page 2' is locked by Emma, 'Page 3' is locked by Emma, and 497 more pages are locked.")]
    public async Task The_message_stays_short_however_many_pages_are_locked(int lockCount, string expected)
    {
        _service.HasLocks(Enumerable.Range(1, lockCount).Select(LockOnPage).ToArray());
        var notification = Publishing(hasIdentity: true);

        await _enforcer.EnforceAsync(notification, notification.PublishedEntities, "publish");

        notification.Cancel.Should().BeTrue();
        notification.Messages.GetAll().Should().ContainSingle().Which.Message.Should().Be(expected);
    }

    [Fact]
    public async Task A_page_that_has_never_been_saved_is_not_looked_up()
    {
        var notification = Publishing(hasIdentity: false);

        await _enforcer.EnforceAsync(notification, notification.PublishedEntities, "publish");

        notification.Cancel.Should().BeFalse();
        await _service.DidNotReceiveWithAnyArgs().GetLocksAsync(default!, default);
    }

    private static ContentPublishingNotification Publishing(bool hasIdentity)
    {
        var content = Substitute.For<IContent>();
        content.Key.Returns(Guid.NewGuid());
        content.HasIdentity.Returns(hasIdentity);
        return new ContentPublishingNotification(content, new EventMessages());
    }

    private static ContentLockOverviewItem LockOnPage(int number) => new()
    {
        Key = Guid.NewGuid(),
        NodeName = $"Page {number}",
        ContentType = "page",
        CheckedOutBy = "Emma",
        CheckedOutByKey = Guid.NewGuid(),
    };
}
