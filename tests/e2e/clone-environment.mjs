// Exercise the shared environment editor with browser-only data.
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const base = process.env.BASE_URL ?? 'http://localhost:8080';
const browser = await chromium.launch();
try {
    for (const width of [1120, 390]) {
        const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width, height: 893 } });
        await page.addInitScript(() => localStorage.setItem('perftool.fakeMode', 'true'));
        await page.goto(base);
        await page.locator('#boot-splash').waitFor({ state: 'detached' });
        if (await page.locator('.workspace-toggle:visible').count())
            await page.locator('.workspace-toggle:visible').click();
        await page.locator('a[href="environments"]:visible').first().click();
        const original = page.locator('.env-item[title="Staging"]');
        await original.click();
        const name = page.locator('#env-name');
        const values = page.locator('.env-row .val input');
        const read = () => values.evaluateAll(inputs => inputs.map(i => i.value));
        const before = await read();
        await page.getByRole('button', { name: 'Show value' }).click();
        const clone = page.getByRole('button', { name: 'Clone', exact: true });
        await clone.click();
        assert.equal(await name.inputValue(), 'Staging copy');
        assert.deepEqual(await read(), before);
        assert.equal(await values.last().getAttribute('type'), 'password');
        await values.first().fill('https://clone.example');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await original.click();
        assert.deepEqual(await read(), before);
        assert.equal(await original.locator('.tag').textContent(), 'active');
        await clone.click();
        assert.equal(await name.inputValue(), 'Staging copy 2');
        await name.fill('STAGING');
        assert(await page.locator('.env-foot .primary').isDisabled());
        await page.close();
    }
} finally {
    await browser.close();
}
