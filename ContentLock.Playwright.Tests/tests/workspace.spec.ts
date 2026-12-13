import * as path from 'path';
import { test } from '../code/base';
import { ConstantHelper } from '@umbraco-cms/acceptance-test-helpers';
import { expect } from '@playwright/test';
import { closeActionsMenu } from '../code/actionsMenu';

const warrenAuthFile = path.join(__dirname, '../playwright/.auth/user.json');
const restrictedAuthFile = path.join(__dirname, '../playwright/.auth/restricted-user.json');

test.use({
    storageState: warrenAuthFile,
    viewport: { width: 1920, height: 1080 },
});

test.beforeEach(async ({ page, umbracoUi, umbracoApi }) => {
    await page.goto('/umbraco');
    await umbracoUi.content.goToSection(ConstantHelper.sections.content);
    await umbracoApi.resetContentLocks();
});

// Helper: lock 'Home' via the entity action menu and return the content key from the API response.
async function lockHomeNode(page: any, umbracoUi: any): Promise<string> {
    await umbracoUi.content.clickActionsMenuForContent('Home');
    await expect(page.getByTestId('entity-action:contentlock.entityaction.document.lock')).toBeVisible();

    const lockResponsePromise = page.waitForResponse((resp: any) =>
        resp.url().includes('/umbraco/contentlock/api/v1/Lock/') && resp.status() === 200
    );
    await page.getByTestId('entity-action:contentlock.entityaction.document.lock').click();
    const lockResponse = await lockResponsePromise;
    const lockData = await lockResponse.json();

    // Make sure the actions menu is closed (see closeActionsMenu for why)
    await closeActionsMenu(page);

    return lockData.key as string;
}

test.describe('Workspace Footer App', () => {

    test('workspace footer is visible when the current user has locked the page', async ({ page, umbracoUi }) => {
        // Warren locks Home and gets the content key from the API response
        const contentKey = await lockHomeNode(page, umbracoUi);

        // Navigate to the locked content workspace using the Umbraco Bellissima deep-link URL.
        // Wait for networkidle so SignalR has time to deliver the lock state to the workspace context.
        await page.goto(`/umbraco/section/content/workspace/document/edit/${contentKey}`);
        await page.waitForLoadState('networkidle');

        // The workspace footer app element should be present and visible
        const footerApp = page.locator('contentlock-workspacefooterapp');
        await expect(footerApp).toBeVisible({ timeout: 10000 });
    });

    test('workspace footer is visible for a user viewing a page locked by another user', async ({ page, umbracoUi, browser }) => {
        // Warren locks Home and captures the content key
        const contentKey = await lockHomeNode(page, umbracoUi);

        // Open a second browser context for the restricted user (no ContentLock.Unlocker permission)
        const restrictedContext = await browser.newContext({
            storageState: restrictedAuthFile,
            viewport: { width: 1920, height: 1080 },
            ignoreHTTPSErrors: true,
        });
        const restrictedPage = await restrictedContext.newPage();

        try {
            // Restricted user navigates to the locked content's workspace.
            // First establish the backoffice shell, then navigate to the workspace.
            await restrictedPage.goto('/umbraco');
            await restrictedPage.waitForLoadState('networkidle');
            await restrictedPage.goto(
                `/umbraco/section/content/workspace/document/edit/${contentKey}`
            );
            await restrictedPage.waitForLoadState('networkidle');

            // The footer app should show the page is locked by someone else.
            // Allow extra time for SignalR to deliver the lock state to this new client.
            const footerApp = restrictedPage.locator('contentlock-workspacefooterapp');
            await expect(footerApp).toBeVisible({ timeout: 15000 });
        } finally {
            await restrictedContext.close();
        }
    });

    test('workspace footer is not visible when the page is unlocked', async ({ page, umbracoUi, umbracoApi }) => {
        // Lock Home and navigate to the workspace — confirm the footer shows the locked state.
        const contentKey = await lockHomeNode(page, umbracoUi);
        await page.goto(`/umbraco/section/content/workspace/document/edit/${contentKey}`);
        await page.waitForLoadState('networkidle');

        const footerApp = page.locator('contentlock-workspacefooterapp');
        await expect(footerApp).toBeVisible({ timeout: 10000 });

        // Reset all locks via the E2E test API while staying on the workspace page. This:
        //   1. Deletes all locks from the database
        //   2. Broadcasts RemoveAllLocksToClients via SignalR to all connected clients
        // The workspace context observes contentLocks reactively — on receiving the broadcast
        // it sets pageState = Unlocked, so the footer stops showing "locked" text.
        await umbracoApi.resetContentLocks();

        // After the SignalR broadcast the workspace footer should disappear or no longer be visible.
        await expect(footerApp).not.toBeVisible({ timeout: 10000 });
    });

    // Regression test for https://github.com/warrenbuckley/Umbraco.Community.ContentLock/issues/101
    // The SignalR client must register its handlers BEFORE calling start(). The server pushes the
    // current locks from OnConnectedAsync straight after the handshake; if that push is processed
    // before the handlers exist, it is silently dropped and the client never learns about the lock.
    //
    // Whether that happens depends on timing: it only bites when the handshake response and the
    // pushes arrive in the same WebSocket message. A normal run almost never hits that, so this test
    // forces the worst case: it holds back the handshake response and every message up to
    // ReceiveLatestContentLocks, then delivers them to the page as ONE WebSocket message.
    test('lock state pushed on connect is not lost when it arrives with the SignalR handshake', async ({ page, umbracoUi }) => {
        // Lock Home so the lock exists before the next SignalR connection is made
        const contentKey = await lockHomeNode(page, umbracoUi);

        // SignalR JSON protocol: every message ends with the ASCII record separator
        await page.routeWebSocket(/ContentLockHub/, (ws) => {
            const server = ws.connectToServer();
            let held = '';
            let releasing = false;
            const release = () => {
                if (held) ws.send(held);
                held = '';
                releasing = true;
            };
            // Safety net: if the server ever stops sending the locks on connect, don't hang the page
            setTimeout(release, 5000);

            server.onMessage((message) => {
                if (releasing || typeof message !== 'string') {
                    ws.send(message);
                    return;
                }
                held += message;
                if (message.includes('ReceiveLatestContentLocks')) release();
            });
        });

        // A full page load opens a new SignalR connection, so the only way this client can learn
        // about the existing lock is the ReceiveLatestContentLocks push from OnConnectedAsync.
        await page.goto(`/umbraco/section/content/workspace/document/edit/${contentKey}`);
        await page.waitForLoadState('networkidle');

        const footerApp = page.locator('contentlock-workspacefooterapp');
        await expect(footerApp).toBeVisible({ timeout: 10000 });
    });
});

