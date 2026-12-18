// Run against the tracing Aspire host after a Shop full mix run with stored traces.
import { chromium } from 'playwright';
import assert from 'node:assert/strict';

const base = process.env.BASE_URL ?? 'https://localhost:7050';
const browser = await chromium.launch();
try {
  const fresh = async path => {
    const page = await browser.newPage({ ignoreHTTPSErrors: true, permissions: ['clipboard-read', 'clipboard-write'] });
    page.setDefaultTimeout(15000);
    page.on('pageerror', error => console.error(error.message));
    await page.goto(new URL(path, base).href);
    return page;
  };
  const copy = async page => {
    await page.getByRole('button', { name: 'Share link', exact: true }).click();
    await page.getByRole('menuitem', { name: 'Copy link to clipboard', exact: true }).click();
    await page.locator('.top .copy-ok').waitFor();
    return page.evaluate(() => navigator.clipboard.readText());
  };
  const api = await browser.newContext({ ignoreHTTPSErrors: true });
  const get = async path => (await api.request.get(base + '/api/runs' + path)).json();
  const runs = (await get('?limit=50')).filter(r => r.storedTraceCount > 0);
  assert.ok(runs.length, 'Start a tracing example run first');
  const id = (runs[1] ?? runs[0]).runId;
  const root = base + '/runs/' + encodeURIComponent(id);
  const snapshot = await get('/' + id + '/snapshot');
  const bee = snapshot.newBees[0];
  const scenario = root + '/scenario/' + (bee.entry + 1);
  const overview = await fresh(root);
  await overview.locator('.sc-card').first().waitFor();
  if (process.env.SHOTS) await overview.screenshot({path: process.env.SHOTS + '/run-link.png'});
  assert.equal(await copy(overview), root);
  await overview.setViewportSize({width: 390, height: 844});
  await overview.locator('.top-phone').waitFor();
  await overview.locator('.top-phone .icon-toggle').waitFor();
  assert.ok(await overview.locator('.top-phone').evaluate(el => el.scrollWidth <= el.clientWidth + 1));
  if (process.env.SHOTS) await overview.screenshot({path: process.env.SHOTS + '/run-link-phone.png'});
  await overview.setViewportSize({width: 1280, height: 720});
  for (const suffix of ['/calls?scenario=1', '/logs?scenario=1&level=error', '/environment', '/scenario/1?show=slow']) {
    await overview.goto(root + suffix);
    await overview.waitForURL(url => !url.pathname.startsWith('/runs/'));
    await overview.locator('.run-context, .call-list, .calls-page, .top .icon-toggle').first().waitFor();
    assert.equal(await copy(overview), root + suffix);
  }
  const target = scenario + '/bee/' + (bee.sequence + 1) + '?beeTab=calls';
  const detail = await fresh(target);
  await detail.locator('.bp[aria-label="Bee B' + (bee.sequence + 1) + '"]').waitFor();
  assert.equal(await copy(detail), target);
  const trace = (await get('/' + id + '/traces')).find(t => t.status === 'found' && t.spanCount > 1);
  const traceUrl = root + '/traces/' + trace.traceId;
  const traces = await fresh(traceUrl + '?show=failed');
  const span = traces.locator('.tx-item').nth(1);
  await span.click();
  const spanId = await span.locator('[data-span-bar]').getAttribute('data-span-bar');
  const link = await copy(traces);
  assert.equal(link, traceUrl + '?span=' + spanId + '&show=failed');
  const reopened = await fresh(link);
  await reopened.locator('#span-details').waitFor();
  assert.equal(await reopened.locator('.tx-item.picked [data-span-bar]').getAttribute('data-span-bar'), spanId);
  const missing = await fresh('/runs/missing-run-for-link-test/scenario/1');
  await missing.getByText('Could not open run', { exact: false }).first().waitFor();
  assert.equal(await missing.locator('.scn').count(), 0);
  console.log('Run, bee, pinned trace and missing run links passed');
} finally {
  await browser.close();
}
