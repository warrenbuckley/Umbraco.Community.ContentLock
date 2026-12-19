---
title: Installation
description: Install ContentLock via NuGet and run the first-time migration.
---

ContentLock is distributed as a NuGet package and requires **Umbraco CMS**.

---

## Install via NuGet CLI

```bash
dotnet add package Umbraco.Community.ContentLock
```

## Install via Package Manager Console (Visual Studio)

```powershell
Install-Package Umbraco.Community.ContentLock
```

---

## First-Run Migration

On the first startup after installing the package, Umbraco automatically runs the ContentLock migration plan (`ContentLockMigrationPlan`). This:

1. **Creates the `ContentLocks` database table** — stores active locks (content key, user key, timestamps).
2. **Adds the `ContentLock.Unlocker` permission** to the built-in **Administrators** user group.
3. **Adds the `ContentLock.Lock` permission** to every user group that exists at that moment, so everyone who could lock pages before still can. This step also runs when you upgrade from an earlier version. User groups you create later don't get it automatically; see [Permissions](/permissions/).
4. **Adds a ContentLock row to Umbraco's `umbracoLock` table** (id `1923868607`). Locking and bulk unlocking take this lock, so editors locking pages at the same moment queue up instead of clashing. This step also runs when you upgrade from an earlier version.

No manual database changes or configuration is required.

### If you turned off unattended package migrations

Umbraco runs package migrations at startup unless `Umbraco:CMS:Unattended:PackageMigrationsUnattended` is set to `false` (it's `true` by default).

If you've set it to `false`, run ContentLock's migration yourself after installing or upgrading: in the backoffice, go to **Settings** → **Packages** → **Installed**, open **ContentLock**, and run its pending migrations.

Until you do:

- On a new install, the `ContentLocks` table doesn't exist yet, so nothing can be locked.
- After upgrading to 17.3.0 or 18.1.0, **locking a page and bulk unlocking fail with an error**, because the lock row they need isn't there yet. Pages that are already locked stay locked, and editors can still release their own locks.

---

## Confirming the Install

After restarting your Umbraco site:

1. Log in to the backoffice.
2. Open the **Content** section.
3. Right-click any content node in the tree — you should see a **Lock** action in the context menu.
4. Check for the **Content Lock** dashboard tab in the Content section header.

---

## Optional: Configure appsettings

ContentLock works out of the box with default settings. If you want to customise behaviour (disable online users, configure TURN servers for cross-network audio calls, etc.), add a `ContentLock` section to your `appsettings.json`:

```json
{
  "ContentLock": {
    "SignalRClientLogLevel": "Info",
    "OnlineUsers": {
      "Enable": true,
      "Sounds": {
        "Enable": true
      }
    },
    "WebRTC": {
      "Enable": true
    }
  }
}
```

See the [Configuration Overview](/configuration/overview/) for all available options.

---

## Next Steps

- [Quick Start](/getting-started/quick-start/) — lock your first node
- [Configuration Overview](/configuration/overview/) — full settings reference
