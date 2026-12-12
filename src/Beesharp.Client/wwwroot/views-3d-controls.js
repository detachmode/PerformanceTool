// Pointer coordinates and pan offsets use CSS pixels, independent of canvas resolution.
export function installControls(canvas, api) {
  const stage = canvas.parentElement;
  const page = stage.closest('.v3d-page');
  const controller = new AbortController();
  const on = (el, type, fn, options) => el.addEventListener(type, fn, { ...options, signal: controller.signal });
  const pointers = new Map();
  const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
  const cam = api.cam;
  let gesture, held, lastTap, custom = false;
  const point = e => {
    const rect = canvas.getBoundingClientRect();
    return { x: e.clientX - rect.left, y: e.clientY - rect.top };
  };
  const distance = (a,b) => Math.hypot(a.x - b.x, a.y - b.y);
  const mid = (a,b) => ({x:(a.x + b.x)/2, y:(a.y + b.y)/2});
  const center = () => ({x:canvas.clientWidth/2, y:canvas.clientHeight * .54});
  function changed() {
    api.clearHover();
    api.redraw();
    if (!custom) api.notify('OnCameraCustom');
    custom = true;
  }
  function pan(dx,dy) {
    const limit = Math.max(canvas.clientWidth, canvas.clientHeight) * cam.targetZoom;
    cam.tx = clamp(cam.tx + dx, -limit, limit);
    cam.ty = clamp(cam.ty + dy, -limit, limit);
    changed();
  }
  function orbit(dx,dy) {
    cam.targetYaw += dx * .008;
    cam.targetPitch = clamp(cam.targetPitch + dy * .008, .035, Math.PI/2);
    changed();
  }
  function zoom(factor, anchor = center(), destination = anchor) {
    const c = center();
    const next = clamp(cam.targetZoom * factor, .35, 6);
    const scale = next / cam.targetZoom;
    // Keep the same projected world point under the pinch midpoint or cursor.
    cam.targetZoom = next;
    cam.tx = destination.x - c.x - (anchor.x - c.x - cam.tx) * scale;
    cam.ty = destination.y - c.y - (anchor.y - c.y - cam.ty) * scale;
    changed();
  }
  function focus(hit = api.selection()) {
    const target = api.targets().find(t => hit && t.data.laneIndex === hit.laneIndex && t.data.bucketIndex === hit.bucketIndex);
    if (!target) return;
    const b = target.box;
    cam.targetZoom = cam.zoom;
    cam.tx = cam.x;
    cam.ty = cam.y;
    const factor = Math.min(3, canvas.clientHeight * .45 / Math.max(1, b.maxY-b.minY),
      canvas.clientWidth * .46 / Math.max(1,b.maxX-b.minX));
    zoom(factor, {x:(b.minX+b.maxX)/2, y:(b.minY+b.maxY)/2}, center());
  }

  on(canvas,'contextmenu', e => e.preventDefault());
  on(canvas,'pointerdown', e => {
    if (e.button > 2 || pointers.size >= 2) return;
    canvas.focus({preventScroll:true});
    canvas.setPointerCapture(e.pointerId);
    const p = point(e);
    pointers.set(e.pointerId,p);
    clearTimeout(held);
    gesture = {start:p, moved:pointers.size > 1, pan:e.button !== 0 || e.shiftKey};
    if (pointers.size > 1) lastTap = null;
    if (e.pointerType === 'touch' && pointers.size === 1) {
      held = setTimeout(() => {
        const hit = api.pick(p.x,p.y);
        if (!hit || !gesture || gesture.moved) return;
        gesture.moved = true;
        api.select(hit);
        api.notify('OnIsolate', hit.laneIndex);
      }, 540);
    }
  });
  on(canvas,'pointermove', e => {
    const p = point(e);
    const prev = pointers.get(e.pointerId);
    if (!prev) {
      if (!pointers.size && e.pointerType !== 'touch') api.hover(e);
      return;
    }
    const other = [...pointers.entries()].find(([id]) => id !== e.pointerId)?.[1];
    if (!gesture.moved && distance(p,gesture.start) < (e.pointerType === 'touch' ? 7 : 4)) return;
    clearTimeout(held);
    gesture.moved = true;
    pointers.set(e.pointerId,p);
    if (other) zoom(distance(p,other)/Math.max(1,distance(prev,other)), mid(prev,other), mid(p,other));
    else if (gesture.pan) pan(p.x-prev.x,p.y-prev.y);
    else orbit(p.x-prev.x,p.y-prev.y);
  });
  function release(e) {
    if (!pointers.delete(e.pointerId)) return;
    clearTimeout(held);
    if (pointers.size) { gesture.moved = true; return; }
    if (e.type === 'pointerup' && !gesture.moved && !gesture.pan) {
      const p = point(e);
      const hit = api.pick(p.x,p.y);
      const now = performance.now();
      if (lastTap && now-lastTap.when < 340 && distance(p,lastTap) < 22) {
        focus(hit || api.selection());
        lastTap = null;
      } else {
        api.select(hit);
        lastTap = {...p,when:now};
      }
    }
    gesture = null;
  }
  for (const type of ['pointerup','pointercancel','lostpointercapture']) on(canvas,type,release);
  on(canvas,'pointerleave',api.clearHover);
  on(canvas,'wheel', e => {
    e.preventDefault();
    zoom(Math.exp(-clamp(e.deltaY * (e.deltaMode ? 16 : 1), -160, 160) * .002),point(e));
  },{passive:false});

  const timeline = stage.querySelector('.v3d-play');
  const [start,end] = timeline.querySelectorAll('input');
  const play = timeline.querySelector('[data-nav=play]');
  const skip = timeline.querySelector('[data-nav=failure]');
  const speed = timeline.querySelector('select');
  const output = timeline.querySelector('output');
  let n = 0, duration = 0, failures = [], failingLane = [], lo = 0, hi = 0, timer, kind;
  function stop() {
    clearInterval(timer);
    timer = null;
    play.textContent = '▶';
    play.setAttribute('aria-label','Replay timeline');
  }
  function range(a,b) {
    lo = clamp(a,0,n-1);
    hi = clamp(b,lo+1,n);
    start.value = lo;
    end.value = hi;
    const seconds = i => (duration*i/n).toFixed(duration < 60 ? 1 : 0);
    output.textContent = seconds(lo)+'–'+seconds(hi)+'s';
    start.setAttribute('aria-valuetext',seconds(lo)+' seconds');
    end.setAttribute('aria-valuetext',seconds(hi)+' seconds');
    const sel = api.selection();
    if (sel && (sel.bucketIndex < lo || sel.bucketIndex >= hi)) api.select(null);
    api.clearHover();
    api.redraw();
  }
  on(start,'input',()=>{ stop(); range(Math.min(+start.value,hi-1),hi); });
  on(end,'input',()=>{ stop(); range(lo,Math.max(lo+1,+end.value)); });
  function replay() {
    if (timer) { stop(); return; }
    if (hi === n) range(lo,lo+1);
    play.textContent = 'Ⅱ';
    play.setAttribute('aria-label','Pause timeline');
    let t = performance.now();
    timer = setInterval(()=>{
      const now = performance.now();
      const elapsed = (now-t) * parseFloat(speed.value) / 1000;
      const advance = Math.floor(elapsed * n / duration);
      if (advance > 0) {
        t += advance * duration * 1000 / n / parseFloat(speed.value);
        range(lo,hi+advance);
      }
      if (hi >= n) stop();
    },60);
  }
  const actions = {
    top:()=>api.preset('top'), front:()=>api.preset('front'), side:()=>api.preset('side'),
    in:()=>zoom(1.25), out:()=>zoom(.8), focus:()=>focus(), home:()=>api.preset('iso'),
    all:()=>{stop();range(0,n);}, play:replay,
    failure:()=>{
      stop();
      const bucket = failures.find(i=>i >= hi) ?? failures[0];
      if (bucket !== undefined) { range(bucket,bucket+1); api.select({bucketIndex:bucket, laneIndex:failingLane[bucket]}); }
    }
  };
  on(stage,'click',e=>actions[e.target.closest('[data-nav]')?.dataset.nav]?.());
  on(canvas,'keydown', e=>{
    const action = {Home:'home',f:'focus',F:'focus','+':'in','=':'in','-':'out'}[e.key];
    const dir = {ArrowLeft:[-1,0],ArrowRight:[1,0],ArrowUp:[0,-1],ArrowDown:[0,1]}[e.key];
    if (action) actions[action]();
    else if (dir) (e.shiftKey ? pan : orbit)(dir[0]*24,dir[1]*24);
    else return;
    e.preventDefault();
  });
  on(document,'keydown', e=>{
    if (e.key === 'Escape' && page.classList.contains('wide')) api.notify('OnExitExpanded');
  });
  const grip = page.querySelector('.v3d-grip');
  let dragY, sheetHeight;
  on(grip,'pointerdown',e=>{
    dragY=e.clientY;
    sheetHeight=grip.parentElement.offsetHeight;
    grip.setPointerCapture(e.pointerId);
  });
  on(grip,'pointermove',e=>{
    if (grip.hasPointerCapture(e.pointerId))
      page.style.setProperty('--sheet-height',clamp(sheetHeight+dragY-e.clientY,110,innerHeight*.65)+'px');
  });
  return {
    reset(){custom=false;},
    reveal(bucket) {
      if (n && (bucket<lo || bucket>=hi)) {stop();range(0,n);}
    },
    frameLane(index) {
      const row = api.targets().filter(t=>t.data.laneIndex === index);
      if (!row.length) return;
      const left = Math.min(...row.map(t=>t.box.minX)), right = Math.max(...row.map(t=>t.box.maxX));
      const top = Math.min(...row.map(t=>t.box.minY)), bottom = Math.max(...row.map(t=>t.box.maxY));
      cam.targetZoom=cam.zoom;
      cam.tx=cam.x;
      cam.ty=cam.y;
      zoom(Math.min(canvas.clientWidth*.78/Math.max(1,right-left),
        canvas.clientHeight*.55/Math.max(1,bottom-top),2),{x:(left+right)/2,y:(top+bottom)/2},center());
    },
    visible: i => !n || (i>=lo && i<hi),
    update(next,seconds,bad){
      const size = seconds > 0 ? next.timeBuckets : 0;
      const reset = kind !== next.kind || n !== size;
      kind = next.kind;
      n=size;
      duration=seconds;
      failingLane=bad;
      failures=bad.map((lane,i)=>lane>=0?i:-1).filter(i=>i>=0);
      skip.disabled=!failures.length;
      timeline.hidden=!n;
      if (reset) stop();
      if (!n) return;
      start.max=n-1;
      end.max=n;
      range(reset?0:lo,reset?n:hi);
    },
    dispose(){ stop(); clearTimeout(held); controller.abort(); }
  };
}
