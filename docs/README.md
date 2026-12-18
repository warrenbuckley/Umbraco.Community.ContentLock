# Content Lock: docs

Documentation site for [Umbraco.Community.ContentLock](https://github.com/warrenbuckley/Umbraco.Community.ContentLock), built with [Astro](https://astro.build/) in the Hack Make Do style (no Starlight).

Live site: **https://warrenbuckley.github.io/Umbraco.Community.ContentLock/**

## Local development

Node.js 22 or later.

```bash
cd docs
npm install
npm run dev        # http://localhost:4321/Umbraco.Community.ContentLock/
```

| Command | What it does |
|---|---|
| `npm run dev` | Dev server with hot reload (search is only built by `npm run build`) |
| `npm run build` | Checks internal links, builds to `dist/` and indexes it for search (Pagefind) |
| `npm run preview` | Serves the production build |
| `npm run check` | Type checks the Astro files |

## Writing pages

Pages are Markdown or MDX in `src/content/docs/`. `title` is required; `description` shows as the page's lead and in search results.

```md
---
title: My new page
description: One sentence that answers what the page is about.
---
```

- **Sidebar**: add the page to `src/nav.ts`. Pages in `reference/` are added automatically.
- **Links**: write internal links from the site root, without the GitHub Pages path: `[Install](/getting-started/installation/)`. The base path is added at build time, so links work on GitHub Pages, pull request previews and a custom domain. `npm run build` fails on a link to a page that doesn't exist.
- **Callouts**: `:::note`, `:::tip`, `:::caution` or `:::danger`, with an optional label: `:::tip[Start without TURN]`.
- **Code**: fenced blocks get the language tag and a Copy button. Add a filename with `title="appsettings.json"`; mark lines with `// [!code highlight]`, `// [!code ++]` or `// [!code --]`.
- **Version chips**: in MDX, `import Badge from '../../components/Badge.astro';` then `<Badge text="17.1.0+" />`.

## One site for every version

The docs cover every supported version of the package (15.x to 18.x and later) and live **only on the default branch** (`v17/dev` for now). The other version branches, such as `v18/dev`, have no `docs/` folder.

- **Feature pull requests on another version branch don't change `docs/`.** Make the docs change in the pull request for the default branch. If the feature only exists on another branch, open a docs-only pull request against the default branch.
- **Mark what only applies to some versions** instead of keeping a copy of the docs per version: a version chip (`<Badge text="18.1.0+" />`, see above) or a callout such as `:::note[Umbraco 19+]`.
- **Supported Versions** in `getting-started/introduction.md` lists every package version. Add a row for each new major version.
- When the default branch changes, move `docs/` to it and update the branch check in `.github/workflows/docs.yml` (`refs/heads/v17/dev`) and the deploy trigger. The site URL doesn't change.

## Design

The look comes from the Hack Make Do design system (November 2026):

- `src/styles/hmd/tokens.css` and `src/styles/hmd/components.css`: the brand book's tokens and `hmd-` components, copied as they are. Update them from the design system rather than editing them here.
- `src/scripts/hmd.js`: the brand's `<hmd-copy>` element (the Copy button on code blocks).
- `src/styles/docs.css`: the docs layout around them (sidebar, contents, search, theme). Uses tokens only.

Night (dark) is the default theme; the header switch changes to Paper (light) and remembers it.

## Deployment

`.github/workflows/docs.yml`:

- **Pull requests** that change `docs/` are type checked and built. `docs-preview.yml` then publishes the build to a Cloudflare preview URL and comments it on the pull request. Each push to the pull request updates the preview. Previews are `noindex`.
- **Pushes to `v17/dev`** that change `docs/` deploy to GitHub Pages.

One-time setup:

1. Settings > Pages > Source: **GitHub Actions**.
2. For previews: in Cloudflare pick a workers.dev subdomain, create an API token with **Workers Scripts: Edit**, and add the repository secrets `CLOUDFLARE_API_TOKEN` and `CLOUDFLARE_ACCOUNT_ID`. Until then the preview job skips with a notice.

### Moving to a custom domain

To serve the docs from, for example, `contentlock.hackmakedo.com`:

1. Add a `CNAME` DNS record `contentlock` → `warrenbuckley.github.io` in Cloudflare (DNS only, grey cloud, so GitHub can issue the certificate).
2. Settings > Pages > Custom domain: `contentlock.hackmakedo.com`, then tick **Enforce HTTPS**.
3. Add the repository variables `DOCS_SITE` = `https://contentlock.hackmakedo.com` and `DOCS_BASE` = `/`, then re-run the **Docs site** workflow.

GitHub Pages redirects the old `warrenbuckley.github.io/Umbraco.Community.ContentLock/` URLs to the new domain.
