// Run against the published app. Fake mode keeps the user's live plan untouched.
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const base = process.env.BASE_URL ?? 'http://localhost:8080';
const browser = await chromium.launch();
try {
    const page = await browser.newPage({ viewport: { width: 1280, height: 620 } });
    await page.addInitScript(() => localStorage.setItem('perftool.fakeMode', 'true'));
    await page.goto(base + '/plans');
    await page.getByRole('button', { name: 'Configure', exact: true }).first().click();
    await page.getByRole('button', { name: /Add scenario/ }).first().click();
    await page.locator('.pe-add-item[title="User journey"]').click();
    const panel = page.locator('.pe-insp-body');
    await panel.getByText('More options', { exact: true }).click();
    const trigger = panel.locator('.duration-trigger');
    const picker = page.locator('.duration-picker:popover-open');
    for (const height of [620, 400]) {
        await page.setViewportSize({ width: 1280, height });
        await trigger.evaluate(el => el.scrollIntoView({ block: 'end' }));
        await trigger.click();
        const rect = await picker.boundingBox();
        assert(rect.y >= 0 && rect.y + rect.height <= height, JSON.stringify(rect));
        await picker.getByRole('button', { name: 'Apply' }).click();
    }

    // Give the page room to scroll below the panel, then wheel past its last field.
    await page.evaluate(() => window.scrollTo(0, 0));
    assert(await page.evaluate(() => document.scrollingElement.scrollHeight > innerHeight));
    await panel.evaluate(el => { el.scrollTop = el.scrollHeight; });
    const box = await panel.boundingBox();
    await page.mouse.move(box.x + 30, box.y + box.height / 2);
    await page.mouse.wheel(0, 480);
    await page.waitForTimeout(300);
    assert.equal(await page.evaluate(() => window.scrollY), 0);
} finally {
    await browser.close();
}
