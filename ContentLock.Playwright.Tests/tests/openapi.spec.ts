import { test } from '../code/base';
import { expect } from '@playwright/test';

// The package's OpenAPI document is used to generate the backoffice API client and is shown in Swagger.
// Attribute mistakes on the controllers (e.g. a duplicate response type) only break it at runtime,
// so check that it still builds and lists every endpoint.
test('the ContentLock OpenAPI document builds and lists every endpoint', async ({ request }) => {
    const response = await request.get('/umbraco/swagger/contentlock/swagger.json');
    expect(response.status(), (await response.text()).slice(0, 300)).toBe(200);

    const paths = Object.keys((await response.json()).paths);
    for (const endpoint of ['Lock/{key}', 'Unlock/{key}', 'BulkUnlock', 'TurnCredentials']) {
        expect(paths.some((p) => p.endsWith(endpoint)), `${endpoint} in ${paths.join(', ')}`).toBeTruthy();
    }
});
