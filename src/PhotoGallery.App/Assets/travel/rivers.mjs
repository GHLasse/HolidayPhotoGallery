// Turns the river pieces of the map tiles into a few continuous lines for the trip map.
// Tiles cut a river into many pieces which overlap at tile borders, differ slightly from tile to tile
// and sometimes leave small gaps. Everything here works in screen pixels; m is the shorter screen side.

const dist = (p, q) => Math.hypot(p.x - q.x, p.y - q.y);
const length = line => line.reduce((sum, p, i) => i ? sum + dist(line[i - 1], p) : 0, 0);

function nearest(p, lines) {
  let d = Infinity, at = null, on = null;
  for (const line of lines) for (let i = 1; i < line.length; i++) {
    const a = line[i - 1], dx = line[i].x - a.x, dy = line[i].y - a.y, l2 = dx * dx + dy * dy || 1;
    const t = Math.min(1, Math.max(0, ((p.x - a.x) * dx + (p.y - a.y) * dy) / l2));
    const q = { x: a.x + t * dx, y: a.y + t * dy }, e = dist(p, q);
    if (e < d) { d = e; at = q; on = line; }
  }
  return { d, at, on };
}

function densify(line, step) {
  const out = [line[0]];
  for (let i = 1; i < line.length; i++) {
    const a = line[i - 1], b = line[i], n = Math.max(1, Math.ceil(dist(a, b) / step));
    for (let k = 1; k <= n; k++) out.push({ x: a.x + (b.x - a.x) * k / n, y: a.y + (b.y - a.y) * k / n });
  }
  return out;
}

// Direction in which a line leaves its last point, looking back about `span` pixels.
function heading(line, span) {
  const end = line[line.length - 1];
  let i = line.length - 2;
  while (i > 0 && dist(line[i], end) < span) i--;
  const d = dist(line[i], end) || 1;
  return { x: (end.x - line[i].x) / d, y: (end.y - line[i].y) / d };
}

// Joins lines end to end, closest pair first, as long as the river does not fold back on itself.
function join(lines, gap, span) {
  const out = lines.slice();
  for (;;) {
    let best = null;
    for (let i = 0; i < out.length; i++) for (let j = i + 1; j < out.length; j++) {
      for (const a of [out[i], [...out[i]].reverse()]) for (const b of [out[j], [...out[j]].reverse()]) {
        const d = dist(a[a.length - 1], b[0]);
        if (d > gap || (best && d >= best.d)) continue;
        const u = heading(a, span), v = heading([...b].reverse(), span);   // both point towards the joint
        if (u.x * v.x + u.y * v.y > .3) continue;
        best = { d, i, j, line: a.concat(d < .5 ? b.slice(1) : b) };
      }
    }
    if (!best) return out;
    out[best.i] = best.line; out.splice(best.j, 1);
  }
}

// One river: its pieces in, as few clean lines as possible out.
export function stitch(pieces, m) {
  const near = m * .01, gap = m * .035, hook = m * .02, arm = m * .15, span = m * .02;
  const whole = join(pieces.filter(p => p.length > 1), m * .003, span).sort((a, b) => length(b) - length(a));
  const kept = [];
  for (const line of whole) {
    const pts = densify(line, near / 2), covered = pts.map(p => nearest(p, kept));
    for (let i = 0; i < pts.length; i++) {
      if (covered[i].d <= near) continue;
      const first = i;
      let j = i;
      while (j + 1 < pts.length && covered[j + 1].d > near) j++;
      const run = pts.slice(i, j + 1), from = i > 0 ? covered[i - 1].at : null, to = j + 1 < pts.length ? covered[j + 1].at : null;
      const island = from && to && covered[first - 1].on === covered[j + 1].on;   // leaves a line and comes back to it
      i = j;
      const len = length(run);
      if (len < hook || (island && len < arm)) continue;   // a stub, or a side arm round an island
      if (from) run.unshift(from);
      if (to) run.push(to);
      kept.push(run);
    }
  }
  return join(kept, gap, span);
}

// byName: Map of river name to its pieces. Returns the biggest rivers in view, widest first.
export function pickRivers(byName, m, view, count = 3) {
  const seen = p => p.x >= 0 && p.x <= view.width && p.y >= 0 && p.y <= view.height;
  const visible = line => line.reduce((sum, p, i) => i && (seen(p) || seen(line[i - 1])) ? sum + dist(line[i - 1], p) : sum, 0);
  const rivers = [...byName].map(([name, pieces]) => {
    const lines = stitch(pieces, m);
    return { name, lines, len: lines.reduce((sum, l) => sum + visible(l), 0) };
  }).filter(r => r.len > m * .15).sort((a, b) => b.len - a.len).slice(0, count);
  // The tiles carry no river width, so the length in view stands for the size of the river.
  for (const r of rivers) r.width = Math.max(2.5, m * .008 * (.45 + .55 * Math.sqrt(r.len / rivers[0].len)));
  return rivers;
}
