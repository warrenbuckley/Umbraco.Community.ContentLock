import * as path from 'path';
import { test } from '../code/base';
import { ConstantHelper, UiHelpers } from '@umbraco-cms/acceptance-test-helpers';
import { expect, Page } from '@playwright/test';
import { closeActionsMenu } from '../code/actionsMenu';

// Issue #126 — UnlockOnPublish
// The test site is started with ContentLock__UnlockOnPublish=true (see playwright.config.ts).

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

test.afterEach(async ({ umbracoApi }) => {
    await umbracoApi.resetContentLocks();
});

// Lock a node through its entity action menu in the content tree, as an editor would
async function lockNode(page: Page, umbracoUi: UiHelpers, name: string): Promise<string> {
    await umbracoUi.content.clickActionsMenuForContent(name);
    const lockAction = page.getByTestId('entity-action:contentlock.entityaction.document.lock');
    await expect(lockAction).toBeVisible();

    const lockResponsePromise = page.waitForResponse((resp) =>
        resp.url().includes('/umbraco/contentlock/api/v1/Lock/') && resp.status() === 200
    );
    await lockAction.click();
    const lockData = await (await lockResponsePromise).json();
    await closeActionsMenu(page);
    return lockData.key as string;
}

// Edit a text field on the page and Save (not publish). Umbraco only republishes
// pages in a branch that have unpublished changes, so this puts the page into the branch publish.
async function saveUnpublishedChange(page: Page, contentKey: string) {
    await openWorkspace(page, contentKey);
    // Every page in the Clean Starter Kit test site has an SEO tab with text fields
    await page.getByRole('tab', { name: 'SEO' }).click();
    await page.locator('umb-property-editor-ui-text-box #input:visible').first().fill(`Edited ${Date.now()}`);
    const saved = page.waitForResponse((resp) =>
        resp.request().method() === 'PUT'
        && new URL(resp.url()).pathname === `/umbraco/management/api/v1/document/${contentKey}`
    );
    await page.getByTestId('workspace-action:Umb.WorkspaceAction.Document.Save').click();
    expect((await saved).ok()).toBeTruthy();
}

async function openWorkspace(page: Page, contentKey: string) {
    await page.goto(`/umbraco/section/content/workspace/document/edit/${contentKey}`);
    await page.waitForLoadState('networkidle');
}

// Resolves when the Management API publish request for this document has completed.
// 'Save and publish' calls .../update-and-publish; 'Publish with descendants' calls
// .../publish-with-descendants (which can finish in the background, so assertions below
// use retrying expects rather than assuming the lock state is final at this point).
function waitForPublish(page: Page, contentKey: string) {
    const publishUrl = new RegExp(`/umbraco/management/api/v1/document/${contentKey}/(update-and-publish|publish|publish-with-descendants)$`);
    return page.waitForResponse((resp) =>
        resp.request().method() === 'PUT' && publishUrl.test(new URL(resp.url()).pathname)
    );
}

test.describe('Unlock on publish (#126)', () => {

    test('publishing a page you have locked removes your lock', async ({ page, umbracoUi }) => {
        const homeKey = await lockNode(page, umbracoUi, 'Home');

        await openWorkspace(page, homeKey);
        const footerApp = page.locator('contentlock-workspacefooterapp');
        await expect(footerApp).toBeVisible({ timeout: 10000 });

        const published = waitForPublish(page, homeKey);
        await umbracoUi.content.clickSaveAndPublishButton();
        expect((await published).ok()).toBeTruthy();

        // Live: the SignalR broadcast clears the lock in the open workspace
        await expect(footerApp).not.toBeVisible({ timeout: 10000 });

        // Persisted: after a reload the page is still unlocked
        await openWorkspace(page, homeKey);
        await expect(page.locator('contentlock-workspacefooterapp')).not.toBeVisible({ timeout: 10000 });
    });

    test('publishing with descendants keeps locks held by other editors', async ({ page, umbracoUi, browser }) => {
        const restrictedContext = await browser.newContext({
            storageState: restrictedAuthFile,
            viewport: { width: 1920, height: 1080 },
            ignoreHTTPSErrors: true,
        });
        const restrictedPage = await restrictedContext.newPage();
        const restrictedUi = new UiHelpers(restrictedPage);

        try {
            // The restricted editor locks the child page 'About'...
            await restrictedPage.goto('/umbraco/section/content');
            await restrictedPage.waitForLoadState('networkidle');
            await restrictedUi.content.clickCaretButtonForContentName('Home');
            const aboutKey = await lockNode(restrictedPage, restrictedUi, 'About');

            // ...and saves a change to it without publishing
            await saveUnpublishedChange(restrictedPage, aboutKey);

            // Warren locks 'Home', saves a change and publishes it with its descendants (which includes 'About')
            const homeKey = await lockNode(page, umbracoUi, 'Home');
            await saveUnpublishedChange(page, homeKey);
            const published = waitForPublish(page, homeKey);
            await umbracoUi.content.clickViewMoreOptionsButton();
            await umbracoUi.content.clickPublishWithDescendantsButton();
            await umbracoUi.content.clickPublishWithDescendantsModalButton();
            expect((await published).ok()).toBeTruthy();

            // Warren's own lock on 'Home' is removed...
            await openWorkspace(page, homeKey);
            await expect(page.locator('contentlock-workspacefooterapp')).not.toBeVisible({ timeout: 10000 });

            // ...but the other editor's lock on 'About' is kept
            await openWorkspace(page, aboutKey);
            await expect(page.locator('contentlock-workspacefooterapp')).toBeVisible({ timeout: 15000 });
        } finally {
            await restrictedContext.close();
        }
    });
});
