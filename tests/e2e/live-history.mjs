// Run against an isolated local Beesharp host. Creates two runs using the host's own build info.
import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const base = process.env.BASE_URL ?? 'http://127.0.0.1:5481';
assert.equal(new URL(base).hostname, '127.0.0.1');
async function api(action, body) {
  const response = await fetch(base + '/api/runs/' + action, action === 'current' ? {} : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  });
  assert.ok(response.ok, await response.clone().text());
  return response.json();
}
const start = (label, durationSeconds) => api('start', { plan: {
  durationSeconds, scenarios: [{ scenarioId: 'http-get', label, ratePerMinute: 120,
    parameters: { url: base + '/build-info.json' } }]
} });

const browser = await chromium.launch();
let live;
try {
  const past = await start('Previous baseline', 3);
  const page = await browser.newPage({ viewport: { width: 1360, height: 800 } });
  page.setDefaultTimeout(12000);
  for (let i = 0; i < 50 && (await api('current')).state === 'Running'; i++)
    await page.waitForTimeout(200);
  assert.equal((await api('current')).state, 'Finished');
  live = await start('Current workload', 90);
  await page.goto(base);
  const badge = page.locator('.active-run');
  await badge.waitFor();
  const openHistory = async () => {
    await page.locator(`.run-table tr[title="${past.runId}"]`).click();
    await page.getByText('Previous baseline', { exact: true }).first().waitFor();
    assert.ok((await page.locator('.run-export').getAttribute('href')).includes(past.runId));
  };
  await openHistory();
  await badge.locator('strong').waitFor();
  assert.equal(await page.locator('.run-stop').count(), 0);
  await api('pause');
  await badge.filter({ hasText: 'Paused' }).waitFor();
  await page.locator('.run-context a[href="logs"]').click();
  await api('resume');
  await badge.filter({ hasText: 'Running' }).waitFor();
  await page.locator('.run-context a[href="overview"]').click();
  await page.getByText('Previous baseline', { exact: true }).first().waitFor();
  assert.equal((await api('current')).runId, live.runId);
  if (process.env.SHOTS) await page.screenshot({ path: process.env.SHOTS + '/history.png' });
  await page.setViewportSize({ width: 390, height: 844 });
  await page.locator('.top-phone .active-run').waitFor();
  if (process.env.SHOTS) await page.screenshot({ path: process.env.SHOTS + '/phone.png' });
  await badge.click();
  await page.getByText('Current workload', { exact: true }).first().waitFor();
  assert.ok((await page.locator('.run-export').getAttribute('href')).includes(live.runId));
  await page.setViewportSize({ width: 1360, height: 800 });
  await page.locator('.workspace-rail .recent-run').first().click();
  await badge.locator('strong').waitFor();
  await page.locator('.workspace-rail a[title="Runs"]').click();
  await page.locator('.home-card-live').click();
  await page.getByText('Current workload', { exact: true }).first().waitFor();
  await page.locator('.workspace-rail .recent-run').first().click();
  await badge.locator('strong').waitFor();
  await api('stop');
  live = null;
  await badge.waitFor({ state: 'detached' });
  assert.ok((await page.locator('.run-export').getAttribute('href')).includes(past.runId));
  console.log('History stayed selected through pause, resume, tab changes and stop. Both return paths worked.');
} finally {
  await browser.close();
  if (live && (await api('current')).runId === live.runId) await api('stop');
}
