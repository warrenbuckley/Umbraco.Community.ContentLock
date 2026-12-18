// Small progressive enhancements: theme switch, search dialog, "On this page" current section.
// Everything on the page works without them.

// ---- Theme: Night (dark, the brand ground) or Paper (light) ----
const root = document.documentElement;
const toggle = document.querySelector<HTMLButtonElement>('[data-theme-toggle]');
const paint = () => {
	const light = root.dataset.theme === 'light';
	if (!toggle) return;
	toggle.setAttribute('aria-label', light ? 'Switch to the Night (dark) theme' : 'Switch to the Paper (light) theme');
	const icon = toggle.querySelector('[data-theme-icon]');
	if (icon) icon.textContent = light ? '☾' : '☀';
};
paint();
toggle?.addEventListener('click', () => {
	root.dataset.theme = root.dataset.theme === 'light' ? 'dark' : 'light';
	try {
		localStorage.setItem('cl-theme', root.dataset.theme);
	} catch {}
	paint();
});

// ---- Search: Pagefind, loaded the first time the dialog opens ----
const dialog = document.querySelector<HTMLDialogElement>('dialog.cl-search');
const mount = document.getElementById('cl-search');
let loaded = false;
async function openSearch() {
	if (!dialog || !mount) return;
	dialog.showModal();
	if (!loaded) {
		loaded = true;
		const bundle = (mount.dataset.bundle ?? '/pagefind/').replace(/\/?$/, '/');
		try {
			const css = document.createElement('link');
			css.rel = 'stylesheet';
			css.href = `${bundle}pagefind-ui.css`;
			document.head.append(css);
			await import(/* @vite-ignore */ `${bundle}pagefind-ui.js`);
			// @ts-expect-error PagefindUI is a global set by pagefind-ui.js
			new window.PagefindUI({ element: mount, bundlePath: bundle, showSubResults: true, showImages: false, resetStyles: false });
		} catch {
			mount.textContent = 'Search is built with the site (npm run build). It is not available in npm run dev.';
		}
	}
	mount.querySelector<HTMLInputElement>('input')?.focus();
}
document.querySelectorAll('[data-search-open]').forEach((b) => b.addEventListener('click', openSearch));
document.querySelector('[data-search-close]')?.addEventListener('click', () => dialog?.close());
dialog?.addEventListener('click', (e) => {
	if (e.target === dialog) dialog.close();
});
document.addEventListener('keydown', (e) => {
	const t = e.target as HTMLElement;
	const typing = t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName);
	if (!typing && (e.key === '/' || ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 'k'))) {
		e.preventDefault();
		openSearch();
	}
});

// ---- "On this page": mark the section in view ----
const toc = document.querySelector('.hmd-toc');
if (toc && 'IntersectionObserver' in window) {
	const links = new Map<string, HTMLAnchorElement>();
	toc.querySelectorAll<HTMLAnchorElement>('a[href^="#"]').forEach((a) => links.set(decodeURIComponent(a.hash.slice(1)), a));
	const headings = [...links.keys()].map((id) => document.getElementById(id)).filter((h): h is HTMLElement => !!h);
	const visible = new Set<string>();
	const observer = new IntersectionObserver(
		(entries) => {
			for (const e of entries) e.isIntersecting ? visible.add(e.target.id) : visible.delete(e.target.id);
			const current = headings.find((h) => visible.has(h.id))?.id;
			if (!current) return;
			links.forEach((a, id) => (id === current ? a.setAttribute('aria-current', 'true') : a.removeAttribute('aria-current')));
		},
		{ rootMargin: '-80px 0px -60% 0px' },
	);
	headings.forEach((h) => observer.observe(h));
}

// ---- Sidebar on phones: a disclosure ----
document.querySelector('.cl-sidebar details')?.toggleAttribute('open', window.matchMedia('(min-width: 1000px)').matches);
