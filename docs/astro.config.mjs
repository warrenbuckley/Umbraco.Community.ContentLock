// @ts-check
import { defineConfig } from 'astro/config';
import mdx from '@astrojs/mdx';
import { unified } from '@astrojs/markdown-remark';
import sitemap from '@astrojs/sitemap';
import remarkDirective from 'remark-directive';
import { transformerNotationDiff, transformerNotationHighlight } from '@shikijs/transformers';
import { remarkCallouts } from './src/plugins/remark-callouts.mjs';
import { remarkBaseLinks } from './src/plugins/remark-base-links.mjs';
import { transformerCodeBlock } from './src/plugins/shiki-codeblock.mjs';

// Where the site is served. The live site is on GitHub Pages; pull request previews
// (.github/workflows/docs-preview.yml) build with DOCS_BASE=/ and DOCS_PREVIEW=true.
// To move to a custom domain such as contentlock.hackmakedo.com, set DOCS_SITE to it and DOCS_BASE to /
// (the repository variables used by docs.yml), and add the CNAME in Cloudflare.
const site = process.env.DOCS_SITE || 'https://warrenbuckley.github.io';
const base = process.env.DOCS_BASE || '/Umbraco.Community.ContentLock';

export default defineConfig({
	site,
	base,
	trailingSlash: 'always',
	integrations: [mdx(), sitemap()],
	markdown: {
		// remark plugins need the unified processor. remarkCallouts: :::note/:::tip blocks;
		// remarkBaseLinks: content links are written from the site root (/features/dashboard/), this adds `base`
		processor: unified({ remarkPlugins: [remarkDirective, remarkCallouts, [remarkBaseLinks, { base }]] }),
		shikiConfig: {
			// Brand colours come from CSS variables (src/styles/docs.css), so code reads in both themes
			theme: 'css-variables',
			langAlias: { cshtml: 'razor' },
			transformers: [transformerNotationHighlight(), transformerNotationDiff(), transformerCodeBlock()],
		},
	},
});
