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
        await rows.nth(1).waitFor();
        const count = await rows.count();
        const row = rows.nth(1);
        const details = page.getByRole('dialog', { name: 'Span details' });
        if (width > 500) {
            await row.hover();
            await page.getByRole('tooltip').waitFor();
            await row.click();
        } else {
            await row.tap();
        }
        await details.waitFor();
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
        await details.getByText('Trace and span IDs').click();
        await details.getByRole('button', { name: 'Copy span ID' }).waitFor();
        await page.keyboard.press('Escape');
        await details.waitFor({ state: 'hidden' });
        await row.press('Enter');
        await details.getByRole('button', { name: 'Close span details' }).click();
        await details.waitFor({ state: 'hidden' });
        await row.click();
        await details.getByRole('button', { name: 'Focus branch' }).click();
        await page.waitForURL(/branch=/);
        assert((await rows.count()) < count);
        await page.getByRole('button', { name: '← Back' }).click();
        await rows.first().waitFor();
        assert.equal(await rows.count(), count);
        const saved = page.locator('.tx-entry[aria-pressed=true] code');
        if (await saved.count()) {
            const traceId = await saved.textContent();
            const query = page.locator('#trace-query');
            await query.fill(traceId.toUpperCase());
            await query.press('Enter');
            await page.waitForURL(url => url.searchParams.get('traceId') === traceId.toLowerCase());
            await rows.first().waitFor();
            assert.equal(await rows.count(), count);
        }
        const steps = page.getByLabel('Isolate step');
        if (await steps.count()) {
            const stepId = await steps.locator('option').nth(1).getAttribute('value');
            const step = rows.filter({ has: page.locator(`[data-span-bar="${stepId}"]`) });
            const color = await step.locator('small').evaluate(el => el.style.color);
            await steps.selectOption({ index: 1 });
            await page.waitForURL(/branch=/);
            assert(await rows.count() < count);
            assert.equal(await rows.first().locator('small').evaluate(el => el.style.color), color);
            await steps.selectOption('');
            await page.waitForURL(url => !url.searchParams.has('branch'));
            assert.equal(await rows.count(), count);
        }
        assert.deepEqual(errors, []);
        await page.close();
    }
} finally {
    await browser.close();
}
