// The placement rules from PlayerModel.java: a card covers corners of the cards around it, and closed corners can't be covered
{
  const box = document.querySelector("#cards"), svg = box.querySelector("svg"), view = box.querySelector(".view"), out = box.querySelector("output"), hand = box.querySelector(".hand");
  const KINDS = { F: ["Fungi", "#ff7a6b"], P: ["Plant", "#7ddc7a"], A: ["Animal", "#6db3ff"], I: ["Insect", "#d694ff"] };
  const W = 120, H = 76, CW = 28, CH = 24, LIMIT = 16; // shortcut: 16 cards, so they stay readable without panning
  const DIRS = [[-1, 1], [1, 1], [-1, -1], [1, -1]]; // top left, top right, bottom left, bottom right
  const key = (x, y) => x + "," + y, pick = a => a[Math.random() * a.length | 0];
  let table, cards, chosen;

  // Front: a closed corner (null), an empty one ("") and two with a symbol. Back: four empty corners and a symbol in the middle
  function newCard() {
    const kind = pick(Object.keys(KINDS)), corners = [null, "", kind, Math.random() < 0.7 ? kind : pick(Object.keys(KINDS))].sort(() => Math.random() - 0.5);
    return { kind, corners, back: false };
  }
  const corner = (card, i) => card.back ? "" : card.corners[i];
  // The corners a card placed at x, y would cover
  const around = (x, y) => DIRS.flatMap(([dx, dy], i) => { const card = table.get(key(x + dx, y + dy)); return card ? [{ card, i: 3 - i }] : []; });
  function spots() {
    const found = new Map();
    for (const c of table.values()) for (const [dx, dy] of DIRS) {
      const x = c.x + dx, y = c.y + dy;
      if (!table.has(key(x, y))) found.set(key(x, y), { x, y, free: around(x, y).every(n => corner(n.card, n.i) !== null) });
    }
    return [...found.values()];
  }
  function count() {
    const sum = { F: 0, P: 0, A: 0, I: 0 };
    for (const c of table.values()) {
      if (c.back) sum[c.kind]++;
      else c.corners.forEach((s, i) => { if (s && !c.covered.has(i)) sum[s]++; });
    }
    return sum;
  }

  const text = (x, y, s, fill, size = 17) => `<text x="${x}" y="${y}" fill="${fill}" font-size="${size}" text-anchor="middle" dominant-baseline="central">${s}</text>`;
  function face(card) {
    let s = `<rect width="${W}" height="${H}" rx="7" fill="#141a18" stroke="${KINDS[card.kind][1]}" stroke-width="2.5"/>`;
    DIRS.forEach(([dx, dy], i) => {
      const value = corner(card, i), x = dx < 0 ? 0 : W - CW, y = dy > 0 ? 0 : H - CH;
      if (value === null) return;
      s += `<rect x="${x}" y="${y}" width="${CW}" height="${CH}" rx="6" fill="none" stroke="${KINDS[card.kind][1]}" stroke-width="1.6"/>`;
      if (value) s += text(x + CW / 2, y + CH / 2 + 1, value, KINDS[value][1]);
    });
    return s + (card.back ? text(W / 2, H / 2 + 1, card.kind, KINDS[card.kind][1], 24) : "");
  }
  const describe = c => `${KINDS[c.kind][0]} card, ` + (c.back ? "flipped: four empty corners"
    : ["top left", "top right", "bottom left", "bottom right"].map((where, i) => `${where} ${c.corners[i] === null ? "closed" : c.corners[i] ? KINDS[c.corners[i]][0].toLowerCase() : "empty"}`).join(", "));
  const at = ({ x, y }) => [x * (W - CW), -y * (H - CH)];

  function render() {
    const free = table.size < LIMIT ? spots() : [];
    let n = 0;
    svg.innerHTML = [...table.values()].map(c => `<g transform="translate(${at(c)})">${face(c)}</g>`).join("") + free.map(s => {
      const [x, y] = at(s), cx = x + W / 2, cy = y + H / 2;
      return `<g class="spot${s.free ? "" : " shut"}" role="button" tabindex="0" data-x="${s.x}" data-y="${s.y}" aria-label="${s.free ? `Free spot ${n}` : "Closed spot"}">
        <circle class="hit" cx="${cx}" cy="${cy}" r="25"/><circle cx="${cx}" cy="${cy}" r="17"/>${text(cx, cy + 1, s.free ? n++ : "×", "currentColor", 18)}</g>`;
    }).join("");
    const all = [...table.values(), ...free].map(at), xs = all.map(p => p[0]), ys = all.map(p => p[1]);
    const left = Math.min(...xs) - 8, top = Math.min(...ys) - 8, w = Math.max(...xs) + W + 8 - left, h = Math.max(...ys) + H + 8 - top;
    svg.setAttribute("viewBox", [left, top, w, h].join(" "));
    // Always fits the view, except on touch screens, where small spots are hard to hit and you drag the table instead
    const SCALE = matchMedia("(pointer: coarse)").matches ? 0.85 : 0, wide = Math.max(view.clientWidth, w * SCALE), high = Math.max(view.clientHeight, h * SCALE), k = Math.min(wide / w, high / h);
    svg.style.width = wide + "px";
    svg.style.height = high + "px";
    const [lx, ly] = at([...table.values()].at(-1));
    view.scrollTo((lx + W / 2 - left - w / 2) * k + (wide - view.clientWidth) / 2, (ly + H / 2 - top - h / 2) * k + (high - view.clientHeight) / 2);
    const sum = count();
    box.querySelector(".sum").innerHTML = Object.entries(KINDS).map(([k, [name, c]]) => `<li><b style="color:${c}">${k}</b> ${name} ${sum[k]}</li>`).join("");
    hand.innerHTML = cards.map((c, i) => `<button type="button" aria-pressed="${i === chosen}" aria-label="${describe(c)}"><svg viewBox="-3 -3 ${W + 6} ${H + 6}" aria-hidden="true">${face(c)}</svg></button>`).join("");
  }
  function place(x, y) {
    const covers = around(x, y);
    if (covers.some(n => corner(n.card, n.i) === null)) { out.textContent = "Not there: a card next to it has no corner on that side."; return; }
    const lost = covers.map(n => corner(n.card, n.i)).filter(Boolean);
    covers.forEach(n => n.card.covered.add(n.i));
    table.set(key(x, y), { ...cards[chosen], x, y, covered: new Set() });
    cards[chosen] = newCard();
    out.textContent = table.size === LIMIT ? "The table is full. Start again to play another one."
      : lost.length ? `Placed over ${lost.map(k => KINDS[k][0].toLowerCase()).join(" and ")}, which no longer count${lost.length > 1 ? "" : "s"}.` : "Placed. No symbols were covered.";
    render();
  }
  function start() {
    table = new Map([["0,0", { kind: "F", corners: ["F", "P", "A", "I"], back: false, x: 0, y: 0, covered: new Set() }]]);
    cards = [newCard(), newCard(), newCard()];
    chosen = 0;
    render();
  }
  const press = e => { const s = e.target.closest(".spot"); if (s) place(+s.dataset.x, +s.dataset.y); };
  svg.addEventListener("click", press);
  svg.addEventListener("keydown", e => {
    if (e.key !== "Enter" && e.key !== " " || !e.target.closest(".spot")) return;
    e.preventDefault();
    press(e);
    svg.querySelector(".spot")?.focus();
  });
  hand.addEventListener("click", e => {
    const i = [...hand.children].indexOf(e.target.closest("button"));
    if (i < 0) return;
    chosen = i;
    render();
    hand.children[i].focus();
  });
  box.querySelector(".turn").addEventListener("click", () => { cards[chosen].back = !cards[chosen].back; render(); });
  box.querySelector(".again").addEventListener("click", () => { start(); out.textContent = "New table"; });
  start();
}
