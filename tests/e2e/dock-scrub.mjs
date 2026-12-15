// Run with node tests/e2e/dock-scrub.mjs. No server required.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright';

const assets = new URL('../../src/Beesharp.Client/wwwroot/', import.meta.url);
const browser = await chromium.launch();
try {
  const page = await browser.newPage({ viewport: { width: 390, height: 844 }, hasTouch: true });
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  await page.setContent(`<div class="chart-wrap" style="width:362px">
      <span class="dock-window"></span><button data-scale-by="0.5">+</button>
      <div class="dock-panel">
        <canvas class="dock-overview"></canvas><canvas class="dock-plot"></canvas>
        <canvas class="dock-track" tabindex="0"></canvas>
        <button class="dock-open"></button><button class="dock-back">Back</button>
        <span class="dock-name"></span><span class="dock-stat"></span><span class="dock-time"></span>
        <span class="dock-duration"></span><span class="dock-counts"></span>
      </div></div>`);
  await page.addStyleTag({ content: await readFile(new URL('app.css', assets), 'utf8') });
  const module = await readFile(new URL('dock-magnify.js', assets), 'utf8');
  await page.evaluate(async (source) => {
    document.documentElement.classList.add('phone');
    const { attach, update } = await import(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
    const panel = document.querySelector('.dock-panel');
    window.calls = [];
    attach(panel, { invokeMethodAsync: async (...args) => window.calls.push(args) });
    window.feed = (finished, from, to, burstInterval = 0) =>
      update(panel, {
        reset: true,
        finished,
        active: [],
        elapsed: 120,
        from,
        to,
        burstInterval,
        gain: 1,
        limit: 160,
      });
    const steady = Array.from({ length: 180 }, (_, i) => [i, ((i + 0.5) * 2) / 3, 500, i % 3]).flat();
    window.feed(steady, 55, 65);
  }, module);
  const plot = page.locator('.dock-plot'),
    rail = page.locator('.dock-track');
  const view = () => plot.evaluate((e) => [Number(e.dataset.start), Number(e.dataset.span)]);
  const name = () => page.locator('.dock-name').textContent();
  const frame = () =>
    page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))));
  const input = await page.context().newCDPSession(page);
  const touch = async (target, type, x) => {
    const box = await target.boundingBox();
    await input.send('Input.dispatchTouchEvent', {
      type,
      touchPoints: x == null ? [] : [{ x: box.x + x, y: box.y + box.height / 2 }],
    });
    await frame();
  };
  await touch(rail, 'touchStart', 60);
  const seen = [];
  for (const x of [70, 110, 150, 190, 230, 270, 310]) {
    await touch(rail, 'touchMove', x);
    seen.push(await name());
  }
  await touch(rail, 'touchEnd');
  assert.equal(await name(), seen.at(-1));
  assert.deepEqual(seen, ['B85', 'B87', 'B89', 'B91', 'B93', 'B95', 'B96']);
  assert.equal(await page.evaluate(() => window.calls.some(([method]) => method === 'Pick')), false);
  await touch(rail, 'touchStart', 180);
  await touch(rail, 'touchMove', 354);
  await page.waitForFunction(() => +document.querySelector('.dock-plot').dataset.start > 56);
  await touch(rail, 'touchEnd');
  const edge = await view();
  assert.equal(edge[1], 10);
  await page.waitForTimeout(380);
  assert.deepEqual(await view(), edge);

  await touch(plot, 'touchStart', 90);
  await touch(plot, 'touchMove', 171);
  const pan = await view();
  await touch(plot, 'touchEnd');
  assert.deepEqual(await view(), pan);
  assert.ok(Math.abs(edge[0] - pan[0] - 810 / 326) < 1e-5);

  // At a 12.5 second span, a little scheduling jitter mixes time buckets
  // with individual bars. Check the actual canvas edges, including the lens.
  await page.evaluate(() => {
    const ctx = document.querySelector('.dock-plot').getContext('2d');
    const clear = ctx.clearRect.bind(ctx),
      round = ctx.roundRect.bind(ctx);
    window.intersections = [];
    let right;
    ctx.clearRect = (...args) => {
      right = -Infinity;
      clear(...args);
    };
    ctx.roundRect = (x, y, w, h, radii) => {
      if (Array.isArray(radii)) {
        if (x < right) window.intersections.push([x, right]);
        right = x + w;
      }
      round(x, y, w, h, radii);
    };
    window.jitter = Array.from({ length: 180 }, (_, i) => [
      i,
      (i * 2) / 3 + (i % 3 === 1 ? 0.13 : 0),
      400 + i,
      i % 3,
    ]).flat();
  });
  for (const width of [362, 730]) {
    await page.locator('.chart-wrap').evaluate((el, width) => {
      el.style.width = width + 'px';
    }, width);
    for (const span of [12.5, 7.5, 15, 25, 30, 60]) {
      await page.evaluate((span) => window.feed(window.jitter, 44.8, 44.8 + span), span);
      await frame();
      await touch(rail, 'touchStart', 60);
      await touch(rail, 'touchMove', 210);
      await touch(rail, 'touchEnd');
      assert.deepEqual(
        await page.evaluate(() => window.intersections),
        [],
        'overlap at ' + width + 'px / ' + span + 's',
      );
    }
  }
  await page.locator('.chart-wrap').evaluate((el) => {
    el.style.width = '362px';
  });
  await frame();

  // Non-consecutive sequences, shuffled completion order, one clustered burst.
  await page.evaluate(() =>
    window.feed(
      Array.from({ length: 100 }, (_, i) => [3 * i, 60 + i / 10000, 500, i % 3])
        .reverse()
        .flat(),
      0,
      120,
      8,
    ),
  );
  await frame();
  await page.locator('.dock-open').click();
  const ids = await page.evaluate(() => window.calls.find(([m]) => m === 'Group')[1]);
  assert.deepEqual(
    ids,
    Array.from({ length: 100 }, (_, i) => i * 3),
  );
  const before = await name();
  await rail.press('ArrowRight');
  await frame();
  assert.notEqual(await name(), before);
  await page.locator('.dock-open').click();
  assert.equal(
    await page.evaluate(() => window.calls.find(([m]) => m === 'Pick')[1]),
    'a' + (Number((await name()).slice(1)) - 1),
  );
  await page.locator('.dock-back').click();
  assert.deepEqual(await view(), [0, 120]);

  // Desktop mouse hover + click on stacked (grouped) bar and single bee keeps the magnification lens active.
  await page.evaluate(() => document.documentElement.classList.remove('phone'));
  await frame();
  const lens = () => plot.evaluate((e) => Number(e.dataset.lens));
  const plotBox = await plot.boundingBox();
  const centerX = plotBox.x + plotBox.width / 2;
  const centerY = plotBox.y + plotBox.height / 2;
  // 1) Stacked (grouped) bar in the middle of [0, 120]
  await page.evaluate(() => {
    window.calls.length = 0;
  });
  await page.mouse.move(centerX, centerY);
  await page.waitForFunction(() => Number(document.querySelector('.dock-plot').dataset.lens) > 0.95);
  await page.mouse.down();
  await frame();
  assert.ok((await lens()) > 0.95, 'lens should stay active on mousedown over stacked bar');
  await page.mouse.up();
  await frame();
  assert.ok((await lens()) > 0.95, 'lens should stay active right after clicking stacked bar');
  await page.waitForTimeout(220);
  assert.ok((await lens()) > 0.95, 'lens should remain active while mouse still hovers stacked bar');
  assert.equal(await page.evaluate(() => window.calls.some(([m]) => m === 'Group')), true);

  // 2) Single bee bar (zoomed in so each bar is a single bee)
  await page.evaluate(() => {
    window.calls.length = 0;
    const steady = Array.from({ length: 180 }, (_, i) => [i, ((i + 0.5) * 2) / 3, 500, i % 3]).flat();
    window.feed(steady, 55, 65);
  });
  await frame();
  await page.mouse.move(centerX + 1, centerY);
  await page.waitForFunction(() => Number(document.querySelector('.dock-plot').dataset.lens) > 0.95);
  await page.mouse.down();
  await frame();
  assert.ok((await lens()) > 0.95, 'lens should stay active on mousedown over single bee');
  await page.mouse.up();
  await frame();
  assert.ok((await lens()) > 0.95, 'lens should stay active right after clicking single bee');
  await page.waitForTimeout(220);
  assert.ok((await lens()) > 0.95, 'lens should remain active while mouse still hovers single bee');
  assert.equal(await page.evaluate(() => window.calls.some(([m]) => m === 'Pick')), true);

  // 3) Moving the mouse away from the plot turns the lens off
  await page.mouse.move(0, 0);
  await page.waitForFunction(() => Number(document.querySelector('.dock-plot').dataset.lens) < 0.05);

  assert.deepEqual(errors, []);
} finally {
  await browser.close();
}
