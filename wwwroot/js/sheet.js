// Редактор таблицы: выделение, ввод, буфер обмена, кнопки и работа вместе с коллегами.
// Расчёты — formula.js, действия — sheet-model.js, отрисовка — sheet-view.js, обмен с сервером — sheet-sync.js.
(() => {
  'use strict';
  const root = document.getElementById('sheet');
  if (!root) return;
  const F = window.CTSheet, io = F.io, CT = window.CT, L = F.LIMITS, touch = F.touch, esc = F.esc;
  const $ = id => document.getElementById('sh-' + id);
  const first = JSON.parse(document.getElementById('sheet-data').textContent), id = first.id;
  const box = $('grid'), cellBox = $('edit'), bar = $('fx'), tips = $('tips'), addr = $('addr'), finder = $('find');
  const me = +document.querySelector('.sb').dataset.me;
  const g = new F.Grid(), m = new F.SheetModel(g);
  let can = first.can, name = first.name, access = first.access;
  const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));
  const plural = (n, one, few, many) => (n % 10 === 1 && n % 100 !== 11 ? one : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 10 || n % 100 >= 20) ? few : many);
  const say = (text, kind) => CT.toast(text, kind);

  function load(data) {
    g.cells = new Map();
    g.setLayout(data.layout);
    for (const [r, c, v, s] of data.cells) if (g.rowAt.has(r) && g.colAt.has(c)) g.set(r, c, v, s);
  }
  load(first);
  const view = new F.SheetView(box, m);

  // ---------- Выделение: активная ячейка i:j и прямоугольник между углами a и b ----------
  let sel = { i: 0, j: 0, a: [0, 0], b: [0, 0], whole: '' }, tabFrom = -1;
  const lastRow = () => g.rows.length - 1, lastCol = () => g.cols.length - 1;
  const one = a => a.r1 === a.r2 && a.c1 === a.c2;
  function area() {
    const { a, b, whole } = sel, rows = whole === 'col' || whole === 'all', cols = whole === 'row' || whole === 'all';
    return { r1: rows ? 0 : Math.min(a[0], b[0]), r2: rows ? lastRow() : Math.max(a[0], b[0]), c1: cols ? 0 : Math.min(a[1], b[1]), c2: cols ? lastCol() : Math.max(a[1], b[1]) };
  }
  /** Выделенное без пустого хвоста: столбец целиком — это только заполненная часть. */
  function filled(a = area()) {
    const used = g.extent();
    return sel.whole ? { r1: a.r1, c1: a.c1, r2: Math.max(a.r1, Math.min(a.r2, used.r)), c2: Math.max(a.c1, Math.min(a.c2, used.c)) } : a;
  }
  function select(i, j, { extend, whole = '', reveal = true } = {}) {
    i = clamp(i, 0, lastRow()); j = clamp(j, 0, lastCol());
    if (extend) sel.b = [i, j];
    else { sel = { i, j, a: [i, j], b: [i, j], whole }; tabFrom = -1; }
    if (reveal) { if (need > 1) render(); view.reveal(whole === 'col' || whole === 'all' ? -1 : i, whole === 'row' || whole === 'all' ? -1 : j, whole === 'col' && touch ? 24 : 0); }
    draw(1);
    tellCursor();
  }
  function selectArea(a) { select(a.r1, a.c1); sel.b = [a.r2, a.c2]; draw(1); }
  /** Enter и Tab: внутри выделенного прямоугольника — по кругу, иначе на соседнюю ячейку. */
  function step(di, dj) {
    const a = area();
    if (!one(a) && !sel.whole) {
      const w = a.c2 - a.c1 + 1, h = a.r2 - a.r1 + 1, size = w * h, at = dj ? (sel.i - a.r1) * w + sel.j - a.c1 : (sel.j - a.c1) * h + sel.i - a.r1, to = (at + di + dj + size) % size;
      sel.i = a.r1 + (dj ? Math.floor(to / w) : to % h); sel.j = a.c1 + (dj ? to % w : Math.floor(to / h));
      view.reveal(sel.i, sel.j); draw(1); tellCursor();
      return;
    }
    if (di > 0 && sel.i === lastRow() && writable() && g.rows.length < L.rows) run(m.addRows(Math.min(50, L.rows - g.rows.length)), true);
    select(sel.i + di, sel.j + dj);
  }
  /** Ctrl+стрелка: до края заполненного или до следующего заполненного. */
  function jump(i, j, di, dj) {
    const full = (r, c) => { const v = g.at(r, c); return v !== null && v !== ''; }, inside = (r, c) => r >= 0 && c >= 0 && r <= lastRow() && c <= lastCol();
    if (!inside(i + di, j + dj)) return [i, j];
    const run = full(i, j) && full(i + di, j + dj);
    do { i += di; j += dj; } while (inside(i + di, j + dj) && (run ? full(i + di, j + dj) : !full(i, j)));
    return [i, j];
  }
  const cellName = (i, j) => F.colName(j) + (i + 1);
  const areaName = (a, whole) => (whole === 'row' ? a.r1 + 1 + ':' + (a.r2 + 1) : whole === 'col' ? F.colName(a.c1) + ':' + F.colName(a.c2) : one(a) ? cellName(a.r1, a.c1) : cellName(a.r1, a.c1) + ':' + cellName(a.r2, a.c2));
  /** Прямоугольник, запомненный номерами строк и столбцов: он переживает чужие вставки. */
  const pin = a => ({ r1: g.rows[a.r1], r2: g.rows[a.r2], c1: m.colId(a.c1), c2: m.colId(a.c2) });
  function unpin(p) {
    const a = { r1: g.rowAt.get(p.r1), r2: g.rowAt.get(p.r2), c1: g.colAt.get(p.c1), c2: g.colAt.get(p.c2) };
    return Object.values(a).some(n => n === undefined) || a.r2 < a.r1 || a.c2 < a.c1 ? null : a;
  }

  // ---------- Перерисовка: 1 — выделение, 2 — содержимое ----------
  let need = 0, frame = 0;
  function draw(level) { need = Math.max(need, level); frame = frame || requestAnimationFrame(render); }
  function render() {
    cancelAnimationFrame(frame);
    const level = need;
    need = frame = 0;
    if (!level) return;
    if (level > 1) view.layout();
    view.paint(level > 1);
    view.heads(area(), sel.whole);
    view.frames(frames());
    panel();
    placeEditor(); placeKnobs();
  }
  let scrolling = 0;
  box.addEventListener('scroll', () => {
    scrolling = scrolling || requestAnimationFrame(() => { scrolling = 0; if (view.paint(false)) view.heads(area(), sel.whole); placeEditor(); placeKnobs(); });
  }, { passive: true });
  new ResizeObserver(() => draw(2)).observe(box);
  if (document.fonts) document.fonts.ready.then(() => { view.fonts(); draw(2); });

  function frames() {
    const a = area(), many = !one(a), list = [], handle = ed ? '' : touch ? '<b class="th a"></b><b class="th z"></b>' : sel.whole || !writable() ? '' : '<b class="fh"></b>';
    for (const p of people.values()) {
      const i = g.rowAt.get(p.row), j = g.colAt.get(p.col);
      if (i !== undefined && j !== undefined) list.push({ a: { r1: i, r2: i, c1: j, c2: j }, cls: 'who', color: tint(p.userId), html: Date.now() - p.moved < 3000 ? `<span>${esc(p.name)}</span>` : '' });
    }
    if (many) list.push({ a, cls: 'rng', html: handle });
    const cut = clip && clip.at && unpin(clip.at);
    if (cut) list.push({ a: cut, cls: 'cut' });
    if (drag && drag.to) list.push({ a: drag.to, cls: 'fill' });
    for (const r of refs) list.push({ a: r.a, cls: 'ref', color: r.color });
    list.push({ a: { r1: sel.i, r2: sel.i, c1: sel.j, c2: sel.j }, cls: 'act', html: many ? '' : handle });
    return list;
  }

  /** Адрес, строка формул, состояние кнопок, итоги внизу. */
  function panel() {
    const a = area(), x = m.raw(sel.i, sel.j), s = F.parseStyle(x ? x.s : ''), v = g.at(sel.i, sel.j);
    if (document.activeElement !== addr) addr.value = areaName(a, sel.whole);
    if (!ed) { bar.value = g.editText(x, s.f); grow(); }
    cellBox.setAttribute('aria-label', cellName(sel.i, sel.j) + (x ? ': ' + F.format(v, s.f) : ', пустая'));
    for (const key of ['b', 'i', 's', 'w']) press(key, s[key]);
    for (const side of 'lcr') press('a' + side, s.a === side);
    tool('undo').disabled = !undone.length; tool('redo').disabled = !redone.length;
    tool('ink').style.setProperty('--k', s.c ? `var(--k-${s.c})` : ''); tool('paint').style.setProperty('--k', s.g ? `var(--k-${s.g})` : '');
    const format = $('format'), kind = /^[npm]\d/.test(s.f) ? s.f[0] + s.f.slice(2) : s.f;
    if (![...format.options].some(o => o.value === kind)) format.add(new Option('Деньги, ' + kind.slice(1), kind));
    format.value = kind;
    const link = typeof v === 'string' && /^https?:\/\/\S+$/i.test(v.trim()) ? v.trim() : '';
    $('link').hidden = !link;
    if (link) $('link').href = link;
    $('stat').textContent = one(a) ? (v instanceof F.CellError ? v + ' — ' + F.ERR_HINT[v.code] : '') : totals(a);
    if (CT.calculator) CT.calculator.aim();
  }
  const tool = act => $('tools').querySelector(`[data-do="${act}"]`);
  function press(act, on) { const b = tool(act); b.classList.toggle('on', !!on); b.setAttribute('aria-pressed', String(!!on)); }
  function totals(a) {
    let count = 0, full = 0, sum = 0, f = null, dates = false;
    m.each(a, x => {
      const v = g.value(x.r, x.c);
      if (v === null || v === '') return;
      full++;
      if (typeof v !== 'number') return;
      const s = F.parseStyle(x.s).f;
      count++; sum += v; dates = dates || s[0] === 'd';
      f = f === null || f === s ? s : '';
    });
    const kind = f && /^[npm]/.test(f) ? f : 'n0', show = n => F.format(F.clean(n), kind[0] + Math.max(+kind[1], digitsOf(kind[0] === 'p' ? n * 100 : n) ? 2 : 0) + kind.slice(2));
    return [count && !dates && 'Сумма: ' + show(sum), count > 1 && !dates && 'Среднее: ' + show(sum / count), full && 'Заполнено: ' + full].filter(Boolean).join('   ·   ');
  }

  // ---------- Изменения, отмена и возврат ----------
  const undone = [], redone = [];
  const writable = () => can.edit && !sync.stopped;
  function run(change, silent) {
    if (!change || !writable()) return false;
    const why = m.refusal(change);
    if (why) { say(why, 'err'); return false; }
    if (!change.ops.length && !change.cells.length) return true;
    const at = { ...sel, pins: remember() }, back = m.apply(change);
    if (!silent) { undone.push({ change: back, at }); if (undone.length > 300) undone.shift(); redone.length = 0; }
    sync.push({ ops: change.ops, cells: change.cells });
    fitSelection();
    draw(2);
    return true;
  }
  function history(from, to) {
    if (!writable() || !from.length) return;
    const h = from.pop(), why = m.refusal(h.change);
    if (why) { say(why, 'err'); return; }
    const at = { ...sel, pins: remember() }, back = m.apply(h.change);
    to.push({ change: back, at });
    sync.push(h.change);
    sel = { i: h.at.i, j: h.at.j, a: h.at.a, b: h.at.b, whole: h.at.whole };
    recall(h.at.pins);
    render();
    view.reveal(sel.i, sel.j);
    draw(2); tellCursor();
  }
  function fitSelection() {
    sel.i = clamp(sel.i, 0, lastRow()); sel.j = clamp(sel.j, 0, lastCol());
    for (const p of [sel.a, sel.b]) { p[0] = clamp(p[0], 0, lastRow()); p[1] = clamp(p[1], 0, lastCol()); }
  }
  const remember = () => [[sel.i, sel.j], sel.a, sel.b].map(([i, j]) => [g.rows[i], m.colId(j)]);
  function recall(pins) {
    const [at, a, b] = pins.map(([r, c], n) => { const old = [[sel.i, sel.j], sel.a, sel.b][n]; return [g.rowAt.get(r) ?? old[0], g.colAt.get(c) ?? old[1]]; });
    [sel.i, sel.j] = at; sel.a = a; sel.b = b;
    fitSelection();
  }
  /** Чужая правка: выделение и прокрутка остаются на тех же строках, даже если выше что-то вставили. */
  function steady(fn) {
    const pins = remember(), top = view.rowAt(view.fh + box.scrollTop), row = g.rows[top];
    fn();
    recall(pins);
    view.layout();
    const now = g.rowAt.get(row);
    if (now !== undefined && now !== top && box.scrollTop) box.scrollTop += view.top[now] - view.top[top];
    if (ed && (!g.rowAt.has(ed.r) || !g.colAt.has(ed.c))) { cancel(); say('Строку, в которой вы писали, удалил коллега', 'err'); }
    draw(2);
  }

  // ---------- Ввод ----------
  // ed: {r, c — ячейка, from: 'cell' | 'bar' — где курсор, arrows — стрелки уходят из ячейки, old, pick — вставленный мышью адрес}
  let ed = null, refs = [];
  const field = () => (ed && ed.from === 'bar' ? bar : cellBox);
  function edit({ text, from = touch ? 'bar' : 'cell', arrows = false, typed = false } = {}) {
    if (ed) return true;
    if (!writable()) return false;
    const x = m.raw(sel.i, sel.j), old = g.editText(x, F.parseStyle(x ? x.s : '').f);
    ed = { r: g.rows[sel.i], c: m.colId(sel.j), from, arrows, old, pick: null };
    if (clip) clip.at = null;
    view.reveal(sel.i, sel.j);
    root.classList.add('editing');
    if (!typed) for (const t of [cellBox, bar]) if (t.value !== (text ?? old)) t.value = text ?? old;
    const t = field();
    if (document.activeElement !== t) { t.focus({ preventScroll: true }); t.setSelectionRange(t.value.length, t.value.length); }
    else if (!typed && from === 'cell') t.setSelectionRange(t.value.length, t.value.length);
    onText();
    view.frames(frames());
    return true;
  }
  /** Текст в одном из полей изменился: второе повторяет его. */
  function onText() {
    const t = field(), other = t === bar ? cellBox : bar;
    if (other.value !== t.value) other.value = t.value;
    refs = t.value[0] === '=' ? readRefs(t.value) : [];
    grow(); placeEditor(); suggest();
    view.frames(frames());
  }
  function close() {
    ed = null; refs = [];
    cellBox.value = '';
    tips.hidden = true;
    root.classList.remove('editing');
  }
  /** Телефон ставит в формулах «умные» кавычки — возвращаем обычные. */
  const straight = t => (t[0] === '=' && !t.includes('"') ? t.replace(/[“”„‟]/g, '"') : t);
  function commit(di = 0, dj = 0, stay) {
    if (!ed) return;
    const e = ed, text = straight(field().value), i = g.rowAt.get(e.r), j = g.colAt.get(e.c);
    close();
    if (text !== e.old && i !== undefined && j !== undefined) {
      run({ ops: [], cells: [[e.r, e.c, ...m.typed(text, m.style(i, j))]] });
    }
    if (di || dj) step(di, dj);
    draw(1);
    if (!stay) focusGrid();
  }
  function cancel() { if (!ed) return; close(); draw(1); focusGrid(); }
  /** На компьютере клавиши ловит невидимое поле, на телефоне фокус поднял бы клавиатуру. */
  function focusGrid() { if (touch) { if (document.activeElement === bar || document.activeElement === cellBox) document.activeElement.blur(); } else cellBox.focus({ preventScroll: true }); }

  function placeEditor() {
    const i = ed ? g.rowAt.get(ed.r) : sel.i, j = ed ? g.colAt.get(ed.c) : sel.j, s = cellBox.style;
    if (i === undefined || j === undefined) return;
    const c = view.cell(i, j);
    if (!ed) { s.cssText = `left:${clamp(c.x, 0, box.clientWidth - 12)}px;top:${clamp(c.y, 0, box.clientHeight - 12)}px;width:10px;height:10px`; return; }
    const style = F.parseStyle(m.style(i, j)), text = cellBox.value, longest = Math.max(...text.split('\n').map(t => view.width(t, style.b))) + 18;
    const width = Math.max(c.w + 1, Math.min(longest, box.clientWidth - c.x - 2));
    s.cssText = `left:${c.x - 1}px;top:${c.y - 1}px;width:${width}px;height:0;font-weight:${style.b ? 700 : 400};${c.hidden ? 'opacity:0;pointer-events:none' : ''}`;
    s.height = clamp(cellBox.scrollHeight + 2, c.h + 1, Math.max(c.h + 1, box.clientHeight - c.y)) + 'px';
    placeTips();
  }
  function grow() { bar.style.height = ''; if (ed && bar.scrollHeight > bar.clientHeight + 4) bar.style.height = Math.min(bar.scrollHeight + 2, 140) + 'px'; }

  for (const t of [cellBox, bar]) {
    t.addEventListener('input', () => {
      if (!ed) { if (!writable()) { cellBox.value = ''; return; } edit({ from: t === bar ? 'bar' : 'cell', arrows: t === cellBox, typed: true }); return; }
      ed.pick = null;
      onText();
    });
    t.addEventListener('blur', () => setTimeout(() => { if (ed && document.hasFocus() && document.activeElement !== bar && document.activeElement !== cellBox && !document.activeElement.closest('.ct-calc,[data-calc]')) commit(0, 0, true); }, 0));
    t.addEventListener('keydown', e => { if (ed) editKey(e); else if (t === cellBox) idleKey(e); });
    for (const type of ['click', 'keyup']) t.addEventListener(type, () => { if (ed) suggest(); });
  }
  bar.addEventListener('focus', () => { if (ed) ed.from = 'bar'; else edit({ from: 'bar' }); });
  cellBox.addEventListener('focus', () => { if (ed) ed.from = 'cell'; });
  $('ok').addEventListener('click', () => commit());

  // ----- Адреса в формуле -----
  if (touch) bar.placeholder = can.edit ? 'Значение или формула' : ''; // длинный пример на телефоне занял бы две строки
  const TINT = ['#6ac6fa', '#ff9f7a', '#8fdc8a', '#d7a6ff', '#ffd166', '#ff8fb1'];
  const tint = n => TINT[Math.abs(n) % TINT.length];
  function readRefs(text) {
    const toks = F.lex(text).filter(t => t.t !== 'space'), out = [], known = new Map();
    const at = t => [t.m[4] - 1, F.colIndex(t.m[2])];
    for (let n = 0; n < toks.length; n++) {
      const t = toks[n], s = t.s;
      let p, q, e = t.e;
      if (t.t === 'cols') { p = [0, F.colIndex(t.m[2])]; q = [lastRow(), F.colIndex(t.m[4])]; }
      else if (t.t === 'ref') {
        p = q = at(t);
        if (toks[n + 1] && toks[n + 1].m[0] === ':' && toks[n + 2] && toks[n + 2].t === 'ref') { q = at(toks[n + 2]); e = toks[n + 2].e; n += 2; }
      } else continue;
      const a = { r1: Math.min(p[0], q[0]), r2: Math.min(lastRow(), Math.max(p[0], q[0])), c1: Math.min(p[1], q[1]), c2: Math.min(lastCol(), Math.max(p[1], q[1])) };
      const key = text.slice(s, e).toUpperCase().replace(/\$/g, '');
      if (!known.has(key)) known.set(key, tint(known.size));
      if (a.r1 <= a.r2 && a.c1 <= a.c2) out.push({ a, color: known.get(key), s, e });
    }
    return out;
  }
  const quoted = text => (text.match(/"/g) || []).length % 2 === 1;
  /** Курсор стоит там, где в формуле ждут значение, — щелчок по ячейке вставит её адрес. */
  function canPick() {
    const t = field(), at = t.selectionStart, text = t.value;
    if (!ed || text[0] !== '=') return false;
    if (ed.pick && at === ed.pick.s + ed.pick.n) return true;
    const before = text.slice(0, at).trimEnd();
    return !quoted(before) && /(?:[=(;+\-*/^&<>:]|(?:^|\D),)$/.test(before) && !/^[\wА-Яа-яЁё$"(]/.test(text.slice(t.selectionEnd));
  }
  function pick(a, whole) {
    const t = field(), text = areaName(a, whole), s = ed.pick ? ed.pick.s : t.selectionStart, n = ed.pick ? ed.pick.n : t.selectionEnd - s;
    t.setRangeText(text, s, s + n, 'end');
    ed.pick = { s, n: text.length, a };
    onText();
  }
  /** F4: A1 → $A$1 → A$1 → $A1 */
  function anchor() {
    const t = field(), at = t.selectionStart, tok = F.lex(t.value).find(x => x.t === 'ref' && x.s <= at && at <= x.e);
    if (t.value[0] !== '=' || !tok) return;
    const [, c, col, r, row] = tok.m, next = c && r ? ['', '$'] : r ? ['$', ''] : c ? ['', ''] : ['$', '$'], text = next[0] + col + next[1] + row;
    t.setRangeText(text, tok.s, tok.e, 'end');
    ed.pick = null;
    onText();
  }

  // ----- Подсказки функций -----
  let offers = [], offer = 0;
  function suggest() {
    offers = [];
    const t = field(), at = t.selectionStart, text = t.value, before = text.slice(0, at);
    if (!ed || text[0] !== '=' || at !== t.selectionEnd || quoted(before)) { tips.hidden = true; return; }
    const word = /(?:^|[^\wА-Яа-яЁё$"])([A-Za-zА-Яа-яЁё][\w.А-Яа-яЁё]*)$/.exec(before);
    if (word && !/^[\wА-Яа-яЁё(]/.test(text.slice(at))) {
      const w = word[1].toUpperCase().replace(/Ё/g, 'Е'), starts = n => n.replace(/Ё/g, 'Е').startsWith(w);
      offers = F.FUNCTIONS.filter(f => starts(f.ru) || starts(f.en)).sort((a, b) => starts(b.ru) - starts(a.ru)).slice(0, 7);
    }
    if (offers.length) {
      offer = Math.min(offer, offers.length - 1);
      tips.innerHTML = offers.map((f, n) => `<button type="button" tabindex="-1" class="${n === offer ? 'on' : ''}" data-fn="${n}"><b>${f.ru}</b><span>${esc(f.about)}</span></button>`).join('');
      tips.hidden = false;
      placeTips();
      return;
    }
    offer = 0;
    // Внутри скобок — что писать дальше.
    const stack = [];
    let last = null;
    for (const tok of F.lex(before)) {
      if (tok.t === 'space') continue;
      if (tok.t === 'open') stack.push({ def: last && last.t === 'name' ? F.lookup(last.m[0]) : null, n: 0 });
      else if (tok.t === 'close') stack.pop();
      else if (tok.t === 'sep' && stack.length) stack[stack.length - 1].n++;
      last = tok;
    }
    const inside = stack.pop();
    if (!inside || !inside.def) { tips.hidden = true; return; }
    const args = inside.def.args ? inside.def.args.split(';') : [], now = Math.min(inside.n, args.length - 1);
    tips.innerHTML = `<p><b>${inside.def.ru}</b>(${args.map((a, n) => (n === now ? '<em>' + esc(a.trim()) + '</em>' : esc(a.trim()))).join('; ')})<small>${esc(inside.def.about)}</small></p>`;
    tips.hidden = false;
    placeTips();
  }
  function placeTips() {
    if (tips.hidden) return;
    const w = tips.offsetWidth, h = tips.offsetHeight, wide = $('view').clientWidth, high = $('view').clientHeight;
    const b = bar.getBoundingClientRect(), r = $('view').getBoundingClientRect();
    const c = ed.from === 'bar' ? { x: b.left - r.left, y: Math.max(0, b.bottom - r.top) + 4, h: 0 } : { x: cellBox.offsetLeft, y: cellBox.offsetTop, h: cellBox.offsetHeight + 4 };
    tips.style.left = clamp(c.x, 4, Math.max(4, wide - w - 4)) + 'px';
    tips.style.top = (c.y + c.h + h > high && c.y - h - 4 > 0 ? c.y - h - 4 : c.y + c.h) + 'px';
  }
  function accept(f) {
    const t = field(), at = t.selectionStart, from = at - /[\w.А-Яа-яЁё]*$/.exec(t.value.slice(0, at))[0].length;
    t.setRangeText(f.ru + (f.args ? '(' : '()'), from, at, 'end');
    ed.pick = null; offer = 0;
    t.focus({ preventScroll: true });
    onText();
  }
  tips.addEventListener('mousedown', e => e.preventDefault());
  tips.addEventListener('click', e => { const b = e.target.closest('[data-fn]'); if (b && ed) accept(offers[+b.dataset.fn]); });

  // ---------- Клавиши ----------
  const ARROWS = { ArrowUp: [-1, 0], ArrowDown: [1, 0], ArrowLeft: [0, -1], ArrowRight: [0, 1] };
  function editKey(e) {
    if (e.isComposing) return;
    const k = e.key, open = !tips.hidden && offers.length;
    const stop = () => { e.preventDefault(); e.stopPropagation(); };
    if (k === 'Escape') { stop(); if (open) { offers = []; tips.hidden = true; } else cancel(); return; }
    if (open && (k === 'ArrowDown' || k === 'ArrowUp')) { stop(); offer = (offer + (k === 'ArrowDown' ? 1 : offers.length - 1)) % offers.length; suggest(); return; }
    if (open && (k === 'Tab' || k === 'Enter') && !e.shiftKey && !e.altKey) { stop(); accept(offers[offer]); return; }
    if (k === 'Enter') {
      stop();
      if (e.altKey || e.ctrlKey || e.metaKey) { field().setRangeText('\n', field().selectionStart, field().selectionEnd, 'end'); ed.pick = null; onText(); return; }
      const column = tabFrom;
      commit(e.shiftKey ? -1 : 1, 0, touch);
      if (column >= 0 && one(area())) select(sel.i, column);
      if (touch) edit({ from: 'bar' }); // ввод столбиком: клавиатура остаётся
      return;
    }
    if (k === 'Tab') { stop(); const column = tabFrom < 0 ? sel.j : tabFrom; commit(0, e.shiftKey ? -1 : 1); tabFrom = column; return; }
    if (k === 'F4') { stop(); anchor(); return; }
    if (k === 'F2') { stop(); ed.arrows = !ed.arrows; return; }
    const d = ARROWS[k];
    if (!d || !ed.arrows || e.ctrlKey || e.metaKey || e.altKey) return;
    if (canPick()) { // стрелками выбираем ячейку для формулы
      stop();
      const p = ed.pick && ed.pick.a, from = p ? ed.pick.to : [sel.i, sel.j], to = [clamp(from[0] + d[0], 0, lastRow()), clamp(from[1] + d[1], 0, lastCol())], a = e.shiftKey && p ? ed.pick.from : to;
      pick({ r1: Math.min(a[0], to[0]), r2: Math.max(a[0], to[0]), c1: Math.min(a[1], to[1]), c2: Math.max(a[1], to[1]) });
      Object.assign(ed.pick, { from: a, to });
      view.reveal(...to);
    } else if (!e.shiftKey) { stop(); commit(...d); }
  }
  function idleKey(e) {
    if (e.isComposing) return;
    const k = e.key, ctrl = e.ctrlKey || e.metaKey, shift = e.shiftKey, d = ARROWS[k], from = shift ? sel.b : [sel.i, sel.j];
    const go = (i, j) => { e.preventDefault(); select(i, j, { extend: shift }); };
    if (e.altKey) { if (!ctrl && (e.code === 'Equal' || k === '=')) { e.preventDefault(); total('СУММ'); } return; }
    if (d) { go(...(ctrl ? jump(from[0], from[1], ...d) : [from[0] + d[0], from[1] + d[1]])); return; }
    if (k === 'Home') { box.scrollLeft = 0; if (ctrl) box.scrollTop = 0; return go(ctrl ? 0 : from[0], 0); }
    if (k === 'End') { const used = g.extent(); return go(ctrl ? Math.max(0, used.r) : from[0], Math.max(0, used.c)); }
    if (k === 'PageDown' || k === 'PageUp') return go(from[0] + (k === 'PageDown' ? view.page : -view.page), from[1]);
    if (k === 'Tab') { e.preventDefault(); const column = tabFrom < 0 ? sel.j : tabFrom; step(0, shift ? -1 : 1); tabFrom = column; return; }
    if (k === 'Enter' && !ctrl) { e.preventDefault(); const column = tabFrom; step(shift ? -1 : 1, 0); if (column >= 0 && one(area())) select(sel.i, column); return; }
    if (k === 'F2') { e.preventDefault(); edit(); return; }
    if (k === 'Escape') { if (clip && clip.at) { clip.at = null; draw(1); } return; }
    if (k === 'Delete' || k === 'Backspace') { e.preventDefault(); run(m.clear(area())); return; }
    if (k === ' ' && (ctrl || shift)) { e.preventDefault(); if (ctrl) select(sel.i, sel.j, { whole: shift ? 'all' : 'col', reveal: false }); else select(sel.i, sel.j, { whole: 'row', reveal: false }); return; }
    if (k === ' ' && isCheck(sel.i, sel.j)) { e.preventDefault(); toggle(); return; }
    if (!ctrl) return;
    const act = { KeyZ: () => (shift ? history(redone, undone) : history(undone, redone)), KeyY: () => history(redone, undone), KeyB: () => mark('b'), KeyI: () => mark('i'), Digit5: () => mark('s'),
      KeyA: () => select(sel.i, sel.j, { whole: 'all', reveal: false }), KeyF: openFind, KeyD: fillDown, KeyP: print, KeyS: () => { sync.flush(); say('Таблица сохраняется сама', 'ok'); },
      Semicolon: () => put(F.dateText(F.serial(new Date().getFullYear(), new Date().getMonth() + 1, new Date().getDate()))) }[e.code];
    if (act) { e.preventDefault(); act(); }
  }
  /** Фокус нигде — печатать всё равно можно сразу в таблицу. */
  const atGrid = () => { const a = document.activeElement; return !ed && (!a || a === document.body || a === cellBox || box.contains(a)) && !document.querySelector('.modal-ov.open,.cp-ov.open,dialog[open]'); };
  document.addEventListener('keydown', e => { if (e.target === document.body && atGrid()) { cellBox.focus({ preventScroll: true }); idleKey(e); } });
  function put(text) { run({ ops: [], cells: [[g.rows[sel.i], m.colId(sel.j), ...m.typed(text, m.style(sel.i, sel.j))]] }); }

  // ---------- Действия ----------
  function restyle(patch) { return run(m.restyle(area(), patch)); }
  function mark(key) { const on = !F.parseStyle(m.style(sel.i, sel.j))[key]; restyle(s => { s[key] = on; }); }
  const isCheck = (i, j) => { const x = m.raw(i, j), v = x ? g.value(x.r, x.c) : null; return !!x && F.parseStyle(x.s).f === 'x' && (v === null || typeof v === 'boolean') && x.lit !== undefined; };
  function toggle() {
    const on = g.at(sel.i, sel.j) !== true, cells = [];
    m.each(filled(), (x, i, j) => { if (isCheck(i, j)) cells.push([x.r, x.c, on ? 'TRUE' : 'FALSE', x.s]); });
    run({ ops: [], cells });
  }
  const digitsOf = v => (typeof v === 'number' ? Math.min(6, (/\.(\d+)$/.exec(String(F.clean(v))) || ['', ''])[1].length) : 0);
  function setFormat(kind) {
    const now = F.parseStyle(m.style(sel.i, sel.j)).f, v = g.at(sel.i, sel.j);
    const digits = /^[npm]\d/.test(now) ? now[1] : kind === 'p' ? Math.min(2, digitsOf(typeof v === 'number' ? v * 100 : v)) : digitsOf(v) ? 2 : 0;
    const change = m.restyle(area(), (s, x) => { s.f = /^[npm]/.test(kind) ? kind[0] + digits + kind.slice(1) : kind; });
    for (const cell of change.cells) {
      const was = F.literal(cell[2]);
      if (cell[2][0] === '=') continue;
      if (kind === 't') { if (typeof was === 'number') cell[2] = F.asText(F.editText(cell[2], F.parseStyle((g.cell(cell[0], cell[1]) || { s: '' }).s).f)); }
      else if (kind !== 'x' && typeof was === 'string') { const p = F.parseInput(was); if (!p.formula && typeof F.literal(p.v) === 'number') cell[2] = p.v; } // число, записанное текстом
    }
    run(change);
  }
  function decimals(d) {
    restyle((s, x) => {
      const v = x ? g.value(x.r, x.c) : null;
      if (/^[npm]\d/.test(s.f)) s.f = s.f[0] + clamp(+s.f[1] + d, 0, 6) + s.f.slice(2);
      else if (!s.f && typeof v === 'number') s.f = 'n' + clamp(digitsOf(v) + d, 0, 6);
    });
  }
  function insert(axis, at, n) {
    if (!run(axis === 'r' ? m.insertRows(at, n) : m.insertCols(at, n))) return;
    if (axis === 'r') { select(at, sel.j, { whole: 'row' }); sel.b = [at + n - 1, sel.j]; } else { select(sel.i, at, { whole: 'col' }); sel.b = [sel.i, at + n - 1]; }
    draw(1);
  }
  function remove(axis) {
    const a = area();
    if (!run(axis === 'r' ? m.deleteRows(a.r1, a.r2) : m.deleteCols(a.c1, a.c2))) return;
    select(axis === 'r' ? a.r1 : sel.i, axis === 'r' ? sel.j : a.c1, { reveal: false });
  }
  function fillDown() {
    const a = area(), r2 = a.r2;
    if (a.r1 === r2) { if (a.r1 > 0) run(m.fill({ ...a, r1: a.r1 - 1, r2: a.r1 - 1 }, { ...a, r1: a.r1 - 1 })); }
    else run(m.fill({ ...a, r2: a.r1 }, a));
  }
  /** Двойной щелчок по маркеру: протянуть вниз до конца соседнего списка. */
  function fillToEnd() {
    const a = area(), side = [a.c1 - 1, a.c2 + 1].filter(j => j >= 0 && j <= lastCol()), full = (i, j) => { const v = g.at(i, j); return v !== null && v !== ''; };
    const j = side.find(c => full(a.r2 + 1, c));
    if (j === undefined) return;
    let end = a.r2 + 1;
    while (end < lastRow() && full(end + 1, j)) end++;
    const to = { ...a, r2: end };
    if (run(m.fill(a, to))) { sel.b = [to.r2, to.c2]; sel.a = [a.r1, a.c1]; draw(1); }
  }
  const TOTALS = [['СУММ', 'Сумма'], ['СРЗНАЧ', 'Среднее'], ['СЧЁТ', 'Количество чисел'], ['МИН', 'Наименьшее'], ['МАКС', 'Наибольшее']];
  /** Сумма: для одной ячейки — чисел над ней или слева, для выделенного — под каждым столбцом. */
  function total(fn) {
    if (!writable()) return;
    const a = filled(), number = (i, j) => typeof g.at(i, j) === 'number';
    if (one(a)) {
      const { i, j } = sel;
      let r = i, c = j;
      while (r > 0 && number(r - 1, j)) r--;
      while (r === i && c > 0 && number(i, c - 1)) c--;
      const text = r < i ? areaName({ r1: r, r2: i - 1, c1: j, c2: j }) : c < j ? areaName({ r1: i, r2: i, c1: c, c2: j - 1 }) : '';
      edit({ text: `=${fn}(${text}`, arrows: true });
      return;
    }
    const down = a.r2 > a.r1, cells = [], ops = [], blank = (i, j) => { const v = g.at(i, j); return v === null || v === ''; };
    let at = down ? a.r2 : a.c2, free = true;
    for (let k = down ? a.c1 : a.r1; k <= (down ? a.c2 : a.r2); k++) free = free && (down ? blank(at, k) : blank(k, at));
    if (!free) at++; else if (down) a.r2--; else a.c2--;
    if (at > (down ? lastRow() : lastCol())) ops.push(...(down ? m.addRows(1) : m.insertCols(at, 1)).ops);
    const wide = ops.length ? m.after(ops) : g;
    for (let k = down ? a.c1 : a.r1; k <= (down ? a.c2 : a.r2); k++) {
      const part = down ? { r1: a.r1, r2: a.r2, c1: k, c2: k } : { r1: k, r2: k, c1: a.c1, c2: a.c2 }, i = down ? at : k, j = down ? k : at;
      let any = false;
      for (let r = part.r1; r <= part.r2; r++) for (let c = part.c1; c <= part.c2; c++) any = any || number(r, c);
      if (!any) continue;
      if (!blank(i, j)) { say('Под выделенным уже что-то есть. Выделите и пустую строку под числами', 'err'); return; }
      cells.push([wide.rows[i], wide.cols[j][0], ...m.typed(`=${fn}(${areaName(part)})`, m.style(Math.min(i, lastRow()), Math.min(j, lastCol())), wide)]);
    }
    if (!cells.length) { say('В выделенном нет чисел', 'err'); return; }
    if (run({ ops, cells })) draw(1);
  }
  function sortBy(desc) {
    let a = area(), { i, j } = sel;
    if (one(a) || a.c1 === a.c2 || sel.whole) {
      if (sel.whole === 'col') while (i < lastRow() && (g.at(i, j) === null || g.at(i, j) === '')) i++;
      a = m.list(i, j);
    }
    if (a.r2 <= a.r1) { say('Поставьте курсор в список, который нужно отсортировать', 'err'); return; }
    const change = m.sort(a, j, desc), head = a.r1 > 0 ? g.at(a.r1 - 1, j) : null;
    if (!change) { say('Уже отсортировано'); return; }
    if (run(change)) say(`Строки ${a.r1 + 1}–${a.r2 + 1} отсортированы по столбцу «${typeof head === 'string' && head ? head : F.colName(j)}»`, 'ok');
  }
  function freeze(rows, cols) {
    if (rows > L.frozenRows || cols > L.frozenCols) { say(`Закрепить можно не больше ${L.frozenRows} строк и ${L.frozenCols} столбцов`, 'err'); return; }
    if (rows !== g.fr || cols !== g.fc) run({ ops: [['fz', rows, cols]], cells: [] });
  }
  function resize(j, width) {
    const a = area(), many = (sel.whole === 'col' || sel.whole === 'all') && j >= a.c1 && j <= a.c2, ops = [];
    for (let k = many ? a.c1 : j; k <= (many ? a.c2 : j); k++) { const w = clamp(Math.round(width === undefined ? view.best(k) : width), L.minWidth, L.maxWidth); if (w !== g.cols[k][1]) ops.push(['w', m.colId(k), w]); }
    run({ ops, cells: [] });
  }

  // ---------- Буфер обмена ----------
  const TYPE = 'application/x-ciphertrack';
  let clip = null; // {text, block, cut, at: рамка вокруг скопированного}
  function take(cut) {
    const a = filled(), block = m.copy(a);
    clip = { text: io.toText(m, a, '\t'), block: { ...block, tab: sync.tab, cut }, cut, at: pin(a) };
    draw(1);
    return clip;
  }
  function insertClip(block, text) {
    const to = area();
    if (block && block.cut && clip && clip.cut && block.tab === sync.tab) {
      const from = clip.at && unpin(clip.at);
      clip = null;
      if (!from) { say('Вырезанные ячейки изменились — вырежьте их ещё раз', 'err'); draw(1); return; }
      paste(m.move(from, to.r1, to.c1));
    } else if (block) paste(m.paste(block, sel.whole ? { ...to, r2: to.r1 + block.h - 1, c2: to.c1 + block.w - 1 } : to));
    else if (text) {
      const rows = io.parseText(text, '\t');
      // Одно значение на выделенный прямоугольник — во все ячейки.
      if (rows.length === 1 && rows[0].length === 1 && !one(to) && !sel.whole) paste(m.pasteText(Array.from({ length: to.r2 - to.r1 + 1 }, () => Array(to.c2 - to.c1 + 1).fill(rows[0][0])), to.r1, to.c1));
      else paste(m.pasteText(rows, to.r1, to.c1));
    }
  }
  function paste(change) { if (run(change)) { selectArea(change.area); if (clip) clip.at = null; } }
  const ours = () => atGrid() && !String(getSelection());
  for (const type of ['beforecopy', 'beforecut', 'beforepaste']) document.addEventListener(type, e => { if (ours()) e.preventDefault(); }); // без этого Safari не пришлёт copy: выделенного текста нет
  document.addEventListener('copy', e => { if (ours()) onCopy(e, false); });
  document.addEventListener('cut', e => { if (ours()) onCopy(e, writable()); });
  function onCopy(e, cut) {
    const c = take(cut);
    e.clipboardData.setData('text/plain', c.text);
    e.clipboardData.setData(TYPE, JSON.stringify(c.block));
    e.preventDefault();
  }
  document.addEventListener('paste', e => {
    if (!atGrid() || !writable()) return;
    e.preventDefault();
    const text = e.clipboardData.getData('text/plain').replace(/\r\n?/g, '\n');
    let block = null;
    try { block = JSON.parse(e.clipboardData.getData(TYPE) || 'null'); } catch { /* чужие данные */ }
    if (!block && clip && clip.text === text) block = clip.block;
    if (!block && !text && e.clipboardData.files.length) { say('Картинки и файлы в ячейки не вставляются', 'err'); return; }
    insertClip(block, text);
  });
  /** Пункты меню «Копировать» и «Вырезать»: события буфера там нет. */
  function copyMenu(cut) {
    const c = take(cut);
    if (navigator.clipboard) navigator.clipboard.writeText(c.text).catch(() => {});
    if (touch) say(cut ? 'Вырезано. Выберите ячейку и нажмите «Вставить»' : 'Скопировано', 'ok');
  }
  async function pasteMenu() {
    let text = null;
    try { text = (await navigator.clipboard.readText()).replace(/\r\n?/g, '\n'); } catch { /* браузер не дал прочитать буфер */ }
    if (clip && (text === null || text === '' || text === clip.text)) insertClip(clip.block, clip.text);
    else if (text) insertClip(null, text);
    else say(touch ? 'Браузер не дал прочитать буфер обмена' : 'Нажмите Ctrl+V', 'err');
  }

  // ---------- Мышь и касания ----------
  let drag = null, held = 0, longPress = false, lastTouch = false, pressed = {};
  box.addEventListener('mousedown', e => { if (!view.hit(e.clientX, e.clientY).bar) e.preventDefault(); }); // фокус остаётся в поле ввода
  box.addEventListener('pointerdown', grab);
  // Круглые ручки по углам выделенного рисует таблица, а палец ловят прозрачные зоны поверх: у края закреплённой части ручка видна наполовину.
  const knobs = !touch ? [] : ['a', 'b'].map(end => {
    const zone = document.createElement('div');
    zone.className = 'sh-knob'; zone.dataset.end = end;
    zone.addEventListener('pointerdown', grab);
    $('view').append(zone);
    return zone;
  });
  function placeKnobs() {
    const a = area();
    for (const zone of knobs) {
      const at = ed ? null : zone.dataset.end === 'a' ? view.corner(a.r1, a.c1) : view.corner(a.r2, a.c2, true);
      zone.hidden = !at;
      if (at) zone.style.cssText = `left:${at.x}px;top:${at.y}px`;
    }
  }
  function grab(e) {
    const h = view.hit(e.clientX, e.clientY), knob = e.currentTarget !== box, grip = e.target.closest('.rz');
    lastTouch = e.pointerType === 'touch';
    pressed = { grip: grip ? +grip.dataset.col : -1, knob, fill: !!e.target.closest('.fh') }; // захват указателя подменит цель щелчка
    if (h.bar && !lastTouch) return;
    clearTimeout(held);
    if (lastTouch && !grip) held = setTimeout(() => { longPress = true; drag = null; if (navigator.vibrate) navigator.vibrate(15); menuAt(h, e.clientX, e.clientY); }, 480);
    if (lastTouch && !knob && !grip) { drag = { kind: 'wait', x: e.clientX, y: e.clientY }; return; }
    if (e.button !== 0) return;
    if (ed && !canPick()) commit();
    closeMenu();
    if (!touch && !ed) cellBox.focus({ preventScroll: true });
    const whole = h.head, extend = e.shiftKey && !ed;
    if (grip) { const j = +grip.dataset.col; drag = { kind: 'width', j, x: e.clientX, width: g.cols[j][1] }; }
    else if (knob) drag = { kind: 'cells', end: e.currentTarget.dataset.end, x: e.clientX, y: e.clientY };
    else if (pressed.fill) drag = { kind: 'fill', src: area() };
    else if (ed) { if (whole === 'row' || whole === 'all' || h.outside) return; drag = { kind: 'pick', from: [h.i, h.j], whole }; pickTo(h); }
    else if (h.outside) return;
    else {
      const head = whole === 'row' || whole === 'col' || whole === 'all';
      select(h.i, h.j, { extend, whole: extend ? sel.whole : whole, reveal: !head });
      drag = { kind: 'cells', head: whole, check: !extend && !head && writable() && isCheck(h.i, h.j) && onCheck(h) ? [h.i, h.j] : null };
    }
    box.setPointerCapture(e.pointerId);
  }
  const onCheck = h => { const a = F.parseStyle(m.style(h.i, h.j)).a || 'c', w = g.cols[h.j][1], x = a === 'l' ? 14 : a === 'r' ? w - 14 : w / 2; return Math.abs(h.dx - x) < (touch ? 22 : 13); };
  function pickTo(h) { const [i, j] = drag.from; pick({ r1: drag.whole ? 0 : Math.min(i, h.i), r2: drag.whole ? lastRow() : Math.max(i, h.i), c1: Math.min(j, h.j), c2: Math.max(j, h.j) }, drag.whole); Object.assign(ed.pick, { from: [i, j], to: [h.i, h.j] }); }
  let pointer = null, gliding = 0;
  box.addEventListener('pointermove', e => {
    if (!drag) return;
    if (drag.kind === 'wait' || drag.end) {
      if (Math.hypot(e.clientX - drag.x, e.clientY - drag.y) <= 9) return;
      clearTimeout(held);
      if (drag.kind === 'wait') { drag = null; return; }
      // Тянут за угол: противоположный остаётся на месте.
      const a = area(), from = drag.end === 'a';
      sel.a = from ? [a.r2, a.c2] : [a.r1, a.c1]; sel.b = from ? [a.r1, a.c1] : [a.r2, a.c2];
      drag.end = '';
    }
    pointer = [e.clientX, e.clientY];
    follow();
    gliding = gliding || requestAnimationFrame(glide);
  });
  /** Тянут за край окна — таблица прокручивается сама. */
  function glide() {
    gliding = 0;
    if (!drag || !pointer || drag.kind === 'width' || drag.kind === 'wait') return;
    const r = box.getBoundingClientRect(), over = (p, lo, hi) => (p < lo ? p - lo : p > hi ? p - hi : 0);
    const dx = drag.head === 'row' ? 0 : over(pointer[0], r.left + view.side + view.fw + 4, r.right - 14), dy = drag.head === 'col' ? 0 : over(pointer[1], r.top + 30 + view.fh, r.bottom - 14);
    const left = sel.b[1] < view.fc && dx < 0 ? 0 : dx, up = sel.b[0] < view.fr && dy < 0 ? 0 : dy;
    if (!left && !up) return;
    box.scrollLeft += clamp(left / 3, -40, 40); box.scrollTop += clamp(up / 3, -40, 40);
    follow();
    gliding = requestAnimationFrame(glide);
  }
  function follow() {
    const r = box.getBoundingClientRect();
    const h = view.hit(clamp(pointer[0], r.left + 2, r.left + box.clientWidth - 2), clamp(pointer[1], r.top + 2, r.top + box.clientHeight - 2));
    if (drag.kind === 'width') {
      const line = $('guide') || Object.assign(document.createElement('div'), { id: 'sh-guide' });
      drag.to = null; drag.next = clamp(drag.width + pointer[0] - drag.x, L.minWidth, L.maxWidth);
      line.style.left = view.cell(0, drag.j).x + drag.next - 1 + 'px';
      if (!line.parentNode) $('view').append(line);
    } else if (drag.kind === 'pick') pickTo(h);
    else if (drag.kind === 'fill') {
      const s = drag.src, down = h.i > s.r2 ? h.i - s.r2 : h.i < s.r1 ? h.i - s.r1 : 0, side = h.j > s.c2 ? h.j - s.c2 : h.j < s.c1 ? h.j - s.c1 : 0;
      drag.to = !down && !side ? null : Math.abs(down) >= Math.abs(side) ? { ...s, r1: Math.min(s.r1, h.i), r2: Math.max(s.r2, h.i) } : { ...s, c1: Math.min(s.c1, h.j), c2: Math.max(s.c2, h.j) };
      view.frames(frames());
    } else if (sel.b[0] !== h.i || sel.b[1] !== h.j) { drag.check = null; sel.b = [h.i, h.j]; draw(1); }
  }
  function drop(e) {
    clearTimeout(held);
    const d = drag;
    drag = null; pointer = null;
    if (!d || d.kind === 'wait') return;
    if (d.end) { if (e.type === 'pointerup') tap(e.clientX, e.clientY); return; } // ручку не потянули, а коснулись
    if (d.kind === 'width') { if ($('guide')) $('guide').remove(); if (e.type === 'pointerup' && d.next) resize(d.j, d.next); }
    if (d.kind === 'fill') { if (e.type === 'pointerup' && d.to && run(m.fill(d.src, d.to))) { sel.a = [d.to.r1, d.to.c1]; sel.b = [d.to.r2, d.to.c2]; } draw(1); }
    if (d.check && e.type === 'pointerup') toggle();
    if (d.kind === 'cells') tellCursor();
  }
  box.addEventListener('pointerup', drop);
  box.addEventListener('pointercancel', drop);
  box.addEventListener('dblclick', e => {
    if (lastTouch) return;
    const h = view.hit(e.clientX, e.clientY);
    if (pressed.grip >= 0) resize(pressed.grip);
    else if (pressed.fill) fillToEnd();
    else if (!h.head && !h.outside && !h.bar && !ed && !(isCheck(h.i, h.j) && onCheck(h))) edit();
  });
  // Касание: первое выделяет ячейку, второе открывает ввод, долгое — меню.
  box.addEventListener('click', e => { if (lastTouch && !longPress && !pressed.knob && pressed.grip < 0) tap(e.clientX, e.clientY); });
  function tap(x, y) {
    const h = view.hit(x, y);
    closeMenu();
    if (ed && canPick() && !h.outside && h.head !== 'row' && h.head !== 'all') { drag = { from: [h.i, h.j], whole: h.head }; pickTo(h); drag = null; return; }
    if (ed) commit(0, 0, true);
    if (h.outside) return;
    const again = !h.head && sel.i === h.i && sel.j === h.j && one(area());
    if (!again) select(h.i, h.j, { whole: h.head });
    if (!h.head && writable() && isCheck(h.i, h.j) && onCheck(h)) toggle();
    else if (again) edit({ from: 'bar' });
    else focusGrid();
  }

  // ---------- Меню ----------
  let pop = null, popFrom = null;
  function closeMenu() { if (!pop) return; pop.remove(); pop = null; if (popFrom) popFrom.setAttribute('aria-expanded', 'false'); popFrom = null; }
  /** items: {text, hint, on, danger, off, run} или null — черта. at — кнопка либо точка [x, y]. */
  function menu(items, at) {
    const same = popFrom && popFrom === at;
    closeMenu();
    if (same) return;
    pop = document.createElement('div');
    pop.className = 'sh-menu';
    if (Array.isArray(items)) {
      pop.setAttribute('role', 'menu');
      items = items.filter((it, n) => it !== false && it !== undefined);
      items.forEach((it, n) => {
        if (!it) { if (n && n < items.length - 1 && items[n - 1]) pop.append(document.createElement('hr')); return; }
        const b = document.createElement('button');
        b.type = 'button'; b.setAttribute('role', 'menuitem'); b.className = it.danger ? 'danger' : ''; b.disabled = !!it.off;
        b.innerHTML = `<span>${esc(it.text)}</span>${it.on ? '<i>✓</i>' : it.hint && !touch ? `<kbd>${esc(it.hint)}</kbd>` : ''}`;
        b.addEventListener('click', () => { closeMenu(); focusGrid(); it.run(); });
        pop.append(b);
      });
    } else pop.append(items);
    pop.addEventListener('mousedown', e => e.preventDefault());
    pop.addEventListener('click', e => { if (longPress) e.stopPropagation(); }, true); // палец отпустили после долгого нажатия — это ещё не выбор пункта
    document.body.append(pop);
    const r = Array.isArray(at) ? { left: at[0], bottom: at[1], top: at[1] } : at.getBoundingClientRect(), w = pop.offsetWidth, h = pop.offsetHeight;
    pop.style.left = clamp(r.left, 8, Math.max(8, innerWidth - w - 8)) + 'px';
    pop.style.top = (r.bottom + 4 + h > innerHeight - 8 ? Math.max(8, r.top - h - 4) : r.bottom + 4) + 'px';
    if (!Array.isArray(at)) { popFrom = at; at.setAttribute('aria-expanded', 'true'); }
    const buttons = [...pop.querySelectorAll('button:not(:disabled)')];
    if (!touch && buttons.length) buttons[0].focus({ preventScroll: true });
    pop.addEventListener('keydown', e => {
      const n = buttons.indexOf(document.activeElement), d = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[e.key];
      if (d) { e.preventDefault(); buttons[(n + d + buttons.length) % buttons.length].focus(); }
      if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); e.stopPropagation(); closeMenu(); focusGrid(); }
    });
  }
  document.addEventListener('pointerdown', e => { longPress = false; if (pop && !pop.contains(e.target) && !(popFrom && popFrom.contains(e.target))) closeMenu(); }, true);
  window.addEventListener('blur', closeMenu);

  const rowsText = a => (a.r1 === a.r2 ? 'строку ' + (a.r1 + 1) : `строки ${a.r1 + 1}–${a.r2 + 1}`);
  const colsText = a => (a.c1 === a.c2 ? 'столбец ' + F.colName(a.c1) : `столбцы ${F.colName(a.c1)}–${F.colName(a.c2)}`);
  function lineItems() {
    const a = area(), rows = Math.min(a.r2 - a.r1 + 1, 500), cols = a.c2 - a.c1 + 1, r = sel.whole !== 'col' && sel.whole !== 'all', c = sel.whole !== 'row' && sel.whole !== 'all';
    const nr = rows > 1 ? `${rows} ${plural(rows, 'строку', 'строки', 'строк')}` : 'строку', nc = cols > 1 ? `${cols} ${plural(cols, 'столбец', 'столбца', 'столбцов')}` : 'столбец';
    return [
      r && { text: `Вставить ${nr} выше`, run: () => insert('r', a.r1, rows) }, r && { text: `Вставить ${nr} ниже`, run: () => insert('r', a.r2 + 1, rows) },
      c && { text: `Вставить ${nc} слева`, run: () => insert('c', a.c1, cols) }, c && { text: `Вставить ${nc} справа`, run: () => insert('c', a.c2 + 1, cols) }, null,
      c && { text: cols > 1 ? 'Подобрать ширину столбцов' : 'Подобрать ширину столбца', run: () => { const ops = []; for (let k = a.c1; k <= a.c2; k++) { const w = view.best(k); if (w !== g.cols[k][1]) ops.push(['w', m.colId(k), w]); } run({ ops, cells: [] }); } }, null,
      r && { text: 'Удалить ' + rowsText(a), danger: true, run: () => remove('r') }, c && { text: 'Удалить ' + colsText(a), danger: true, run: () => remove('c') }
    ];
  }
  function freezeItems() {
    const a = area();
    return [
      { text: a.r2 ? `Закрепить строки 1–${a.r2 + 1}` : 'Закрепить верхнюю строку', on: g.fr === a.r2 + 1, off: sel.whole === 'col' || a.r2 >= L.frozenRows, run: () => freeze(a.r2 + 1, g.fc) },
      { text: a.c2 ? `Закрепить столбцы A–${F.colName(a.c2)}` : 'Закрепить первый столбец', on: g.fc === a.c2 + 1, off: sel.whole === 'row' || a.c2 >= L.frozenCols, run: () => freeze(g.fr, a.c2 + 1) }, null,
      { text: 'Снять закрепление', off: !g.fr && !g.fc, run: () => freeze(0, 0) }
    ];
  }
  const sortItems = () => [{ text: 'По возрастанию: А → Я, 0 → 9', run: () => sortBy(false) }, { text: 'По убыванию: Я → А, 9 → 0', run: () => sortBy(true) }];
  function menuAt(h, x, y) {
    if (ed) commit();
    const a = area();
    if (!(h.i >= a.r1 && h.i <= a.r2 && h.j >= a.c1 && h.j <= a.c2 && (!h.head || h.head === sel.whole))) select(h.i, h.j, { whole: h.head, reveal: false });
    render();
    const w = writable();
    menu([
      w && { text: 'Вырезать', hint: 'Ctrl+X', run: () => copyMenu(true) }, { text: 'Копировать', hint: 'Ctrl+C', run: () => copyMenu(false) }, w && { text: 'Вставить', hint: 'Ctrl+V', run: pasteMenu }, null,
      ...(w ? [...lineItems(), null, { text: 'Очистить содержимое', hint: 'Delete', run: () => run(m.clear(area())) }, { text: 'Сбросить оформление', run: () => restyle(s => Object.assign(s, F.parseStyle(''))) }] : [])
    ], [x, y]);
  }
  root.addEventListener('contextmenu', e => {
    if (!e.target.closest('.sh-view') || (ed && e.target === cellBox) || e.target.closest('.sh-find,.sh-gone')) return;
    e.preventDefault();
    if (lastTouch && longPress) return;
    if (e.target === cellBox) { const c = view.cell(sel.i, sel.j), r = box.getBoundingClientRect(); menuAt({ i: sel.i, j: sel.j, head: sel.whole }, r.left + c.x + 20, r.top + c.y + c.h); return; } // клавиша меню
    const h = view.hit(e.clientX, e.clientY);
    if (!h.outside && !h.bar) { clearTimeout(held); longPress = lastTouch; menuAt(h, e.clientX, e.clientY); }
  });
  function colours(key, at) {
    const now = F.parseStyle(m.style(sel.i, sel.j))[key], panel = document.createElement('div');
    panel.className = 'sh-colours';
    const NAMES = { '': key === 'c' ? 'Обычный цвет' : 'Без заливки', red: 'Красный', orange: 'Оранжевый', yellow: 'Жёлтый', green: 'Зелёный', blue: 'Синий', violet: 'Фиолетовый', gray: 'Серый' };
    for (const c of ['', ...F.COLORS]) {
      const b = document.createElement('button');
      b.type = 'button'; b.title = NAMES[c]; b.setAttribute('aria-label', NAMES[c]); b.className = (c ? '' : 'none') + (c === now ? ' on' : '');
      if (c) b.style.setProperty('--k', `var(--k-${c})`);
      b.addEventListener('click', () => { closeMenu(); focusGrid(); restyle(s => { s[key] = c; }); });
      panel.append(b);
    }
    menu(panel, at);
  }

  // ---------- Кнопки ----------
  const DO = {
    undo: () => history(undone, redone), redo: () => history(redone, undone), less: () => decimals(-1), extra: () => decimals(1),
    b: () => mark('b'), i: () => mark('i'), s: () => mark('s'), w: () => mark('w'), ink: b => colours('c', b), paint: b => colours('g', b),
    al: () => side('l'), ac: () => side('c'), ar: () => side('r'),
    sum: b => menu(TOTALS.map(([fn, text]) => ({ text, hint: fn, run: () => total(fn) })), b), sort: b => menu(sortItems(), b), lines: b => menu(lineItems(), b), freeze: b => menu(freezeItems(), b),
    find: openFind, rows: () => { const n = Math.min(100, L.rows - g.rows.length); if (n <= 0) say(`В таблице может быть не больше ${L.rows} строк`, 'err'); else if (run(m.addRows(n), true)) { render(); box.scrollTop = box.scrollHeight; } }
  };
  const side = a => { const now = F.parseStyle(m.style(sel.i, sel.j)).a; restyle(s => { s.a = now === a ? '' : a; }); };
  root.addEventListener('mousedown', e => { if (e.target.closest('.sh-tools button,.sh-foot button,#sh-ok')) e.preventDefault(); });
  root.addEventListener('click', e => {
    const b = e.target.closest('[data-do]');
    if (!b || b.disabled) return;
    if (ed) commit();
    DO[b.dataset.do](b);
    if (!pop && b.dataset.do !== 'find') focusGrid();
  });
  $('format').addEventListener('change', e => { if (ed) commit(); setFormat(e.target.value); focusGrid(); });
  addr.addEventListener('focus', () => addr.select());
  addr.addEventListener('keydown', e => {
    if (e.key === 'Escape') { panel(); focusGrid(); addr.value = areaName(area(), sel.whole); }
    if (e.key !== 'Enter') return;
    e.preventDefault();
    const text = addr.value.trim().replace(/\$/g, ''), [r] = readRefs('=' + text), row = /^(\d+)(?::(\d+))?$/.exec(text);
    if (r) { focusGrid(); selectArea(r.a); if (/^\D+:\D+$/.test(text)) { sel.whole = 'col'; draw(1); } }
    else if (row && +row[1] >= 1 && +row[1] <= g.rows.length) { focusGrid(); select(row[1] - 1, 0, { whole: 'row' }); sel.b = [clamp((row[2] || row[1]) - 1, 0, lastRow()), 0]; draw(1); }
    else say('Такой ячейки нет. Пример: B25 или B2:D10', 'err');
  });

  // ----- Поиск -----
  let hits = [], hit = -1;
  function openFind() { finder.hidden = false; $('find-q').focus(); $('find-q').select(); search(0); }
  function closeFind() { finder.hidden = true; focusGrid(); }
  function search(d) {
    const q = $('find-q').value.trim().toLocaleLowerCase('ru');
    hits = [];
    if (q) for (let i = 0; i <= g.extent().r; i++) {
      const row = g.cells.get(g.rows[i]);
      if (!row) continue;
      const found = [];
      for (const x of row.values()) {
        if (x.v === '') continue;
        const shown = F.format(g.value(x.r, x.c), F.parseStyle(x.s).f).replace(/[\u00a0\u202f]/g, ' ').toLocaleLowerCase('ru');
        if (shown.includes(q) || (x.lit === undefined && g.toShown(x.v).toLocaleLowerCase('ru').includes(q)) || (typeof x.lit === 'number' && g.editText(x, '').includes(q))) found.push(g.colAt.get(x.c));
      }
      for (const j of found.sort((a, b) => a - b)) hits.push([i, j]);
    }
    const here = hits.findIndex(([i, j]) => i > sel.i || (i === sel.i && j >= sel.j)), exact = here >= 0 && hits[here][0] === sel.i && hits[here][1] === sel.j;
    hit = !hits.length ? -1 : here < 0 ? (d < 0 ? hits.length - 1 : 0) : d > 0 && exact ? (here + 1) % hits.length : d < 0 ? (here - 1 + hits.length) % hits.length : here;
    $('find-n').textContent = !q ? '' : hits.length ? `${hit + 1} из ${hits.length}` : 'Нет совпадений';
    if (hit >= 0) select(...hits[hit]);
  }
  $('find-q').addEventListener('input', () => search(0));
  finder.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); search(e.shiftKey ? -1 : 1); } if (e.key === 'Escape') { e.stopPropagation(); closeFind(); } });
  finder.addEventListener('click', e => { const b = e.target.closest('[data-find]'); if (b) { if (b.dataset.find === '0') closeFind(); else search(+b.dataset.find); } });

  // ---------- Название, доступ, файлы ----------
  const ACCESS = { edit: 'Меняет вся команда', view: 'Команда только смотрит', private: 'Только я и администраторы' };
  const reply = async r => {
    if (r.redirected || !(r.headers.get('content-type') || '').includes('json')) throw new Error('HTTP ' + r.status);
    const data = await r.json();
    if (!r.ok) throw Object.assign(new Error(data.error), { shown: true });
    return data;
  };
  async function update(values) {
    try { await reply(await fetch('/Tables/Update/' + id, { method: 'POST', headers: { Accept: 'application/json' }, body: new URLSearchParams(values) })); return true; }
    catch (e) { say(e.shown ? e.message : 'Не удалось сохранить. Проверьте связь и повторите', 'err'); return false; }
  }
  const title = $('name');
  title.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); title.blur(); focusGrid(); } if (e.key === 'Escape') { title.value = name; title.blur(); focusGrid(); } });
  title.addEventListener('change', async () => {
    const next = title.value.replace(/\s+/g, ' ').trim();
    if (next === name) return;
    if (!next || !await update({ name: next })) title.value = name; else { name = next; headline(); }
  });
  $('access').addEventListener('click', e => {
    if (!can.manage) return;
    menu(Object.entries(ACCESS).map(([key, text]) => ({ text, on: key === access, run: async () => { if (key !== access && await update({ access: key })) { access = key; headline(); say(text, 'ok'); } } })), e.currentTarget);
  });
  function headline() {
    document.title = name + ' - CipherTrack';
    title.value = name; title.readOnly = !can.manage;
    title.style.width = Math.ceil(view.width(name || ' ', true) * 1.24) + 26 + 'px';
    const b = $('access');
    b.lastElementChild.textContent = can.edit ? ACCESS[access] : 'Только просмотр';
    b.title = can.manage ? 'Кто видит и меняет таблицу' : ACCESS[access]; b.disabled = !can.manage;
    root.classList.toggle('ro', !writable());
    cellBox.readOnly = bar.readOnly = !writable();
  }
  const send = url => { const form = $('post'); form.action = url; form.submit(); };
  async function duplicate() {
    sync.flush();
    for (let n = 0; n < 40 && sync.dirty && !sync.fails; n++) await new Promise(done => setTimeout(done, 100)); // в копию должна попасть и последняя правка
    if (sync.dirty) say('Сначала нужно сохранить правки, а связи нет', 'err'); else send('/Tables/Copy');
  }
  const file = async (kind) => {
    const used = g.extent(), a = { r1: 0, c1: 0, r2: Math.max(0, used.r), c2: Math.max(0, used.c) };
    if (kind === 'csv') io.save(new Blob(['\ufeff' + io.toText(m, a, ';').replace(/\n/g, '\r\n')], { type: 'text/csv' }), name + '.csv');
    else try { io.save(await io.writeXlsx(m, name), name + '.xlsx'); } catch { say('Не удалось собрать файл Excel в этом браузере', 'err'); }
  };
  $('more').addEventListener('click', e => menu([
    { text: 'Скачать для Excel (.xlsx)', run: () => file('xlsx') }, { text: 'Скачать CSV', run: () => file('csv') }, { text: 'Печать или PDF', hint: 'Ctrl+P', run: print }, null,
    { text: 'Скопировать ссылку', run: () => CT.copy(location.origin + '/Tables/Open/' + id) }, { text: 'Создать копию', run: duplicate }, null,
    can.manage && { text: 'Удалить таблицу', danger: true, run: () => { if (confirm(`Удалить таблицу «${name}»? Вернуть её будет нельзя.`)) { leaving = true; send('/Tables/Delete'); } } }
  ], e.currentTarget));
  const print = () => window.print();
  let paper = null;
  window.addEventListener('afterprint', () => { if (paper) paper.remove(); paper = null; });
  window.addEventListener('beforeprint', () => {
    const used = g.extent();
    if (paper) paper.remove();
    let rows = '', width = 0;
    for (let j = 0; j <= used.c; j++) width += g.cols[j][1];
    for (let i = 0; i <= used.r; i++) {
      rows += '<tr>';
      for (let j = 0; j <= used.c; j++) {
        const x = m.raw(i, j), s = F.parseStyle(x ? x.s : ''), v = x ? g.value(x.r, x.c) : null;
        const text = s.f === 'x' && (v === null || typeof v === 'boolean') ? (v ? '☑' : '☐') : F.format(v, s.f), a = s.a || (typeof v === 'number' ? 'r' : typeof v === 'string' ? 'l' : 'c');
        rows += `<td class="a-${a}${s.b ? ' b' : ''}${s.i ? ' i' : ''}${s.s ? ' s' : ''}${s.w ? ' w' : ''}${s.c ? ' c-' + s.c : ''}${s.g ? ' k-' + s.g : ''}">${esc(text)}</td>`;
      }
      rows += '</tr>';
    }
    paper = document.createElement('div');
    paper.className = 'sh-print';
    paper.innerHTML = `<style>@page{size:${width > 760 ? 'landscape' : 'portrait'};margin:12mm}</style><h1>${esc(name)}</h1><table><colgroup>${g.cols.slice(0, used.c + 1).map(c => `<col style="width:${(c[1] / width * 100).toFixed(2)}%">`).join('')}</colgroup>${rows}</table>`;
    document.body.append(paper);
  });

  // ---------- Обмен с сервером ----------
  const STATUS = { saved: 'Сохранено', saving: 'Сохраняю…', offline: 'Нет связи. Правки сохранятся, когда она появится', out: 'Вы вышли из аккаунта. Войдите в соседней вкладке — правки сохранятся', stopped: '' };
  let leaving = false, signedOut = false;
  function status(kind) {
    const s = $('status');
    s.textContent = kind === 'saved' && !can.edit ? '' : STATUS[kind === 'offline' && signedOut ? 'out' : kind];
    s.className = 'sh-status ' + kind;
  }
  /** Ответ JSON — это решение сервера. Всё остальное (вход, перезапуск, обрыв) — повторим позже. */
  async function answer(r) {
    signedOut = r.redirected && /\/Auth\//i.test(r.url);
    if (signedOut) { if (sync.kind === 'offline') status('offline'); throw new Error('signed out'); }
    const json = (r.headers.get('content-type') || '').includes('json');
    if (r.status === 400 && !json) { gone('Сеанс изменился: вы вошли заново или под другим аккаунтом. Обновите страницу, чтобы продолжить', true); throw new Error('stale page'); }
    if (!json || r.status >= 500 || r.status === 429) throw new Error('HTTP ' + r.status);
    const data = await r.json();
    return r.ok ? data : { ok: false, status: r.status, error: data.error || 'Не удалось сохранить' };
  }
  const SMALL = 15000; // такие запросы браузер доведёт, даже если страницу закроют (предел — 64 КБ на все сразу)
  function post(body, last) {
    const text = JSON.stringify(body);
    return fetch('/Tables/Save/' + id, { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: text, keepalive: last || text.length < SMALL });
  }
  const sync = new F.SheetSync(m, first, {
    send: async body => answer(await post(body)),
    load: async () => {
      const data = await answer(await fetch('/Tables/Data/' + id, { headers: { Accept: 'application/json' }, cache: 'no-store' }));
      return data.ok ? data : { gone: data.error };
    },
    remote: change => steady(() => m.apply(change)),
    reset: (data, mine) => {
      steady(() => { load(data); if (mine) m.apply(mine); });
      if (can.edit !== data.can.edit || can.manage !== data.can.manage || name !== data.name || access !== data.access) meta(data);
    },
    status, refused: text => say(text, 'err'), gone: text => gone(text)
  });
  function meta(data) {
    if (can.edit && !data.can.edit && ed) cancel();
    can = data.can; access = data.access;
    if (document.activeElement !== title) name = data.name;
    headline(); status(sync.kind); draw(1);
  }
  function gone(text, reload) {
    if (leaving) return;
    if (ed) cancel();
    sync.stopped = true;
    closeMenu(); status('stopped'); headline(); draw(1);
    const panel = $('gone');
    panel.firstElementChild.textContent = text;
    if (reload) Object.assign(panel.lastElementChild, { href: location.href, textContent: 'Обновить страницу' });
    panel.hidden = false;
  }

  // ----- Коллеги в таблице -----
  const people = new Map();
  let hub = null, cursorTimer = 0, told = '';
  function tellCursor() {
    clearTimeout(cursorTimer);
    cursorTimer = setTimeout(() => {
      const at = g.rows[sel.i] + ':' + m.colId(sel.j);
      if (!hub || hub.state !== 'Connected' || at === told) return;
      told = at;
      hub.send('SheetCursor', g.rows[sel.i], m.colId(sel.j)).catch(() => {});
    }, 120);
  }
  function named(list) { for (const p of list) p.moved = Date.now(); draw(1); setTimeout(() => draw(1), 3100); }
  function faces() {
    const others = [...new Map([...people.values()].filter(p => p.userId !== me).map(p => [p.userId, p])).values()], host = $('people');
    host.textContent = '';
    for (const p of others.slice(0, 5)) {
      const b = document.createElement('button');
      b.type = 'button'; b.className = 'sh-face'; b.style.setProperty('--k', tint(p.userId)); b.title = p.name + ' сейчас в таблице';
      if (/^(\/|https:\/\/)/.test(p.avatar)) { const img = new Image(); img.src = p.avatar; img.alt = p.name; img.onerror = () => { img.remove(); b.textContent = p.name.trim()[0]; }; b.append(img); } else b.textContent = p.name.trim()[0] || '?';
      b.addEventListener('click', () => { const i = g.rowAt.get(p.row), j = g.colAt.get(p.col); if (i !== undefined && j !== undefined) view.reveal(i, j); });
      host.append(b);
    }
    if (others.length > 5) { const more = document.createElement('span'); more.className = 'sh-face'; more.textContent = '+' + (others.length - 5); host.append(more); }
  }
  // Калькулятор ставит результат в выбранную ячейку, а если её уже пишут — на место курсора.
  CT.calcTarget = () => !writable() ? null : {
    label: 'В ячейку ' + (ed ? cellName(g.rowAt.get(ed.r), g.colAt.get(ed.c)) : cellName(sel.i, sel.j)),
    put: text => {
      const t = field();
      if (!ed) { put(text); focusGrid(); return; }
      t.focus({ preventScroll: true });
      t.setRangeText(text, t.selectionStart, t.selectionEnd, 'end');
      ed.pick = null;
      onText();
    }
  };
  CT.standalone = true; // правки приходят сюда сами, и организация у таблицы своя
  CT.live(h => {
    hub = h;
    hub.on('sheet', e => { if (e.id === id) sync.receive(e); });
    hub.on('sheetPeople', e => {
      if (e.id !== id) return;
      people.clear();
      for (const p of e.people) if (p.conn !== hub.connectionId) people.set(p.conn, p);
      faces(); named([...people.values()]);
    });
    hub.on('sheetCursor', e => { const p = e.id === id && people.get(e.conn); if (p) { p.row = e.row; p.col = e.col; named([p]); } });
    hub.on('sheetMeta', e => { if (e.id === id) meta(e); });
    hub.on('sheetGone', e => { if (e.id === id) sync.stop(e.text); });
    hub.onclose(() => { people.clear(); faces(); draw(1); });
  }, h => h.invoke('SheetJoin', id).then(rev => {
    if (rev < 0) { sync.reload(); return; } // сервер объяснит: удалена или закрыт доступ
    told = '';
    tellCursor();
    sync.catchUp(rev);
  }).catch(() => {}));

  window.addEventListener('online', () => sync.wake());
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) { if (sync.pending) sync.flush(); return; }
    g.touch(); draw(2); // СЕГОДНЯ() могло смениться
    sync.wake();
  });
  // Уходят со страницы: недописанное в ячейке и неотправленное уходит вслед.
  window.addEventListener('pagehide', () => {
    if (ed) commit(0, 0, true);
    const body = sync.leave();
    if (body) post(body, true).catch(() => {});
  });
  window.addEventListener('pageshow', e => { if (e.persisted) sync.reload(); });
  window.addEventListener('beforeunload', e => {
    if (leaving || !sync.dirty) return;
    const size = job => (job && !job.done ? JSON.stringify([job.ops, ...job.cells.values()]).length : 0);
    if (sync.fails || size(sync.pending) > 25000 || size(sync.sent) >= SMALL - 200) { sync.flush(); e.preventDefault(); e.returnValue = ''; }
  });
  // iPhone не сжимает страницу под клавиатуру: сжимаем сами, чтобы ячейка осталась видна.
  const vv = window.visualViewport;
  if (touch && vv) vv.addEventListener('resize', () => {
    document.body.style.height = vv.height < innerHeight - 80 ? vv.height + 'px' : '';
    window.scrollTo(0, 0);
    if (ed) requestAnimationFrame(() => { render(); view.reveal(sel.i, sel.j); });
  });

  F.page = { model: m, view, sync, run }; // для проверок (tests/tables.cjs) и отладки
  headline(); status('saved'); draw(2);
  if (!touch) focusGrid();
})();
