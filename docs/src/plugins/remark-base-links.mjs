import { visit } from 'unist-util-visit';

/**
 * Content links are written from the site root, e.g. [Install](/getting-started/installation/).
 * Astro doesn't add `base` to links in Markdown, so this does, which lets the same content work on
 * GitHub Pages (/Umbraco.Community.ContentLock/), a pull request preview (/) or a custom domain (/).
 */
export function remarkBaseLinks({ base = '/' } = {}) {
	const prefix = base.replace(/\/$/, '');
	const fix = (url) =>
		prefix && typeof url === 'string' && url.startsWith('/') && !url.startsWith('//') && !url.startsWith(`${prefix}/`)
			? prefix + url
			: url;
	return (tree) => {
		visit(tree, (node) => {
			if (node.type === 'link' || node.type === 'definition') node.url = fix(node.url);
			if ((node.type === 'mdxJsxFlowElement' || node.type === 'mdxJsxTextElement') && node.attributes) {
				for (const attr of node.attributes) if (attr.name === 'href' || attr.name === 'src') attr.value = fix(attr.value);
			}
		});
	};
}
