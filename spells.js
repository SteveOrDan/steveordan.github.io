// The recognizer with its working shown: what you drew, the closest template on top, and every score
{
const circle = Array.from({ length: 33 }, (_, i) => [50 + 40 * Math.cos(i * Math.PI / 16), 50 + 40 * Math.sin(i * Math.PI / 16)]);
const shapes = [
  { name: "Circle", closed: [true], raw: [circle] },
  { name: "Triangle", closed: [true], anyAngle: true, raw: [[[50, 10], [90, 80], [10, 80], [50, 10]]] },
  { name: "Lightning", anyAngle: true, raw: [[[62, 5], [32, 52], [66, 48], [36, 95]]] },
  { name: "Cross", closed: [false, false], raw: [[[50, 8], [50, 92]], [[8, 50], [92, 50]]] },
  { name: "Arrow", closed: [false, false], anyAngle: true, raw: [[[8, 50], [92, 50]], [[64, 22], [92, 50], [64, 78]]] },
  { name: "Circle with a line", closed: [true, false], anyAngle: true, raw: [circle, [[10, 50], [90, 50]]] },
].map(s => makeGlyph(s.raw, s));

const board = document.querySelector("#spells .board"), svg = board.querySelector("svg");
const out = document.querySelector("#spells output"), rows = document.querySelector("#spells tbody");
const d = points => "M" + points.map(p => p.map(n => n.toFixed(1)).join(" ")).join("L");
const line = (points, cls) => {
  const p = svg.appendChild(document.createElementNS(svg.namespaceURI, "path"));
  p.setAttribute("class", cls);
  p.setAttribute("d", d(points));
  return p;
};
const at = e => { const r = board.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top]; };
let strokes = [], current = null, path = null, timer = 0, done = true;

board.addEventListener("pointerdown", e => {
  if (e.button) return;
  clearTimeout(timer);
  board.setPointerCapture(e.pointerId);
  if (done) { strokes = []; svg.replaceChildren(); done = false; }
  current = [at(e)];
  path = line(current, "drawn");
});
board.addEventListener("pointermove", e => {
  if (!current) return;
  const p = at(e), last = current.at(-1);
  if (Math.hypot(p[0] - last[0], p[1] - last[1]) < 4) return;
  current.push(p);
  path.setAttribute("d", d(current));
});
const lift = () => {
  if (!current) return;
  if (current.length > 4) strokes.push(current); else path.remove();
  current = null;
  timer = setTimeout(show, 700); // Wait in case another stroke follows
};
board.addEventListener("pointerup", lift);
board.addEventListener("pointercancel", lift);

function show() {
  done = true;
  if (!strokes.length) return;
  const { drawn, ranking } = recognize(strokes, shapes);
  if (!ranking.length) {
    out.textContent = `No shape here has ${strokes.length} strokes. Try one or two.`;
    rows.replaceChildren();
    return;
  }
  const [best] = ranking, c = Math.cos(-best.angle), s = Math.sin(-best.angle);
  for (const stroke of best.template.strokes) line(stroke.map(([x, y]) => [
    (x * c - y * s) * drawn.scale + drawn.centre[0], (x * s + y * c) * drawn.scale + drawn.centre[1]]), "fit");
  out.textContent = best.distance < 0.4 ? `${best.template.name}` : `Closest is ${best.template.name.toLowerCase()}, but not by much`;
  rows.replaceChildren(...ranking.map(r => {
    const tr = document.createElement("tr");
    for (const text of [r.template.name, r.distance.toFixed(2), Math.round(-r.angle * 180 / Math.PI) + "°"]) tr.appendChild(document.createElement("td")).textContent = text;
    return tr;
  }));
}
// Start with an example, so the table is not empty
const { width: w, height: h } = board.getBoundingClientRect(), k = Math.min(w, h) / 130;
const sketch = pts => pts.map(([x, y]) => { const a = -0.42, u = (x - 50) * k, v = (y - 50) * k; return [w / 2 + u * Math.cos(a) - v * Math.sin(a), h / 2 + u * Math.sin(a) + v * Math.cos(a)]; });
strokes = [[[9, 55], [28, 50], [52, 52], [74, 48], [93, 51]], [[60, 20], [72, 30], [84, 40], [94, 50], [82, 60], [73, 70], [61, 83]]].map(sketch);
strokes.forEach(s => line(s, "drawn"));
show();
}
