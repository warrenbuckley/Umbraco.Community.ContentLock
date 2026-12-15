import { expect, Page, Response } from '@playwright/test';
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
