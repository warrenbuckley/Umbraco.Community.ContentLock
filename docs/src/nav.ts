/**
 * The sidebar. Pages under reference/ are added automatically (sorted by title); every other page
 * needs an entry here. `badge` shows a version chip, e.g. the release a feature arrived in.
 */
export interface NavLink {
	label: string;
	slug: string;
	badge?: string;
}
export interface NavGroup {
	label: string;
	items: NavLink[];
	autogenerate?: string;
}

export const nav: NavGroup[] = [
	{
		label: 'Getting started',
		items: [
			{ label: 'Introduction', slug: 'getting-started/introduction' },
			{ label: 'Installation', slug: 'getting-started/installation' },
			{ label: 'Quick start', slug: 'getting-started/quick-start' },
		],
	},
	{
		label: 'Features',
		items: [
			{ label: 'Content locking', slug: 'features/content-locking' },
			{ label: 'Dashboard', slug: 'features/dashboard' },
			{ label: 'Online users', slug: 'features/online-users' },
			{ label: 'Audio calling', slug: 'features/audio-calling', badge: '17.1.0+' },
		],
	},
	{
		label: 'Configuration',
		items: [
			{ label: 'Overview', slug: 'configuration/overview' },
			{ label: 'Online users', slug: 'configuration/online-users' },
			{ label: 'Audio calling', slug: 'configuration/audio-calling', badge: '17.1.0+' },
		],
	},
	{ label: 'Permissions', items: [{ label: 'Unlocker permission', slug: 'permissions' }] },
	{ label: 'Reference', items: [], autogenerate: 'reference/' },
	{ label: 'Changelog', items: [{ label: 'Changelog', slug: 'changelog' }] },
];

export const repo = 'https://github.com/warrenbuckley/Umbraco.Community.ContentLock';
export const editBase = `${repo}/edit/v17/dev/docs/src/content/docs/`;
