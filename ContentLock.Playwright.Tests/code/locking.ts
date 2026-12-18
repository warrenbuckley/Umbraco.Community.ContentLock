import { APIResponse, expect, Page, Response } from '@playwright/test';
import { closeActionsMenu } from './actionsMenu';

const lockAction = (page: Page) => page.getByTestId('entity-action:contentlock.entityaction.document.lock');

/**
 * Clicks Lock in a tree item's actions menu, as an editor would, and returns the Lock API response
 * whatever its status. Use this when the lock is expected to fail.
 */
export async function tryLockNode(page: Page, umbracoUi: any, name: string): Promise<Response> {
    await umbracoUi.content.clickActionsMenuForContent(name);
    await expect(lockAction(page)).toBeVisible();

    const responsePromise = page.waitForResponse((resp) => resp.url().includes('/umbraco/contentlock/api/v1/Lock/'));
    await lockAction(page).click();
    const response = await responsePromise;
    await closeActionsMenu(page);
    return response;
}

/** Locks a node through its actions menu, expects success and returns the parsed response. */
export async function lockNode(page: Page, umbracoUi: any, name: string): Promise<any> {
    const response = await tryLockNode(page, umbracoUi, name);
    expect(response.status(), `locking '${name}'`).toBe(200);
    return response.json();
}

/**
 * Overrides ContentLock settings at runtime through the E2E-only endpoint (ContentLock.E2E).
 * Keys are relative to the ContentLock section, e.g. { 'LockLimit:MaxLocksPerUser': '2' }.
 */
export async function setContentLockOptions(page: Page, options: Record<string, string>) {
    const query = new URLSearchParams(options).toString();
    const response = await page.request.get(`/umbraco/contentlock-e2e/api/options?${query}`);
    expect(response.ok()).toBeTruthy();
}

/** Removes every override set with setContentLockOptions. */
export async function resetContentLockOptions(page: Page) {
    const response = await page.request.get('/umbraco/contentlock-e2e/api/options/reset');
    expect(response.ok()).toBeTruthy();
}

/**
 * Umbraco 17+ keeps the backoffice access token in an httpOnly cookie, and only uses it for API requests
 * that send this placeholder bearer token (as the backoffice itself does). page.request shares the
 * page's cookies, so this calls the API as whoever is logged in on that page.
 */
const asLoggedInUser = { Authorization: 'Bearer [redacted]' };

/** Calls the ContentLock backoffice API (…/contentlock/api/v1/{path}) as the user logged in on `page`. */
export async function contentLockApi(page: Page, method: 'GET' | 'POST', path: string, data?: unknown): Promise<APIResponse> {
    return page.request.fetch(`/umbraco/contentlock/api/v1/${path}`, { method, data, headers: asLoggedInUser });
}

/** Calls Umbraco's Management API (…/management/api/v1/{path}) as the user logged in on `page`. */
export async function managementApi(page: Page, method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, data?: unknown): Promise<APIResponse> {
    return page.request.fetch(`/umbraco/management/api/v1/${path}`, { method, data, headers: asLoggedInUser });
}

/** Finds a document's key by name, searching the root and one level of children in the content tree. */
export async function documentKey(page: Page, name: string): Promise<string> {
    const tree = async (path: string) => {
        const response = await page.request.get(`/umbraco/management/api/v1/tree/document/${path}`, { headers: asLoggedInUser });
        expect(response.ok(), `reading the content tree (${path})`).toBeTruthy();
        return (await response.json()).items as Array<{ id: string; variants: Array<{ name: string }> }>;
    };
    const named = (items: Awaited<ReturnType<typeof tree>>) => items.find((i) => i.variants.some((v) => v.name === name));

    const roots = await tree('root?skip=0&take=100');
    const root = named(roots);
    if (root) return root.id;

    for (const parent of roots) {
        const child = named(await tree(`children?parentId=${parent.id}&skip=0&take=100`));
        if (child) return child.id;
    }
    throw new Error(`No document named '${name}' found`);
}
