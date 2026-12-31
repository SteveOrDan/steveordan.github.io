// JavaScript port of code/GlyphRecognizer.cs, the spell recognizer from Wizard of Booze.
// A glyph is a list of strokes, a stroke is a list of [x, y] points.
const { makeGlyph, recognize } = (() => {
const POINTS = 32;

const length = s => s.reduce((sum, p, i) => i ? sum + Math.hypot(p[0] - s[i - 1][0], p[1] - s[i - 1][1]) : 0, 0);

// Same number of evenly spaced points on every stroke
function resample(stroke) {
  const step = length(stroke) / (POINTS - 1);
  if (!step) return Array.from({ length: POINTS }, () => [...stroke[0]]);
  const out = [[...stroke[0]]];
  let walked = 0;
  for (let i = 1; i < stroke.length; i++) {
    const [ax, ay] = stroke[i - 1], [bx, by] = stroke[i];
    const d = Math.hypot(bx - ax, by - ay);
    while (out.length < POINTS && d && walked + d >= step * out.length - 1e-9) {
      const t = (step * out.length - walked) / d;
      out.push([ax + (bx - ax) * t, ay + (by - ay) * t]);
    }
    walked += d;
  }
  while (out.length < POINTS) out.push([...stroke.at(-1)]);
  return out;
}

// Move to the centroid and scale to size 1, so position and size do not matter
function makeGlyph(raw, options = {}) {
  const lengths = raw.map(length), total = lengths.reduce((a, b) => a + b, 0) || 1;
  const weights = lengths.map(l => l / total);
  const strokes = raw.map(resample);
  const mean = f => strokes.reduce((sum, s, i) => sum + weights[i] * s.reduce((a, p) => a + f(p), 0) / POINTS, 0);
  const centre = [mean(p => p[0]), mean(p => p[1])];
  const scale = Math.sqrt(mean(p => (p[0] - centre[0]) ** 2 + (p[1] - centre[1]) ** 2)) || 1;
  return {
    ...options, weights, centre, scale,
    closed: options.closed ?? raw.map(() => false),
    strokes: strokes.map(s => s.map(p => [(p[0] - centre[0]) / scale, (p[1] - centre[1]) / scale])),
  };
}

const cross = (o, a, b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);

function hull(points) {
  points.sort((p, q) => p[0] - q[0] || p[1] - q[1]);
  if (points.length < 3) return points;
  const out = [];
  const add = (p, floor) => {
    while (out.length >= floor && cross(out.at(-2), out.at(-1), p) <= 0) out.pop();
    out.push(p);
  };
  points.forEach(p => add(p, 2));
  const lower = out.length + 1;
  points.slice(0, -1).reverse().forEach(p => add(p, lower));
  out.pop();
  return out;
}

// Every way to pair two strokes (direction, and start point if closed) becomes one (dot, cross) point
function pairHull(drawn, template, weight, closed) {
  const m = closed ? POINTS - 1 : POINTS, w = weight / m, options = [];
  let norms = 0;
  for (let i = 0; i < m; i++) norms += drawn[i][0] ** 2 + drawn[i][1] ** 2 + template[i][0] ** 2 + template[i][1] ** 2;
  for (let shift = 0; shift < (closed ? m : 1); shift++) for (const reversed of [false, true]) {
    let dot = 0, crs = 0;
    for (let i = 0; i < m; i++) {
      const p = drawn[closed ? (reversed ? shift - i + m : shift + i) % m : reversed ? POINTS - 1 - i : i], q = template[i];
      dot += p[0] * q[0] + p[1] * q[1];
      crs += p[0] * q[1] - p[1] * q[0];
    }
    options.push([w * dot, w * crs]);
  }
  return { corners: hull(options), norms: norms * w };
}

function match(drawn, template) {
  const n = drawn.strokes.length, max = template.anyAngle ? Math.PI : 20 * Math.PI / 180;
  const pairs = drawn.strokes.map((d, j) => template.strokes.map((t, k) =>
    pairHull(d, t, (drawn.weights[j] + template.weights[k]) / 2, template.closed[k])));
  let best = Infinity, sum = [1, 0];
  (function search(j, used, sums, z) {
    if (j === n) {
      for (const v of sums) {
        const size = Math.hypot(...v);
        const aligned = v[0] >= size * Math.cos(max) ? size : v[0] * Math.cos(max) + Math.abs(v[1]) * Math.sin(max);
        if (z - 2 * aligned < best) { best = z - 2 * aligned; sum = v; }
      }
      return;
    }
    for (let k = 0; k < n; k++) if (!(used & 1 << k)) {
      const { corners, norms } = pairs[j][k];
      search(j + 1, used | 1 << k, hull(sums.flatMap(a => corners.map(b => [a[0] + b[0], a[1] + b[1]]))), z + norms);
    }
  })(0, 0, [[0, 0]], 0);
  return { template, distance: Math.sqrt(Math.max(best, 0)), angle: Math.max(-max, Math.min(max, Math.atan2(sum[1], sum[0]))) };
}

// Templates with the same number of strokes, best match first
function recognize(raw, templates) {
  const drawn = makeGlyph(raw);
  return { drawn, ranking: templates.filter(t => t.strokes.length === raw.length).map(t => match(drawn, t)).sort((a, b) => a.distance - b.distance) };
}

return { makeGlyph, recognize };
})();
