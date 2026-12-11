// Installs the Chromium build that web-test-runner's own Playwright copy expects.
// `npx playwright` resolves to a different Playwright copy (from @playwright/cli),
// whose browser build can differ, so resolve the test runner's copy explicitly.
import { createRequire } from 'node:module';
import { spawnSync } from 'node:child_process';
import path from 'node:path';

const require = createRequire(import.meta.url);
const launcher = require.resolve('@web/test-runner-playwright');
// 'playwright/cli.js' is not an exported subpath, so locate it via the package.json
const playwrightPkg = require.resolve('playwright/package.json', { paths: [launcher] });
const playwrightCli = path.join(path.dirname(playwrightPkg), 'cli.js');

const result = spawnSync(process.execPath, [playwrightCli, 'install', ...process.argv.slice(2), 'chromium'], {
    stdio: 'inherit',
});
process.exit(result.status ?? 1);
