// Fails the docs build if an internal Markdown/MDX link is missing the site base path
// or points at a page that does not exist. Astro does not add `base` to links in content,
// so `[Install](/getting-started/installation/)` would 404 on GitHub Pages.
import { readdirSync, readFileSync, existsSync } from 'node:fs';
import { join, relative } from 'node:path';

const base = '/Umbraco.Community.ContentLock';
const contentDir = new URL('../src/content/docs/', import.meta.url).pathname;

const files = readdirSync(contentDir, { recursive: true })
	.map(String)
	.filter((f) => /\.mdx?$/.test(f));

// A link target exists if a matching page file is in the content folder.
const pageExists = (path) => {
	const slug = path.replace(/^\/+|\/+$/g, '');
	return ['.md', '.mdx', '/index.md', '/index.mdx'].some((ext) => existsSync(join(contentDir, slug + ext)))
		|| (slug === '' && existsSync(join(contentDir, 'index.mdx')));
};

const problems = [];
for (const file of files) {
	const lines = readFileSync(join(contentDir, file), 'utf8').split('\n');
	lines.forEach((line, i) => {
		for (const [, href] of line.matchAll(/\]\((\/[^)\s]*)\)|href="(\/[^"]*)"/g).map((m) => [m[0], m[1] ?? m[2]])) {
			if (href.startsWith('//')) continue;
			const where = `${relative(process.cwd(), join(contentDir, file))}:${i + 1}`;
			if (!href.startsWith(`${base}/`)) {
				problems.push(`${where}  missing base path: ${href}  ->  ${base}${href}`);
				continue;
			}
			const path = href.slice(base.length).split(/[#?]/)[0];
			if (!pageExists(path)) problems.push(`${where}  page not found: ${href}`);
		}
	});
}

if (problems.length) {
	console.error(`Found ${problems.length} broken internal link(s) in docs content:\n  ${problems.join('\n  ')}`);
	process.exit(1);
}
console.log(`check-links: ${files.length} files OK`);
