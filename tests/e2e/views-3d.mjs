// Use a tracing host with recent completed runs that share endpoints and include failures.
import { chromium } from 'playwright';
import assert from 'node:assert/strict';

const browser = await chromium.launch();
try {
  const page = await browser.newPage({ ignoreHTTPSErrors: true, viewport: {width:1440,height:900}, hasTouch:true });
  page.setDefaultTimeout(10000);
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  page.on('console', m => {
    if (m.text().includes('Unhandled exception rendering component')) errors.push(m.text());
  });
  const base = process.env.BASE_URL ?? 'https://localhost:7050';
  await page.goto(base + '/');
  await page.locator('.recent-run').first().click();
  await page.waitForSelector('.history-info-stats');
  await page.locator('a[href="experimental"]:visible').click();
  await page.locator('a[href="3d"]').click();
  const canvas = page.locator('.v3d-canvas');
  const nav = action => page.locator('[data-nav="'+action+'"]').click();
  const tab = name => page.getByRole('tab',{name, exact:true}).click();
  const frame = async () => {
    await page.waitForTimeout(650);
    return canvas.evaluate(el => el.toDataURL().length);
  };
  await page.waitForSelector('.v3d-play:visible');
  for (const name of ['Terrain','Latency','Run history','Errors','Swarm','Calls','Bottlenecks']) {
    await tab(name);
    await page.waitForTimeout(350);
    assert.equal(await page.locator('.v3d-page [role=tab][aria-selected=true]').innerText(), name);
  }
  await page.waitForSelector('.v3d-play:visible');
  const initial = await frame();
  assert(initial > 10000);
  const {x,y,width,height} = await canvas.boundingBox();
  await page.mouse.move(x+width/2,y+height/2);
  await page.mouse.down({button:'right'});
  await page.mouse.move(x+width/2+74,y+height/2+20,{steps:5});
  await page.mouse.up({button:'right'});
  assert.notEqual(await frame(),initial);
  await canvas.press('Home');
  await nav('top');
  await page.waitForSelector('[data-pose=top]');
  await nav('home');
  await nav('failure');
  await page.waitForSelector('.v3d-selection .v3d-stat-grid');
  await nav('focus');
  await page.locator('[aria-label="Clear selection"]').click();
  await nav('all');
  await nav('play');
  await page.waitForSelector('[aria-label="Pause timeline"]');
  await nav('play');
  await nav('all');
  await page.getByRole('button',{name:'Fullscreen'}).click();
  await page.waitForSelector('.v3d-page.wide');
  await page.keyboard.press('Escape');
  await page.waitForSelector('.v3d-page.wide',{state:'detached'});
  await page.setViewportSize({width:390,height:844});
  await nav('home');
  const before = await frame();
  const box = await canvas.boundingBox();
  const cdp = await page.context().newCDPSession(page);
  const touch = (type,offset,pan=0) => cdp.send('Input.dispatchTouchEvent', {
    type, touchPoints: type==='touchEnd' ? [] : [-1,1].map((sign,id)=>({
      id, x:box.x+box.width/2+sign*offset+pan, y:box.y+box.height/2
    }))
  });
  await touch('touchStart',40);
  await touch('touchMove',85,15);
  await touch('touchEnd',0);
  assert.notEqual(await frame(),before);
  assert.equal(await page.locator('.v3d-page.has-pick').count(),0);
  await nav('home');
  await nav('failure');
  await page.waitForSelector('.v3d-selection .v3d-stat-grid');
  await page.locator('[aria-label="Clear selection"]').click();
  await tab('Regressions');
  const baseline = page.getByRole('combobox',{name:'Baseline'});
  await page.waitForSelector('.v3d-lane-list .v3d-lane-btn small');
  await baseline.selectOption('1');
  await page.waitForTimeout(400);
  assert.equal(await baseline.inputValue(),'1');
  assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth),390);
  await page.locator('.v3d-card:first-child .v3d-lane-btn').click();
  const endpoint = await page.locator('.v3d-selection .v3d-sel-title').innerText();
  await page.getByRole('button',{name:'Open calls →'}).click();
  await page.locator('.cl-head-title h1').filter({hasText:endpoint}).waitFor();
  assert.equal(new URL(page.url()).searchParams.get('endpoint'),endpoint);
  assert.deepEqual(errors,[]);
  console.log('Checked charts, camera, playback, touch and drill-down',endpoint);
} finally {
  await browser.close();
}
