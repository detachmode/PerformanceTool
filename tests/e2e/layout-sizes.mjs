// Layout check at many window sizes against a running Beesharp host (brain 0059, 0068). Usage:
//   BASE_URL=http://127.0.0.1:5411 node layout-sizes.mjs [--shots <folder>] [--widths 1920,1440] [--heights 700,1000]
// For every width x height it opens the app in Fake mode (seeded run, no server data needed) and visits the Overview (finished, running, edit mode with the scenario
// settings side panel), the scenario page, Calls, Logs, Editor and Environment. On each it checks:
//   - no horizontal page scrollbar (document.scrollingElement.scrollWidth <= innerWidth),
//   - the workspace header and run tabs do not overflow and their items do not overlap,
//   - fixed side panels (the scenario settings panel) reach from the header to the bottom edge, with no gap and not hidden behind it.
// Exit code 1 on any failure. With --shots a screenshot per state and size goes into the folder (deviceScaleFactor 1).
import { chromium } from 'playwright';
import { mkdirSync } from 'node:fs';

const arg = name => { const i = process.argv.indexOf(`--${name}`); return i > 0 ? process.argv[i + 1] : null; };
const base = (process.env.BASE_URL ?? 'http://127.0.0.1:5411').replace(/\/$/, '');
const widths = (arg('widths') ?? '1920,1600,1440,1280,1100,1024,960,900,861,800,761,390').split(',').map(Number);
const heights = (arg('heights') ?? '700,1000').split(',').map(Number);
const shots = arg('shots');
if (shots) mkdirSync(shots, { recursive: true });

const failures = [];
const report = (size, state, what) => { const m = `${size} ${state}: ${what}`; failures.push(m); console.log('FAIL', m); };

