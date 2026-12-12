// Run against the tracing example with a completed Shop full mix run.
// BASE_URL=https://localhost:7050 node tests/e2e/bee-sheet.mjs
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const browser = await chromium.launch();
try {
  const page = await browser.newPage({
    ignoreHTTPSErrors: true,
    isMobile: true,
    hasTouch: true,
    viewport: { width: 390, height: 844 },
  });
  await page.goto(process.env.BASE_URL ?? 'https://localhost:7050');
  await page.locator('.home-history tbody tr td:first-child button').first().click();
  await page.locator('.sc-card .sc-title').first().click();
  await page.getByRole('tab', { name: 'Chart' }).tap();
  const sheet = page.locator('.bee-sheet');
  const plot = page.locator('.dock-plot');
  await plot.waitFor();
  const open = async () => {
    await page.locator('.dock-open').tap();
    await sheet.waitFor();
    await page.waitForURL(/sheet=1/);
  };
  const closed = async () => {
    await page.waitForURL((url) => !url.searchParams.has('sheet'));
    await sheet.waitFor({ state: 'hidden' });
    assert.equal(await page.locator('.scn').getAttribute('data-tab'), 'chart');
  };

  // Select a non-default bee, so the URL includes both bee and sheet.
  await page.locator('.dock-track').tap({ position: { x: 180, y: 30 } });
  await page.locator('.dock-open').tap();
  await page.locator('.dock-back').waitFor();
  await open();
  await page.waitForURL(/[?&]bee=\d+/);
  await sheet.getByRole('tab', { name: /Calls/ }).tap();
  await page.waitForURL(/beeTab=calls/);
  assert.equal(await page.locator('.scn').getAttribute('data-tab'), 'chart');
  await page.goBack();
  await closed();
  await open();
  await sheet.locator('.sheet-grab').tap();
  await page.locator('.bee-sheet.full').waitFor();
  await sheet.getByRole('button', { name: /Close Selected bee/i }).tap();
  await closed();
  await open();
  await page.locator('.sheet-backdrop').tap({ position: { x: 140, y: 155 } });
  await closed();
} finally {
  await browser.close();
}
