import { visit } from 'unist-util-visit';

/**
 * Turns :::note, :::tip, :::caution and :::danger blocks (with an optional [Custom label]) into the
 * Hack Make Do Callout: <aside class="hmd-callout"><span class="hmd-callout__label">Tip</span>…</aside>.
 * The label is always written out, so the meaning never relies on colour.
 */
const labels = { note: 'Note', tip: 'Tip', caution: 'Heads up', danger: 'Warning' };

export function remarkCallouts() {
	return (tree) => {
		visit(tree, (node) => {
			if (node.type !== 'containerDirective' || !(node.name in labels)) return;

			// remark-directive puts a [label] in a first paragraph flagged directiveLabel
			let label = labels[node.name];
			const first = node.children[0];
			if (first?.type === 'paragraph' && first.data?.directiveLabel) {
				label = first.children.map((c) => ('value' in c ? c.value : '')).join('') || label;
				node.children.shift();
			}

			node.data = {
				hName: 'aside',
				hProperties: { className: ['hmd-callout', `hmd-callout--${node.name}`], 'aria-label': label },
			};
			node.children.unshift({
				type: 'paragraph',
				data: { hName: 'span', hProperties: { className: ['hmd-callout__label'], 'aria-hidden': 'true' } },
				children: [{ type: 'text', value: label }],
			});
		});
	};
}
