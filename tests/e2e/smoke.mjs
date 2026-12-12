// Smoke test against a running Beesharp host (CI: the freshly built Docker image). Usage: BASE_URL=http://localhost:8080 node smoke.mjs
// Fails when the client does not boot: unresolved asset placeholders in index.html, missing _framework files, script errors,
// or the server API not answering. Exit code 1 on any failure.
import { chromium } from 'playwright';

const base = (process.env.BASE_URL ?? 'http://localhost:8080').replace(/\/$/, '');
const failures = [];
const check = (ok, what) => { console.log(`${ok ? 'ok  ' : 'FAIL'} ${what}`); if (!ok) failures.push(what); };

// 1. The server answers and index.html has its placeholders filled.
const indexRes = await fetch(`${base}/`);
const index = await indexRes.text();
check(indexRes.ok, `GET / -> ${indexRes.status}`);
check(!index.includes('{fingerprint}'), 'index.html has no #[.{fingerprint}] placeholder left');
check(!index.includes('<script type="importmap"></script>') && !index.includes('"imports":{}'), 'index.html has a filled importmap');

const api = await fetch(`${base}/api/scenarios`);
check(api.ok, `GET /api/scenarios -> ${api.status}`);

// 2. The WebAssembly client boots in a real browser, on / and on a deep link.
const browser = await chromium.launch();
try {
  for (const path of ['/', '/calls', '/editor']) {
    const page = await browser.newPage();
    const errors = [];
    // Every page boot auto-pairs the assistant (brain 0076): POST /api/agent/sessions/local first, falling back to an
    // explicit token-scoped session when the server refuses it. The refusal is expected behind Docker's port map (CI):
    // the endpoint only answers on loopback, and the container sees the browser's request coming from the bridge gateway.
    let refusedPair = 0; // POST /api/agent/sessions/local answered 4xx (expected outside loopback)
    let paired = false;  // a pair call succeeded (local auto-pair or the fallback session)
    const pairPath = r => new URL(r.url()).pathname;
    const isPairCall = r => r.request().method() === 'POST'
      && (pairPath(r) === '/api/agent/sessions' || pairPath(r) === '/api/agent/sessions/local');
    page.on('pageerror', e => errors.push(`page error: ${e.message}`));
    page.on('console', m => {
      if (m.type() !== 'error') return;
      // Chromium logs every non-2xx fetch as a console error; discount exactly the ones for the expected refusals.
      if (refusedPair > 0 && /Failed to load resource: the server responded with a status of \d{3} \(/.test(m.text())) { refusedPair--; return; }
      errors.push(`console: ${m.text()}`);
    });
    page.on('response', r => {
      if (!r.url().startsWith(base)) return;
      if (isPairCall(r)) {
        if (r.ok()) paired = true;
        else if (pairPath(r) === '/api/agent/sessions/local') refusedPair++;
        else errors.push(`${r.status()} ${r.url()}`); // the fallback session itself failing is a real error
        return;
      }
      if (r.status() >= 400) errors.push(`${r.status()} ${r.url()}`);
    });
    page.on('requestfailed', r => { if (r.url().startsWith(base)) errors.push(`request failed: ${r.url()} (${r.failure()?.errorText})`); });

    await page.goto(base + path);
    let booted = true;
    try {
      // The boot splash disappears once Blazor has rendered the layout; wait for a usable workspace navigation control.
      await page.locator('#boot-splash').waitFor({ state: 'detached', timeout: 60_000 });
      await page.locator('.workspace-start:visible, button[aria-label="Workspace menu"]:visible').first().waitFor({ timeout: 10_000 });
    } catch {
      booted = false;
      const msg = await page.locator('#boot-error-msg').textContent().catch(() => null);
      if (msg) errors.push(`boot error shown: ${msg}`);
    }
    // When local auto-pair is refused, the fallback session must still pair, or the assistant silently has no session.
    for (let i = 0; !paired && i < 100; i++) await page.waitForTimeout(100);
    check(booted, `client boots on ${path}`);
    check(paired, `assistant pairs with the server on ${path}`);
    check(errors.length === 0, `no errors on ${path}${errors.length ? ':\n       ' + errors.join('\n       ') : ''}`);
    await page.close();
  }
} finally {
  await browser.close();
}

if (failures.length) { console.error(`\n${failures.length} check(s) failed`); process.exit(1); }
console.log('\nall checks passed');