test.describe('Lock/Unlock Entity Actions Visibility', () => {

    test('Lock action is visible and Unlock action is hidden when page is not locked', async ({ page, umbracoUi }) => {
        await umbracoUi.content.clickActionsMenuForContent('Home');

        // Lock should be available (no lock in place)
        await expect(page.getByTestId('entity-action:contentlock.entityaction.document.lock')).toBeVisible();

        // Unlock should not be present (nothing to unlock)
        await expect(page.getByTestId('entity-action:contentlock.entityaction.document.unlock')).not.toBeVisible();
    });

    test('Unlock action is visible and Lock action is hidden when page is locked', async ({ page, umbracoUi, dashboard }) => {
        // Lock the page first
        await lockHomeNode(page, umbracoUi);

        // Use the Content Lock dashboard as a SignalR sync point before re-opening entity actions.
        // Entity action conditions are evaluated on menu open — if SignalR hasn't delivered the
        // AddLockToClients event yet, conditions still show Lock instead of Unlock.
        await dashboard.goto();
        await dashboard.showsNumberOfLocks(1);

        // Navigate back to the content section
        await umbracoUi.content.goToSection(ConstantHelper.sections.content);

        // Re-open the actions menu — conditions now reflect the current lock state
        await umbracoUi.content.clickActionsMenuForContent('Home');

        // After locking, Unlock should be available and Lock hidden
        await expect(page.getByTestId('entity-action:contentlock.entityaction.document.unlock')).toBeVisible();
        await expect(page.getByTestId('entity-action:contentlock.entityaction.document.lock')).not.toBeVisible();
    });

    test('restricted user cannot see Unlock action for a page locked by another user', async ({ page, umbracoUi, browser }) => {
        // Warren locks Home
        const contentKey = await lockHomeNode(page, umbracoUi);

        // Open a browser context as the restricted user
        const restrictedContext = await browser.newContext({
            storageState: restrictedAuthFile,
            viewport: { width: 1920, height: 1080 },
            ignoreHTTPSErrors: true,
        });
        const restrictedPage = await restrictedContext.newPage();

        try {
            // Restricted user navigates to the locked content workspace
            await restrictedPage.goto('/umbraco');
            await restrictedPage.waitForLoadState('networkidle');
            await restrictedPage.goto(
                `/umbraco/section/content/workspace/document/edit/${contentKey}`
            );
            await restrictedPage.waitForLoadState('networkidle');

            // Open the entity actions menu on the workspace.
            // Use .first() — there are multiple umb-entity-actions-bundle elements in the page;
            // we want the workspace header one.
            await restrictedPage.locator('umb-entity-actions-bundle').first().click();

            // The Unlock action should not be visible (no ContentLock.Unlocker permission)
            await expect(
                restrictedPage.getByTestId('entity-action:contentlock.entityaction.document.unlock')
            ).not.toBeVisible();
        } finally {
            await restrictedContext.close();
        }
    });
});
