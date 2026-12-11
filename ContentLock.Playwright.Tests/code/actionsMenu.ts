import { expect, Page } from '@playwright/test';

/**
 * Ensures the tree item actions menu is closed after an entity action has been clicked.
 *
 * Previously the menu stayed open after an entity action (https://github.com/umbraco/Umbraco-CMS/issues/19761),
 * so tests toggled it closed by clicking the actions button again. Depending on the backoffice/browser version
 * the menu may now close by itself, in which case that toggle click re-opens it instead.
 *
 * Pressing Escape closes the menu if it is open and does nothing if it is already closed,
 * so this works either way.
 */
export async function closeActionsMenu(page: Page): Promise<void> {
    await page.keyboard.press('Escape');
    // Only match our Lock/Unlock menu items: other entity actions (e.g. the tree's "Create" button)
    // are always visible outside of the menu.
    await expect(page.getByTestId(/^entity-action:contentlock\.entityaction\./).first()).toBeHidden();
}
