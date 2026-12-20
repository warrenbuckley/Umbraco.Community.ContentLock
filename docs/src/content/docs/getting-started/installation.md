---
title: Installation
description: Install ContentLock via NuGet and run the first-time migration.
---

ContentLock is distributed as a NuGet package and requires **Umbraco CMS**.

## Supported versions

| Package | Umbraco | .NET | Branch | Status |
| --- | --- | --- | --- | --- |
| 19.x | 19 | net11.0 | `v19/dev` | In development, not released yet |
| 18.x | 18 | net10.0 | `v18/dev` | Supported until Umbraco 18 end of life (25 June 2027) |
| 17.x | 17 (LTS) | net10.0 | `v17/dev` | Supported (LTS) until Umbraco 17 end of life (27 November 2028) |
| 16.x | 16 | net9.0 | `v16/dev` | Not maintained (Umbraco 16 reached end of life on 12 June 2026) |
| 15.x and 1.0.x | 15 | net9.0 | `v15/dev` | Not maintained (Umbraco 15 reached end of life on 14 November 2025) |

Install the package version whose major number matches your Umbraco major version. For example, use ContentLock 17.x on Umbraco 17.

End-of-life dates come from [Umbraco's long term support and end of life page](https://umbraco.com/products/knowledge-center/long-term-support-and-end-of-life/).

Please raise pull requests against the newest supported branch. Fixes are then ported back to the older supported branches where relevant. Documentation changes go to `v17/dev`, because the docs site lives only on that branch.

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
4. **Adds a ContentLock row to Umbraco's `umbracoLock` table** (id `1923868607`). Locking and unlocking take this lock, so editors locking and unlocking pages at the same moment take turns instead of clashing. This step also runs when you upgrade from an earlier version.

No manual database changes or configuration is required.

### If you turned off unattended package migrations

Umbraco runs package migrations at startup unless `Umbraco:CMS:Unattended:PackageMigrationsUnattended` is set to `false` (it's `true` by default).

If you've set it to `false`, run ContentLock's migration yourself after installing or upgrading: in the backoffice, go to **Settings** → **Packages** → **Installed**, open **ContentLock**, and run its pending migrations.

Until you do:

- On a new install, the `ContentLocks` table doesn't exist yet, so nothing can be locked.
- After upgrading to 17.3.0 or 18.1.0, **locking and unlocking pages fail with an error**, because the lock row they need isn't there yet. Pages that are already locked stay locked until the migration has run.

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