/** Runs in the page: the layout problems of the current state. */
function inspect() {
  const problems = [];
  const vw = window.innerWidth, vh = window.innerHeight;
  const se = document.scrollingElement;
  if (se.scrollWidth > vw + 1) problems.push(`horizontal page scroll: scrollWidth ${se.scrollWidth} > ${vw}`);
  const vis = e => { const r = e.getBoundingClientRect(); const c = getComputedStyle(e); return r.width > 0 && r.height > 0 && c.visibility !== 'hidden' && c.display !== 'none'; };
  const overlap = (a, b) => { const x = Math.min(a.right, b.right) - Math.max(a.left, b.left), y = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top); return x > 3 && y > 3; };
  const name = e => (e.className && typeof e.className === 'string' ? '.' + e.className.trim().split(/\s+/)[0] : e.tagName.toLowerCase()) + (e.textContent ? ` "${e.textContent.trim().slice(0, 18)}"` : '');
  if (document.querySelector('.player, .tabbar, .runbar')) problems.push('unexpected bottom bar');
  if (!document.querySelector('.breadcrumbs')) problems.push('missing breadcrumbs');
  for (const sel of ['.top', '.run-context']) {
    const bar = [...document.querySelectorAll(sel)].find(vis);
    if (!bar) continue;
    if (bar.scrollWidth > bar.clientWidth + 1) problems.push(`${sel} overflows: scrollWidth ${bar.scrollWidth} > ${bar.clientWidth}`);
    const br = bar.getBoundingClientRect();
    if (br.right > vw + 1 || br.left < -1) problems.push(`${sel} outside the window (${Math.round(br.left)}..${Math.round(br.right)})`);
    // The bar's leaf items (a leaf = an element whose children are all text), not wrappers: they must stay inside it and not overlap each other.
    const items = [...bar.querySelectorAll('*')].filter(e => vis(e) && e.children.length === 0 && getComputedStyle(e).position !== 'absolute' && e.getBoundingClientRect().width > 4 && !e.closest('.dd-menu') && !e.closest('svg'));
    for (const e of items) {
      const r = e.getBoundingClientRect();
      if (r.right > br.right + 1 || r.left < br.left - 1) problems.push(`${sel}: ${name(e)} sticks out of the bar`);
      if (r.bottom > br.bottom + 1 || r.top < br.top - 1) problems.push(`${sel}: ${name(e)} sticks out vertically (wrapped?)`);
      if (sel !== '.top' && e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).textOverflow === 'ellipsis') problems.push(`${sel}: ${name(e)} is cut off (ellipsis)`);
    }
    for (let i = 0; i < items.length; i++) for (let j = i + 1; j < items.length; j++) {
      if (items[i].contains(items[j]) || items[j].contains(items[i])) continue;
      if (overlap(items[i].getBoundingClientRect(), items[j].getBoundingClientRect())) problems.push(`${sel}: ${name(items[i])} overlaps ${name(items[j])}`);
    }
  }
  const grid = document.querySelector('.scenario-grid');
  if (grid && vis(grid)) {
    const columns = getComputedStyle(grid).gridTemplateColumns.split(' ').length;
    if (columns > 4 || (grid.clientWidth >= 1200 && columns !== 4))
      problems.push(`unexpected scenario grid: ${columns} columns at ${grid.clientWidth}px`);
    for (const row of grid.querySelectorAll('.sc-outcomes')) {
      const cells = [...row.children];
      const bounds = row.getBoundingClientRect();
      if (!cells.length || cells.length > 3 || cells.some(cell => /^0(?:\.0)?%/.test(cell.textContent.trim())))
        problems.push('unexpected empty or zero outcome');
      const width = bounds.width / cells.length;
      cells.forEach((cell, i) => {
        const rect = cell.getBoundingClientRect();
        if (Math.abs(rect.width - width) > 1 || Math.abs(rect.left - bounds.left - i * width) > 1)
          problems.push('scenario outcomes do not share the row equally');
      });
    }
    const outcomes = grid.querySelectorAll('.sc-outcomes .sc-big');
    if (new Set(Array.from(outcomes, item => getComputedStyle(item).fontSize)).size > 1)
      problems.push('scenario percentages use different font sizes');
    for (const item of grid.querySelectorAll('.sc-outcomes, .sc-outcomes .sc-big')) {
      if (item.scrollWidth > item.clientWidth + 1) problems.push(`scenario legend overflows: ${item.textContent.trim()}`);
    }
    const panel = document.querySelector('.ed-side.open');
    if (vw > 860 && panel && grid.getBoundingClientRect().right > panel.getBoundingClientRect().left + 1)
      problems.push('plan cards run under the settings panel');
  }
  // Fixed side panels: from the header to the window bottom, no gap.
  const top = document.querySelector('.run-context') ?? document.querySelector('.top');
  const topBottom = top ? top.getBoundingClientRect().bottom : 0;
  const floorY = vh;
  for (const sel of ['.ed-side', '.asst', '.asst-panel']) {
    for (const p of document.querySelectorAll(sel)) {
      if (!vis(p) || getComputedStyle(p).position !== 'fixed') continue;
      const r = p.getBoundingClientRect();
      if (Math.abs(r.top - topBottom) > 2) problems.push(`${sel} starts at ${Math.round(r.top)}, top bar ends at ${Math.round(topBottom)}`);
      if (Math.abs(r.bottom - floorY) > 2) problems.push(`${sel} ends at ${Math.round(r.bottom)}, expected ${Math.round(floorY)} (window bottom)`);
      if (r.left < 0 || r.right > vw + 1) problems.push(`${sel} outside the window (${Math.round(r.left)}..${Math.round(r.right)})`);
    }
  }
  return problems;
}

