using ContentLock.Interfaces;
using ContentLock.Models;
using ContentLock.Options;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Umbraco.Cms.Infrastructure.BackgroundJobs;
using Xunit;

namespace ContentLock.Tests.Integration;

/// <summary>#193: a lock is enforced on the server, whichever way the content is changed.</summary>
public partial class LockEnforcementTests : IClassFixture<ContentLockSiteFactory>
{
    // IContentService still takes user ids, not keys
#pragma warning disable CS0618 // Type or member is obsolete
    private const int SuperUserId = Umbraco.Cms.Core.Constants.Security.SuperUserId;
#pragma warning restore CS0618
    private static readonly Guid SuperUserKey = Umbraco.Cms.Core.Constants.Security.SuperUserKey;

    private readonly ContentLockSiteFactory _site;

    public LockEnforcementTests(ContentLockSiteFactory site) => _site = site;

    public enum Change { Save, Publish, Unpublish, Move, RollBack, Trash, Delete }

    public static TheoryData<Change> AllChanges => new(Enum.GetValues<Change>());

    // ── Who a lock stops ────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task The_lock_holder_can_make_every_change(Change change)
    {
        var site = await StartAsync();
        var page = site.CreatePage();
        await site.LockAsync(page, site.Holder);

        var result = await site.AsAsync(site.Holder, () => site.Make(change, page));

        result.Success.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task Another_user_cannot_make_any_change_and_is_told_who_holds_the_lock(Change change)
    {
        var site = await StartAsync();
        var page = site.CreatePage();
        await site.LockAsync(page, site.Holder);
        var before = site.Reload(page);

        // Has the Unlocker permission, which doesn't help: they have to unlock the page first
        var result = await site.AsAsync(site.Other, () => site.Make(change, page));

        result.Success.Should().BeFalse();
        result.Messages.Should().ContainSingle(x => x.MessageType == EventMessageType.Error)
            .Which.Message.Should().Contain($"'{page.Name}' is locked by {site.Holder.Name}");
        site.Reload(page).Should().BeEquivalentTo(before, "nothing about the page may have changed");
        (await site.IsLockedAsync(page)).Should().BeTrue();
    }

    [Theory]
    [InlineData(Change.Save, true)]
    [InlineData(Change.Publish, true)]
    [InlineData(Change.Unpublish, true)]
    [InlineData(Change.Move, true)]
    [InlineData(Change.RollBack, true)]
    [InlineData(Change.Trash, false)]
    [InlineData(Change.Delete, false)]
    public async Task Code_with_no_signed_in_user_can_only_not_remove_a_locked_page(Change change, bool allowed)
    {
        var site = await StartAsync();
        var page = site.CreatePage();
        await site.LockAsync(page, site.Holder);

        site.Make(change, page).Success.Should().Be(allowed);

        (await site.IsLockedAsync(page)).Should().BeTrue();
    }

    // ── Settings ────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task BlockBackgroundCode_stops_code_with_no_signed_in_user(Change change)
    {
        var site = await StartAsync(enforcement => enforcement.BlockBackgroundCode = true);
        var page = site.CreatePage();
        await site.LockAsync(page, site.Holder);

        site.Make(change, page).Success.Should().BeFalse();
    }

    [Theory]
    [InlineData(Change.Save, true)]
    [InlineData(Change.Publish, true)]
    [InlineData(Change.Unpublish, true)]
    [InlineData(Change.Move, true)]
    [InlineData(Change.RollBack, true)]
    [InlineData(Change.Trash, false)]
    [InlineData(Change.Delete, false)]
    public async Task With_enforcement_off_a_lock_only_stops_the_page_being_removed(Change change, bool allowed)
    {
        var site = await StartAsync(enforcement => enforcement.Enable = false);
        var page = site.CreatePage();
        await site.LockAsync(page, site.Holder);

        (await site.AsAsync(site.Other, () => site.Make(change, page))).Success.Should().Be(allowed);
    }

    // ── A locked page below the one being changed ───────────────────────────

    [Theory]
    [InlineData(Change.Move)]
    [InlineData(Change.Trash)]
    [InlineData(Change.Delete)]
    public async Task Moving_or_removing_a_page_is_stopped_by_a_lock_anywhere_below_it(Change change)
    {
        var site = await StartAsync();
        var top = site.CreatePage();
        var locked = site.CreatePage(site.CreatePage(top));
        await site.LockAsync(locked, site.Holder);
        await site.LockAsync(top, site.Other);

        var result = await site.AsAsync(site.Other, () => site.Make(change, top));

        result.Success.Should().BeFalse();
        result.Messages.Should().ContainSingle().Which.Message.Should().Contain($"'{locked.Name}' is locked by {site.Holder.Name}");
        site.Reload(top).ParentId.Should().Be(top.ParentId);
        (await site.IsLockedAsync(top)).Should().BeTrue("nothing was removed, so the user keeps their own lock");
    }

    [Fact]
    public async Task A_lock_on_a_page_next_to_it_does_not_stop_a_move()
    {
        var site = await StartAsync();
        var parent = site.CreatePage();
        var (page, sibling) = (site.CreatePage(parent), site.CreatePage(parent));
        await site.LockAsync(sibling, site.Holder);
        await site.LockAsync(parent, site.Holder);

        (await site.AsAsync(site.Other, () => site.Make(Change.Move, page))).Success.Should().BeTrue();
    }

    [Theory]
    [InlineData(Change.Trash)]
    [InlineData(Change.Delete)]
    public async Task Removing_a_page_releases_the_users_own_locks_below_it(Change change)
    {
        var site = await StartAsync();
        var top = site.CreatePage();
        var child = site.CreatePage(top);
        await site.LockAsync(child, site.Holder);

        (await site.AsAsync(site.Holder, () => site.Make(change, top))).Success.Should().BeTrue();

        (await site.IsLockedAsync(child)).Should().BeFalse();
    }

    [Fact]
    public async Task Unpublishing_a_page_above_a_locked_one_is_allowed_with_a_warning()
    {
        var site = await StartAsync();
        var parent = site.CreatePage();
        var locked = site.CreatePage(parent);
        await site.LockAsync(locked, site.Holder);

        var result = await site.AsAsync(site.Other, () => site.Make(Change.Unpublish, parent));

        result.Success.Should().BeTrue();
        result.Messages.Should().ContainSingle(x => x.MessageType == EventMessageType.Warning)
            .Which.Message.Should().Contain($"'{locked.Name}' is locked by {site.Holder.Name}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Publishing_with_descendants_skips_locked_pages_and_publishes_the_rest(bool inBackground)
    {
        var site = await StartAsync();
        var parent = site.CreatePage();
        var (locked, free) = (site.CreatePage(parent), site.CreatePage(parent));
        var belowLocked = site.CreatePage(locked);
        await site.LockAsync(locked, site.Holder);
        foreach (var page in new[] { parent, locked, free, belowLocked })
        {
            site.Content.Save(Renamed(site.Reload(page)), SuperUserId).Success.Should().BeTrue();
        }

        // In the background there is no HttpContext, so this is only stopped if we remember who started it
        var publishing = site.Services.GetRequiredService<IContentPublishingService>();
        var result = await site.AsAsync(site.Other, () => publishing.PublishBranchAsync(
            parent.Key, ["*"], PublishBranchFilter.Default, site.Other.Key, useBackgroundThread: inBackground));
        if (result.Result.AcceptedTaskId is { } taskId)
        {
            await WaitUntilAsync(async () => await publishing.IsPublishingBranchAsync(taskId) is false);
            result = await publishing.GetPublishBranchResultAsync(taskId);
        }

        result.Result.SucceededItems.Select(x => x.Key).Should().BeEquivalentTo([parent.Key, free.Key]);
        result.Result.FailedItems.Select(x => x.Key).Should().BeEquivalentTo([locked.Key]);
        site.HasUnpublishedChanges(parent).Should().BeFalse();
        site.HasUnpublishedChanges(free).Should().BeFalse();
        site.HasUnpublishedChanges(locked).Should().BeTrue();
        site.HasUnpublishedChanges(belowLocked).Should().BeTrue("Umbraco leaves out everything below a page it couldn't publish");
        (await site.IsLockedAsync(locked)).Should().BeTrue();
    }

    // ── What a lock doesn't stop ────────────────────────────────────────────

    [Fact]
    public async Task Sorting_is_allowed_and_keeps_the_lock_but_does_not_open_the_page_up()
    {
        var site = await StartAsync();
        var parent = site.CreatePage();
        var (locked, sibling) = (site.CreatePage(parent), site.CreatePage(parent));
        await site.LockAsync(locked, site.Holder);

        // The same instances are used again below, as a sort is recognised by instance
        IContent[] sorted = [site.Reload(sibling), site.Reload(locked)];
        (await site.AsAsync(site.Other, () => site.Content.Sort(sorted, site.Other.Id))).Success.Should().BeTrue();

        site.Reload(locked).SortOrder.Should().Be(1);
        (await site.IsLockedAsync(locked)).Should().BeTrue();
        (await site.AsAsync(site.Other, () => site.Content.Save(sorted[1], site.Other.Id))).Success.Should().BeFalse();
    }

    [Fact]
    public async Task Copying_a_locked_page_and_creating_a_page_below_it_are_allowed()
    {
        var site = await StartAsync();
        var locked = site.CreatePage();
        await site.LockAsync(locked, site.Holder);

        var copy = await site.AsAsync(site.Other, () => site.Content.Copy(site.Reload(locked), site.Elsewhere.Id, false, site.Other.Id));
        copy.Should().NotBeNull();

        var child = site.Content.Create("Child", locked.Id, locked.ContentType.Alias, site.Other.Id);
        (await site.AsAsync(site.Other, () => site.Content.Save(child, site.Other.Id))).Success.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scheduled_publishing_and_unpublishing_of_a_locked_page_still_work(bool blockBackgroundCode)
    {
        var site = await StartAsync(enforcement => enforcement.BlockBackgroundCode = blockBackgroundCode);
        var (toPublish, toUnpublish) = (site.CreatePage(), site.CreatePage());
        site.Content.Save(Renamed(site.Reload(toPublish)), SuperUserId).Success.Should().BeTrue();
        var due = DateTime.UtcNow.AddMinutes(-1);
        site.Content.PersistContentSchedule(site.Reload(toPublish), ContentScheduleCollection.CreateWithEntry(due, null));
        site.Content.PersistContentSchedule(site.Reload(toUnpublish), ContentScheduleCollection.CreateWithEntry(null, due));
        await site.LockAsync(toPublish, site.Holder);
        await site.LockAsync(toUnpublish, site.Holder);

        // Umbraco's own job, as only that marks the work as scheduled
        await site.Services.GetServices<IDistributedBackgroundJob>().Single(x => x.Name == "ScheduledPublishingJob").ExecuteAsync();

        site.HasUnpublishedChanges(toPublish).Should().BeFalse();
        site.Reload(toUnpublish).Published.Should().BeFalse();
    }

    /// <summary>Newer Umbraco versions have more members on the job than the version ContentLock compiles against.</summary>
    [Fact]
    public async Task The_scheduled_publishing_job_keeps_its_own_settings()
    {
        var site = await StartAsync();
        var settings = site.Services.GetRequiredService<IOptionsMonitor<ScheduledPublishingSettings>>().CurrentValue;
        settings.AlignToClock.Should().BeFalse("it's the default, so only the real job can say true below");
        settings.AlignToClock = true;

        var job = site.Services.GetServices<IDistributedBackgroundJob>().Single(x => x.Name == "ScheduledPublishingJob");

        job.Period.Should().Be(TimeSpan.FromMinutes(1));
        job.AlignToClock.Should().BeTrue();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private async Task<Site> StartAsync(Action<ContentLockOptions.EnforcementOptions>? configure = null)
    {
        var services = await _site.StartAsync();

        // The site is shared by the tests in this class, so start from the defaults
        var enforcement = new ContentLockOptions.EnforcementOptions();
        configure?.Invoke(enforcement);
        services.GetRequiredService<IOptionsMonitor<ContentLockOptions>>().CurrentValue.Enforcement = enforcement;

        // The E2E project's migration creates the test users; it may finish just after ContentLock's
        var users = services.GetRequiredService<IUserService>();
        await WaitUntilAsync(() => Task.FromResult(
            users.GetByEmail("restricted@hackmakedo.com") is not null && users.GetByEmail("emma@hackmakedo.com") is not null));

        return await Site.CreateAsync(
            services, holder: users.GetByEmail("restricted@hackmakedo.com")!, other: (await users.GetAsync(SuperUserKey))!);
    }

    private static IContent Renamed(IContent content)
    {
        content.Name += " (edited)";
        return content;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (await condition() is false)
        {
            DateTime.UtcNow.Should().BeBefore(deadline, "it should happen within a minute");
            await Task.Delay(100);
        }
    }

    private sealed record ChangeResult(bool Success, IReadOnlyList<EventMessage> Messages);

    private sealed class Site
    {
        private const string PageType = "enforcementTestPage";
        private int _pages;

        public required IServiceProvider Services { get; init; }
        public required IContentService Content { get; init; }

        /// <summary>Holds the locks. Doesn't have the Unlocker permission.</summary>
        public required IUser Holder { get; init; }

        /// <summary>Administrator, with the Unlocker permission.</summary>
        public required IUser Other { get; init; }

        /// <summary>A page to move and copy to.</summary>
        public IContent Elsewhere { get; private set; } = null!;

        public static async Task<Site> CreateAsync(IServiceProvider services, IUser holder, IUser other)
        {
            // No properties, so nothing can fail validation when publishing
            var contentTypes = services.GetRequiredService<IContentTypeService>();
            if (contentTypes.Get(PageType) is null)
            {
                var type = new ContentType(services.GetRequiredService<IShortStringHelper>(), Umbraco.Cms.Core.Constants.System.Root)
                {
                    Alias = PageType,
                    Name = "Enforcement test page",
                    AllowedAsRoot = true,
                };
                (await contentTypes.CreateAsync(type, SuperUserKey)).Success.Should().BeTrue();

                // The Management API checks this when moving. The type has to exist before it can allow itself.
                type.AllowedContentTypes = [new ContentTypeSort(type.Key, 0, type.Alias)];
                (await contentTypes.UpdateAsync(type, SuperUserKey)).Success.Should().BeTrue();
            }

            var site = new Site
            {
                Services = services,
                Content = services.GetRequiredService<IContentService>(),
                Holder = holder,
                Other = other,
            };
            site.Elsewhere = site.CreatePage();
            return site;
        }

        /// <summary>Creates a published page that also has an older version to roll back to.</summary>
        public IContent CreatePage(IContent? parent = null)
        {
            var page = Content.Create(
                $"Page {++_pages}", parent?.Id ?? Umbraco.Cms.Core.Constants.System.Root, PageType, SuperUserId);
            for (var i = 0; i < 2; i++)
            {
                Content.Save(page, SuperUserId).Success.Should().BeTrue();
                Content.Publish(page, ["*"], SuperUserId).Success.Should().BeTrue();
            }

            return page;
        }

        public IContent Reload(IContent page) => Content.GetById(page.Key)!;

        public bool HasUnpublishedChanges(IContent page) => Reload(page).Edited;

        public ChangeResult Make(Change change, IContent page)
        {
            var content = Reload(page);
            switch (change)
            {
                case Change.Publish:
                    return From(Content.Publish(content, ["*"], SuperUserId));
                case Change.Unpublish:
                    return From(Content.Unpublish(content, "*", SuperUserId));
                case Change.Save:
                    return From(Content.Save(Renamed(content), SuperUserId));
                case Change.Move:
                    return From(Content.Move(content, Elsewhere.Id, SuperUserId));
                case Change.RollBack:
                    var oldest = Content.GetVersionsSlim(content.Id, 0, 100).Last();
                    oldest.VersionId.Should().NotBe(content.VersionId);
                    return From(Content.Rollback(content.Id, oldest.VersionId, "*", SuperUserId));
                case Change.Trash:
                    return From(Content.MoveToRecycleBin(content, SuperUserId));
                case Change.Delete:
                    return From(Content.Delete(content, SuperUserId));
                default:
                    throw new ArgumentOutOfRangeException(nameof(change));
            }

            static ChangeResult From<T>(OperationResult<T> result) where T : struct
                => new(result.Success, result.EventMessages!.GetAll().ToList());
        }

        public Task<T> AsAsync<T>(IUser user, Func<T> action) => AsAsync(user, () => Task.FromResult(action()));

        public Task<T> AsAsync<T>(IUser user, Func<Task<T>> action) => SignedInUser.RunAsAsync(Services, user, action);

        public async Task LockAsync(IContent page, IUser user)
        {
            await using var scope = Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<IContentLockService>().TryLockContentAsync(page.Key, user.Key))
                .Outcome.Should().Be(LockContentOutcome.Locked);
        }

        public async Task<bool> IsLockedAsync(IContent page)
        {
            await using var scope = Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<IContentLockService>().GetLockInfoAsync(page.Key, SuperUserKey)).IsLocked;
        }
    }
}
