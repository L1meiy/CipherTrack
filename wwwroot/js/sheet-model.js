// Действия с таблицей: что изменится при вставке, удалении, сортировке, протягивании и вставке из буфера.
// Без DOM — проверяется в Node вместе с formula.js. Действие — это {ops, cells}: перестановки строк и столбцов
// (их выполняет applyOp) и ячейки [строка, столбец, значение, оформление]. В таком виде оно уходит и на сервер.
(function (root) {
  'use strict';
  const node = typeof module !== 'undefined' && module.exports;
  const F = node ? require('./formula.js') : root.CTSheet;
  const LIMITS = { rows: 5000, cols: 100, cells: 40000, value: 4000, frozenRows: 20, frozenCols: 10, minWidth: 40, maxWidth: 600, width: 110 };

  const isFormula = v => v[0] === '=';
  /** Номера новых строк случайные: двое могут вставлять строки одновременно, и совпасть они не должны. */
  function freshIds(taken, n) {
    const out = new Set();
    while (out.size < n) {
      const id = 1e6 + Math.floor(Math.random() * 2.1e9);
      if (!taken.has(id)) out.add(id);
    }
    return [...out];
  }
  /** Подряд идущие удаляемые: [[номера], номер следующей оставшейся или 0]. */
  function blocks(ids, gone) {
    const out = [];
    for (let i = 0; i < ids.length; i++) {
      if (!gone.has(ids[i])) continue;
      const from = i;
      while (i < ids.length && gone.has(ids[i])) i++;
      out.push([ids.slice(from, i), ids[i] || 0]);
    }
    return out;
  }
  function inverse(g, op) {
    const [kind, a, b] = op;
    if (kind === 'ir') { const ids = b.filter(id => !g.rowAt.has(id)); return ids.length ? [['dr', ids]] : []; }
    if (kind === 'ic') { const ids = b.map(c => c[0]).filter(id => !g.colAt.has(id)); return ids.length ? [['dc', ids]] : []; }
    if (kind === 'dr') return blocks(g.rows, new Set(a)).map(([ids, next]) => ['ir', next, ids]);
    if (kind === 'dc') return blocks(g.cols.map(c => c[0]), new Set(a)).map(([ids, next]) => ['ic', next, ids.map(id => g.cols[g.colAt.get(id)].slice())]);
    if (kind === 'w') { const c = g.cols[g.colAt.get(a)]; return c ? [['w', a, c[1]]] : []; }
    if (kind === 'fz') return [['fz', g.fr, g.fc]];
    const ids = new Set(a);
    return [['or', g.rows.filter(id => ids.has(id))]];
  }

  const MONTHS = ['январь', 'февраль', 'март', 'апрель', 'май', 'июнь', 'июль', 'август', 'сентябрь', 'октябрь', 'ноябрь', 'декабрь'];
  const DAYS = ['понедельник', 'вторник', 'среда', 'четверг', 'пятница', 'суббота', 'воскресенье'];
  const NAMES = [MONTHS, DAYS, ['пн', 'вт', 'ср', 'чт', 'пт', 'сб', 'вс'], ['янв', 'фев', 'мар', 'апр', 'май', 'июн', 'июл', 'авг', 'сен', 'окт', 'ноя', 'дек']];
  /** Чем продолжить ряд: функция k → хранимое значение для k-й ячейки после ряда (отрицательные — перед ним) или null. */
  function series(list, style) {
    const values = list.map(v => (isFormula(v) ? undefined : F.literal(v))), n = values.length, last = values[n - 1];
    if (values.every(v => typeof v === 'number')) {
      const date = F.parseStyle(style).f[0] === 'd';
      if (n === 1 && !date) return null;
      const step = n === 1 ? 1 : values[1] - values[0];
      if (values.some((v, i) => i > 1 && Math.abs(v - values[i - 1] - step) > 1e-9 * Math.max(1, Math.abs(v)))) return null;
      return k => String(F.clean(k > 0 ? last + step * k : values[0] + step * k));
    }
    if (!values.every(v => typeof v === 'string' && v)) return null;
    const low = values.map(v => v.toLowerCase());
    const names = NAMES.find(set => low.every((v, i) => set.includes(v) && (!i || set.indexOf(v) === (set.indexOf(low[i - 1]) + 1) % set.length)));
    if (names) {
      const at = names.indexOf(low[0]), word = values[0];
      const as = word === word.toUpperCase() ? s => s.toUpperCase() : word[0] !== word[0].toLowerCase() ? s => s[0].toUpperCase() + s.slice(1) : s => s;
      return k => as(names[((at + (k > 0 ? n - 1 + k : k)) % names.length + names.length) % names.length]);
    }
    const parts = values.map(v => /^([\s\S]*?)(\d{1,9})$/.exec(v));
    if (parts.some(p => !p || p[1] !== parts[0][1])) return null;
    const nums = parts.map(p => +p[2]), step = n === 1 ? 1 : nums[1] - nums[0], width = parts[0][2][0] === '0' ? parts[0][2].length : 0;
    if (nums.some((v, i) => i > 1 && v - nums[i - 1] !== step)) return null;
    return k => { const v = k > 0 ? nums[n - 1] + step * k : nums[0] + step * k; return F.asText(v < 0 ? values[0] : parts[0][1] + String(v).padStart(width, '0')); };
  }

  class SheetModel {
    constructor(grid) { this.g = grid; }

    // ----- Применение -----
    /** Выполняет действие и возвращает обратное. */
    apply(change) {
      const g = this.g, back = [], before = new Map();
      const keep = (r, c) => {
        const k = r + ':' + c;
        if (before.has(k)) return;
        const x = g.cell(r, c);
        before.set(k, [r, c, x ? x.v : '', x ? x.s : '']);
      };
      for (const op of change.ops) {
        if (op[0] === 'dr') for (const id of op[1]) for (const c of (g.cells.get(id) || new Map()).keys()) keep(id, c);
        if (op[0] === 'dc') for (const [r, row] of g.cells) for (const c of op[1]) if (row.has(c)) keep(r, c);
        const undo = inverse(g, op), fr = g.fr, fc = g.fc;
        F.applyOp(g, op);
        if (op[0] !== 'fz' && (g.fr !== fr || g.fc !== fc)) undo.push(['fz', fr, fc]);
        back.unshift(...undo);
      }
      for (const [r, c, v, s] of change.cells) {
        if (!g.rowAt.has(r) || !g.colAt.has(c)) continue; // коллега удалил эту строку
        keep(r, c);
        g.set(r, c, v, s);
      }
      return { ops: back, cells: [...before.values()] };
    }

    /** Почему действие не поместится в таблицу; null — всё в порядке. Те же лимиты проверяет сервер. */
    refusal(change) {
      const g = this.g, wide = change.ops.length ? this.after(change.ops) : g;
      if (wide.rows.length > LIMITS.rows) return 'В таблице может быть не больше ' + LIMITS.rows + ' строк';
      if (wide.cols.length > LIMITS.cols) return 'В таблице может быть не больше ' + LIMITS.cols + ' столбцов';
      if (!wide.rows.length || !wide.cols.length) return 'В таблице должна остаться хотя бы одна строка и один столбец';
      let more = 0;
      for (const [r, c, v, s] of change.cells) {
        if (v.length > LIMITS.value) return 'В одной ячейке может быть не больше ' + LIMITS.value + ' знаков';
        more += (v || s ? 1 : 0) - (g.cell(r, c) ? 1 : 0);
      }
      return more > 0 && g.extent().count + more > LIMITS.cells ? 'В таблице может быть не больше ' + LIMITS.cells / 1000 + ' 000 заполненных ячеек' : null;
    }

    // ----- Помощники -----
    colId(j) { return this.g.cols[j][0]; }
    raw(i, j) { return this.g.cell(this.g.rows[i], this.colId(j)); }
    style(i, j) { const x = this.raw(i, j); return x ? x.s : ''; }
    /** Все формулы с хотя бы одной ссылкой: fn(ячейка, разобранная формула). */
    formulas(fn) {
      for (const row of this.g.cells.values()) for (const x of row.values()) {
        if (x.lit !== undefined) continue;
        const p = F.parse(x.v);
        if (p.refs.length || p.ranges.length) fn(x, p);
      }
    }
    /** Непустые ячейки прямоугольника {r1, c1, r2, c2}: fn(ячейка, строка, столбец). */
    each(a, fn) {
      const g = this.g;
      for (let i = a.r1; i <= a.r2; i++) {
        const row = g.cells.get(g.rows[i]);
        if (!row) continue;
        for (const x of row.values()) { const j = g.colAt.get(x.c); if (j >= a.c1 && j <= a.c2) fn(x, i, j); }
      }
    }

    // ----- Строки и столбцы -----
    /**
     * Вставка n строк перед i-й. Новые берут у соседней оформление и формулы вычисляемых столбцов,
     * а сумма, которая стоит прямо под списком, захватывает и их.
     */
    insertRows(i, n) {
      const g = this.g, ids = freshIds(g.rowAt, n), op = ['ir', g.rows[i] || 0, ids], cells = this.stretch(i, ids, 'r');
      const like = i > g.fr ? i - 1 : i, source = g.cells.get(g.rows[like]);
      let wide = null;
      if (source) for (const x of source.values()) {
        const formula = like < i && this.column(like, g.colAt.get(x.c));
        if (formula) wide ||= this.after([op]);
        ids.forEach((id, k) => { const v = formula ? wide.shifted(x.v, k + 1, 0) : ''; if (v || x.s) cells.push([id, x.c, v, x.s]); });
      }
      return { ops: [op], cells };
    }
    /** Пустые строки в конец таблицы. */
    addRows(n) { return { ops: [['ir', 0, freshIds(this.g.rowAt, n)]], cells: [] }; }
    insertCols(j, n) {
      const g = this.g, ids = freshIds(g.colAt, n), cells = this.stretch(j, ids, 'c');
      const like = j > g.fc ? j - 1 : j < g.cols.length ? j : -1, width = like >= 0 ? g.cols[like][1] : LIMITS.width;
      if (like >= 0) for (const [r, row] of g.cells) { const x = row.get(this.colId(like)); if (x && x.s) for (const id of ids) cells.push([r, id, '', x.s]); }
      return { ops: [['ic', j < g.cols.length ? this.colId(j) : 0, ids.map(id => [id, width])]], cells };
    }
    /** Формула строки i повторяется в соседней — значит, это вычисляемый столбец, и новая строка тоже должна считаться. */
    column(i, j) {
      const x = this.raw(i, j);
      if (!x || x.lit !== undefined) return false;
      const same = k => { const y = k >= this.g.fr && k < this.g.rows.length && this.raw(k, j); return !!y && y.lit === undefined && this.g.shifted(x.v, k - i, 0) === y.v; };
      const p = F.parse(x.v);
      return p.refs.length + p.ranges.length > 0 && (same(i + 1) || same(i - 1));
    }
    /** Диапазоны, которые кончаются прямо перед местом вставки, а формула стоит сразу за ним. */
    stretch(at, ids, axis) {
      const g = this.g, cells = [], rows = axis === 'r', order = rows ? g.rowAt : g.colAt, lastId = ids[ids.length - 1];
      if (at < 2 || at >= (rows ? g.rows : g.cols).length) return cells;
      const line = rows ? g.rows[at] : this.colId(at);
      this.formulas((x, p) => {
        if (x[axis] !== line || !p.ranges.length) return;
        const v = F.rewrite(x.v, () => undefined, (a, b) => {
          if (rows && a.r === null) return undefined;
          const pa = order.get(a[axis]), pb = order.get(b[axis]);
          if (pa === undefined || pb === undefined || pa === pb || Math.max(pa, pb) !== at - 1) return undefined;
          return pa > pb ? [{ ...a, [axis]: lastId }, b] : [a, { ...b, [axis]: lastId }];
        });
        if (v !== x.v) cells.push([x.r, x.c, v, x.s]);
      });
      return cells;
    }
    deleteRows(i1, i2) { const gone = this.g.rows.slice(i1, i2 + 1); return { ops: [['dr', gone]], cells: this.shrink(new Set(gone), new Set()) }; }
    deleteCols(j1, j2) { const gone = this.g.cols.slice(j1, j2 + 1).map(c => c[0]); return { ops: [['dc', gone]], cells: this.shrink(new Set(), new Set(gone)) }; }
    /** Край диапазона удаляют — диапазон сжимается до соседней строки, как в Excel. */
    shrink(rows, cols) {
      const g = this.g, cells = [], colIds = g.cols.map(c => c[0]);
      /** Новые края вдоль одной оси; null — от диапазона ничего не осталось. */
      const edge = (a, b, gone, at, ids) => {
        if (!gone.has(a) && !gone.has(b)) return [a, b];
        const pa = at.get(a), pb = at.get(b);
        if (pa === undefined || pb === undefined) return null;
        let lo = Math.min(pa, pb), hi = Math.max(pa, pb);
        while (lo <= hi && gone.has(ids[lo])) lo++;
        while (hi >= lo && gone.has(ids[hi])) hi--;
        return lo > hi ? null : pa <= pb ? [ids[lo], ids[hi]] : [ids[hi], ids[lo]];
      };
      this.formulas((x, p) => {
        if (rows.has(x.r) || cols.has(x.c) || !p.ranges.some(n => rows.has(n.a.r) || rows.has(n.b.r) || cols.has(n.a.c) || cols.has(n.b.c))) return;
        const v = F.rewrite(x.v, () => undefined, (a, b) => {
          const c = edge(a.c, b.c, cols, g.colAt, colIds), r = a.r === null ? [null, null] : edge(a.r, b.r, rows, g.rowAt, g.rows);
          return c && r ? [{ c: c[0], r: r[0] }, { c: c[1], r: r[1] }] : null;
        });
        if (v !== x.v) cells.push([x.r, x.c, v, x.s]);
      });
      return cells;
    }

    // ----- Значения и оформление -----
    clear(a) { const cells = []; this.each(a, x => { if (x.v !== '') cells.push([x.r, x.c, '', x.s]); }); return { ops: [], cells }; }
    /** Меняет оформление ячеек: patch(разобранное оформление) правит его на месте. */
    restyle(a, patch) {
      const g = this.g, cells = [], used = g.extent();
      // Выделили таблицу целиком — оформляем заполненную часть, а не сотни тысяч пустых ячеек.
      const big = (a.r2 - a.r1 + 1) * (a.c2 - a.c1 + 1) > 6000, r2 = big ? Math.max(a.r1, Math.min(a.r2, used.r)) : a.r2, c2 = big ? Math.max(a.c1, Math.min(a.c2, used.c)) : a.c2;
      for (let i = a.r1; i <= r2; i++) for (let j = a.c1; j <= c2; j++) {
        const x = this.raw(i, j), old = x ? x.s : '', style = { ...F.parseStyle(old) };
        patch(style, x);
        const s = F.styleText(style);
        if (s !== old) cells.push([g.rows[i], this.colId(j), x ? x.v : '', s]);
      }
      return { ops: [], cells };
    }

    // ----- Буфер обмена -----
    /** Прямоугольник для вставки: формулы записаны обычными адресами, поэтому годятся и для другой таблицы. */
    copy(a) {
      const cells = [];
      this.each(a, (x, i, j) => cells.push([i - a.r1, j - a.c1, x.lit === undefined ? this.g.toShown(x.v) : x.v, x.s]));
      return { h: a.r2 - a.r1 + 1, w: a.c2 - a.c1 + 1, r: a.r1, c: a.c1, cells };
    }
    /** Вставка copy() в прямоугольник to: если он больше и кратен, содержимое повторяется. Возвращает и занятое место. */
    paste(block, to) {
      const g = this.g, h = to.r2 - to.r1 + 1, w = to.c2 - to.c1 + 1;
      const repeat = h % block.h === 0 && w % block.w === 0 && (h > block.h || w > block.w), ny = repeat ? h / block.h : 1, nx = repeat ? w / block.w : 1;
      const area = { r1: to.r1, c1: to.c1, r2: to.r1 + block.h * ny - 1, c2: to.c1 + block.w * nx - 1 };
      const { ops, rows, cols } = this.room(area.r2, area.c2);
      const cells = new Map();
      this.each({ ...area, r2: Math.min(area.r2, g.rows.length - 1), c2: Math.min(area.c2, g.cols.length - 1) }, x => cells.set(x.r + ':' + x.c, [x.r, x.c, '', '']));
      const wide = ops.length ? this.after(ops) : g;
      for (let y = 0; y < ny; y++) for (let x = 0; x < nx; x++) for (const [di, dj, v, s] of block.cells) {
        const i = area.r1 + y * block.h + di, j = area.c1 + x * block.w + dj;
        if (i >= rows.length || j >= cols.length) continue;
        cells.set(rows[i] + ':' + cols[j], [rows[i], cols[j], isFormula(v) ? wide.toStored(v, i - block.r - di, j - block.c - dj) : v, s]);
      }
      area.r2 = Math.min(area.r2, rows.length - 1); area.c2 = Math.min(area.c2, cols.length - 1);
      return { ops, cells: [...cells.values()], area };
    }
    /** Вставка текста (Excel, сайт, CSV): matrix — строки из ячеек. Оформление ячеек остаётся. */
    pasteText(matrix, i, j) {
      const width = Math.max(...matrix.map(line => line.length)), { ops, rows, cols } = this.room(i + matrix.length - 1, j + width - 1);
      const wide = ops.length ? this.after(ops) : this.g, cells = new Map();
      const put = formulas => matrix.forEach((line, y) => line.forEach((text, x) => {
        const r = rows[i + y], c = cols[j + x];
        if (!r || !c || (text.trim()[0] === '=') !== formulas) return;
        const old = this.g.cell(r, c), near = (a, b) => (cells.get(a + ':' + b) || [])[3];
        cells.set(r + ':' + c, [r, c, ...this.typed(text, old ? old.s : '', wide, near)]);
      }));
      put(false); put(true); // формулы берут формат у только что вставленных чисел
      return { ops, cells: [...cells.values()], area: { r1: i, c1: j, r2: Math.min(i + matrix.length, rows.length) - 1, c2: Math.min(j + width, cols.length) - 1 } };
    }
    /** Сколько строк и столбцов добавить, чтобы хватило места до [r2][c2]. */
    room(r2, c2) {
      const g = this.g, ops = [], rows = g.rows.slice(), cols = g.cols.map(c => c[0]);
      const more = Math.min(r2 + 1, LIMITS.rows) - rows.length, wide = Math.min(c2 + 1, LIMITS.cols) - cols.length;
      if (more > 0) { const ids = freshIds(g.rowAt, more); ops.push(['ir', 0, ids]); rows.push(...ids); }
      if (wide > 0) { const ids = freshIds(g.colAt, wide); ops.push(['ic', 0, ids.map(id => [id, LIMITS.width])]); cols.push(...ids); }
      return { ops, rows, cols };
    }
    /** Таблица без ячеек с уже выполненными ops — чтобы записать адреса новых строк. */
    after(ops) { const g = new F.Grid(); g.setLayout(this.g.layout()); for (const op of ops) F.applyOp(g, op); return g; }

    /** Что ввёл человек → [значение, оформление] с учётом формата ячейки. */
    typed(text, s, g = this.g, near = () => undefined) {
      text = F.tidy(text);
      const style = { ...F.parseStyle(s) }, kind = f => (f ? f[0] : ''), p = F.parseInput(text);
      if (!p.formula && text.trim().includes('\n')) style.w = true; // несколько строк в одной ячейке должны быть видны
      if (style.f === 't') return [F.asText(text), F.styleText(style)];
      if (p.formula) {
        const v = g.toStored(closed(p.v));
        if (!style.f) style.f = g.guess(F.parse(v).ast, (r, c) => F.parseStyle(near(r, c) ?? ((this.g.cell(r, c) || {}).s || '')).f);
        return [v, F.styleText(style)];
      }
      if (typeof F.literal(p.v) === 'number') {
        if (p.f) { if (p.f === 'dt' || (kind(p.f) !== kind(style.f) && !(kind(p.f) === 'n' && style.f))) style.f = p.f; }
        else if (kind(style.f) === 'p') return [String(F.clean(F.literal(p.v) / 100)), s]; // в процентной ячейке 15 — это 15%
        else if (kind(style.f) === 'd') style.f = '';
      } else if (p.f === 't') style.f = 't';
      return [p.v, F.styleText(style)];
    }
    /** Перенос (вырезать и вставить): ссылки на перенесённые ячейки идут следом. */
    move(a, i, j) {
      const g = this.g, h = a.r2 - a.r1, w = a.c2 - a.c1, { ops, rows, cols } = this.room(i + h, j + w);
      /** Новое место ячейки; undefined — её не переносят, null — она не поместилась. */
      const to = (r, c) => {
        const y = g.rowAt.get(r), x = g.colAt.get(c);
        if (!(y >= a.r1 && y <= a.r2 && x >= a.c1 && x <= a.c2)) return undefined;
        const at = { r: rows[i + y - a.r1], c: cols[j + x - a.c1] };
        return at.r && at.c ? at : null;
      };
      const one = ref => (ref.r === null ? undefined : to(ref.r, ref.c));
      const follow = v => F.rewrite(v, one, (p, q) => { const x = one(p), y = one(q); return x === undefined || y === undefined ? undefined : x && y ? [x, y] : null; });
      const cells = new Map(), put = cell => cells.set(cell[0] + ':' + cell[1], cell);
      this.formulas(x => { if (to(x.r, x.c) === undefined) { const v = follow(x.v); if (v !== x.v) put([x.r, x.c, v, x.s]); } });
      const area = { r1: i, c1: j, r2: Math.min(i + h, rows.length - 1), c2: Math.min(j + w, cols.length - 1) };
      this.each({ ...area, r2: Math.min(area.r2, g.rows.length - 1), c2: Math.min(area.c2, g.cols.length - 1) }, x => put([x.r, x.c, '', '']));
      const taken = [];
      this.each(a, x => { taken.push(x); put([x.r, x.c, '', '']); });
      for (const x of taken) { const t = to(x.r, x.c); if (t) put([t.r, t.c, x.lit === undefined ? follow(x.v) : x.v, x.s]); }
      return { ops, cells: [...cells.values()], area };
    }

    /** Протягивание src до dst (dst больше src в одну сторону). */
    fill(src, dst) {
      const g = this.g, cells = [], down = dst.r1 !== src.r1 || dst.r2 !== src.r2;
      const [s1, s2, d1, d2] = down ? [src.r1, src.r2, dst.r1, dst.r2] : [src.c1, src.c2, dst.c1, dst.c2], n = s2 - s1 + 1;
      for (let line = down ? src.c1 : src.r1; line <= (down ? src.c2 : src.r2); line++) {
        const get = k => (down ? this.raw(k, line) : this.raw(line, k)), list = [];
        for (let k = s1; k <= s2; k++) list.push(get(k) || { v: '', s: '' });
        const next = series(list.map(x => x.v), list[0].s);
        for (let k = d1; k <= d2; k++) {
          if (k >= s1 && k <= s2) continue;
          const from = ((k - s1) % n + n) % n, x = list[from], d = k - s1 - from;
          const v = isFormula(x.v) ? g.shifted(x.v, down ? d : 0, down ? 0 : d) : next ? next(k > s2 ? k - s2 : k - s1) : x.v;
          const old = get(k);
          if (v !== (old ? old.v : '') || x.s !== (old ? old.s : '')) cells.push(down ? [g.rows[k], this.colId(line), v, x.s] : [g.rows[line], this.colId(k), v, x.s]);
        }
      }
      return { ops: [], cells };
    }

    // ----- Сортировка -----
    /** Сплошной блок данных вокруг ячейки. */
    region(i, j) {
      const g = this.g, full = new Set(), a = { r1: i, c1: j, r2: i, c2: j };
      for (const row of g.cells.values()) for (const x of row.values()) if (x.v !== '' && g.colAt.has(x.c)) full.add(g.rowAt.get(x.r) * 1000 + g.colAt.get(x.c));
      const row = (r, c1, c2) => { for (let c = c1; c <= c2; c++) if (full.has(r * 1000 + c)) return true; return false; };
      const col = (c, r1, r2) => { for (let r = r1; r <= r2; r++) if (full.has(r * 1000 + c)) return true; return false; };
      for (let grown = true; grown;) {
        grown = false;
        if (a.r1 > 0 && row(a.r1 - 1, a.c1 - 1, a.c2 + 1)) { a.r1--; grown = true; }
        if (a.r2 < g.rows.length - 1 && row(a.r2 + 1, a.c1 - 1, a.c2 + 1)) { a.r2++; grown = true; }
        if (a.c1 > 0 && col(a.c1 - 1, a.r1 - 1, a.r2 + 1)) { a.c1--; grown = true; }
        if (a.c2 < g.cols.length - 1 && col(a.c2 + 1, a.r1 - 1, a.r2 + 1)) { a.c2++; grown = true; }
      }
      return a;
    }
    /** Строки списка вокруг ячейки для сортировки: без закреплённых, шапки и строк «Итого». Под итогом начинается уже другой список. */
    list(i, j) {
      const g = this.g, a = this.region(i, j), values = r => { const out = []; for (let c = a.c1; c <= a.c2; c++) { const v = g.at(r, c); if (v !== null && v !== '') out.push([v, c]); } return out; };
      if (a.r1 < g.fr) a.r1 = Math.min(g.fr, a.r2);
      else if (a.r1 < a.r2) {
        const head = values(a.r1), bold = head.length > 0 && head.every(([, c]) => F.parseStyle(this.style(a.r1, c)).b);
        const texts = head.length > 0 && head.every(([v]) => typeof v === 'string');
        if (texts && (bold || head.some(([, c]) => { const v = g.at(a.r1 + 1, c); return v !== null && typeof v !== 'string'; }))) a.r1++;
      }
      const total = r => { let yes = false; this.each({ ...a, r1: r, r2: r }, x => { if (x.lit === undefined) for (const n of F.parse(x.v).ranges) { const m = g.range(n); if (m && m.rows > 1 && m.r2 < r && m.r2 >= a.r1) yes = true; } }); return yes; };
      for (let r = a.r1; r <= a.r2; r++) if (total(r)) { if (r >= i) a.r2 = r - 1; else a.r1 = r + 1; }
      return a;
    }
    /** Сортирует строки прямоугольника a по столбцу j; null — порядок уже такой. */
    sort(a, j, desc) {
      const g = this.g, group = v => (v === null || v === '' ? 2 : v instanceof F.CellError ? 1 : 0), keys = [];
      for (let i = a.r1; i <= a.r2; i++) keys.push({ i, v: g.at(i, j) });
      keys.sort((x, y) => group(x.v) - group(y.v) || (group(x.v) ? 0 : (desc ? -1 : 1) * F.order(x.v, y.v)) || x.i - y.i);
      if (keys.every((k, n) => k.i === a.r1 + n)) return null;
      const to = new Map(keys.map((k, n) => [k.i, a.r1 + n])); // откуда → куда

      // Рядом с блоком в тех же строках есть другие данные — их не трогаем, переносим только ячейки блока.
      let alone = true;
      this.each({ r1: a.r1, r2: a.r2, c1: 0, c2: g.cols.length - 1 }, (x, i, c) => { if (c < a.c1 || c > a.c2) alone = false; });
      const inside = c => { const at = g.colAt.get(c); return at >= a.c1 && at <= a.c2; };
      const cells = [];
      if (!alone) {
        const next = new Map();
        this.each(a, x => next.set(x.r + ':' + x.c, [x.r, x.c, '', '']));
        this.each(a, (x, i) => {
          const at = to.get(i), move = ref => { const from = g.rowAt.get(ref.r); return ref.r === null || ref.absRow || from === undefined || (ref.r !== x.r && (from < a.r1 || from > a.r2 || !inside(ref.c))) ? undefined : g.rows[from + at - i] ? { c: ref.c, r: g.rows[from + at - i] } : null; };
          next.set(g.rows[at] + ':' + x.c, [g.rows[at], x.c, x.lit === undefined ? F.rewrite(x.v, move, (p, q) => ends(p, q, move)) : x.v, x.s]);
        });
        for (const cell of next.values()) { const old = g.cell(cell[0], cell[1]); if (!old || old.v !== cell[2] || old.s !== cell[3]) cells.push(cell); }
        return { ops: [], cells };
      }
      const rows = g.rows.slice();
      for (const [from, at] of to) rows[at] = g.rows[from];
      this.formulas(x => {
        const from = g.rowAt.get(x.r), d = to.has(from) ? to.get(from) - from : 0;
        // Адреса должны указывать туда же, куда указывали: строки под ними поменялись, поэтому меняются и номера.
        const move = ref => {
          const at = ref.r === null || ref.r === x.r ? undefined : g.rowAt.get(ref.r);
          if (!to.has(at)) return undefined;
          const id = rows[at + (ref.absRow ? 0 : d)];
          return id ? { c: ref.c, r: id } : null;
        };
        const v = F.rewrite(x.v, move, (p, q) => ends(p, q, move));
        if (v !== x.v) cells.push([x.r, x.c, v, x.s]);
      });
      return { ops: [['or', rows.slice(a.r1, a.r2 + 1)]], cells };
    }
  }
  /** Края диапазона двигаются по отдельности. */
  function ends(p, q, move) {
    const x = move(p), y = move(q);
    if (x === undefined && y === undefined) return undefined;
    return x === null || y === null ? null : [x || p, y || q];
  }
  /** Дописывает забытые закрывающие скобки. */
  function closed(formula) {
    let open = 0, quoted = false;
    for (const ch of formula) { if (ch === '"') quoted = !quoted; else if (!quoted) open += ch === '(' ? 1 : ch === ')' ? -1 : 0; }
    return open > 0 && !quoted ? formula + ')'.repeat(open) : formula;
  }

  Object.assign(F, { SheetModel, LIMITS });
  if (node) module.exports = F;
})(typeof window === 'undefined' ? globalThis : window);
