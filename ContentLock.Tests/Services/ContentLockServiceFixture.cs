using System.Data;
using ContentLock.Models.Database;
using ContentLock.Options;
using ContentLock.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Scoping;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.Persistence;
using IScope = Umbraco.Cms.Infrastructure.Scoping.IScope;
using IScopeProvider = Umbraco.Cms.Infrastructure.Scoping.IScopeProvider;

namespace ContentLock.Tests.Services;

/// <summary>
/// A <see cref="ContentLockService"/> backed by fakes, for testing the Try* methods without a database.
/// <list type="bullet">
/// <item>Lock rows live in <see cref="Rows"/>, which the fake database reads from.</item>
/// <item>Inner scopes (<c>autoComplete: true</c>, used by the existing read/write methods) and the outer scope
/// (<c>autoComplete: false</c>, used by the Try* methods) are separate fakes, so tests can check that only the
/// outer scope is completed, and only on success.</item>
/// <item>Every content key is a page named after its key, unless it's in <see cref="MissingPages"/>.</item>
/// <item>Every user has the Lock permission, unless they're in <see cref="CannotLock"/>.</item>
/// <item>Users in <see cref="Unlockers"/> have the Unlocker permission; users in <see cref="MissingUsers"/> don't exist.</item>
/// </list>
/// </summary>
internal sealed class ContentLockServiceFixture
{
    public required ContentLockService Service { get; init; }
    public required IUmbracoDatabase Database { get; init; }
    public required IScope OuterScope { get; init; }
    public required IEventAggregator Events { get; init; }
    public required IAuditService Audit { get; init; }
    public required ContentLockOptions Options { get; init; }
    public required List<ContentLocks> Rows { get; init; }
    public required HashSet<Guid> MissingPages { get; init; }
    public required HashSet<Guid> Unlockers { get; init; }
    public required HashSet<Guid> CannotLock { get; init; }
    public required HashSet<Guid> MissingUsers { get; init; }

    public void HasLock(Guid contentKey, Guid userKey, int minutesAgo = 1) => Rows.Add(new ContentLocks
    {
        ContentKey = contentKey,
        UserKey = userKey,
        LockedAtDate = DateTime.Now.AddMinutes(-minutesAgo),
    });

    public static ContentLockServiceFixture Create(int maxLocksPerUser = 0,
        ContentLockOptions.LockLimitBehaviour whenLimitReached = ContentLockOptions.LockLimitBehaviour.Reject)
    {
        var rows = new List<ContentLocks>();
        var missingPages = new HashSet<Guid>();
        var unlockers = new HashSet<Guid>();
        var cannotLock = new HashSet<Guid>();
        var missingUsers = new HashSet<Guid>();

        var database = Substitute.For<IUmbracoDatabase>();
        database.SingleOrDefaultById<ContentLocks>(Arg.Any<object>())
            .Returns(ci => rows.SingleOrDefault(r => r.ContentKey == (Guid)ci[0]));
        database.Fetch<ContentLocks>().Returns(_ => rows.ToList());

        var innerScope = Substitute.For<IScope>();
        innerScope.Database.Returns(database);
        var outerScope = Substitute.For<IScope>();
        outerScope.Database.Returns(database);

        var scopeProvider = Substitute.For<IScopeProvider>();
        scopeProvider.CreateScope(Arg.Any<IsolationLevel>(), Arg.Any<RepositoryCacheMode>(), Arg.Any<IEventDispatcher?>(),
                Arg.Any<IScopedNotificationPublisher?>(), Arg.Any<bool?>(), Arg.Any<bool>(), true)
            .Returns(innerScope);
        scopeProvider.CreateScope(Arg.Any<IsolationLevel>(), Arg.Any<RepositoryCacheMode>(), Arg.Any<IEventDispatcher?>(),
                Arg.Any<IScopedNotificationPublisher?>(), Arg.Any<bool?>(), Arg.Any<bool>(), false)
            .Returns(outerScope);

        var entities = Substitute.For<IEntityService>();
        entities.Get(Arg.Any<Guid>(), UmbracoObjectTypes.Document).Returns(ci =>
        {
            if (missingPages.Contains((Guid)ci[0])) return null;

            var page = Substitute.For<IDocumentEntitySlim>();
            page.Name.Returns(ci[0].ToString());
            page.ContentTypeAlias.Returns("page");
            return page;
        });

        var users = Substitute.For<IUserService>();
        users.GetAsync(Arg.Any<Guid>()).Returns(ci =>
        {
            var key = (Guid)ci[0];
            if (missingUsers.Contains(key)) return null;
            var user = Substitute.For<IUser>();
            user.Key.Returns(key);
            user.Name.Returns($"User {key}");
            var group = Substitute.For<IReadOnlyUserGroup>();
            var permissions = new HashSet<string>();
            if (cannotLock.Contains(key) is false) permissions.Add(Constants.LockPermission);
            if (unlockers.Contains(key)) permissions.Add(Constants.Permission);
            group.Permissions.Returns(permissions);
            user.Groups.Returns([group]);
            return user;
        });

        var options = new ContentLockOptions
        {
            LockLimit = new() { MaxLocksPerUser = maxLocksPerUser, WhenLimitReached = whenLimitReached },
        };
        var optionsMonitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
        optionsMonitor.CurrentValue.Returns(_ => options);

        var events = Substitute.For<IEventAggregator>();
        var audit = Substitute.For<IAuditService>();

        var service = new ContentLockService(
            NullLogger<ContentLockService>.Instance,
            scopeProvider,
            users,
            audit,
            Substitute.For<IUserIdKeyResolver>(),
            Substitute.For<IIdKeyMap>(),
            entities,
            events,
            optionsMonitor);

        return new ContentLockServiceFixture
        {
            Service = service,
            Database = database,
            OuterScope = outerScope,
            Events = events,
            Audit = audit,
            Options = options,
            Rows = rows,
            MissingPages = missingPages,
            Unlockers = unlockers,
            CannotLock = cannotLock,
            MissingUsers = missingUsers,
        };
    }
}
