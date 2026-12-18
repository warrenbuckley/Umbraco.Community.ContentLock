// DIAGNOSTIC for #176, on a draft branch only: never merge.
import * as path from 'path';
import { test } from '../code/base';
import { APIResponse, Browser, Page } from '@playwright/test';
import { contentLockApi, documentKey, managementApi } from '../code/locking';

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');
const teamLeadAuthFile = path.join(__dirname, '../playwright/.auth/teamlead.json');
const teamLeadsGroup = 'Team Leads (ContentLock E2E)';

test.use({ storageState: warrenAuthFile });

/** Times a request (the test site's StallWatchdog dumps stacks for anything in flight > 3 s). */
async function timed(label: string, i: number, run: () => Promise<APIResponse>): Promise<{ ms: number; status: number }> {
    const start = Date.now();
    const response = await run();
    const ms = Date.now() - start;
    if (ms > 1000) console.log(`SLOW ${label} #${i}: ${ms} ms (status ${response.status()})`);
    return { ms, status: response.status() };
}

async function openAsTeamLead(browser: Browser): Promise<Page> {
    const context = await browser.newContext({ storageState: teamLeadAuthFile, ignoreHTTPSErrors: true });
    const page = await context.newPage();
    await page.goto('/umbraco/section/content');
    await page.waitForLoadState('networkidle');
    return page;
}

test('stall repro: save the team lead group while the team lead is signed in', async ({ page, browser }) => {
    test.setTimeout(30 * 60 * 1000);
    const iterations = Number(process.env.STALL_ITERATIONS ?? 40);

    // Open the backoffice first so the saved sign-in is refreshed: by the time this spec runs (last), the token
    // in the saved storage state may have been revoked by OpenIddict's replay protection.
    await page.goto('/umbraco/section/content');
    await page.waitForLoadState('networkidle');
    const probe = await managementApi(page, 'GET', 'user/current');
    console.log(`signed in as Warren: status ${probe.status()}`);

    const home = await documentKey(page, 'Home');
    const groups = await (await managementApi(page, 'GET', 'user-group?skip=0&take=100')).json();
    const group = groups.items.find((g: { name: string }) => g.name === teamLeadsGroup);
    const put = (perms: string[]) => managementApi(page, 'PUT', `user-group/${group.id}`, {
        name: teamLeadsGroup, alias: group.alias, icon: 'icon-users', sections: ['Umb.Section.Content'], languages: [],
        hasAccessToAllLanguages: true, documentRootAccess: true, mediaRootAccess: true,
        fallbackPermissions: ['Umb.Document.Read', ...perms], permissions: [],
    });
    await put(['ContentLock.Lock']);

    const lead = await openAsTeamLead(browser);
    const times: Record<string, number[]> = { lock: [], put: [], unlock: [] };
    for (let i = 0; i < iterations; i++) {
        times.lock.push((await timed('lock', i, () => contentLockApi(lead, 'GET', `Lock/${home}`))).ms);
        // A real save each time: alternate between two permission sets that both keep Lock
        times.put.push((await timed('put', i, () => put(i % 2 ? ['ContentLock.Lock'] : ['ContentLock.Lock', 'ContentLock.Unlocker']))).ms);
        times.unlock.push((await timed('unlock', i, () => contentLockApi(lead, 'GET', `Unlock/${home}`))).ms);
    }
    for (const [k, v] of Object.entries(times)) {
        const sorted = [...v].sort((a, b) => a - b);
        console.log(`${k}: n=${v.length} median=${sorted[Math.floor(v.length / 2)]} max=${sorted[v.length - 1]} ms`);
    }
    await lead.context().close();
});
