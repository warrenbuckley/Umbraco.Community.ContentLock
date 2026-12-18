---
title: Permissions
description: The Lock and Unlocker permissions, what each one allows, and how they work together.
---

ContentLock adds two permissions to Umbraco user groups:

| Permission | Key | Allows |
|---|---|---|
| **Lock** | `ContentLock.Lock` | Locking a page so other users can't edit it. |
| **Unlocker** | `ContentLock.Unlocker` | Unlocking pages locked by **other** users, and bulk unlocking from the dashboard. |

They are separate: a group can have either one, both or neither.

---

## The Rules

1. **Locking a page needs the Lock permission.** Without it, the **Lock** action isn't shown, and the server refuses lock requests from other code too.
2. **You can always unlock your own lock.** This never needs a permission. Suppose an admin removes the Lock permission while someone still holds locks. That user can still release those locks, so pages aren't left stuck.
3. **Unlocking someone else's lock needs the Unlocker permission.** The same goes for bulk unlocking from the [dashboard](/Umbraco.Community.ContentLock/features/dashboard/).
4. **Having Unlocker doesn't give you Lock.** If an admin removes Lock from a group, that group can't lock pages, even if it has Unlocker.
5. **Neither permission controls editing.** Umbraco's own document permissions decide who can edit and publish. A user without the Lock permission can still edit any page that isn't locked; they just can't lock it. A page locked by someone else is read-only for everyone else, whatever their permissions.
6. **A user's groups are combined.** If any of a user's groups has a permission, the user has it.

---

## Common Setups

| Lock | Unlocker | Who this suits | What they can do |
|:---:|:---:|---|---|
| ✅ | ✅ | Administrators, senior editors | Lock pages, unlock anyone's lock, bulk unlock from the dashboard. |
| ✅ | ❌ | Editors | Lock pages and unlock their own locks. |
| ❌ | ✅ | Team leads, site managers, support | Unlock other people's locks and bulk unlock, but not lock pages themselves. |
| ❌ | ❌ | Read-only users, reviewers | Unlock any locks they still hold, but nothing else. They can still edit unlocked pages if Umbraco's permissions allow it. |

### Example: A Team Lead Who Doesn't Edit Content

Sam leads a team of editors but doesn't edit pages themselves. When an editor goes on holiday with ten pages still locked, Sam clears those locks so the rest of the team can carry on.

Give Sam's user group **Unlocker** but not **Lock**:

- Sam doesn't see a **Lock** action anywhere, so they can't lock a page by accident.
- On the **Content Lock** dashboard, Sam can select the locked pages and unlock them in one go.
- Editors who lose a lock this way see a message that the page has been unlocked and can be edited again.

---

## Default Assignment

When ContentLock is installed, or a site is upgraded to a version that adds a permission, a migration runs once:

- **Lock** is given to **every user group that exists at that moment**. Nobody loses the Lock action when they install or upgrade. Afterwards, an admin can remove it from groups that shouldn't lock pages.
- **Unlocker** is given to the **Administrators** group only.

:::caution[User groups created later]
User groups created **after** the migration has run don't get the Lock permission automatically. When you create a new user group whose users should lock pages, tick **Lock** in its permissions.
:::

---

## Changing a Group's Permissions

1. In the Umbraco backoffice, go to **Users** → **User Groups**.
2. Open the user group you want to change.
3. Scroll to the **Default permissions** for documents and find the **Content Lock** section.
4. Tick or untick **Lock** and **Unlocker**.
5. Click **Save**.

The change applies to the server straight away. The backoffice shows or hides the Lock action the next time the user loads the backoffice.

:::note[Per-page permissions]
Umbraco also lets you set document permissions for specific pages (**Granular permissions**). ContentLock currently reads only the group's **default** permissions, so Lock or Unlocker set for a single page or section has no effect. This is tracked in [#173](https://github.com/warrenbuckley/Umbraco.Community.ContentLock/issues/173).
:::

---

## When an Action Is Refused

If a lock or unlock is refused, the user sees a notification that explains why:

| Situation | Message |
|---|---|
| Locking without the Lock permission | *You don't have permission to lock pages. Ask an administrator to give your user group the Lock permission.* |
| Unlocking someone else's page without Unlocker | *This page is locked by {name}. Only they, or a user with the Unlocker permission, can unlock it.* |
| Bulk unlocking without Unlocker | *You need the Unlocker permission to unlock pages from the dashboard.* |

The API returns these as `ProblemDetails` responses with the types `ContentLock.LockDenied`, `ContentLock.UnlockDenied` and `ContentLock.BulkUnlockDenied`.

---

## Permission Details

| Property | Lock | Unlocker |
|---|---|---|
| Permission key | `ContentLock.Lock` | `ContentLock.Unlocker` |
| C# constant | `ContentLock.Constants.LockPermission` | `ContentLock.Constants.Permission` |
| Label | `Lock` | `Unlocker` |
| Given to on install or upgrade | Every existing user group | Administrators |

---

## Checking the Permissions in C#

ContentLock has extension methods on `IUser`, in `ContentLock.Extensions.IUserExtensions`:

```csharp
bool canLock = user.HasContentLockPermission();
bool canUnlockOthers = user.HasContentUnlockPermission();
```

To lock or unlock on behalf of a user from your own code, use `IContentLockService.TryLockContentAsync` and `TryUnlockContentAsync`. They apply all of these rules for you, and return `LockContentOutcome.NotAllowed` or `UnlockContentOutcome.NotAllowed` when the user doesn't have the permission they need.
