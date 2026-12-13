using System.Security.Claims;
using ContentLock.Interfaces;
using ContentLock.Options;
using ContentLock.SignalR;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;
using Xunit;

namespace ContentLock.Tests.SignalR;

/// <summary>
/// The WebRTC call methods on <see cref="ContentLockHub"/> act on user keys sent by the client.
/// These tests check that only the users in a ring or call can answer, relay ICE candidates to,
/// decline or end it, and that a third backoffice user ("Mallory") cannot.
/// Each test uses new random user keys, so the hub's static call state does not leak between tests.
/// </summary>
public class ContentLockHubCallAuthorizationTests
{
    private const string Offer = "sdp-offer";
    private const string Answer = "sdp-answer";

    /// <summary>A set of users connected to the hub, each with their own client proxy to check what they received.</summary>
    private sealed class World
    {
        private readonly Dictionary<string, IContentLockHubEvents> _proxiesByConnection = new();
        public ContentLockOptions Options { get; } = new();
        public IContentLockHubEvents AllClients { get; } = Substitute.For<IContentLockHubEvents>();

        public World() => Options.WebRTC.RingTimeoutSeconds = 600; // never times out during a test

        public User Connect(string name)
        {
            var user = new User(Guid.NewGuid(), name, $"conn-{Guid.NewGuid()}", Substitute.For<IContentLockHubEvents>());
            _proxiesByConnection[user.ConnectionId] = user.Proxy;
            ContentLockHub.ConnectedUsers.GetOrAdd(user.Key, _ => []).Add(user.ConnectionId);
            user.Hub = CreateHubFor(user);
            return user;
        }

        private ContentLockHub CreateHubFor(User user)
        {
            var optionsMonitor = Substitute.For<IOptionsMonitor<ContentLockOptions>>();
            optionsMonitor.CurrentValue.Returns(_ => Options);

            var identity = new ClaimsIdentity(Umbraco.Cms.Core.Constants.Security.BackOfficeAuthenticationType);
            identity.AddRequiredClaims("1", user.Key, user.Name, user.Name, null, null, "en-US", "stamp", ["content"], ["admin"]);

            var context = Substitute.For<HubCallerContext>();
            context.User.Returns(new ClaimsPrincipal(identity));
            context.ConnectionId.Returns(user.ConnectionId);

            var clients = Substitute.For<IHubCallerClients<IContentLockHubEvents>>();
            clients.Caller.Returns(user.Proxy);
            clients.All.Returns(AllClients);
            clients.Clients(Arg.Any<IReadOnlyList<string>>())
                .Returns(call => _proxiesByConnection[((IReadOnlyList<string>)call[0])[0]]);

            return new ContentLockHub(
                Substitute.For<IContentLockService>(),
                optionsMonitor,
                Substitute.For<IHubContext<ContentLockHub, IContentLockHubEvents>>(),
                Substitute.For<IEventAggregator>(),
                Substitute.For<IUserService>(),
                NullLogger<ContentLockHub>.Instance)
            {
                Context = context,
                Clients = clients,
            };
        }
    }

    private sealed record User(Guid Key, string Name, string ConnectionId, IContentLockHubEvents Proxy)
    {
        public ContentLockHub Hub { get; set; } = null!;
    }

    private static (World world, User alice, User bob, User mallory) AliceRingsBob()
    {
        var world = new World();
        var alice = world.Connect("Alice");
        var bob = world.Connect("Bob");
        var mallory = world.Connect("Mallory");
        alice.Hub.SendCallOfferAsync(bob.Key, Offer).GetAwaiter().GetResult();
        bob.Proxy.Received(1).ReceiveCallOffer(alice.Key, "Alice", Offer);
        return (world, alice, bob, mallory);
    }

    private static async Task<(World world, User alice, User bob, User mallory)> AliceInCallWithBob()
    {
        var (world, alice, bob, mallory) = AliceRingsBob();
        await bob.Hub.SendCallAnswerAsync(alice.Key, Answer);
        ContentLockHub.ActiveCalls[alice.Key].Should().Be(bob.Key);
        alice.Proxy.ClearReceivedCalls();
        bob.Proxy.ClearReceivedCalls();
        return (world, alice, bob, mallory);
    }

    // ── Answer ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendCallAnswer_FromTheUserBeingRung_ConnectsTheCall()
    {
        var (_, alice, bob, _) = AliceRingsBob();

        await bob.Hub.SendCallAnswerAsync(alice.Key, Answer);

        await alice.Proxy.Received(1).ReceiveCallAnswer(Answer, bob.Key);
        ContentLockHub.ActiveCalls[alice.Key].Should().Be(bob.Key);
        ContentLockHub.ActiveCalls[bob.Key].Should().Be(alice.Key);
    }

    [Fact]
    public async Task SendCallAnswer_FromAnotherUser_IsNotRelayedAndBobCanStillAnswer()
    {
        var (_, alice, bob, mallory) = AliceRingsBob();

        await mallory.Hub.SendCallAnswerAsync(alice.Key, "mallory-sdp");

        await alice.Proxy.DidNotReceiveWithAnyArgs().ReceiveCallAnswer(default!, default);
        ContentLockHub.ActiveCalls.Should().NotContainKey(alice.Key).And.NotContainKey(mallory.Key);
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeTrue("Mallory must not cancel Alice's ring");

        await bob.Hub.SendCallAnswerAsync(alice.Key, Answer);
        await alice.Proxy.Received(1).ReceiveCallAnswer(Answer, bob.Key);
    }

