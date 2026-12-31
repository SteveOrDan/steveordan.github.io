// The rule from CellEditModeManager.cs: a cell can go only if the hive stays in one piece
{
const svg = document.querySelector("#hive"), out = document.querySelector("#hive-says");
const DIRS = [[1, 0], [1, -1], [0, -1], [-1, 0], [-1, 1], [0, 1]], R = 3, SIZE = 40;
const key = (q, r) => q + "," + r;
const near = k => { const [q, r] = k.split(",").map(Number); return DIRS.map(([a, b]) => key(q + a, r + b)); };
const hive = new Set(["-3,1", "-3,2", "-2,0", "-2,1", "-2,2", "-1,0", "-1,1", "0,0", "1,-1", "2,-1", "2,0", "2,-2", "3,-2", "3,-1"]);
const cells = new Map();

// Cells you can still reach from `start` when `gone` is missing
function reach(start, gone) {
  const seen = new Set([start]), queue = [start];
  for (const cur of queue) for (const n of near(cur))
    if (n !== gone && hive.has(n) && !seen.has(n)) { seen.add(n); queue.push(n); }
  return seen;
}
const paint = () => cells.forEach((el, k) => {
  const on = hive.has(k), can = !on && near(k).some(n => hive.has(n));
  el.setAttribute("class", "cell " + (on ? "on" : can ? "can" : "off"));
  el.setAttribute("aria-label", on ? "Cell, press to remove" : can ? "Empty, press to build" : "Out of reach");
});
function use(k) {
  if (!hive.has(k)) {
    if (!near(k).some(n => hive.has(n))) return;
    hive.add(k);
    out.textContent = "Built. New cells must touch the hive.";
  } else {
    const first = near(k).find(n => hive.has(n));
    const together = first ? reach(first, k) : new Set();
    if (!first) { out.textContent = "That's the last cell, so it stays."; return; }
    if (together.size < hive.size - 1) {
      paint();
      cells.get(k).classList.add("cut");
      out.textContent = "Not that one. Without it the hive would split in two.";
      return;
    }
    hive.delete(k);
    out.textContent = `Removed. The other ${hive.size} cells are still connected.`;
  }
  paint();
}
for (let q = -R; q <= R; q++) for (let r = Math.max(-R, -q - R); r <= Math.min(R, -q + R); r++) {
  if (Math.abs(r + q / 2) > 2) continue;
  const x = SIZE * 1.5 * q, y = SIZE * Math.sqrt(3) * (r + q / 2), k = key(q, r);
  const el = svg.appendChild(document.createElementNS(svg.namespaceURI, "polygon"));
  el.setAttribute("points", Array.from({ length: 6 }, (_, i) => [x + SIZE * Math.cos(i * Math.PI / 3), y + SIZE * Math.sin(i * Math.PI / 3)].map(n => n.toFixed(1))).join(" "));
  el.setAttribute("role", "button");
  el.setAttribute("tabindex", k === "0,0" ? 0 : -1);
  el.addEventListener("click", () => use(k));
  el.addEventListener("keydown", e => {
    if (e.key === "Enter" || e.key === " ") { e.preventDefault(); use(k); }
    const step = { ArrowRight: [1, 0], ArrowLeft: [-1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
    const next = step && cells.get(key(q + step[0], r + step[1]));
    if (next) { e.preventDefault(); el.tabIndex = -1; next.tabIndex = 0; next.focus(); }
  });
  cells.set(k, el);
}
paint();
}
