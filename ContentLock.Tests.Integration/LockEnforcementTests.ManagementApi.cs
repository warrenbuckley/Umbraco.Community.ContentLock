using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Xunit;

namespace ContentLock.Tests.Integration;

/// <summary>
/// The same rules through real Management API requests. The requests are made by Umbraco API users that sign in with
/// client credentials, like the Umbraco Developer MCP server and other integrations do.
/// </summary>
public partial class LockEnforcementTests
{
    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task Management_API_lets_the_lock_holder_make_every_change(Change change)
    {
        var site = await StartAsync();
        var holder = await ApiUser.SignInAsync(_site, "Api Holder");
        var page = site.CreatePage();
        await site.LockAsync(page, holder.User);

        var response = await holder.MakeAsync(change, page, site);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(AllChanges))]
    public async Task Management_API_refuses_every_change_by_another_user_and_says_who_holds_the_lock(Change change)
    {
        var site = await StartAsync();
        var holder = await ApiUser.SignInAsync(_site, "Api Holder");
        var other = await ApiUser.SignInAsync(_site, "Api Other");
        var page = site.CreatePage();
        await site.LockAsync(page, holder.User);
        var before = site.Reload(page);

        var response = await other.MakeAsync(change, page, site);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadNotifications(response).Should().ContainSingle()
            .Which.Should().Contain($"'{page.Name}' is locked by Api Holder");
        site.Reload(page).Should().BeEquivalentTo(before, "nothing about the page may have changed");
        (await site.IsLockedAsync(page)).Should().BeTrue();
    }

    [Fact]
    public async Task Management_API_refuses_to_move_a_page_with_a_locked_page_below_it()
    {
        var site = await StartAsync();
        var other = await ApiUser.SignInAsync(_site, "Api Other");
        var parent = site.CreatePage();
        var locked = site.CreatePage(parent);
        await site.LockAsync(locked, site.Holder);

        var response = await other.MakeAsync(Change.Move, parent, site);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ReadNotifications(response).Should().ContainSingle().Which.Should().Contain($"'{locked.Name}' is locked by {site.Holder.Name}");
    }

    [Fact]
    public async Task Management_API_allows_sorting_a_locked_page()
    {
        var site = await StartAsync();
        var other = await ApiUser.SignInAsync(_site, "Api Other");
        var parent = site.CreatePage();
        var (locked, sibling) = (site.CreatePage(parent), site.CreatePage(parent));
        await site.LockAsync(locked, site.Holder);

        var response = await other.Client.PutAsJsonAsync("document/sort", new
        {
            parent = new { id = parent.Key },
            sorting = new[] { new { id = sibling.Key, sortOrder = 0 }, new { id = locked.Key, sortOrder = 1 } },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        site.Reload(locked).SortOrder.Should().Be(1);
        (await site.IsLockedAsync(locked)).Should().BeTrue();
    }

    [Fact]
    public async Task Management_API_publish_with_descendants_skips_locked_pages()
    {
        var site = await StartAsync();
        var other = await ApiUser.SignInAsync(_site, "Api Other");
        var parent = site.CreatePage();
        var (locked, free) = (site.CreatePage(parent), site.CreatePage(parent));
        await site.LockAsync(locked, site.Holder);
        foreach (var page in new[] { parent, locked, free })
        {
            site.Content.Save(Renamed(site.Reload(page)), SuperUserId).Success.Should().BeTrue();
        }

        var response = await other.Client.PutAsJsonAsync(
            $"document/{parent.Key}/publish-with-descendants", new { includeUnpublishedDescendants = false, cultures = new[] { "*" } });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        // Umbraco publishes in the background, after the response
        await WaitUntilAsync(() => Task.FromResult(site.HasUnpublishedChanges(free) is false));
        site.HasUnpublishedChanges(parent).Should().BeFalse();
        site.HasUnpublishedChanges(locked).Should().BeTrue();
    }

    /// <summary>The messages the backoffice shows as notifications. Other API clients can read them too.</summary>
    private static List<string> ReadNotifications(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("Umb-Notifications", out var values).Should().BeTrue("the reason should be in the response");
        using var notifications = JsonDocument.Parse(values!.Single());
        return notifications.RootElement.EnumerateArray().Select(x => x.GetProperty("message").GetString()!).ToList();
    }

    private sealed record ApiUser(IUser User, HttpClient Client)
    {
        private const string Secret = "contentlock-integration-tests";

        /// <summary>Creates an administrator API user with this name, unless it exists, and signs in as them.</summary>
        public static async Task<ApiUser> SignInAsync(ContentLockSiteFactory factory, string name)
        {
            var clientId = $"umbraco-back-office-{name.Replace(" ", "-").ToLowerInvariant()}";
            await using var scope = factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserService>();
            var user = await users.FindByClientIdAsync(clientId);
            if (user is null)
            {
                var email = $"{clientId}@example.com";
                var created = await users.CreateAsync(SuperUserKey, new UserCreateModel
                {
                    Name = name,
                    Email = email,
                    UserName = email,
                    Kind = UserKind.Api,
                    UserGroupKeys = new HashSet<Guid> { Umbraco.Cms.Core.Constants.Security.AdminGroupKey },
                }, approveUser: true);
                created.Success.Should().BeTrue($"creating the API user gave {created.Status}");
                user = created.Result.CreatedUser!;
                (await scope.ServiceProvider.GetRequiredService<IBackOfficeUserClientCredentialsManager>()
                    .SaveAsync(user.Key, clientId, Secret)).Success.Should().BeTrue();
            }

            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost/umbraco/management/api/v1/"),
            });
            var token = await client.PostAsync("security/back-office/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = Secret,
            }));
            var body = await token.Content.ReadAsStringAsync();
            token.StatusCode.Should().Be(HttpStatusCode.OK, body);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", JsonDocument.Parse(body).RootElement.GetProperty("access_token").GetString());
            return new ApiUser(user, client);
        }

        public Task<HttpResponseMessage> MakeAsync(Change change, IContent page, Site site) => change switch
        {
            Change.Save => Client.PutAsJsonAsync($"document/{page.Key}", new
            {
                values = Array.Empty<object>(),
                variants = new[] { new { culture = (string?)null, segment = (string?)null, name = $"{page.Name} (edited)" } },
                template = (object?)null,
            }),
            Change.Publish => Client.PutAsJsonAsync(
                $"document/{page.Key}/publish", new { publishSchedules = new[] { new { culture = (string?)null } } }),
            Change.Unpublish => Client.PutAsJsonAsync($"document/{page.Key}/unpublish", new { cultures = (string[]?)null }),
            Change.Move => Client.PutAsJsonAsync($"document/{page.Key}/move", new { target = new { id = site.Elsewhere.Key } }),
            Change.RollBack => RollBackAsync(page),
            Change.Trash => Client.PutAsync($"document/{page.Key}/move-to-recycle-bin", null),
            Change.Delete => Client.DeleteAsync($"document/{page.Key}"),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };

        private async Task<HttpResponseMessage> RollBackAsync(IContent page)
        {
            var versions = await Client.GetFromJsonAsync<JsonElement>($"document-version?documentId={page.Key}&skip=0&take=100");
            var oldest = versions.GetProperty("items").EnumerateArray().Last().GetProperty("id").GetGuid();
            return await Client.PostAsync($"document-version/{oldest}/rollback", null);
        }
    }
}
