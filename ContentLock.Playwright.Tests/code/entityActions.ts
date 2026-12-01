import { Page, expect } from "@playwright/test";
import { UiHelpers } from "@umbraco/playwright-testhelpers";

// Umbraco leaves the menu open after an action (Umbraco-CMS#19761); 17.8 only closes it on Escape, 17.3 only on the actions button
export async function closeEntityActionsMenu(page: Page, umbracoUi: UiHelpers, contentName: string) {
    // Any menu item of the open actions menu; the Content Lock ones re-render (Lock -> Unlock) right after an action
    const menuItem = page.locator('uui-menu-item[data-mark^="entity-action:"]').first();
    if (await menuItem.isHidden()) {
        return;
    }

    await page.keyboard.press('Escape');
    try {
        await expect(menuItem).toBeHidden({ timeout: 2000 });
    } catch {
        await umbracoUi.content.clickActionsMenuForContent(contentName);
        await expect(menuItem).toBeHidden();
    }
}
