using System.Diagnostics;
using ContentLock.Interfaces;
using ContentLock.Models;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Services;
using Xunit;

namespace ContentLock.Tests.Integration;

/// <summary>
/// #183: on SQLite, a lock reads the existing lock and then writes. Without a write lock taken first, the write fails
/// with SQLITE_BUSY_SNAPSHOT if another connection commits in between, after waiting for the whole busy timeout
/// (and Umbraco 17 before 17.10 retries that for minutes).
/// </summary>
public class ConcurrentLockTests : IClassFixture<ContentLockSiteFactory>
{
    private const int Editors = 8;

    // Generous: correct code takes milliseconds. The site's SQLite busy timeout is 2 s (see ContentLockSiteFactory).
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private static readonly Guid SuperUserKey = Umbraco.Cms.Core.Constants.Security.SuperUserKey;

    private readonly ContentLockSiteFactory _site;

    public ConcurrentLockTests(ContentLockSiteFactory site) => _site = site;

    [Fact]
    public async Task Editors_locking_different_pages_at_the_same_moment_all_get_their_lock_promptly()
    {
        var services = await StartWithNoLocksAsync();
        var pages = Pages(services, Editors);

        var attempts = await AllAtOnceAsync(services, pages.Select(page => (Func<IContentLockService, Task<string>>)(async service =>
            (await service.TryLockContentAsync(page, SuperUserKey)).Outcome.ToString())));

        attempts.Select(a => a.Outcome).Should().AllBeEquivalentTo(nameof(LockContentOutcome.Locked));
        attempts.Max(a => a.Milliseconds).Should().BeLessThan(1500, "a lock shouldn't wait for SQLite's busy timeout");
    }

    [Fact]
    public async Task A_bulk_unlock_while_editors_lock_other_pages_finishes_promptly()
    {
        var services = await StartWithNoLocksAsync();
        var pages = Pages(services, Editors + 4);
        var toBulkUnlock = pages.Take(4).ToArray();
        var toLock = pages.Skip(4).ToArray();

        using var setupScope = services.CreateScope();
        var contentLockService = setupScope.ServiceProvider.GetRequiredService<IContentLockService>();
        foreach (var page in toBulkUnlock)
        {
            (await contentLockService.TryLockContentAsync(page, SuperUserKey)).Outcome.Should().Be(LockContentOutcome.Locked);
        }

        // An admin bulk unlocks from the dashboard while editors lock other pages
        var work = toLock.Select(page => (Func<IContentLockService, Task<string>>)(async service =>
                (await service.TryLockContentAsync(page, SuperUserKey)).Outcome.ToString()))
            .Prepend(async service => (await service.TryBulkUnlockAsync(toBulkUnlock, SuperUserKey)).Outcome.ToString());

        var attempts = await AllAtOnceAsync(services, work);

        attempts[0].Outcome.Should().Be(nameof(BulkUnlockOutcome.Unlocked));
        attempts.Skip(1).Select(a => a.Outcome).Should().AllBeEquivalentTo(nameof(LockContentOutcome.Locked));
        attempts.Max(a => a.Milliseconds).Should().BeLessThan(1500, "no request should wait for SQLite's busy timeout");
    }

