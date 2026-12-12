// Run against a tracing example bee with a recorded trace and at least one child span.
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const base = process.env.BASE_URL ?? 'https://localhost:7050';
const browser = await chromium.launch();
try {
    for (const width of [1440, 390]) {
        const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: { width, height: 900 }, hasTouch: width < 500 });
        const errors = [];
        page.on('pageerror', e => errors.push(e.message));
        const recent = await (await page.request.get(base + '/api/runs?limit=1')).json();
        const run = process.env.RUN_ID ?? recent[0].runId;
        await page.goto(base + '/traces?run=' + encodeURIComponent(run) + '&bee=' + (process.env.BEE ?? 1));
        const rows = page.locator('.tx-row.tx-item');
        await rows.nth(1).click();
        const count = await rows.count();
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await rows.nth(1).hover();
        await rows.nth(1).getByRole('button', { name: 'Focus branch' }).click();
        await page.waitForURL(/branch=/);
        assert((await rows.count()) < count);
        await page.getByRole('button', { name: '← Back' }).click();
        await rows.first().waitFor();
        assert.equal(await rows.count(), count);
        assert.deepEqual(errors, []);
        await page.close();
    }
} finally {
    await browser.close();
}
