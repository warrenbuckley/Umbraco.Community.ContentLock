import { playwrightLauncher } from '@web/test-runner-playwright';
import { esbuildPlugin } from '@web/dev-server-esbuild';

export default {
    files: 'src/**/*.test.ts',
    nodeResolve: {
        exportConditions: ['browser', 'module', 'import', 'default'],
        mainFields: ['browser', 'module', 'main'],
    },
    browsers: [
        // Uses the Chromium that Playwright manages (install with `npx playwright install chromium`)
        playwrightLauncher({ product: 'chromium' }),
    ],
    plugins: [
        esbuildPlugin({
            ts: true,
            tsconfig: './tsconfig.test.json',
        }),
    ],
    // Serve mockServiceWorker.js from the root so MSW can register it
    rootDir: '.',
    coverageConfig: {
        include: ['src/**/*.ts'],
        exclude: ['src/**/*.test.ts', 'src/api/**'],
    },
};