    [Fact]
    public async Task An_editor_releasing_their_own_lock_never_removes_a_lock_someone_else_has_just_taken()
    {
        var services = await StartWithNoLocksAsync();
        var page = Pages(services, 1)[0];
        var editorA = await UserKeyAsync(services, "restricted@hackmakedo.com"); // Editors: Lock, no Unlocker
        var editorB = await UserKeyAsync(services, "emma@hackmakedo.com");

        using var scope = services.CreateScope();
        var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
        (await contentLockService.TryLockContentAsync(page, editorA)).Outcome.Should().Be(LockContentOutcome.Locked);

        // Editor A clicks Unlock. The test holds A's request just after it has read who holds the lock.
        var pause = new UserLookupPause();
        Task<UnlockContentOutcome> editorAUnlocks;
        Task<(UnlockContentOutcome Admin, LockContentOutcome EditorB)> adminUnlocksThenEditorBLocks;
        using (ExecutionContext.SuppressFlow())
        {
            editorAUnlocks = Task.Run(async () =>
            {
                using var requestScope = services.CreateScope();
                pause.ArmForThisRequest();
                return (await requestScope.ServiceProvider.GetRequiredService<IContentLockService>().TryUnlockContentAsync(page, editorA)).Outcome;
            });
        }

        await pause.Paused.Task.WaitAsync(Deadline);

        // Meanwhile an admin unlocks the page and Editor B locks it
        using (ExecutionContext.SuppressFlow())
        {
            adminUnlocksThenEditorBLocks = Task.Run(async () =>
            {
                using var requestScope = services.CreateScope();
                var service = requestScope.ServiceProvider.GetRequiredService<IContentLockService>();
                var admin = (await service.TryUnlockContentAsync(page, SuperUserKey)).Outcome;
                var editorBLock = (await service.TryLockContentAsync(page, editorB)).Outcome;
                return (admin, editorBLock);
            });
        }

        // If A's check and delete aren't one step, the admin and B finish now, inside A's gap. If they are,
        // the admin waits for A, so give up waiting after a second (below SQLite's 2 s busy timeout).
        await Task.WhenAny(adminUnlocksThenEditorBLocks, Task.Delay(TimeSpan.FromSeconds(1)));
        pause.Release.SetResult();

        var editorAOutcome = await editorAUnlocks.WaitAsync(Deadline);
        var (adminOutcome, editorBOutcome) = await adminUnlocksThenEditorBLocks.WaitAsync(Deadline);

        // In any order the database runs them, Editor B's lock is the last change, so B must still hold the page
        editorBOutcome.Should().Be(LockContentOutcome.Locked);
        var lockNow = await contentLockService.GetLockInfoAsync(page, editorB);
        lockNow.IsLocked.Should().BeTrue(
            $"Editor B's lock must survive (Editor A's unlock: {editorAOutcome}, the admin's unlock: {adminOutcome})");
        lockNow.LockedByKey.Should().Be(editorB);
    }

    private static async Task<Guid> UserKeyAsync(IServiceProvider services, string email)
    {
        // The E2E project's migration creates the test users; it may finish just after ContentLock's
        var userService = services.GetRequiredService<IUserService>();
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            if (userService.GetByEmail(email) is { } user)
            {
                return user.Key;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, $"the E2E test user {email} should exist");
            await Task.Delay(250);
        }
    }

    private async Task<IServiceProvider> StartWithNoLocksAsync()
    {
        var services = await _site.StartAsync();

        // The tests share one site, so start each from no locks
        using var setupScope = services.CreateScope();
        var contentLockService = setupScope.ServiceProvider.GetRequiredService<IContentLockService>();
        var locked = (await contentLockService.GetLockOverviewAsync()).Items.Select(i => i.Key).ToArray();
        if (locked.Length > 0)
        {
            (await contentLockService.TryBulkUnlockAsync(locked, SuperUserKey)).Outcome.Should().Be(BulkUnlockOutcome.Unlocked);
        }

        return services;
    }

    private static Guid[] Pages(IServiceProvider services, int count)
    {
        var pages = services.GetRequiredService<IEntityService>()
            .GetAll(UmbracoObjectTypes.Document)
            .Select(e => e.Key)
            .Take(count)
            .ToArray();
        pages.Should().HaveCount(count, "the Clean starter kit creates enough pages");
        return pages;
    }

    /// <summary>
    /// Runs each piece of work like a separate request, all starting at the same moment, and waits up to the deadline.
    /// Fails the test if any is still running at the deadline, or threw.
    /// </summary>
    private static async Task<Attempt[]> AllAtOnceAsync(IServiceProvider services, IEnumerable<Func<IContentLockService, Task<string>>> work)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Each request gets its own DI scope, and no ambient Umbraco scope shared with the others (SuppressFlow).
        // They all wait at the gate, so they start at the same moment.
        Task<Attempt>[] requests;
        using (ExecutionContext.SuppressFlow())
        {
            requests = work.Select(run => Task.Run(async () =>
            {
                using var scope = services.CreateScope();
                var contentLockService = scope.ServiceProvider.GetRequiredService<IContentLockService>();
                await gate.Task;
                var timer = Stopwatch.StartNew();
                try
                {
                    return new Attempt(await run(contentLockService), null, timer.ElapsedMilliseconds);
                }
                catch (Exception e)
                {
                    return new Attempt(null, $"{e.GetType().Name}: {e.Message}", timer.ElapsedMilliseconds);
                }
            })).ToArray();
        }

        gate.SetResult();
        await Task.WhenAny(Task.WhenAll(requests), Task.Delay(Deadline));

        requests.Count(t => t.IsCompleted is false).Should().Be(0, $"every request should finish well within {Deadline.TotalSeconds} s");
        var attempts = requests.Select(t => t.Result).ToArray();
        attempts.Where(a => a.Error is not null).Select(a => a.Error).Should().BeEmpty();
        return attempts;
    }

    private sealed record Attempt(string? Outcome, string? Error, long Milliseconds);
}
