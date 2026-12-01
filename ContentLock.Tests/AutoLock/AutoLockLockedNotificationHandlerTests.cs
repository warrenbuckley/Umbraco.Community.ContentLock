using ContentLock.AutoLock;
using ContentLock.Models.Backoffice;
using ContentLock.Notifications;
using NSubstitute;
using Xunit;

namespace ContentLock.Tests.AutoLock;

public class AutoLockLockedNotificationHandlerTests
{
    private static readonly Guid Content = Guid.NewGuid();
    private static readonly Guid Editor = Guid.NewGuid();

    private readonly IAutoLockRepository _repository = Substitute.For<IAutoLockRepository>();

    private static ContentLockedNotification Locked() => new(new ContentLockOverviewItem
    {
        Key = Content, NodeName = "Home", ContentType = "home", CheckedOutBy = "Editor", CheckedOutByKey = Editor,
    });

    [Fact]
    public async Task Locked_TurnsTheLockersOwnAutoLockIntoAManualLock()
    {
        _repository.HasAutoLockColumnsAsync().Returns(true);

        await new AutoLockLockedNotificationHandler(_repository).HandleAsync(Locked(), CancellationToken.None);

        await _repository.Received(1).ClearAutoLockAsync(Content, Editor);
    }

    [Fact]
    public async Task Locked_BeforeTheMigrationAddsTheAutoLockColumns_DoesNothing()
    {
        _repository.HasAutoLockColumnsAsync().Returns(false);

        await new AutoLockLockedNotificationHandler(_repository).HandleAsync(Locked(), CancellationToken.None);

        await _repository.DidNotReceiveWithAnyArgs().ClearAutoLockAsync(default, default);
    }
}
