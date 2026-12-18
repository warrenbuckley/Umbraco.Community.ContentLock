import * as path from "path";
import { test as setup } from "../code/base";
import { ConstantHelper } from '@umbraco-cms/acceptance-test-helpers';

const STORAGE_STATE = path.join(__dirname, '../playwright/.auth/teamlead.json');

// The team lead is created by the ContentLock.E2E AddTeamLeadTestUser migration, in the
// "Team Leads (ContentLock E2E)" group. lockPermission.spec.ts sets that group's permissions before each test.
setup('authenticate as team lead', async ({page, umbracoUi}) => {

  await page.goto("/umbraco");
  await page.waitForSelector('[name="username"]', { timeout: 60000 });
  await umbracoUi.login.enterEmail("teamlead@hackmakedo.com");
  await umbracoUi.login.enterPassword("password1234");
  await umbracoUi.login.clickLoginButton();
  // checkSections=false — the team lead only has the Content section
  await page.waitForLoadState('networkidle');
  await umbracoUi.login.goToSection(ConstantHelper.sections.content, false);
  await page.context().storageState({path: STORAGE_STATE});
});