    [Fact]
    public async Task SendCallAnswer_WhenNobodyIsRinging_DoesNothing()
    {
        var world = new World();
        var alice = world.Connect("Alice");
        var mallory = world.Connect("Mallory");

        await mallory.Hub.SendCallAnswerAsync(alice.Key, "mallory-sdp");

        await alice.Proxy.DidNotReceiveWithAnyArgs().ReceiveCallAnswer(default!, default);
        ContentLockHub.ActiveCalls.Should().NotContainKey(mallory.Key);
        await world.AllClients.DidNotReceiveWithAnyArgs().ConnectedUsersInCallUpdated(default!);
    }

    // ── ICE candidates ───────────────────────────────────────────────────

    [Fact]
    public async Task SendIceCandidate_BetweenCallerAndCallee_IsRelayedInBothDirections()
    {
        var (_, alice, bob, _) = AliceRingsBob();

        await alice.Hub.SendIceCandidateAsync(bob.Key, "alice-ice", "0", 0);
        await bob.Hub.SendIceCandidateAsync(alice.Key, "bob-ice", "0", 0);

        await bob.Proxy.Received(1).ReceiveIceCandidate("alice-ice", "0", 0, alice.Key);
        await alice.Proxy.Received(1).ReceiveIceCandidate("bob-ice", "0", 0, bob.Key);
    }

    [Fact]
    public async Task SendIceCandidate_FromAnotherUser_IsNotRelayed()
    {
        var (_, alice, bob, mallory) = await AliceInCallWithBob();

        await mallory.Hub.SendIceCandidateAsync(alice.Key, "mallory-ice", "0", 0);
        await mallory.Hub.SendIceCandidateAsync(bob.Key, "mallory-ice", "0", 0);

        await alice.Proxy.DidNotReceiveWithAnyArgs().ReceiveIceCandidate(default!, default, default, default);
        await bob.Proxy.DidNotReceiveWithAnyArgs().ReceiveIceCandidate(default!, default, default, default);
    }

    // ── Decline ──────────────────────────────────────────────────────────

    [Fact]
    public async Task DeclineCall_FromAnotherUser_DoesNotDeclineOrCancelTheRing()
    {
        var (_, alice, bob, mallory) = AliceRingsBob();

        await mallory.Hub.DeclineCallAsync(alice.Key);

        await alice.Proxy.DidNotReceive().CallDeclined();
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeTrue();
    }

    [Fact]
    public async Task DeclineCall_FromTheUserBeingRung_DeclinesTheCall()
    {
        var (_, alice, bob, _) = AliceRingsBob();

        await bob.Hub.DeclineCallAsync(alice.Key);

        await alice.Proxy.Received(1).CallDeclined();
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeFalse();
    }

    // ── End ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task EndCall_FromAnotherUser_DoesNotEndTheCall()
    {
        var (world, alice, bob, mallory) = await AliceInCallWithBob();
        world.AllClients.ClearReceivedCalls();

        await mallory.Hub.EndCallAsync(alice.Key);
        await mallory.Hub.EndCallAsync(bob.Key);

        await alice.Proxy.DidNotReceive().CallEnded();
        await bob.Proxy.DidNotReceive().CallEnded();
        ContentLockHub.ActiveCalls[alice.Key].Should().Be(bob.Key);
        ContentLockHub.ActiveCalls[bob.Key].Should().Be(alice.Key);
        await world.AllClients.DidNotReceiveWithAnyArgs().ConnectedUsersInCallUpdated(default!);
    }

    [Fact]
    public async Task EndCall_FromAParticipant_EndsTheCallForBoth()
    {
        var (_, alice, bob, _) = await AliceInCallWithBob();

        await bob.Hub.EndCallAsync(alice.Key);

        await alice.Proxy.Received(1).CallEnded();
        ContentLockHub.ActiveCalls.Should().NotContainKey(alice.Key).And.NotContainKey(bob.Key);
    }

    [Fact]
    public async Task EndCall_FromTheCallerWhileRinging_CancelsTheRingForTheCallee()
    {
        var (_, alice, bob, _) = AliceRingsBob();

        await alice.Hub.EndCallAsync(bob.Key);

        await bob.Proxy.Received(1).CallEnded();
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeFalse();
    }

    // ── Offer ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SendCallOffer_WhenWebRTCIsDisabled_IsNotRelayed()
    {
        var world = new World();
        world.Options.WebRTC.Enable = false;
        var alice = world.Connect("Alice");
        var bob = world.Connect("Bob");

        await alice.Hub.SendCallOfferAsync(bob.Key, Offer);

        await bob.Proxy.DidNotReceiveWithAnyArgs().ReceiveCallOffer(default, default!, default!);
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeFalse();
    }

    [Fact]
    public async Task SendCallOffer_ToAUserAlreadyBeingRung_IsBusyAndDoesNotTakeOverTheRing()
    {
        var (_, alice, bob, mallory) = AliceRingsBob();

        await mallory.Hub.SendCallOfferAsync(bob.Key, "mallory-offer");

        await mallory.Proxy.Received(1).CallBusy();
        await bob.Proxy.DidNotReceive().ReceiveCallOffer(mallory.Key, Arg.Any<string>(), Arg.Any<string>());
        ContentLockHub.IsRinging(alice.Key, bob.Key).Should().BeTrue();

        // Bob's decline must still reach Alice, not Mallory
        await bob.Hub.DeclineCallAsync(alice.Key);
        await alice.Proxy.Received(1).CallDeclined();
    }
}
