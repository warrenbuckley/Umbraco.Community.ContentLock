using ContentLock.Interfaces;
using ContentLock.Models;
using ContentLock.Options;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Core.Strings;
using Xunit;

namespace ContentLock.Tests.Integration;

/// <summary>
/// #198: Umbraco also sends a ContentPublishedNotification for pages nobody published: the pages moved by a sort, and the
/// published descendants of a page that goes back online. With UnlockOnPublish on, that must not release a lock held
/// by the page's last publisher.
/// </summary>
public class UnlockOnPublishTests : IClassFixture<ContentLockSiteFactory>
{
    // IContentService still takes user ids, not keys
#pragma warning disable CS0618 // Type or member is obsolete
    private const int EditorId = Umbraco.Cms.Core.Constants.Security.SuperUserId;
#pragma warning restore CS0618
    private static readonly Guid EditorKey = Umbraco.Cms.Core.Constants.Security.SuperUserKey;

    private readonly ContentLockSiteFactory _site;

    public UnlockOnPublishTests(ContentLockSiteFactory site) => _site = site;

    [Fact]
    public async Task Sorting_keeps_the_lock_of_the_editor_who_last_published_the_page()
    {
        var services = await StartWithUnlockOnPublishAsync();
        var contentService = services.GetRequiredService<IContentService>();
        var (page, sibling) = await CreateTwoPublishedPagesAsync(services);
        var someoneElse = await UserIdAsync(services, "emma@hackmakedo.com");

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page.Key, EditorKey)).Outcome.Should().Be(LockContentOutcome.Locked);

        // Someone else swaps the two pages
        contentService.Sort([sibling.Id, page.Id], someoneElse).Success.Should().BeTrue();
        contentService.GetById(page.Key)!.SortOrder.Should().Be(1, "the locked page must really have moved");

        var lockNow = await contentLockService.GetLockInfoAsync(page.Key, EditorKey);
        lockNow.IsLocked.Should().BeTrue("sorting doesn't publish the page, so it must not release the lock");
        lockNow.LockedByKey.Should().Be(EditorKey);
    }

    [Fact]
    public async Task Publishing_an_unpublished_parent_keeps_the_locks_on_its_published_descendants()
    {
        var services = await StartWithUnlockOnPublishAsync();
        var contentService = services.GetRequiredService<IContentService>();
        var (page, _) = await CreateTwoPublishedPagesAsync(services);
        var someoneElse = await UserIdAsync(services, "emma@hackmakedo.com");
        contentService.Unpublish(contentService.GetById(page.ParentId)!, "*", someoneElse).Success.Should().BeTrue();

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page.Key, EditorKey)).Outcome.Should().Be(LockContentOutcome.Locked);

        // Someone else publishes only the parent, which puts the page back online too
        contentService.Publish(contentService.GetById(page.ParentId)!, ["*"], someoneElse).Success.Should().BeTrue();

        (await contentLockService.GetLockInfoAsync(page.Key, EditorKey)).IsLocked.Should().BeTrue(
            "the page itself wasn't published, so its lock must not be released");
    }

    /// <summary>Shows that the tests above have UnlockOnPublish working, so they can't pass just because the option is off.</summary>
    [Fact]
    public async Task Publishing_releases_the_lock_of_the_editor_who_published_the_page()
    {
        var services = await StartWithUnlockOnPublishAsync();
        var contentService = services.GetRequiredService<IContentService>();
        var (page, _) = await CreateTwoPublishedPagesAsync(services);

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page.Key, EditorKey)).Outcome.Should().Be(LockContentOutcome.Locked);

        contentService.Publish(contentService.GetById(page.Key)!, ["*"], EditorId).Success.Should().BeTrue();

        (await contentLockService.GetLockInfoAsync(page.Key, EditorKey)).IsLocked.Should().BeFalse();
    }

    [Fact]
    public async Task Publishing_with_descendants_releases_the_locks_of_the_editor_who_published_them()
    {
        var services = await StartWithUnlockOnPublishAsync();
        var contentService = services.GetRequiredService<IContentService>();
        var (page, _) = await CreateTwoPublishedPagesAsync(services);

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page.Key, EditorKey)).Outcome.Should().Be(LockContentOutcome.Locked);

        var results = contentService.PublishBranch(
            contentService.GetById(page.ParentId)!, PublishBranchFilter.ForceRepublish, ["*"], EditorId);
        results.Should().HaveCount(3).And.OnlyContain(result => result.Success);

        (await contentLockService.GetLockInfoAsync(page.Key, EditorKey)).IsLocked.Should().BeFalse();
    }

    [Fact]
    public async Task Scheduled_publishing_releases_the_lock_of_the_editor_who_last_saved_the_page()
    {
        var services = await StartWithUnlockOnPublishAsync();
        var contentService = services.GetRequiredService<IContentService>();
        var (page, _) = await CreateTwoPublishedPagesAsync(services);

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page.Key, EditorKey)).Outcome.Should().Be(LockContentOutcome.Locked);

        var due = DateTime.UtcNow.AddHours(1);
        contentService.PersistContentSchedule(contentService.GetById(page.Key)!, ContentScheduleCollection.CreateWithEntry(due, null));
        contentService.PerformScheduledPublish(due.AddMinutes(1)).Should().ContainSingle().Which.Success.Should().BeTrue();

        (await contentLockService.GetLockInfoAsync(page.Key, EditorKey)).IsLocked.Should().BeFalse();
    }

    private async Task<IServiceProvider> StartWithUnlockOnPublishAsync()
    {
        var services = await _site.StartAsync();
        services.GetRequiredService<IOptionsMonitor<ContentLockOptions>>().CurrentValue.UnlockOnPublish = true;
        return services;
    }

    /// <summary>Creates a folder with two pages in it, both last published by the editor.</summary>
    private static async Task<(IContent Page, IContent Sibling)> CreateTwoPublishedPagesAsync(IServiceProvider services)
    {
        var contentService = services.GetRequiredService<IContentService>();
        var contentTypeService = services.GetRequiredService<IContentTypeService>();

        // No properties, so nothing can fail validation when publishing
        const string alias = "sortTestPage";
        if (contentTypeService.Get(alias) is null)
        {
            (await contentTypeService.CreateAsync(new ContentType(services.GetRequiredService<IShortStringHelper>(), Umbraco.Cms.Core.Constants.System.Root)
            {
                Alias = alias,
                Name = "Sort test page",
            }, EditorKey)).Success.Should().BeTrue();
        }

        var folder = CreatePublished("Sort test folder", Umbraco.Cms.Core.Constants.System.Root);
        return (CreatePublished("Page", folder.Id), CreatePublished("Sibling", folder.Id));

        IContent CreatePublished(string name, int parentId)
        {
            var content = contentService.Create(name, parentId, alias, EditorId);
            contentService.Save(content, EditorId).Success.Should().BeTrue();
            contentService.Publish(content, ["*"], EditorId).Success.Should().BeTrue();
            return content;
        }
    }

    private static async Task<int> UserIdAsync(IServiceProvider services, string email)
    {
        // The E2E project's migration creates the test users; it may finish just after ContentLock's
        var userService = services.GetRequiredService<IUserService>();
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            if (userService.GetByEmail(email) is { } user)
            {
                return user.Id;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, $"the E2E test user {email} should exist");
            await Task.Delay(250);
        }
    }
}
