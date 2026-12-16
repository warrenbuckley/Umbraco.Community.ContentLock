// Fails the docs build if an internal Markdown/MDX link points at a page that does not exist.
// Write internal links from the site root, without the base path: [Install](/getting-started/installation/).
// src/plugins/remark-base-links.mjs adds the base (GitHub Pages, a preview or a custom domain) at build time.
import { readdirSync, readFileSync, existsSync } from 'node:fs';
import { join, relative } from 'node:path';

const contentDir = new URL('../src/content/docs/', import.meta.url).pathname;
const publicDir = new URL('../public/', import.meta.url).pathname;
const oldBase = '/Umbraco.Community.ContentLock/';

const files = readdirSync(contentDir, { recursive: true })
	.map(String)
	.filter((f) => /\.mdx?$/.test(f));

const pageExists = (path) => {
	const slug = path.replace(/^\/+|\/+$/g, '');
	if (slug === '') return true; // the home page is src/pages/index.astro
	return ['.md', '.mdx', '/index.md', '/index.mdx'].some((ext) => existsSync(join(contentDir, slug + ext))) || existsSync(join(publicDir, slug));
};

const problems = [];
for (const file of files) {
	const lines = readFileSync(join(contentDir, file), 'utf8').split('\n');
	lines.forEach((line, i) => {
		for (const m of line.matchAll(/\]\((\/[^)\s]*)\)|(?:href|src)="(\/[^"]*)"/g)) {
			const href = m[1] ?? m[2];
			if (href.startsWith('//')) continue;
			const where = `${relative(process.cwd(), join(contentDir, file))}:${i + 1}`;
			if (href.startsWith(oldBase)) {
				problems.push(`${where}  drop the base path: ${href}  ->  ${href.slice(oldBase.length - 1)}`);
				continue;
			}
			if (!pageExists(href.split(/[#?]/)[0])) problems.push(`${where}  page not found: ${href}`);
		}
	});
}

if (problems.length) {
	console.error(`Found ${problems.length} broken internal link(s) in docs content:\n  ${problems.join('\n  ')}`);
	process.exit(1);
}
console.log(`check-links: ${files.length} files OK`);
