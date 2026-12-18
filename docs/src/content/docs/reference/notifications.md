---
title: Notifications (Events)
description: Reference of INotification events published by ContentLock for content locking and audio calling.
---

ContentLock publishes standard Umbraco `INotification` events so you can react to lock/unlock and call activity using ordinary `INotificationHandler<T>` / `INotificationAsyncHandler<T>` handlers — no dependency on ContentLock beyond the notification types themselves.

---

## Content Lock Notifications

| Notification | Published From | Payload |
|---|---|---|
| `ContentLockedNotification` | `ContentLockService.TryLockContentAsync()` or `LockContentAsync()`, after a lock is created | `LockItem: ContentLockOverviewItem` |
| `ContentUnlockedNotification` | `ContentLockService.UnlockContentAsync()` after a lock is removed, and `TryLockContentAsync()` for each lock it releases to stay within the [lock limit](/Umbraco.Community.ContentLock/features/content-locking/#lock-limit) | `ContentKey: Guid`, `UnlockedByUserKey: Guid`, `UnlockedByUserName: string` |

:::tip[Locking and unlocking from your own code]
To lock or unlock pages on behalf of a user, use the `Try…` methods on `IContentLockService`. They apply the same rules as the backoffice, and each returns a result whose `Outcome` says what happened:

| Method | Rules | `Outcome` |
|---|---|---|
| `TryLockContentAsync(contentKey, userKey)` | Needs the [Lock permission](/Umbraco.Community.ContentLock/permissions/); refuses when someone else holds the lock; applies `ContentLock:LockLimit` | `Locked`, `NotAllowed`, `AlreadyLockedByAnotherUser`, `LockLimitReached` |
| `TryUnlockContentAsync(contentKey, userKey)` | Only the lock holder (no permission needed), or a user with the Unlocker permission; does nothing if the page isn't locked | `Unlocked`, `NotLocked`, `NotAllowed` |
| `TryBulkUnlockAsync(contentKeys, userKey)` | Needs the Unlocker permission; skips pages that aren't locked | `Unlocked` (with `UnlockedKeys`), `NotAllowed` |

`LockContentAsync` and `UnlockContentAsync` still exist, but they skip these checks.

The `Try…` methods save their changes together, then publish the notifications above, only for what actually changed. They don't push changes to open backoffice sessions over SignalR; the backoffice API endpoints do that.
:::

---

## Call Notifications

These mirror the WebRTC call lifecycle already broadcast over SignalR (see [SignalR Events](/Umbraco.Community.ContentLock/reference/signalr-events/)).

| Notification | Published From | Payload |
|---|---|---|
| `CallInitiatedNotification` | The hub routes a call offer to the callee | `CallerUserKey`, `CallerUserName`, `CalleeUserKey`, `CalleeUserName`, `Timestamp` |
| `CallDeclinedNotification` | The callee explicitly declines an incoming call | Same shape as above |
| `CallMissedNotification` | The ring times out unanswered | Same shape as above |
| `CallEndedNotification` | A call ends — either an explicit hang-up or a party disconnecting mid-call | Same shape as above |

---

## Registering a Handler

Handlers are registered the same way as any other Umbraco notification, in your own `IComposer`:

```csharp
using ContentLock.Notifications;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Notifications;

public class MyContentLockNotificationsComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        builder.AddNotificationAsyncHandler<ContentLockedNotification, MyContentLockedHandler>();
        builder.AddNotificationAsyncHandler<ContentUnlockedNotification, MyContentUnlockedHandler>();
    }
}

public class MyContentLockedHandler : INotificationAsyncHandler<ContentLockedNotification>
{
    public Task HandleAsync(ContentLockedNotification notification, CancellationToken cancellationToken)
    {
        // notification.LockItem.NodeName, .CheckedOutBy, .Key, etc.
        return Task.CompletedTask;
    }
}
```

A handler that throws is logged and swallowed by ContentLock — it will never prevent a lock, unlock, or call from completing normally.
