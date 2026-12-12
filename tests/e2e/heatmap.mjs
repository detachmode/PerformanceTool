// Run against the tracing example with at least two completed runs sharing an endpoint.
// BASE_URL=https://localhost:7050 node tests/e2e/heatmap.mjs
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const browser = await chromium.launch();
try {
  const page = await browser.newPage({ ignoreHTTPSErrors: true });
  const base = process.env.BASE_URL ?? 'https://localhost:7050';
  page.setDefaultTimeout(12000);
  const current = async () => (await page.request.get(base + '/api/runs/current?maxBees=1')).json();
  const live = await current();
  const running = ['Running', 'Paused'].includes(live.state);
  const loads = [];
  page.on('request', r => {
    if (r.method() === 'POST' && r.url().endsWith('/load')) loads.push(r.url());
  });
  await page.goto(base + '/compare');
  if (running) await page.waitForSelector('.active-run');
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await page.waitForSelector('.cmp-open-call:enabled');
    assert.equal(await page.locator('.cmp-cell.empty button').count(), 0);
    const cells = page.locator('.cmp-heat-table tbody tr').filter({
      has: page.locator('.cmp-open-call').nth(1)
    }).first().locator('.cmp-open-call');
    const cell = width === 1440 ? cells.first() : cells.last();
    const { runId, endpoint } = await cell.evaluate(button => {
      const td = button.closest('td');
      return {
        runId: td.closest('table').tHead.rows[0].cells[td.cellIndex].title,
        endpoint: td.parentElement.cells[0].title
      };
    });
    const detail = page.waitForResponse(r => new URL(r.url()).pathname.endsWith('/calls/detail'));
    if (width === 1440) {
      await cell.focus();
      await cell.press('Enter');
    } else {
      await cell.click();
    }
    const response = await detail;
    assert.equal(response.status(), 200);
    assert.equal(decodeURIComponent(new URL(response.url()).pathname), '/api/runs/' + runId + '/calls/detail');
    assert.equal(new URL(page.url()).searchParams.get('endpoint')?.toLowerCase(), endpoint.toLowerCase());
    await page.locator('.cl-head-title h1').filter({ hasText: endpoint }).waitFor();
    if (running) {
      assert.equal(new URL(page.url()).searchParams.get('run'), runId);
      await page.waitForSelector('[aria-label="Stored run calls"] time');
      const sorted = page.waitForResponse(r => r.url().includes('/calls/detail?') && r.url().includes('sort=time'));
      await page.locator('#cl-sort').selectOption('time');
      assert.equal(decodeURIComponent(new URL((await sorted).url()).pathname), '/api/runs/' + runId + '/calls/detail');
      assert.equal(new URL(page.url()).searchParams.get('run'), runId);
      assert.deepEqual(loads, []);
      const status = await current();
      assert.equal(status.runId, live.runId);
      assert.equal(status.state, live.state);
    }
    console.log(width, runId, endpoint);
    await page.goBack();
    await page.waitForURL('**/compare');
  }
} finally {
  await browser.close();
}
