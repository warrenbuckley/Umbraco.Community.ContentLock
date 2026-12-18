/**
 * Wraps each highlighted fence in the Hack Make Do CodeBlock:
 * <figure class="hmd-codeblock"><figcaption class="hmd-codeblock__bar">lang · file · Copy</figcaption><pre>…</pre></figure>
 * A fence's title="…" meta becomes the filename. The Copy button is enhanced by <hmd-copy> (src/scripts/hmd.js).
 */
const names = {
	cs: 'C#', csharp: 'C#', ts: 'TypeScript', typescript: 'TypeScript', js: 'JavaScript', javascript: 'JavaScript',
	json: 'JSON', jsonc: 'JSON', razor: 'Razor', cshtml: 'Razor', html: 'HTML', css: 'CSS', scss: 'SCSS', xml: 'XML',
	yaml: 'YAML', yml: 'YAML', bash: 'Bash', sh: 'Bash', shell: 'Bash', powershell: 'PowerShell', ps1: 'PowerShell',
	pwsh: 'PowerShell', sql: 'SQL', md: 'Markdown', markdown: 'Markdown', diff: 'Diff', text: 'Text', txt: 'Text',
	plaintext: 'Text', ini: 'INI', toml: 'TOML',
};

export function transformerCodeBlock() {
	return {
		name: 'hmd-codeblock',
		root(root) {
			const lang = this.options.lang || 'text';
			const label = names[lang.toLowerCase()] ?? lang.toUpperCase();
			const raw = this.options.meta?.__raw ?? '';
			const file = raw.match(/title=(?:"([^"]+)"|'([^']+)')/)?.slice(1).find(Boolean);
			const name = file ?? label;

			const pre = root.children.find((n) => n.type === 'element' && n.tagName === 'pre');
			if (!pre) return;
			// Keyboard users can scroll the block; the label names it for screen readers
			pre.properties = { ...pre.properties, tabindex: '0', 'aria-label': `${label} code${file ? `: ${file}` : ''}` };
			delete pre.properties.style;

			const span = (cls, text) => ({ type: 'element', tagName: 'span', properties: { className: [cls] }, children: [{ type: 'text', value: text }] });
			const bar = {
				type: 'element',
				tagName: 'figcaption',
				properties: { className: ['hmd-codeblock__bar'] },
				children: [
					span('hmd-codeblock__lang', label),
					...(file ? [span('hmd-codeblock__file', file)] : []),
					{
						type: 'element',
						tagName: 'hmd-copy',
						properties: {},
						children: [{ type: 'element', tagName: 'button', properties: { type: 'button', className: ['hmd-copybtn'], 'aria-label': `Copy code: ${name}` }, children: [{ type: 'text', value: 'Copy' }] }],
					},
				],
			};
			root.children = [{ type: 'element', tagName: 'figure', properties: { className: ['hmd-codeblock'] }, children: [bar, pre] }];
		},
	};
}
