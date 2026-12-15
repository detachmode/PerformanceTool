// Scenario Dock, adapted from timeline-demo. Each instance owns its canvas,
// selection and continuous viewport. Blazor receives settled views only.
const instances = new WeakMap();
export function update(el, snapshot) {
  instances.get(el)?.update(snapshot);
}
export function step(el, direction, status) {
  instances.get(el)?.step(direction, status);
}
export function release(el) {
  instances.get(el)?.release();
}
export function detach(el) {
  instances.get(el)?.dispose();
  instances.delete(el);
}
export function attach(root, ref) {
  detach(root);
  const wrap = root.closest('.chart-wrap'),
    $ = (name) => wrap.querySelector('.dock-' + name);
  const plot = $('plot'),
    overview = $('overview'),
    strip = $('track');
  const clamp = (x, a, b) => Math.max(a, Math.min(x, b));
  const colors = ['#61dfbd', '#ffbd68', '#ff7885', '#9ebcff'],
    labels = ['Fast', 'Slow', 'Failed', 'Running'],
    accent = '#c4b8ff',
    muted = '#a5aabd';
  let start = 0,
    span = 1,
    end = 1,
    minSpan = 1,
    scale = 1,
    gain = 1,
    limit = 160,
    interval = 0;
  const completed = [],
    bySequence = new Map();
  let previous,
    pending,
    frozen = false,
    dirty = false,
    commitTimer,
    disposed = false;
  const controller = new AbortController(),
    options = { signal: controller.signal };
  const invoke = (method, ...args) => {
    if (!disposed) return ref.invokeMethodAsync(method, ...args);
  };
  const number = (b) => 'B' + (b.seq + 1);
  let data = [],
    selected,
    focusX = 0,
    lens = 0,
    dragging = false,
    frameId = 0,
    last = 0;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)');
  const fmt = (t, d = 1) => {
    const u = Math.round(t * 10 ** d) / 10 ** d;
    return Math.floor(u / 60) + ':' + (u % 60).toFixed(d).padStart(d ? 3 + d : 2, '0');
  };
  const duration = (b) => (b.ms >= 1000 ? (b.ms / 1000).toFixed(2) + ' s' : b.ms + ' ms');

  // The demo uses consecutive ids. Keep those internal to the ordered timeline.
  // Beesharp sequences may have gaps, finish out of order or belong to a different scenario.
  function update(snapshot) {
    const { reset, finished, active } = snapshot;
    if (reset) {
      completed.length = 0;
      dirty = true;
    }
    for (let i = 0; i < finished.length; i += 4)
      completed.push({
        seq: finished[i],
        t: finished[i + 1],
        ms: Math.round(finished[i + 2]),
        status: finished[i + 3],
      });
    dirty ||= finished.length > 0 || active.length > 0 || !!previous?.active.length;
    if (frozen && previous) {
      pending = snapshot;
      return;
    }
    apply(snapshot);
  }
  function apply(s) {
    pending = null;
    const old = previous;
    previous = s;
    const pinned = data[selected - 1]?.seq;
    end = Math.max(0.001, s.elapsed);
    minSpan = Math.min(1.5, end);
    gain = s.gain;
    limit = s.limit;
    interval = s.burstInterval;
    if (dirty || old?.burstInterval !== interval) {
      dirty = false;
      bySequence.clear();
      data = completed.slice();
      for (let i = 0; i < s.active.length; i += 2) {
        const t = s.active[i + 1];
        data.push({ seq: s.active[i], t, ms: Math.round(Math.max(0, end - t) * 1000), status: 3 });
      }
      data.sort((a, b) => a.t - b.t || a.seq - b.seq);
      scale = 1;
      for (let i = 0; i < data.length; i++) {
        const b = data[i];
        b.id = i + 1;
        bySequence.set(b.seq, b);
        scale = Math.max(scale, b.ms);
      }
      scale = Math.ceil(scale / 3) * 3;
      const jitter = interval ? Math.min(0.05, interval * 0.1) : 0.001;
      for (let i = 0; i < data.length; ) {
        let j = i + 1;
        while (j < data.length && data[j].t - data[i].t <= jitter) j++;
        const gap = Math.min(data[i].t - (data[i - 1]?.t ?? -Infinity), (data[j]?.t ?? Infinity) - data[i].t);
        // End clusters only have half the inter-cluster gap available on one side.
        const room = Math.min(
          gap,
          interval || Infinity,
          i === 0 ? data[i].t + gap / 2 : Infinity,
          j === data.length ? Math.max(0, end - data[i].t) + gap / 2 : Infinity,
        );
        for (let k = i; k < j; k++) Object.assign(data[k], { j: k - i, size: j - i, room });
        i = j;
      }
      marksKey = overviewKey = null;
      cache = null;
      if (detail) detail = detail.map((b) => bySequence.get(b.seq)).filter(Boolean);
      if (!detail?.length) detail = null;
    }
    if (!s.inGroup) detail = null;
    if (
      !gesture &&
      !commitTimer &&
      !changed &&
      (s.from !== old?.from || s.to !== old?.to || (!s.to && old?.elapsed !== s.elapsed))
    ) {
      start = s.from;
      span = s.to ? s.to - s.from : end;
    }
    selected = bySequence.get(old?.sequence !== s.sequence ? s.sequence : pinned)?.id;
    request();
  }
  function freeze() {
    if (!frozen) {
      frozen = true;
      invoke('Aim', true);
    }
  }
  function resume() {
    if (!frozen) return;
    frozen = false;
    if (pending) apply(pending);
    invoke('Aim', false);
  }
  function commit() {
    clearTimeout(commitTimer);
    commitTimer = 0;
    if (!changed) return;
    changed = false;
    invoke('Zoom', start, start + span);
  }
  let changed = false;
  function settle() {
    clearTimeout(commitTimer);
    commitTimer = setTimeout(commit, 100);
  }
  const pad = 17,
    width = () => plot.clientWidth - 2 * pad;
  const at = (x) => start + ((x - pad) * span) / width();
  const pos = (t) => pad + ((t - start) * width()) / span;
  const nearest = (list, x) =>
    list.reduce((best, b) => (!best || Math.abs(b.x - x) < Math.abs(best.x - x) ? b : best), null);
  // A bar owns a stable slice of the original bees. Zoom and screen width
  // determine the slice size. Panning only translates the slices.
  const levels = [1, 2, 5, 10, 20, 50, 100];

  let detail = null,
    firstMember = 0,
    preview = null;
  function resetPreview() {
    if (preview === null) return;
    preview = null;
    dragging = false;
    request();
  }
  function previewAt(x) {
    const bar = nearest(layout(), x);
    if (!bar || Math.abs(x - bar.x) > bar.pitch / 2 + 6) {
      resetPreview();
      return;
    }
    focusX = x;
    preview = bar.id;
    dragging = true;
    request();
  }
  const detailCapacity = () => Math.max(1, Math.floor(width() / 21));

  function revealMember() {
    if (!detail) return;
    const i = Math.max(
        0,
        detail.findIndex((b) => b.id === selected),
      ),
      n = detailCapacity();
    firstMember = clamp(firstMember, Math.max(0, i - n + 1), Math.max(0, Math.min(i, detail.length - n)));
  }
  const owns = (bar, id) => bar.id <= id && id <= bar.lastId;

  function layout() {
    const w = Math.max(1, width()),
      p = w / span,
      out = [];
    function emit(list, x, pitch, size, t, cell) {
      if (x + pitch / 2 <= pad + 0.5 || x - pitch / 2 >= w + pad - 0.5) return;
      if (cell?.summary) {
        out.push({ ...cell.summary, x });
        return;
      }
      const counts = [0, 0, 0, 0];
      let ms = 0;
      for (const a of list) {
        counts[a.status]++;
        ms = Math.max(ms, a.ms);
      }
      const bw = Math.max(1, pitch - Math.min(6, pitch * 0.17));
      out.push({
        id: list[0].id,
        lastId: list.at(-1).id,
        members: list,
        counts,
        x,
        pitch,
        bw,
        t,
        size,
        ms,
        status: counts[2] ? 2 : counts[1] ? 1 : counts[3] ? 3 : 0,
      });
      if (cell) cell.summary = out.at(-1);
    }
    if (detail) {
      revealMember();
      const part = detail.slice(firstMember, firstMember + detailCapacity()),
        pitch = Math.min(48, w / part.length);
      part.forEach((b, i) => emit([b], pad + w / 2 + (i - (part.length - 1) / 2) * pitch, pitch, 1, b.t));
      return out;
    }

    // Precompute stable groups once per scale. Panning only translates their centres.
    const key = [w, span, limit, end].join();
    if (!cache || cache.key !== key) {
      const minPitch = Math.min(w, Math.max(16, w / limit));
      const cells = [];
      const step = niceStep(minPitch / p);
      for (let i = 0; i < data.length; ) {
        const b = data[i],
          size = b.size;
        const unit = Math.min(end * p / size, size > 1 ? 34 : 42, (b.room * p * (size > 1 ? 0.86 : 1)) / size);
        if (unit * size < minPitch) {
          const slot = Math.floor(b.t / step);
          let j = i + size;
          while (j < data.length && data[j].t < (slot + 1) * step && data[j].room * p < minPitch)
            j += data[j].size;
          // A slot determines membership only. Its midpoint can coincide with
          // an ungrouped neighbour, particularly when a bucket has one bee.
          const center = ((b.t + data[j - 1].t) / 2) * p;
          const pitch = Math.min(step * p, 42);
          cells.push({
            list: data.slice(i, j),
            t: b.t,
            pitch,
            size: 1,
            x: clamp(center, minPitch / 2, end * p - minPitch / 2),
          });
          i = j;
          continue;
        }
        const n = Math.min(size, levels.find((n) => n * unit >= minPitch) || Math.ceil(minPitch / unit));
        const cols = Math.ceil(size / n),
          pitch = (unit * size) / cols;
        // Leave room for bursts at both boundaries of the run.
        const center = clamp(b.t * p, (unit * size) / 2, Math.max((unit * size) / 2, end * p - (unit * size) / 2));
        for (let j = 0; j < cols; j++) {
          cells.push({
            list: data.slice(i + j * n, i + Math.min(size, (j + 1) * n)),
            t: b.t,
            pitch,
            size,
            x: center + (j - (cols - 1) / 2) * pitch,
          });
        }
        i += size;
      }
      // Resolve spacing in run coordinates, before clipping or magnification.
      // Keep time order and exact membership when adjacent slots are too close.
      const packed = [];
      for (const cell of cells) {
        const last = packed.at(-1);
        if (last && cell.x - last.x < minPitch * 0.75) {
          for (const bee of cell.list) last.list.push(bee);
          last.size = 1;
          last.pitch = Math.max(last.pitch, cell.pitch);
        } else {
          packed.push(cell);
        }
      }
      for (let i = 0; i < packed.length; i++) {
        const cell = packed[i];
        // Each bar stays on its side of both neighbour midpoints. The lens
        // maps all edges monotonically, so their order survives a scrub.
        cell.pitch = Math.min(
          cell.pitch,
          i ? cell.x - packed[i - 1].x : 2 * cell.x,
          i + 1 < packed.length ? packed[i + 1].x - cell.x : 2 * (end * p - cell.x),
        );
      }
      cache = { key, cells: packed };
    }
    const offset = start * p;
    let lo = 0,
      hi = cache.cells.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1,
        cell = cache.cells[mid];
      if (cell.x + cell.pitch / 2 < offset) lo = mid + 1;
      else hi = mid;
    }
    for (let i = lo; i < cache.cells.length; i++) {
      const cell = cache.cells[i];
      if (cell.x - cell.pitch / 2 > offset + w) break;
      emit(cell.list, pad + cell.x - offset, cell.pitch, cell.size, cell.t, cell);
    }
    return out;
  }
  let cache = null;
  function niceStep(min) {
    const unit = 10 ** Math.floor(Math.log10(min));
    return unit * ([1, 2, 2.5, 5, 10].find((n) => n * unit >= min) || 10);
  }
  function back() {
    resetPreview();
    detail = null;
    invoke('Group', []);
    request();
  }
  function inspect() {
    resetPreview();
    const bar = layout().find((b) => owns(b, selected));
    if (!bar) return;
    if (bar.members.length === 1) {
      const bee = bar.members[0];
      invoke('Pick', (bee.status === 3 ? 'r' : 'a') + bee.seq);
      return;
    }
    const members = bar.members;
    if (document.documentElement.classList.contains('phone')) {
      detail = members;
      firstMember = Math.max(0, selected - bar.id - Math.floor(detailCapacity() / 2));
    }
    invoke(
      'Group',
      members.map((b) => b.seq),
    );
    request();
  }
  $('open').onclick = inspect;
  $('back').onclick = back;
  function choose(x, bars = layout()) {
    // A clipped sliver at the edge should not take the handle from a fully visible bar.
    const visible = bars.filter((b) => b.x >= pad && b.x <= pad + width());
    const b = nearest(visible.length ? visible : bars, x);
    selected = b?.members[Math.floor(b.members.length / 2)].id;
    focusX = x;
  }

  function setWindow(a, s) {
    resetPreview();
    detail = null;
    changed = true;
    span = clamp(s, minSpan, end);
    start = clamp(a, 0, end - span);
    const bars = layout();
    if (!bars.some((b) => owns(b, selected))) choose(plot.clientWidth / 2, bars);
    request();
  }
  function zoom(s, x) {
    const n = clamp(s, minSpan, end);
    if (x !== undefined) {
      setWindow(at(x) - ((x - pad) * n) / width(), n);
      return;
    }
    const bee = data[selected - 1];
    let a = start + (span - n) / 2;
    if (bee) {
      const spacing = Math.min(34, ((width() / n) * bee.room * 0.86) / bee.size);
      const position = bee.t + ((bee.j - (bee.size - 1) / 2) * spacing * n) / width();
      if (position < a + 0.08 * n || position > a + 0.92 * n) a = position - n / 2;
    }
    setWindow(a, n);
  }
  function surface(el) {
    const w = el.clientWidth,
      h = el.clientHeight,
      d = Math.min(devicePixelRatio, 3);
    if (el.width !== Math.round(w * d) || el.height !== Math.round(h * d)) {
      el.width = Math.round(w * d);
      el.height = Math.round(h * d);
    }
    const c = el.getContext('2d');
    c.setTransform(d, 0, 0, d, 0, 0);
    c.clearRect(0, 0, w, h);
    return [c, w, h];
  }
  function rect(c, x, y, w, h, r, color) {
    if (w <= 0 || h <= 0) return;
    c.fillStyle = color;
    c.beginPath();
    c.roundRect(x, y, w, h, r);
    c.fill();
  }
  function line(c, x, y, X, Y, color, dash = []) {
    c.beginPath();
    c.strokeStyle = color;
    c.setLineDash(dash);
    c.moveTo(x, y);
    c.lineTo(X, Y);
    c.stroke();
    c.setLineDash([]);
  }
  function text(c, s, x, y, color = muted, size = 11, align = 'center', bold = false) {
    c.font = (bold ? '600 ' : '') + size + 'px ui-monospace,monospace';
    c.fillStyle = color;
    c.textAlign = align;
    c.textBaseline = 'middle';
    c.fillText(s, x, y);
  }
  // Cache the run once so auto-panning only moves the overview window.
  const marks = document.createElement('canvas');
  let overviewKey, marksKey;
  function overviewDraw() {
    const size = [end, overview.clientWidth, overview.clientHeight, devicePixelRatio].join();
    const key = [size, start, span].join();
    if (key === overviewKey) return;
    overviewKey = key;
    const [c, w, h] = surface(overview),
      l = pad + (start / end) * width(),
      r = pad + ((start + span) / end) * width();
    if (size !== marksKey) {
      marksKey = size;
      marks.width = overview.width;
      marks.height = overview.height;
      const g = marks.getContext('2d');
      g.setTransform(c.getTransform());
      const pxPerSecond = width() / end;
      for (const b of data) {
        const x = pad + pxPerSecond * (b.t + (b.j - (b.size - 1) / 2) * Math.min(0.34, 4 / b.size));
        const bh = ((h - 24) * b.ms) / scale;
        rect(g, x - 1, h - 12 - bh, Math.max(1.5, width() / 245), bh, 1, colors[b.status]);
      }
    }
    rect(c, pad, 8, width(), h - 16, 7, '#111319');
    c.globalAlpha = 0.39;
    c.drawImage(marks, 0, 0, w, h);
    c.globalAlpha = 1;
    c.save();
    c.beginPath();
    c.rect(l, 0, r - l, h);
    c.clip();
    c.drawImage(marks, 0, 0, w, h);
    c.restore();
    rect(c, l, 6, r - l, h - 12, 5, '#b9abff1c');
    c.strokeStyle = accent;
    c.lineWidth = 1.5;
    c.stroke();
    c.lineWidth = 1;
    for (const x of [l, r]) {
      rect(c, x - 3, h / 2 - 9, 6, 18, 3, accent);
      line(c, x, h / 2 - 4, x, h / 2 + 4, '#4b4269');
    }
  }
  // Integrate a cosine falloff independently on each side. Its displacement
  // is zero at both endpoints and at the finger, so no feedback enters hit testing.
  function dockMap(x, focus, radius, gain) {
    const d = Math.abs(x - focus),
      length = x < focus ? focus - pad : pad + width() - focus;
    if (!lens || length < 1 || d >= length) return x;
    const area = (t) =>
      t >= radius ? radius / 2 : (t + (radius / Math.PI) * Math.sin((Math.PI * t) / radius)) / 2;
    const mean = area(length) / length;
    return (
      x +
      Math.sign(x - focus) * lens * Math.min(gain / Math.max(0.001, 1 - mean), 0.55 / mean) * (area(d) - mean * d)
    );
  }
  function drawPlot(bars) {
    const highlight = preview ?? selected;
    const [c, w, h] = surface(plot),
      base = h - 32,
      top = 39,
      right = w - pad,
      mid = w / 2;
    const sel = bars.find((b) => owns(b, highlight));
    const focus = clamp(focusX, pad, right),
      pitch = sel?.pitch || 20;
    const map = (x) => dockMap(x, focus, clamp(pitch * 2.7, 30, 96), clamp(49 / pitch - 1, 0.16, 7) * gain);
    for (let i = 0; i <= 3; i++) {
      const y = base - ((base - top) * i) / 3;
      line(c, pad, y, right, y, i ? '#343742' : '#484b58', i ? [3, 5] : []);
      if (
        i &&
        !(i === 3 && bars.some((b) => b.size > 1 && b.x > right - 35)) &&
        !bars.some((b) => b.x + b.bw / 2 > right - 54 && b.ms >= (i / 3 - 0.1) * scale)
      )
        text(c, duration({ ms: Math.round((i * scale) / 3) }), right, y - 9, '#a6abbb', 10, 'right');
    }

    const tick = span / (width() / 62);
    const step = [0.25, 0.5, 1, 2, 3, 5, 10, 15, 20, 30, 60].find((t) => t >= tick) || niceStep(tick);
    if (detail)
      text(
        c,
        (firstMember ? '‹  ' : '') +
          number(bars[0].members[0]) +
          ' – ' +
          number(bars.at(-1).members[0]) +
          '  ·  ' +
          detail.length +
          ' bees' +
          (firstMember + bars.length < detail.length ? '  ›' : ''),
        mid,
        base + 17,
        accent,
        12,
      );
    else
      for (let t = Math.ceil(start / step) * step; t <= start + span + 0.0001; t += step) {
        const x = pos(t);
        if (x < pad + 10 || x > right - 10) continue;
        line(c, x, base, x, base + 5, '#676b7c');
        text(c, fmt(t, step < 1 ? 2 : 0), x, base + 18);
      }
    c.save();
    c.beginPath();
    c.rect(pad, 0, width(), base + 3);
    c.clip();
    const groups = new Map();
    for (const b of bars)
      if (b.size > 1) {
        let g = groups.get(b.t);
        if (!g) {
          g = { l: b.x - b.pitch / 2, r: b.x + b.pitch / 2, n: b.size };
          groups.set(b.t, g);
        }
        g.r = b.x + b.pitch / 2;
      }
    for (const [t, g] of groups) {
      const l = Math.max(pad, map(g.l)),
        r = Math.min(right, map(g.r));
      if (r - l < 32) continue;
      rect(c, l, top - 5, r - l, base - top + 5, 5, '#c4b8ff08');
      line(c, l + 2, 25, r - 2, 25, '#635b83');
      line(c, l + 2, 25, l + 2, 29, accent);
      line(c, r - 2, 25, r - 2, 29, accent);
      text(c, r - l > 136 ? 'Burst ×' + g.n + ' · ' + fmt(t, 0) : '×' + g.n, (l + r) / 2, 14, accent, 11);
    }

    if (!bars.length) text(c, 'No starts in this window', mid, h / 2, muted, 13);
    let tooltip;
    for (const b of bars) {
      const on = owns(b, highlight),
        l = map(b.x - b.bw / 2),
        r = map(b.x + b.bw / 2),
        bw = Math.max(1, r - l);
      const rise = b.members.length === 1 ? lens * Math.max(0, 1 - Math.abs(b.x - focus) / 95) : 0;
      const bh = Math.max(4, Math.min(base - top, (((base - top) * b.ms) / scale) * (1 + 0.09 * rise))),
        y = base - bh;
      c.globalAlpha = on ? 1 : 0.85;
      rect(c, l, y, bw, bh, [Math.min(5, bw / 3), Math.min(5, bw / 3), 0, 0], colors[b.status]);
      if (b.members.length > 1) {
        // Height is the longest duration. The coloured segments show proportions.
        c.save();
        c.clip();
        let bottom = base;
        for (let k = 0; k < 4; k++) {
          const h = (bh * b.counts[k]) / b.members.length;
          c.fillStyle = colors[k];
          c.fillRect(l, bottom - h, bw, h + 0.15);
          bottom -= h;
        }
        c.restore();
        if (!(on && lens > 0.1) && bw >= (b.members.length >= 100 ? 17 : 12))
          text(
            c,
            String(b.members.length),
            (l + r) / 2,
            y - 9,
            on ? '#ffffff' : '#bec3d2',
            bw < 18 ? 10 : 12,
            'center',
            true,
          );
      }
      if (on) {
        c.globalAlpha = 1;
        c.lineWidth = 1.6;
        c.strokeStyle = '#f6f7ff';
        c.stroke();
        c.lineWidth = 1;
        const x = (l + r) / 2;
        if (bh >= 20 && bw >= 19 && b.members.length === 1) {
          rect(c, x - 2.6, y + 9, 5.2, 5.2, 3, '#151921');
        }
        if (lens > 0.1) {
          const s =
              (b.members.length > 1 ? b.members.length + ' bees' : number(b.members[0])) +
              (b.members.length > 1 ? ' · max ' : ' · ') +
              duration(b),
            tw = s.length * 7 + 18,
            tx = clamp(x, pad + tw / 2, right - tw / 2);
          const ty = Math.max(groups.size ? 32 : 4, y - 45);
          tooltip = { tx, ty, tw, s };
        }
      }
    }
    if (tooltip) {
      const { tx, ty, tw, s } = tooltip;
      c.globalAlpha = lens;
      rect(c, tx - tw / 2, ty, tw, 26, 8, '#edeaff');
      text(c, s, tx, ty + 13, '#1c1730', 11, 'center', true);
    }
    if (gesture?.type === 'brush' && gesture.moved) {
      const { x, to } = gesture;
      rect(c, Math.min(x, to), top, Math.abs(to - x), base - top, 4, '#c4b8ff42');
    }
    c.globalAlpha = 1;
    c.restore();
  }
  function drawStrip(bars) {
    const [c, w, h] = surface(strip),
      mid = w / 2,
      sel = bars.find((b) => owns(b, preview ?? selected));

    const x = clamp(dragging ? focusX : (sel?.x ?? mid), pad, w - pad);
    line(c, pad, h / 2, w - pad, h / 2, '#414451');
    for (const b of bars) {
      const a = clamp(1 - Math.abs(x - b.x) / 90, 0, 1);
      rect(c, b.x - 1, h / 2 - 5 - 6 * a, 2, 10 + 12 * a, 1, owns(b, preview ?? selected) ? '#fff' : '#7e8194');
    }
    if (!sel && !(gesture?.type === 'dock' && dragging)) return;
    rect(c, x - 13, h / 2 - 20, 26, 40, 11, accent);
    const dir = gesture?.edge || 0;
    if (dir) {
      for (const dy of [-6, 6]) line(c, x - 3 * dir, h / 2 + dy, x + 3 * dir, h / 2, '#35285e');
    } else for (let i = -1; i <= 1; i++) rect(c, x + i * 4 - 1, h / 2 - 6, 2, 12, 1, '#4e436e');
  }
  function draw() {
    const bars = layout();
    if (gesture?.type === 'dock' && dragging) choose(focusX, bars);
    else if (!bars.some((bar) => owns(bar, selected))) choose(plot.clientWidth / 2, bars);
    const shown = preview ?? selected;

    const group = bars.find((bar) => owns(bar, shown)),
      b = data[shown - 1],
      grouped = group?.members.length > 1;
    overviewDraw();
    drawPlot(bars);
    drawStrip(bars);
    $('window').textContent = fmt(start) + ' – ' + fmt(start + span);
    for (const btn of wrap.querySelectorAll('[data-scale-by]'))
      btn.disabled = btn.dataset.scaleBy === '0.5' ? span <= minSpan : span >= end;
    $('back').hidden = !detail;
    $('open').disabled = !group;
    $('open').textContent = grouped ? 'Inspect →' : 'Open →';
    $('name').textContent = grouped ? group.members.length + ' bees' : b ? number(b) : '—';
    $('name').style.color = grouped ? accent : b ? colors[b.status] : muted;
    $('stat').textContent = grouped ? 'Longest' : 'Duration';
    $('time').textContent = b ? fmt(grouped ? group.members[0].t : b.t, 2) : '—';
    $('duration').textContent = b ? duration(grouped ? group : b) : '—';
    const counts = $('counts');
    const words = grouped
      ? group.counts.map((n, k) => (n ? n + ' ' + labels[k].toLowerCase() : ''))
      : labels.map((v, k) => (b?.status === k ? v : ''));
    if (counts.dataset.key !== words.join()) {
      counts.dataset.key = words.join();
      counts.replaceChildren(
        ...words.flatMap((word, i) => {
          if (!word) return [];
          const el = document.createElement('span');
          el.style.color = colors[i];
          el.textContent = word;
          return [el];
        }),
      );
    }
    strip.setAttribute('aria-valuemax', Math.max(1, data.length));
    strip.setAttribute('aria-valuenow', shown || 1);
    strip.setAttribute(
      'aria-valuetext',
      [$('name').textContent, words.filter(Boolean).join(', '), $('duration').textContent].join(' '),
    );
    overview.setAttribute('aria-valuemax', end);
    overview.setAttribute('aria-valuenow', start);
    overview.setAttribute('aria-valuetext', $('window').textContent);
    plot.dataset.start = start;
    plot.dataset.span = span;
    plot.dataset.lens = lens.toFixed(3);
  }
  // Only a captured Dock scrub can pan. Keep the last pointer coordinate
  // fixed and advance by elapsed time, even without another pointermove.
  function advanceEdge(dt) {
    const g = gesture;
    if (g?.type !== 'dock' || !dragging) return false;
    const zone = clamp(width() * 0.09, 26, 60);
    const dir = focusX < pad + zone ? -1 : focusX > pad + width() - zone ? 1 : 0;
    const limit = detail ? Math.max(0, detail.length - detailCapacity()) : end - span;
    const offset = detail ? firstMember : start;
    if (!dir || (dir < 0 ? offset <= 0 : offset >= limit)) {
      g.edge = 0;
      return false;
    }
    if (g.edge !== dir) {
      g.edge = dir;
      g.held = 0;
      g.fraction = 0;
      return true;
    }
    const seconds = Math.min(dt, 50) / 1000;
    g.held += seconds;
    const distance = dir < 0 ? focusX - pad : pad + width() - focusX;
    const depth = clamp(1 - distance / zone, 0, 1);
    const speed = depth ** 1.5 * clamp((g.held - 0.08) / 0.2, 0, 1);
    if (!speed) return true;
    if (detail) {
      // Inspection scrolls only within the open group, preserving its parent view.
      g.fraction += seconds * speed * Math.min(detailCapacity(), 18);
      const steps = Math.floor(g.fraction);
      if (!steps) return true;
      g.fraction -= steps;
      const next = clamp(firstMember + dir * steps, 0, limit);
      selected =
        detail[clamp(detail.findIndex((b) => b.id === selected) + next - firstMember, 0, detail.length - 1)].id;
      firstMember = next;
    } else {
      changed = true;
      start = clamp(start + dir * seconds * speed * span * 0.75, 0, limit);
    }
    return true;
  }
  function request() {
    if (!disposed && !frameId) frameId = requestAnimationFrame(frame);
  }
  function frame(ts) {
    frameId = 0;
    if (!previous || width() < 1) return;
    const dt = last ? Math.max(0, ts - last) : 16;
    last = ts;
    const scrolling = advanceEdge(dt);
    const goal = dragging && gain ? 1 : 0;
    lens += (goal - lens) * (reduce.matches ? 1 : 1 - Math.exp(-dt / 55));
    if (Math.abs(goal - lens) < 0.005) lens = goal;
    draw();
    if (scrolling || lens !== goal) request();
    else last = 0;
  }

  for (const btn of wrap.querySelectorAll('[data-scale-by]'))
    btn.addEventListener(
      'click',
      () => {
        const factor = Number(btn.dataset.scaleBy);
        if (factor) zoom(span * factor);
        else setWindow(0, end);
        commit();
      },
      options,
    );
  const coord = (e, el) => e.clientX - el.getBoundingClientRect().left;
  const isInside = (e, el) => {
    const r = el.getBoundingClientRect();
    return e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom;
  };
  const points = new Map();
  let gesture = null;

  function cancelScrub() {
    gesture = null;
    dragging = false;
    overview.style.cursor = '';
    points.clear();
    resetPreview();
    resume();
    commit();
    request();
  }
  window.addEventListener('blur', cancelScrub, options);
  document.addEventListener(
    'visibilitychange',
    () => {
      if (document.hidden) cancelScrub();
    },
    options,
  );
  function overviewZone(x) {
    if (!end) return 'outside';
    const l = pad + (start / end) * width(),
      r = l + (span / end) * width();
    const zone = Math.min(15, (r - l) * 0.28);
    if (Math.abs(x - l) < zone) return 'left';
    if (Math.abs(x - r) < zone) return 'right';
    return x >= l && x <= r ? 'inside' : 'outside';
  }
  function updateOverviewCursor(x, activeType) {
    if (activeType === 'left' || activeType === 'right') overview.style.cursor = 'ew-resize';
    else if (activeType === 'overview') overview.style.cursor = 'grabbing';
    else {
      const z = overviewZone(x);
      overview.style.cursor = z === 'left' || z === 'right' ? 'ew-resize' : z === 'inside' ? 'grab' : 'pointer';
    }
  }
  function begin(e) {
    if (e.button !== 0 || !previous) return;
    const el = e.currentTarget,
      x = coord(e, el);
    if (gesture && (gesture.el !== el || el !== plot || points.size > 1)) return;

    freeze();
    const keepHover = (el === plot || el === strip) && e.pointerType === 'mouse' && !e.shiftKey && preview !== null;
    if (!keepHover) {
      resetPreview();
      lens = 0;
    }
    if (e.pointerType === 'mouse' && e.currentTarget !== overview) e.currentTarget.focus({ preventScroll: true });
    el.setPointerCapture(e.pointerId);
    points.set(e.pointerId, x);
    if (points.size === 2) {
      resetPreview();
      lens = 0;
      const [a, b] = points.values();
      gesture = { el, type: 'pinch', distance: Math.max(1, Math.abs(a - b)), time: at((a + b) / 2), s: span };
      return;
    }
    let type = el === plot && e.shiftKey && !detail ? 'brush' : 'pan';

    if (el === overview) {
      if (detail) back();
      const z = overviewZone(x);
      type = z === 'left' || z === 'right' ? z : 'overview';
      if (z === 'outside') setWindow((end * (x - pad)) / width() - span / 2, span);
      updateOverviewCursor(x, type);
    }

    if (el === strip) {
      type = 'dock';
      dragging = true;
      choose(x);
      request();
    }
    gesture = { el, type, a: start, s: span, x, first: firstMember, moved: false };
  }
  function move(e) {
    const g = gesture;
    if (!g && e.pointerType === 'mouse' && e.currentTarget === overview) {
      updateOverviewCursor(coord(e, overview));
      return;
    }
    if (!g && e.pointerType === 'mouse' && e.currentTarget === strip) {
      previewAt(coord(e, strip));
      return;
    }
    if (!g || !points.has(e.pointerId)) return;
    const x = coord(e, g.el);
    points.set(e.pointerId, x);
    if (g.type === 'pinch') {
      const [a, b] = points.values(),
        s = clamp((g.s * g.distance) / Math.max(1, Math.abs(b - a)), minSpan, end);
      setWindow(g.time - (((a + b) / 2 - pad) * s) / width(), s);
      return;
    }
    const dx = x - g.x;
    if (Math.abs(dx) > 3) {
      if (!g.moved && g.type !== 'dock') {
        resetPreview();
        lens = 0;
      }
      g.moved = true;
    }
    if (!g.moved && g.type !== 'dock') return;
    const delta = dx / width();
    switch (g.type) {
      case 'brush':
        g.to = clamp(x, pad, pad + width());
        request();
        break;
      case 'pan':
        if (detail && detail.length > detailCapacity()) {
          firstMember = clamp(g.first - Math.round(delta * detailCapacity()), 0, detail.length - detailCapacity());
          selected = detail[firstMember + Math.floor(detailCapacity() / 2)].id;
          request();
        } else if (detail) {
          choose(x);
          request();
        } else setWindow(g.a - delta * g.s, g.s);
        break;
      case 'overview':
        setWindow(g.a + delta * end, g.s);
        break;
      case 'left': {
        const a = clamp(g.a + delta * end, 0, g.a + g.s - minSpan);
        setWindow(a, g.a + g.s - a);
        break;
      }
      case 'right':
        setWindow(g.a, clamp(g.s + delta * end, minSpan, end - g.a));
        break;
      case 'dock':
        choose(x);
        request();
        break;
    }
  }
  // Releasing a pan never writes to the viewport. The last move already
  // committed the exact state the browser will draw, including subpixels.
  function finish(e) {
    if (!points.delete(e.pointerId)) return;
    const g = gesture;
    if (points.size) {
      gesture = { el: plot, type: 'pan', a: start, s: span, x: [...points.values()][0], moved: true };
      return;
    }

    const clickedBar = e.type === 'pointerup' && !g.moved && g.type === 'pan';
    if (clickedBar) choose(g.x);
    if (e.type === 'pointerup' && g.moved && g.type === 'brush') {
      const left = at(Math.min(g.x, g.to)),
        right = at(Math.max(g.x, g.to));
      setWindow(left, right - left);
    }
    gesture = null;
    dragging = false;
    if (g.el === overview) {
      if (e.type === 'pointerup' && e.pointerType === 'mouse') updateOverviewCursor(coord(e, overview));
      else overview.style.cursor = '';
    }
    resume();
    commit();
    if (clickedBar && e.pointerType !== 'touch' && !document.documentElement.classList.contains('phone')) inspect();
    if (e.type === 'pointerup' && e.pointerType === 'mouse' && (g.el === plot || g.el === strip) && isInside(e, g.el))
      previewAt(coord(e, g.el));
    request();
  }
  function navigate(d) {
    resetPreview();
    if (!data.length) return;
    if (detail) {
      selected = detail[clamp(detail.findIndex((b) => b.id === selected) + d, 0, detail.length - 1)].id;
      request();
      return;
    }
    const current = layout().find((b) => owns(b, selected));
    const origin = current ? (d > 0 ? current.lastId : current.id) : selected || 1;
    const b = data[clamp(origin - 1 + d, 0, data.length - 1)];
    reveal(b);
  }
  function reveal(b) {
    selected = b.id;
    if (!layout().some((v) => owns(v, selected))) {
      const pitch = Math.min(34, ((width() / span) * b.room * 0.86) / b.size);
      setWindow(b.t + ((b.j - (b.size - 1) / 2) * pitch * span) / width() - span / 2, span);
    }
    request();
  }
  function step(d, status) {
    const list = data.filter((b) => b.status === status);
    if (!list.length) return;
    const current = layout().find((b) => owns(b, selected));
    const b =
      d > 0
        ? list.find((b) => b.id > (current?.lastId ?? 0)) || list[0]
        : list.findLast((b) => b.id < (current?.id ?? Infinity)) || list.at(-1);
    if (detail) back();
    reveal(b);
    commit();
    inspect();
  }
  for (const el of [overview, plot, strip]) {
    el.onpointerdown = begin;
    el.onpointermove = move;
    el.onpointerup = el.onpointercancel = el.onlostpointercapture = finish;
    el.oncontextmenu = (e) => e.preventDefault();

    el.onkeydown = (e) => {
      if (e.key === 'Escape') return;
      resetPreview();
      const d = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
      if (e.key === 'Enter' || e.key === ' ') inspect();
      else if (e.key === '+' || e.key === '=') zoom(span / 2);
      else if (e.key === '-') zoom(span * 2);
      else if (d && el === overview) setWindow(start + (d * span) / 5, span);
      else if (d) navigate(d);
      else if (e.key === 'Home' || e.key === 'End') {
        const items = detail || data;
        if (items.length) reveal(e.key === 'Home' ? items[0] : items.at(-1));
      } else return;
      e.preventDefault();
      commit();
    };
  }
  strip.onpointerleave = plot.onpointerleave = () => {
    if (!gesture) resetPreview();
  };
  overview.onpointerleave = () => {
    if (!gesture) overview.style.cursor = '';
  };
  plot.onpointermove = (e) => {
    if (!gesture && e.pointerType === 'mouse' && !e.buttons) previewAt(coord(e, plot));
    else move(e);
  };
  plot.ondblclick = (e) => {
    const keepHover = preview !== null && isInside(e, plot);
    choose(coord(e, plot));
    inspect();
    if (keepHover) previewAt(coord(e, plot));
  };
  plot.onwheel = (e) => {
    resetPreview();
    if (e.ctrlKey || e.metaKey) zoom(span * Math.exp(e.deltaY * 0.01), coord(e, plot));
    else if (e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) {
      const delta = e.deltaX || e.deltaY;
      if (detail) navigate(Math.sign(delta) * Math.ceil(Math.abs(delta) / 42));
      else setWindow(start + (delta * span) / width(), span);
    } else return;
    e.preventDefault();
    settle();
  };
  let remainder = 0;
  strip.onwheel = (e) => {
    if (e.ctrlKey || e.metaKey) return;
    e.preventDefault();
    remainder += (Math.abs(e.deltaX) > Math.abs(e.deltaY) ? e.deltaX : e.deltaY) * (e.deltaMode ? 16 : 1);
    const steps = Math.trunc(remainder / 42);
    if (steps) {
      remainder -= steps * 42;
      navigate(steps);
      settle();
    }
  };
  const observer = new ResizeObserver(request);
  for (const canvas of [plot, overview, strip]) observer.observe(canvas);
  instances.set(root, {
    update,
    step,
    release: resume,
    dispose() {
      disposed = true;
      controller.abort();
      observer.disconnect();
      cancelAnimationFrame(frameId);
      clearTimeout(commitTimer);
    },
  });
}