const browser = await chromium.launch();
try {
  for (const h of heights) for (const w of widths) {
    const size = `${w}x${h}`;
    const page = await browser.newPage({ viewport: { width: w, height: h }, deviceScaleFactor: 1 });
    page.on('pageerror', e => report(size, 'page', `script error: ${e.message}`));
    const phone = w <= 760;
    const state = async (name, setup) => {
      try { if (setup) await setup(); } catch (e) { report(size, name, `could not set up: ${e.message.split('\n')[0]}`); return; }
      await page.waitForTimeout(500);
      const problems = await page.evaluate(inspect);
      for (const p of problems) report(size, name, p);
      if (shots) await page.screenshot({ path: `${shots}/${size}-${name}.png` });
      console.log(problems.length ? 'bad ' : 'ok  ', size, name);
    };
    const go = async (path, tab) => {
      const link = page.locator(`a[href="${path}"]:visible`).first();
      if (await link.count()) await link.click(); else await page.goto(`${base}/${path}`);
      await page.waitForTimeout(1200);
    };
    // Choose the seeded simulator before boot, even when the Runs page has no run switcher.
    await page.addInitScript(() => localStorage.setItem('perftool.fakeMode', 'true'));
    await page.goto(`${base}/`);
    await page.locator('#boot-splash').waitFor({ state: 'detached', timeout: 60_000 });
    await page.waitForTimeout(1500);

    await state('runs');
    await state('overview-finished', () => go('overview'));
    await state('overview-plan', async () => {
      await go('plans');
      await page.getByRole('button', { name: 'Configure', exact: true }).first().click();
      await page.waitForSelector('.run-pf-trigger');
    });
    if (!phone) {
      await state('overview-edit-panel', async () => {
        await page.waitForTimeout(600);
        await page.locator('.pe-card').first().click();
        await page.waitForSelector('.ed-side', { timeout: 5000 });
      });
      await page.getByRole('button', { name: 'Close panel', exact: true }).first().click();
    }
    await state('overview-running', async () => {
      await page.getByRole('button', { name: /Start run/ }).first().click();
      await page.waitForTimeout(1500);
    });
    await state('settings-running', async () => {
      if (!await page.locator('.workspace-rail').isVisible()) {
        await page.getByRole('button', { name: 'Workspace menu' }).click();
      }
      await page.locator('.workspace-settings:visible').click();
      await page.waitForSelector('#set-mag');
      if (await page.locator('.run-context').count()) throw new Error('Settings has run tabs');
      await page.waitForSelector('.active-run');
    });
    await page.locator('.active-run').click();
    await page.locator('.run-toggle').click();
    await page.getByRole('button', {name:'Resume run'}).click();
    await page.locator('.run-stop').click();
    await page.locator('.active-run').waitFor({ state: 'detached' });
    await state('scenario', async () => { await page.locator('.sc-card').first().click(); await page.waitForSelector('.scn', { timeout: 5000 }); });
    const overview = page.locator('.run-context a[href="overview"]');
    if (await overview.evaluate(link => link.classList.contains('active')))
      report(size, 'scenario', 'Overview is still highlighted on a scenario');
    await overview.click();
    await page.waitForSelector('.run-context a.active[href="overview"]');
    await page.waitForSelector('.run-overview');
    await state('calls', () => go('calls'));
    if (phone) {
      await page.waitForSelector('.run-identity time');
      await page.locator('.endpoint-picker').click();
      await page.waitForSelector('.endpoint-sheet');
      await page.locator('.endpoint-sheet .sheet-close').click();
    }
    await state('logs', () => go('logs'));
    if (!phone) {
      const levels = page.locator('.lg-filters [aria-label="Level"] button');
      const scenario = page.locator('.lg-filters [aria-label="Scenario"] button').first();
      await scenario.waitFor();
      const top = (await scenario.boundingBox()).y;
      await scenario.click();
      await page.waitForSelector('.lg-filters [aria-label="Scenario"] button[aria-pressed="true"]');
      if (await levels.count() !== 6 || (await scenario.boundingBox()).y !== top)
        throw new Error('Changing the log scenario moved the filters or hid a level');
    }
    await go('overview');
    await page.waitForSelector('.run-overview');
    await state('editor', () => go('editor'));
    await state('environment', () => go('environment'));
    await page.close();
  }
} finally {
  await browser.close();
}

if (failures.length) { console.error(`\n${failures.length} layout problem(s)`); process.exit(1); }
console.log('\nlayout ok at every size');
