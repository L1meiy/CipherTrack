// Раздел «Таблицы»: значения ячеек, форматы и формулы. Без DOM — этот же файл проверяют тесты в Node.
//
// Ячейка хранит строку: число «12.5», TRUE/FALSE, текст, «'текст» (то, что иначе прочиталось бы как число) или формулу.
// В формуле адреса записаны постоянными номерами столбца и строки — {c2r5}, {$c2$r5}, {c2} для целого столбца.
// Поэтому вставка строк и сортировка не требуют переписывать формулы, а человек всегда видит обычные B5 и $B$5.
(function (root) {
  'use strict';

  // ---------- Ошибки ----------
  const ERR_TEXT = {
    div0: '#ДЕЛ/0!', value: '#ЗНАЧ!', ref: '#ССЫЛКА!', name: '#ИМЯ?', na: '#Н/Д', num: '#ЧИСЛО!', loop: '#ЦИКЛ!', parse: '#ОШИБКА!'
  };
  const ERR_HINT = {
    div0: 'Деление на ноль', value: 'Здесь нужно число, а в ячейке текст', ref: 'Ячейка, на которую ссылается формула, удалена или вне таблицы',
    name: 'Нет функции с таким названием', na: 'Значение не найдено', num: 'Получилось недопустимое число',
    loop: 'Формула ссылается сама на себя', parse: 'Ошибка в записи формулы: проверьте скобки и знаки'
  };
  class CellError {
    constructor(code) { this.code = code; }
    toString() { return ERR_TEXT[this.code]; }
  }
  const E = {};
  for (const code in ERR_TEXT) E[code] = new CellError(code);
  const fail = code => { throw E[code]; };

  // ---------- Даты: как в Excel, число дней от 30.12.1899 ----------
  const DAY = 864e5, EPOCH = Date.UTC(1899, 11, 30);
  const pad = n => String(n).padStart(2, '0');
  function serial(y, m, d) {
    const date = new Date(Date.UTC(2000, 0, 1));
    date.setUTCFullYear(y, m - 1, d); // Date.UTC превращает годы 0–99 в 1900-е
    return Math.round((date - EPOCH) / DAY);
  }
  const dateOf = n => new Date(EPOCH + Math.floor(n) * DAY);
  function timeOf(n) {
    const minutes = Math.round((n - Math.floor(n)) * 1440) % 1440;
    return pad(Math.floor(minutes / 60)) + ':' + pad(minutes % 60);
  }
  function dateText(n, withTime) {
    if (!(n >= 0 && n < 2958466)) return ERR_TEXT.num; // дальше 31.12.9999 дат нет
    const d = dateOf(n);
    return pad(d.getUTCDate()) + '.' + pad(d.getUTCMonth() + 1) + '.' + d.getUTCFullYear() + (withTime ? ' ' + timeOf(n) : '');
  }
  function parseDate(text) {
    let y, m, d, rest;
    let p = /^(\d{1,2})[./](\d{1,2})[./](\d{4}|\d{2})(?:\s+(\d{1,2}):(\d{2}))?$/.exec(text);
    if (p) { d = +p[1]; m = +p[2]; y = +p[3]; if (p[3].length === 2) y += y < 70 ? 2000 : 1900; rest = p; }
    else if ((p = /^(\d{4})-(\d{1,2})-(\d{1,2})(?:[T\s]+(\d{1,2}):(\d{2})(?::\d{2})?)?$/.exec(text))) { y = +p[1]; m = +p[2]; d = +p[3]; rest = p; }
    else return null;
    if (m < 1 || m > 12 || d < 1 || y < 1900 || d > new Date(Date.UTC(y, m, 0)).getUTCDate()) return null;
    let n = serial(y, m, d);
    if (rest[4] === undefined) return { n, time: false };
    if (+rest[4] > 23 || +rest[5] > 59) return null;
    return { n: n + (+rest[4] * 60 + +rest[5]) / 1440, time: true };
  }
  function today() { const t = new Date(); return serial(t.getFullYear(), t.getMonth() + 1, t.getDate()); }
  function now() { const t = new Date(); return today() + (t.getHours() * 60 + t.getMinutes()) / 1440; }

  // ---------- Ввод ----------
  const CANON = /^-?\d+(?:\.\d+)?(?:e[-+]?\d+)?$/i;
  const CURRENCY = { '₽': '₽', 'руб': '₽', 'руб.': '₽', 'р.': '₽', '$': '$', '€': '€', '£': '£', '₴': '₴', '₸': '₸', '¥': '¥' };
  /** «1 234,5», «1.5», «1,234,567.89» → число; иначе null. */
  function parseNumber(text) {
    let t = text.replace(/[\u00a0\u202f]/g, ' ').replace(/\u2212/g, '-').trim();
    if (/^[-+]?\d{1,3}(?:,\d{3})+\.\d+$/.test(t) || /^[-+]?\d{1,3}(?:,\d{3}){2,}$/.test(t)) t = t.replace(/,/g, '');
    if (!/^[-+]?(?:\d{1,3}(?: \d{3})+|\d+)(?:[.,]\d+)?(?:e[-+]?\d+)?$/i.test(t)) return null;
    const n = Number(t.replace(/ /g, '').replace(',', '.'));
    return Number.isFinite(n) ? n : null;
  }
  /** Текст, который нельзя спутать с числом, формулой или ИСТИНА/ЛОЖЬ. */
  const asText = t => (t === '' ? '' : /^['=]/.test(t) || t === 'TRUE' || t === 'FALSE' || CANON.test(t) ? "'" + t : t);
  /** Что ввёл человек → {v: как хранить, f: подходящий формат, formula}. */
  /** Переносы строк — одним знаком; нулевой знак и половинки эмодзи база не хранит. */
  const tidy = raw => String(raw).replace(/\r\n?/g, '\n').replace(/\0/g, '').replace(/\p{Surrogate}/gu, '\ufffd');
  function parseInput(raw) {
    const text = tidy(raw), t = text.trim();
    if (t === '') return { v: '' };
    if (text[0] === "'") return { v: asText(text.slice(1)), f: 't' };
    if (t[0] === '=' && t.length > 1) return { v: t, formula: true };
    if (/^(?:true|истина)$/i.test(t)) return { v: 'TRUE' };
    if (/^(?:false|ложь)$/i.test(t)) return { v: 'FALSE' };
    const date = parseDate(t);
    if (date) return { v: String(date.n), f: date.time ? 'dt' : 'd' };
    // Коды с нулями впереди, телефоны и длинные номера остаются текстом: число потеряло бы цифры.
    const digits = t.replace(/\D/g, '');
    if (/^[-+]?0\d/.test(t) || digits.length > 15 || (t[0] === '+' && digits.length > 9)) return { v: asText(text) };
    let n = parseNumber(t);
    if (n !== null) return { v: String(n), f: / \d{3}(?!\d)/.test(t.replace(/[\u00a0\u202f]/g, ' ')) ? 'n' + decimals(t) : undefined };
    let p = /^(.+?)\s*%$/.exec(t);
    if (p && (n = parseNumber(p[1])) !== null) return { v: String(clean(n / 100)), f: 'p' + decimals(p[1]) };
    p = /^(-?)\s*([$€£₽₴₸¥])\s*(.+)$/.exec(t) || (p = /^(.+?)\s*(₽|руб\.?|р\.|\$|€|£|₴|₸|¥)$/i.exec(t)) && [t, '', p[2], p[1]];
    if (p && (n = parseNumber(p[1] + p[3])) !== null) return { v: String(n), f: 'm' + decimals(p[3]) + CURRENCY[p[2].toLowerCase()] };
    return { v: asText(text) };
  }
  function decimals(t) { const p = /[.,](\d+)$/.exec(t); return Math.min(4, p ? p[1].length : 0); }
  /** Убирает «хвост» двоичной дроби: 0.1+0.2 → 0.3. */
  const clean = n => (Number.isFinite(n) ? Number(n.toPrecision(14)) : n);
  /** Хранимая строка → значение: число, текст, true/false или null. */
  function literal(v) {
    if (!v) return null;
    if (v === 'TRUE') return true;
    if (v === 'FALSE') return false;
    if (v[0] === "'") return v.slice(1);
    return CANON.test(v) ? Number(v) : v;
  }

  // ---------- Форматы: '' обычный, n2 число, p1 процент, m2₽ деньги, d дата, dt дата и время, t текст, x флажок ----------
  const formatters = {};
  function grouped(n, digits) {
    const f = formatters[digits] ||= new Intl.NumberFormat('ru-RU', { minimumFractionDigits: digits, maximumFractionDigits: digits });
    n = round(n, digits);
    return f.format(n === 0 ? 0 : n);
  }
  function general(n) {
    const a = Math.abs(n);
    if (a !== 0 && (a >= 1e15 || a < 1e-9)) return n.toExponential(5).replace(/\.?0+e/, 'e').replace('.', ',').replace('e', 'E');
    return String(Number(n.toPrecision(12))).replace('.', ',');
  }
  function format(value, f) {
    if (value === null || value === undefined) return '';
    if (value instanceof CellError) return value.toString();
    if (typeof value === 'boolean') return value ? 'ИСТИНА' : 'ЛОЖЬ';
    if (typeof value !== 'number') return String(value);
    if (!f || f === 't' || f === 'x') return general(value);
    if (f === 'd' || f === 'dt') return dateText(value, f === 'dt');
    const digits = Number(f[1]) || 0;
    if (f[0] === 'n') return grouped(value, digits);
    if (f[0] === 'p') return grouped(value * 100, digits) + '%';
    if (f[0] === 'm') { const s = f.slice(2); return /^[$€£¥]/.test(s) ? (value < 0 ? '-' : '') + s + grouped(Math.abs(value), digits) : grouped(value, digits) + '\u00a0' + s; }
    return general(value);
  }
  /** Число для буфера обмена и CSV: Excel читает «1234,5», а не «1 234,50 ₽». */
  function plain(value, f) {
    if (typeof value !== 'number' || (f && (f[0] === 'd' || f[0] === 'p'))) return format(value, f);
    return String(clean(value)).replace('.', ',');
  }
  /** Что показать в поле ввода для хранимого значения (для формул — Grid.editText). */
  function editText(v, f) {
    const value = literal(v);
    if (typeof value === 'number') {
      if (f === 'd' || f === 'dt') return dateText(value, f === 'dt' || value % 1 !== 0);
      if (f && f[0] === 'p') return String(clean(value * 100)).replace('.', ',') + '%';
      return String(value).replace('.', ',');
    }
    if (typeof value === 'boolean') return format(value);
    if (value === null) return '';
    const again = parseInput(value);
    return again.v === v && !again.formula ? value : "'" + value;
  }

  // ---------- Разбор ----------
  const LOOKALIKE = { А: 'A', В: 'B', Е: 'E', К: 'K', М: 'M', Н: 'H', О: 'O', Р: 'P', С: 'C', Т: 'T', У: 'Y', Х: 'X' };
  function colName(i) {
    let s = '';
    for (i++; i > 0; i = Math.floor((i - 1) / 26)) s = String.fromCharCode(65 + (i - 1) % 26) + s;
    return s;
  }
  /** «B», а заодно и русская «В» → номер столбца с нуля; -1 — это не столбец. */
  function colIndex(name) {
    let n = 0;
    for (const ch of name.toUpperCase()) {
      const c = (LOOKALIKE[ch] || ch).charCodeAt(0) - 64;
      if (c < 1 || c > 26) return -1;
      n = n * 26 + c;
    }
    return n - 1;
  }

  const L = 'A-Za-zА-Яа-яЁё';
  const TOKENS = [
    ['space', /\s+/y],
    ['str', /"(?:[^"]|"")*"/y],
    ['id', /\{(?:!|(\$?)c(\d+)(?:(\$?)r(\d+))?)\}/y],
    ['err', /#(?:ДЕЛ\/0!|ЗНАЧ!|ССЫЛКА!|ИМЯ\?|Н\/Д|ЧИСЛО!|ЦИКЛ!|ОШИБКА!|DIV\/0!|VALUE!|REF!|NAME\?|N\/A|NUM!)/iy],
    ['cols', new RegExp('(\\$?)([' + L + ']{1,3}):(\\$?)([' + L + ']{1,3})(?![\\w' + L + '$(.])', 'y')],
    ['ref', new RegExp('(\\$?)([' + L + ']{1,3})(\\$?)([1-9]\\d{0,5})(?![\\w' + L + '(.])', 'y')],
    ['num', /(?:\d+(?:\.\d+)?|\.\d+)(?:e[-+]?\d+)?/iy],
    ['name', new RegExp('[' + L + '_][\\w.' + L + ']*', 'y')],
    ['op', /<>|<=|>=|[-+*/^&=<>%:]/y],
    ['open', /\(/y], ['close', /\)/y], ['sep', /[;,]/y]
  ];
  /**
   * Куски формулы. Запятая между цифрами — дробная часть («1,5»), но внутри английских функций без «;» она разделяет
   * аргументы, как в самой английской записи: ROUND(1,2). Точка всегда отделяет дробь.
   */
  function lex(src) {
    const semi = new Set(), depth = [];
    for (let i = 0, quoted = false; i < src.length; i++) {
      const ch = src[i];
      if (ch === '"') quoted = !quoted;
      else if (quoted) continue;
      else if (ch === '(') depth.push(i);
      else if (ch === ')') depth.pop();
      else if (ch === ';' && depth.length) semi.add(depth[depth.length - 1]);
    }
    const out = [], frames = [];
    let last = null;
    for (let i = src[0] === '=' ? 1 : 0; i < src.length;) {
      let tok = null;
      for (const [t, re] of TOKENS) {
        re.lastIndex = i;
        const m = re.exec(src);
        if (!m) continue;
        if (t === 'ref' && colIndex(m[2]) < 0) continue;
        if (t === 'cols' && (colIndex(m[2]) < 0 || colIndex(m[4]) < 0)) continue;
        tok = { t, m, s: i, e: re.lastIndex };
        break;
      }
      if (!tok) tok = { t: 'bad', m: [src[i]], s: i, e: i + 1 };
      const frame = frames[frames.length - 1];
      tok.comma = !(frame && frame.latin && !semi.has(frame.at)); // здесь запятая — дробная
      if (tok.t === 'num') {
        const more = tok.comma && !/[.e]/i.test(tok.m[0]) && /^,\d+(?:e[-+]?\d+)?/i.exec(src.slice(tok.e));
        tok.text = tok.m[0] + (more ? more[0].replace(',', '.') : '');
        if (more) tok.e += more[0].length;
      } else if (tok.t === 'open') frames.push({ at: i, latin: !!last && last.t === 'name' && /^[A-Z]/i.test(last.m[0]) });
      else if (tok.t === 'close') frames.pop();
      if (tok.t !== 'space') last = tok;
      out.push(tok);
      i = tok.e;
    }
    return out;
  }
  function rebuild(src, change) {
    let out = '', at = 0;
    for (const tok of lex(src)) {
      const text = change(tok);
      out += src.slice(at, tok.s) + (text === undefined ? src.slice(tok.s, tok.e) : text);
      at = tok.e;
    }
    return out + src.slice(at);
  }

  const parsed = new Map();
  /** Формула в хранимом виде → {ast, refs, ranges, bad}. */
  function parse(src) {
    let hit = parsed.get(src);
    if (hit) return hit;
    if (parsed.size > 20000) parsed.clear();
    const refs = [], ranges = [];
    const toks = lex(src).filter(t => t.t !== 'space');
    let i = 0, nested = 0;
    const peek = (t, text) => i < toks.length && toks[i].t === t && (text === undefined || toks[i].m[0] === text);
    const take = (t, text) => (peek(t, text) ? toks[i++] : null);
    const need = (t, text) => take(t, text) || fail('parse');
    const binary = (next, ops) => () => {
      let left = next();
      while (i < toks.length && toks[i].t === 'op' && ops.includes(toks[i].m[0])) { const op = toks[i++].m[0]; left = { k: 'bin', op, a: left, b: next() }; }
      return left;
    };
    function unary() {
      if (peek('op', '-') || peek('op', '+')) { const op = toks[i++].m[0]; return { k: 'un', op, x: unary() }; }
      let x = primary();
      while (take('op', '%')) x = { k: 'pct', x };
      return x;
    }
    function reference(tok) {
      if (tok.m[2] === undefined) return { k: 'err', code: 'ref' };
      return { k: tok.m[4] === undefined ? 'col' : 'ref', c: +tok.m[2], r: tok.m[4] === undefined ? 0 : +tok.m[4] };
    }
    function primary() {
      if (++nested > 200) fail('parse');
      try {
        const tok = toks[i++];
        if (!tok) fail('parse');
        if (tok.t === 'num') return { k: 'num', v: Number(tok.text) };
        if (tok.t === 'str') return { k: 'str', v: tok.m[0].slice(1, -1).replace(/""/g, '"') };
        if (tok.t === 'err') return { k: 'err', code: 'ref' };
        if (tok.t === 'open') { const x = compare(); need('close'); return x; }
        if (tok.t === 'id') {
          const a = reference(tok);
          if (peek('op', ':')) {
            i++;
            const b = reference(need('id'));
            if (a.k === 'err' || b.k === 'err') return { k: 'err', code: 'ref' };
            if (a.k !== b.k) fail('parse');
            const range = { k: 'range', a, b };
            ranges.push(range);
            return range;
          }
          if (a.k === 'col') fail('parse');
          if (a.k === 'ref') refs.push(a);
          return a;
        }
        if (tok.t === 'name') {
          const name = tok.m[0].toUpperCase();
          if (!take('open')) {
            if (/^(?:ИСТИНА|TRUE)$/.test(name)) return { k: 'bool', v: true };
            if (/^(?:ЛОЖЬ|FALSE)$/.test(name)) return { k: 'bool', v: false };
            return { k: 'err', code: 'name' };
          }
          const args = [];
          if (!take('close')) {
            for (;;) {
              args.push(peek('sep') || peek('close') ? { k: 'none' } : compare());
              if (take('close')) break;
              need('sep');
            }
          }
          const def = FUNCTIONS.get(name.replace(/Ё/g, 'Е'));
          if (!def) return { k: 'err', code: 'name' };
          if (args.length < def.min || args.length > def.max) fail('parse');
          return { k: 'fn', def, args };
        }
        fail('parse');
      } finally { nested--; }
    }
    const compare = binary(binary(binary(binary(binary(unary, ['^']), ['*', '/']), ['+', '-']), ['&']), ['=', '<>', '<', '>', '<=', '>=']);
    try {
      const ast = compare();
      if (i < toks.length) fail('parse');
      hit = { ast, refs, ranges, bad: false };
    } catch (e) {
      if (!(e instanceof CellError)) throw e;
      hit = { ast: { k: 'err', code: e.code }, refs: [], ranges: [], bad: true };
    }
    parsed.set(src, hit);
    return hit;
  }

  // ---------- Вычисление ----------
  class Range {
    constructor(grid, r1, c1, r2, c2) {
      this.grid = grid;
      this.r1 = Math.min(r1, r2); this.r2 = Math.max(r1, r2);
      this.c1 = Math.min(c1, c2); this.c2 = Math.max(c1, c2);
    }
    get rows() { return Math.max(0, this.r2 - this.r1 + 1); }
    get cols() { return this.c2 - this.c1 + 1; }
    get size() { return this.rows * this.cols; }
    at(i, j) { return this.grid.at(this.r1 + i, this.c1 + j); }
    nth(n) { return this.at(Math.floor(n / this.cols), n % this.cols); }
    each(fn) { for (let r = this.r1; r <= this.r2; r++) for (let c = this.c1; c <= this.c2; c++) fn(this.grid.at(r, c)); }
  }
  const single = v => (v instanceof Range ? (v.size === 1 ? v.at(0, 0) : fail('value')) : v);
  const safe = v => { v = single(v); if (v instanceof CellError) throw v; return v; };
  function num(v) {
    v = safe(v);
    if (typeof v === 'number') return v;
    if (v === null) return 0;
    if (typeof v === 'boolean') return v ? 1 : 0;
    const p = parseInput(v), n = p.formula ? null : literal(p.v);
    return typeof n === 'number' ? n : fail('value');
  }
  function text(v) { v = safe(v); return v === null ? '' : format(v, ''); }
  function bool(v) {
    v = safe(v);
    if (typeof v === 'boolean') return v;
    if (typeof v === 'number') return v !== 0;
    if (v === null) return false;
    if (/^(?:истина|true)$/i.test(v)) return true;
    if (/^(?:ложь|false)$/i.test(v)) return false;
    return fail('value');
  }
  const finite = n => (Number.isFinite(n) ? n : fail('num'));
  const rank = v => (typeof v === 'number' ? 0 : typeof v === 'string' ? 1 : 2);
  const lower = s => s.toLocaleLowerCase('ru');
  /** Порядок Excel: числа, затем текст без учёта регистра, затем ложь и истина. Пустая ячейка равна 0 и "". */
  function order(a, b) {
    if (a === null) a = b === null ? 0 : typeof b === 'string' ? '' : typeof b === 'boolean' ? false : 0;
    if (b === null) b = typeof a === 'string' ? '' : typeof a === 'boolean' ? false : 0;
    if (rank(a) !== rank(b)) return rank(a) - rank(b);
    if (typeof a === 'string') { a = lower(a); b = lower(b); return a === b ? 0 : a.localeCompare(b, 'ru'); }
    if (typeof a === 'number' && Math.abs(a - b) <= 1e-12 * Math.max(Math.abs(a), Math.abs(b))) return 0;
    return a < b ? -1 : a > b ? 1 : 0;
  }
  const OPS = {
    '+': (a, b) => num(a) + num(b), '-': (a, b) => num(a) - num(b), '*': (a, b) => num(a) * num(b),
    '/': (a, b) => { const x = num(a), y = num(b); return y === 0 ? fail('div0') : x / y; },
    '^': (a, b) => finite(Math.pow(num(a), num(b))), '&': (a, b) => text(a) + text(b),
    '=': (a, b) => order(safe(a), safe(b)) === 0, '<>': (a, b) => order(safe(a), safe(b)) !== 0,
    '<': (a, b) => order(safe(a), safe(b)) < 0, '>': (a, b) => order(safe(a), safe(b)) > 0,
    '<=': (a, b) => order(safe(a), safe(b)) <= 0, '>=': (a, b) => order(safe(a), safe(b)) >= 0
  };
  function evaluate(node, grid, asRange) {
    switch (node.k) {
      case 'num': case 'str': case 'bool': return node.v;
      case 'none': return null;
      case 'err': return fail(node.code);
      case 'ref': {
        const r = grid.rowAt.get(node.r), c = grid.colAt.get(node.c);
        if (r === undefined || c === undefined) fail('ref');
        if (asRange) return new Range(grid, r, c, r, c);
        const v = grid.at(r, c);
        if (v instanceof CellError) throw v;
        return v;
      }
      case 'range': return grid.range(node) || fail('ref');
      case 'un': { const n = num(evaluate(node.x, grid)); return node.op === '-' ? -n : n; }
      case 'pct': return num(evaluate(node.x, grid)) / 100;
      case 'bin': return OPS[node.op](evaluate(node.a, grid), evaluate(node.b, grid));
      case 'fn': return node.def.lazy ? node.def.run(node.args, grid) : node.def.run(...node.args.map(a => evaluate(a, grid, true)));
    }
    return fail('parse');
  }

  // ---------- Функции: русское и английское имя, подсказка, расчёт ----------
  const FUNCTIONS = new Map(), LIST = [];
  function define(ru, en, args, about, run, options = {}) {
    const all = args ? args.split(';') : [], open = /…$/.test(args);
    const def = {
      ru, en, args, about, run, lazy: !!options.lazy, date: options.date || '', like: options.like,
      min: options.min ?? all.filter(a => !/^\s*\[|…/.test(a)).length, max: open ? 255 : all.length
    };
    LIST.push(def);
    for (const name of [ru, en, ...(options.also || [])]) FUNCTIONS.set(name.replace(/Ё/g, 'Е'), def);
  }
  /** Числа из аргументов: в диапазонах текст пропускается, как в Excel. */
  function numbers(args) {
    const out = [];
    for (const a of args) {
      if (a instanceof Range) a.each(v => { if (v instanceof CellError) throw v; if (typeof v === 'number') out.push(v); });
      else if (a !== null) out.push(num(a));
    }
    return out;
  }
  const flat = args => { const out = []; for (const a of args) if (a instanceof Range) a.each(v => out.push(v)); else out.push(a); return out; };
  const sum = list => clean(list.reduce((a, b) => a + b, 0));
  const average = list => (list.length ? sum(list) / list.length : fail('div0'));
  function round(n, digits) {
    if (!Number.isFinite(n)) return n;
    const shifted = Number(Math.abs(n) + 'e' + digits);
    if (!Number.isFinite(shifted)) return n; // число уже записано с порядком
    return Math.sign(n) * Number(Math.round(shifted) + 'e' + -digits);
  }
  function cut(n, digits, up) {
    const shifted = clean(Number(Math.abs(n) + 'e' + digits));
    return Number.isFinite(shifted) ? Math.sign(n) * Number((up ? Math.ceil : Math.floor)(shifted) + 'e' + -digits) : n;
  }
  const whole = v => Math.trunc(num(v));
  /** Условие СЧЁТЕСЛИ и СУММЕСЛИ: 5, "&gt;10", "&lt;&gt;готово", "Ив*". */
  function matcher(rule) {
    rule = safe(rule);
    if (typeof rule !== 'string') return v => (rule === null ? v === null || v === '' : !(v instanceof CellError) && v !== null && rank(v) === rank(rule) && order(v, rule) === 0);
    const p = /^(<>|<=|>=|=|<|>)?([\s\S]*)$/.exec(rule), op = p[1] || '=', target = literal(parseInput(p[2]).v);
    if (typeof target === 'number') {
      return v => (typeof v === 'number' ? OPS[op](v, target) : op === '<>');
    }
    const word = p[2];
    if (op === '=' || op === '<>') {
      const pattern = new RegExp('^' + lower(word).replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/~([*?])|([*?])/g, (m, esc, wild) => (esc ? '\\' + esc : wild === '*' ? '[\\s\\S]*' : '[\\s\\S]')) + '$');
      const same = v => (v instanceof CellError ? false : pattern.test(v === null ? '' : lower(text(v))));
      return op === '=' ? same : v => !same(v);
    }
    return v => typeof v === 'string' && OPS[op](v, word);
  }
  const asRange = v => (v instanceof Range ? v : fail('value'));
  /** Номера ячеек, где выполнены все условия; диапазоны условий должны совпадать по размеру. */
  function matching(pairs) {
    if (pairs.length % 2) fail('parse');
    const tests = [];
    for (let i = 0; i < pairs.length; i += 2) tests.push([asRange(pairs[i]), matcher(pairs[i + 1])]);
    const first = tests[0][0], hits = [];
    if (tests.some(([r]) => r.rows !== first.rows || r.cols !== first.cols)) fail('value');
    for (let n = 0; n < first.size; n++) if (tests.every(([r, ok]) => ok(r.nth(n)))) hits.push(n);
    return hits;
  }
  const pick = (range, hits) => { const out = []; for (const n of hits) { const v = range.nth(n); if (v instanceof CellError) throw v; if (typeof v === 'number') out.push(v); } return out; };
  /** Диапазон суммирования берёт размер у диапазона условия: СУММЕСЛИ(A1:A9;"x";B1). */
  const resized = (range, like) => new Range(range.grid, range.r1, range.c1, range.r1 + like.rows - 1, range.c1 + like.cols - 1);
  function find(value, range, type) {
    value = safe(value);
    const list = range.cols === 1 || range.rows === 1 ? range.size : fail('na');
    if (type === 0) {
      const ok = typeof value === 'string' ? matcher(/^[<>=]/.test(value) ? '=' + value : value) : matcher(value);
      for (let n = 0; n < list; n++) if (ok(range.nth(n))) return n;
      return -1;
    }
    let best = -1;
    for (let n = 0; n < list; n++) {
      const v = range.nth(n);
      if (v === null || v instanceof CellError || rank(v) !== rank(value)) continue;
      const o = order(v, value);
      if (type > 0 ? o <= 0 : o >= 0) best = n; else break;
    }
    return best;
  }
  const day = v => { const n = num(v); return n >= 0 && n < 2958466 ? Math.floor(n) : fail('num'); };
  function addMonths(n, months, end) {
    const d = dateOf(n), y = d.getUTCFullYear(), m = d.getUTCMonth() + months + 1;
    const last = new Date(Date.UTC(y, end ? m + 0 : m, 0)).getUTCDate();
    return serial(y, m, end ? last : Math.min(d.getUTCDate(), last));
  }
  /** ТЕКСТ(число; "0,00") и ТЕКСТ(дата; "ДД.ММ.ГГГГ"). */
  function pattern(value, mask) {
    if (typeof value === 'string') return value;
    const n = num(value);
    if (/[дмгdmyчсhs]/i.test(mask.replace(/"[^"]*"/g, ''))) {
      const d = dateOf(n), long = (part, options) => new Intl.DateTimeFormat('ru-RU', { timeZone: 'UTC', ...options }).formatToParts(d).find(p => p.type === part).value;
      return mask.replace(/"([^"]*)"|([дd]{1,4}|[мm]{1,4}|[гy]{2,4}|[чh]{1,2}|:[мm]{2}|[сs]{1,2})/gi, (all, quoted, key) => {
        if (quoted !== undefined) return quoted;
        const k = key.toLowerCase(), size = k.length;
        if (k[0] === ':') return ':' + timeOf(n).slice(3);
        if ('дd'.includes(k[0])) return size > 3 ? long('weekday', { weekday: 'long' }) : size === 3 ? long('weekday', { weekday: 'short' }) : size === 2 ? pad(d.getUTCDate()) : String(d.getUTCDate());
        if ('мm'.includes(k[0])) return size > 3 ? long('month', { day: 'numeric', month: 'long' }) : size === 3 ? long('month', { month: 'short' }) : size === 2 ? pad(d.getUTCMonth() + 1) : String(d.getUTCMonth() + 1);
        if ('гy'.includes(k[0])) return size > 2 ? String(d.getUTCFullYear()) : pad(d.getUTCFullYear() % 100);
        if ('чh'.includes(k[0])) return size > 1 ? timeOf(n).slice(0, 2) : String(+timeOf(n).slice(0, 2));
        return '00';
      });
    }
    const p = /[#0](?:[#0 \u00a0]|,(?=[#0]{3}))*(?:[.,][#0]+)?/.exec(mask);
    if (!p) return mask;
    const dec = /[.,]([#0]+)$/.exec(p[0]), group = /[ \u00a0]/.test(p[0]) || /,[#0]{3}[.,]/.test(p[0]) || /#,##0$/.test(p[0]);
    const digits = /#,##0$/.test(p[0]) || !dec ? 0 : dec[1].length, scaled = mask.includes('%') ? n * 100 : n;
    const zeros = (digits ? p[0].slice(0, dec.index) : p[0]).replace(/[^0]/g, '').length; // «000» → 005
    const out = group ? grouped(scaled, digits) : round(scaled, digits).toFixed(digits).replace('.', ',').replace(/\d+/, d => d.padStart(zeros, '0'));
    return mask.slice(0, p.index) + out + mask.slice(p.index + p[0].length);
  }

  define('СУММ', 'SUM', 'число1; …', 'Складывает числа и диапазоны', (...a) => sum(numbers(a)), { min: 1, like: 0 });
  define('СРЗНАЧ', 'AVERAGE', 'число1; …', 'Среднее значение', (...a) => average(numbers(a)), { min: 1, like: 0 });
  define('МИН', 'MIN', 'число1; …', 'Наименьшее число', (...a) => numbers(a).reduce((x, y) => (x === null || y < x ? y : x), null) ?? 0, { min: 1, like: 0 });
  define('МАКС', 'MAX', 'число1; …', 'Наибольшее число', (...a) => numbers(a).reduce((x, y) => (x === null || y > x ? y : x), null) ?? 0, { min: 1, like: 0 });
  define('СЧЁТ', 'COUNT', 'значение1; …', 'Сколько ячеек с числами', (...a) => flat(a).filter(v => typeof v === 'number').length, { min: 1 });
  define('СЧЁТЗ', 'COUNTA', 'значение1; …', 'Сколько непустых ячеек', (...a) => flat(a).filter(v => v !== null).length, { min: 1 });
  define('СЧИТАТЬПУСТОТЫ', 'COUNTBLANK', 'диапазон', 'Сколько пустых ячеек', a => flat([asRange(a)]).filter(v => v === null || v === '').length);
  define('МЕДИАНА', 'MEDIAN', 'число1; …', 'Число посередине ряда', (...a) => { const n = numbers(a).sort((x, y) => x - y), h = n.length >> 1; return n.length ? (n.length % 2 ? n[h] : (n[h - 1] + n[h]) / 2) : fail('num'); }, { min: 1, like: 0 });
  define('ПРОИЗВЕД', 'PRODUCT', 'число1; …', 'Перемножает числа', (...a) => finite(numbers(a).reduce((x, y) => x * y, 1)), { min: 1 });

  define('ЕСЛИ', 'IF', 'условие; если да; [если нет]', 'Выбирает значение по условию', (a, g) => (bool(evaluate(a[0], g)) ? evaluate(a[1], g) : a[2] ? evaluate(a[2], g) : false), { lazy: true, like: 1 });
  define('ЕСЛИМН', 'IFS', 'условие1; значение1; …', 'Первое значение, условие которого выполнено', (a, g) => { for (let i = 0; i + 1 < a.length; i += 2) if (bool(evaluate(a[i], g))) return evaluate(a[i + 1], g); return fail('na'); }, { lazy: true, min: 2, like: 1, also: ['УСЛОВИЯ'] });
  define('ЕСЛИОШИБКА', 'IFERROR', 'значение; если ошибка', 'Заменяет ошибку на другое значение', (a, g) => { try { return safe(evaluate(a[0], g)); } catch (e) { if (!(e instanceof CellError)) throw e; return evaluate(a[1], g); } }, { lazy: true, like: 0 });
  define('И', 'AND', 'условие1; …', 'Истина, если выполнены все условия', (...a) => flat(a).filter(v => v !== null).every(bool), { min: 1 });
  define('ИЛИ', 'OR', 'условие1; …', 'Истина, если выполнено хотя бы одно', (...a) => flat(a).filter(v => v !== null).some(bool), { min: 1 });
  define('НЕ', 'NOT', 'условие', 'Меняет истину на ложь', a => !bool(a));

  define('СУММЕСЛИ', 'SUMIF', 'диапазон; условие; [что складывать]', 'Складывает ячейки по условию', (r, rule, s) => { r = asRange(r); return sum(pick(s ? resized(asRange(s), r) : r, matching([r, rule]))); }, { like: 2 });
  define('СУММЕСЛИМН', 'SUMIFS', 'что складывать; диапазон1; условие1; …', 'Складывает по нескольким условиям', (s, ...a) => sum(pick(resized(asRange(s), asRange(a[0])), matching(a))), { min: 3, like: 0 });
  define('СЧЁТЕСЛИ', 'COUNTIF', 'диапазон; условие', 'Считает ячейки по условию', (r, rule) => matching([r, rule]).length);
  define('СЧЁТЕСЛИМН', 'COUNTIFS', 'диапазон1; условие1; …', 'Считает по нескольким условиям', (...a) => matching(a).length, { min: 2 });
  define('СРЗНАЧЕСЛИ', 'AVERAGEIF', 'диапазон; условие; [что усреднять]', 'Среднее по условию', (r, rule, s) => { r = asRange(r); return average(pick(s ? resized(asRange(s), r) : r, matching([r, rule]))); }, { like: 2 });
  define('СРЗНАЧЕСЛИМН', 'AVERAGEIFS', 'что усреднять; диапазон1; условие1; …', 'Среднее по нескольким условиям', (s, ...a) => average(pick(resized(asRange(s), asRange(a[0])), matching(a))), { min: 3, like: 0 });

  define('ОКРУГЛ', 'ROUND', 'число; [знаков]', 'Округляет до нужного числа знаков', (n, d) => round(num(n), d === undefined ? 0 : whole(d)), { like: 0 });
  define('ОКРУГЛВВЕРХ', 'ROUNDUP', 'число; [знаков]', 'Округляет в большую сторону', (n, d) => cut(num(n), d === undefined ? 0 : whole(d), true), { like: 0 });
  define('ОКРУГЛВНИЗ', 'ROUNDDOWN', 'число; [знаков]', 'Округляет в меньшую сторону', (n, d) => cut(num(n), d === undefined ? 0 : whole(d)), { like: 0 });
  define('ЦЕЛОЕ', 'INT', 'число', 'Целое число не больше данного', n => Math.floor(clean(num(n))));
  define('ОТБР', 'TRUNC', 'число; [знаков]', 'Отбрасывает лишние знаки', (n, d) => cut(num(n), d === undefined ? 0 : whole(d)));
  define('ОСТАТ', 'MOD', 'число; делитель', 'Остаток от деления', (a, b) => { const x = num(a), y = num(b); return y === 0 ? fail('div0') : clean(x - y * Math.floor(x / y)); });
  define('ABS', 'ABS', 'число', 'Число без знака', n => Math.abs(num(n)), { like: 0 });
  define('КОРЕНЬ', 'SQRT', 'число', 'Квадратный корень', n => (num(n) < 0 ? fail('num') : Math.sqrt(num(n))));
  define('СТЕПЕНЬ', 'POWER', 'число; степень', 'Возводит в степень', (a, b) => finite(Math.pow(num(a), num(b))));
  define('ЗНАК', 'SIGN', 'число', '1, 0 или -1', n => Math.sign(num(n)));
  define('ПИ', 'PI', '', 'Число π', () => Math.PI);
  define('EXP', 'EXP', 'степень', 'Число e в степени', n => finite(Math.exp(num(n))));
  define('LN', 'LN', 'число', 'Натуральный логарифм', n => (num(n) > 0 ? Math.log(num(n)) : fail('num')));
  define('LOG10', 'LOG10', 'число', 'Десятичный логарифм', n => (num(n) > 0 ? Math.log10(num(n)) : fail('num')));

  define('ВПР', 'VLOOKUP', 'что искать; таблица; номер столбца; [неточно]', 'Ищет в первом столбце и берёт значение из нужного', (v, t, c, near) => {
    t = asRange(t);
    const col = whole(c);
    if (col < 1) fail('value');
    if (col > t.cols) fail('ref');
    const at = find(v, new Range(t.grid, t.r1, t.c1, t.r2, t.c1), near !== undefined && bool(near) ? 1 : 0);
    return at < 0 ? fail('na') : safe(t.at(at, col - 1));
  });
  define('ПРОСМОТРX', 'XLOOKUP', 'что искать; где искать; что вернуть; [если нет]', 'Ищет значение и берёт соответствующее из другого диапазона', (v, where, from, none) => {
    where = asRange(where); from = asRange(from);
    if (where.size !== from.size) fail('value');
    const at = find(v, where, 0);
    return at < 0 ? (none === undefined ? fail('na') : safe(none)) : safe(from.nth(at));
  }, { also: ['ПРОСМОТРХ'] });
  define('ИНДЕКС', 'INDEX', 'диапазон; строка; [столбец]', 'Значение по номеру строки и столбца', (t, r, c) => {
    t = asRange(t);
    let i = whole(r), j = c === undefined ? 1 : whole(c);
    if (c === undefined && t.rows === 1) { j = i; i = 1; }
    return i < 1 || j < 1 || i > t.rows || j > t.cols ? fail('ref') : safe(t.at(i - 1, j - 1));
  });
  define('ПОИСКПОЗ', 'MATCH', 'что искать; диапазон; [тип]', 'Номер найденной ячейки в диапазоне', (v, r, type) => { const at = find(v, asRange(r), type === undefined ? 0 : Math.sign(whole(type))); return at < 0 ? fail('na') : at + 1; });

  define('СЕГОДНЯ', 'TODAY', '', 'Сегодняшняя дата', today, { date: 'd' });
  define('ТДАТА', 'NOW', '', 'Дата и время сейчас', now, { date: 'dt' });
  define('ДАТА', 'DATE', 'год; месяц; день', 'Собирает дату из чисел', (y, m, d) => { const n = serial(whole(y), whole(m), whole(d)); return n >= 0 && n < 2958466 ? n : fail('num'); }, { date: 'd' });
  define('ГОД', 'YEAR', 'дата', 'Год из даты', d => dateOf(day(d)).getUTCFullYear());
  define('МЕСЯЦ', 'MONTH', 'дата', 'Месяц числом', d => dateOf(day(d)).getUTCMonth() + 1);
  define('ДЕНЬ', 'DAY', 'дата', 'День месяца', d => dateOf(day(d)).getUTCDate());
  define('ДЕНЬНЕД', 'WEEKDAY', 'дата; [тип]', 'День недели: 1 — понедельник (тип 1: 1 — воскресенье)', (d, type) => { const w = dateOf(day(d)).getUTCDay(); return type !== undefined && whole(type) === 1 ? w + 1 : (w + 6) % 7 + 1; });
  define('ДНИ', 'DAYS', 'конец; начало', 'Сколько дней между датами', (a, b) => day(a) - day(b));
  define('РАЗНДАТ', 'DATEDIF', 'начало; конец; "y", "m" или "d"', 'Полных лет, месяцев или дней', (a, b, unit) => {
    const from = day(a), to = day(b), u = lower(text(unit));
    if (from > to) fail('num');
    if (u === 'd') return to - from;
    const x = dateOf(from), y = dateOf(to);
    const months = (y.getUTCFullYear() - x.getUTCFullYear()) * 12 + y.getUTCMonth() - x.getUTCMonth() - (y.getUTCDate() < x.getUTCDate() ? 1 : 0);
    return u === 'm' ? months : u === 'y' ? Math.floor(months / 12) : fail('num');
  });
  define('ДАТАМЕС', 'EDATE', 'дата; месяцев', 'Дата через несколько месяцев', (d, m) => addMonths(day(d), whole(m)), { date: 'd' });
  define('КОНМЕСЯЦА', 'EOMONTH', 'дата; месяцев', 'Последний день месяца', (d, m) => addMonths(day(d), whole(m), true), { date: 'd' });
  define('ЧИСТРАБДНИ', 'NETWORKDAYS', 'начало; конец; [праздники]', 'Рабочие дни без суббот и воскресений', (a, b, off) => {
    const from = day(a), to = day(b), free = new Set(off === undefined ? [] : numbers([off]).map(Math.floor));
    if (Math.abs(to - from) > 40000) fail('num');
    let n = 0;
    for (let d = Math.min(from, to); d <= Math.max(from, to); d++) if (dateOf(d).getUTCDay() % 6 && !free.has(d)) n++;
    return from <= to ? n : -n;
  });

  define('СЦЕПИТЬ', 'CONCATENATE', 'текст1; …', 'Соединяет тексты', (...a) => a.map(text).join(''), { min: 1 });
  define('СЦЕП', 'CONCAT', 'текст1; …', 'Соединяет тексты и диапазоны', (...a) => flat(a).map(text).join(''), { min: 1 });
  define('ОБЪЕДИНИТЬ', 'TEXTJOIN', 'разделитель; пропускать пустые; текст1; …', 'Соединяет тексты через разделитель', (glue, skip, ...a) => { const list = flat(a).map(text); return (bool(skip) ? list.filter(Boolean) : list).join(text(glue)); }, { min: 3 });
  define('ЛЕВСИМВ', 'LEFT', 'текст; [сколько]', 'Первые символы текста', (t, n) => text(t).slice(0, n === undefined ? 1 : Math.max(0, whole(n))));
  define('ПРАВСИМВ', 'RIGHT', 'текст; [сколько]', 'Последние символы текста', (t, n) => { const s = text(t), k = n === undefined ? 1 : whole(n); return k > 0 ? s.slice(-k) : ''; });
  define('ПСТР', 'MID', 'текст; начало; сколько', 'Часть текста', (t, from, n) => (whole(from) < 1 ? fail('value') : text(t).substr(whole(from) - 1, Math.max(0, whole(n)))));
  define('ДЛСТР', 'LEN', 'текст', 'Длина текста', t => text(t).length);
  define('ПРОПИСН', 'UPPER', 'текст', 'ВСЕ БУКВЫ ЗАГЛАВНЫЕ', t => text(t).toLocaleUpperCase('ru'));
  define('СТРОЧН', 'LOWER', 'текст', 'все буквы строчные', t => lower(text(t)));
  define('ПРОПНАЧ', 'PROPER', 'текст', 'Каждое Слово С Заглавной', t => lower(text(t)).replace(/(^|[^a-zа-яё])([a-zа-яё])/gi, (m, a, b) => a + b.toLocaleUpperCase('ru')));
  define('СЖПРОБЕЛЫ', 'TRIM', 'текст', 'Убирает лишние пробелы', t => text(t).trim().replace(/\s+/g, ' '));
  define('ПОДСТАВИТЬ', 'SUBSTITUTE', 'текст; что; на что', 'Заменяет часть текста', (t, a, b) => (text(a) === '' ? text(t) : text(t).split(text(a)).join(text(b))));
  define('НАЙТИ', 'FIND', 'что; где; [с какого]', 'Место текста внутри другого, с учётом регистра', (a, b, from) => { const at = text(b).indexOf(text(a), from === undefined ? 0 : whole(from) - 1); return at < 0 ? fail('value') : at + 1; });
  define('ПОИСК', 'SEARCH', 'что; где; [с какого]', 'То же без учёта регистра', (a, b, from) => { const at = lower(text(b)).indexOf(lower(text(a)), from === undefined ? 0 : whole(from) - 1); return at < 0 ? fail('value') : at + 1; });
  define('ТЕКСТ', 'TEXT', 'значение; "формат"', 'Число или дата текстом: "0,00", "ДД.ММ.ГГГГ"', (v, f) => pattern(safe(v), text(f)));
  define('ЗНАЧЕН', 'VALUE', 'текст', 'Число из текста', num);
  define('ПОВТОР', 'REPT', 'текст; раз', 'Повторяет текст', (t, n) => { const s = text(t), k = whole(n); return k < 0 || s.length * k > 2000 ? fail('value') : s.repeat(k); });
  define('ЕПУСТО', 'ISBLANK', 'ячейка', 'Истина, если ячейка пустая', v => single(v) === null);
  define('ЕЧИСЛО', 'ISNUMBER', 'значение', 'Истина, если это число', v => typeof single(v) === 'number');
  define('ЕТЕКСТ', 'ISTEXT', 'значение', 'Истина, если это текст', v => typeof single(v) === 'string');
  define('ЕОШИБКА', 'ISERROR', 'значение', 'Истина, если в ячейке ошибка', (a, g) => { try { safe(evaluate(a[0], g)); return false; } catch (e) { if (!(e instanceof CellError)) throw e; return true; } }, { lazy: true });

  // ---------- Таблица: строки и столбцы с постоянными номерами, ячейки, расчёт ----------
  class Grid {
    constructor() { this.rows = []; this.cols = []; this.fr = 0; this.fc = 0; this.cells = new Map(); this.ver = 1; this.reindex(); }

    /** cols — [[номер, ширина], …] */
    setLayout(layout) {
      this.rows = layout.rows.slice(); this.cols = layout.cols.map(c => c.slice());
      this.fr = layout.fr || 0; this.fc = layout.fc || 0;
      this.reindex();
    }
    layout() { return { rows: this.rows, cols: this.cols, fr: this.fr, fc: this.fc }; }
    reindex() {
      this.rowAt = new Map(this.rows.map((id, i) => [id, i]));
      this.colAt = new Map(this.cols.map((c, i) => [c[0], i]));
      this.fr = Math.min(this.fr, this.rows.length); this.fc = Math.min(this.fc, this.cols.length);
      for (const id of [...this.cells.keys()]) if (!this.rowAt.has(id)) this.cells.delete(id);
      this.touch();
    }
    touch() { this.ver++; this.used = null; }

    cell(r, c) { const row = this.cells.get(r); return row && row.get(c); }
    set(r, c, v, s) {
      let row = this.cells.get(r);
      if (v === '' && s === '') { if (row) { row.delete(c); if (!row.size) this.cells.delete(r); } }
      else {
        if (!row) this.cells.set(r, row = new Map());
        row.set(c, { r, c, v, s, lit: v[0] === '=' ? undefined : literal(v), ver: 0, val: null, busy: false });
      }
      this.touch();
    }
    /** Последняя занятая строка и столбец (по порядку), -1 — таблица пустая. */
    extent() {
      if (this.used) return this.used;
      let r = -1, c = -1, count = 0;
      for (const [id, row] of this.cells) for (const x of row.values()) {
        count++;
        if (x.v === '' || !this.colAt.has(x.c)) continue;
        r = Math.max(r, this.rowAt.get(id)); c = Math.max(c, this.colAt.get(x.c));
      }
      return (this.used = { r, c, count });
    }

    /** Значение по порядковым номерам. */
    at(i, j) { return i < 0 || j < 0 || i >= this.rows.length || j >= this.cols.length ? null : this.value(this.rows[i], this.cols[j][0]); }
    value(r, c) {
      const x = this.cell(r, c);
      if (!x) return null;
      if (x.lit !== undefined) return x.lit;
      if (x.ver !== this.ver) this.solve(x);
      return x.val;
    }
    /** Сначала считаем то, от чего зависит ячейка; своя очередь вместо рекурсии — длинные цепочки не переполняют стек. */
    solve(first) {
      const stack = [first];
      while (stack.length) {
        const x = stack[stack.length - 1];
        if (x.ver === this.ver && !x.busy) { stack.pop(); continue; }
        const p = parse(x.v);
        if (!x.busy) {
          x.busy = true; x.ver = this.ver; x.val = E.loop; // кто сошлётся обратно, пока считаем, увидит цикл
          const before = stack.length;
          const add = d => { if (d && d.lit === undefined && d.ver !== this.ver) stack.push(d); };
          for (const ref of p.refs) add(this.cell(ref.r, ref.c));
          for (const node of p.ranges) {
            const range = this.range(node);
            if (range) for (let i = range.r1; i <= range.r2; i++) {
              const row = this.cells.get(this.rows[i]);
              if (row) for (let j = range.c1; j <= range.c2; j++) add(row.get(this.cols[j][0]));
            }
          }
          if (stack.length > before) continue;
        }
        try {
          const v = single(evaluate(p.ast, this));
          x.val = v === null ? 0 : typeof v === 'number' ? finite(v) : v;
        } catch (e) {
          if (!(e instanceof CellError)) throw e;
          x.val = e;
        }
        x.busy = false;
        stack.pop();
      }
    }
    range(node) {
      const c1 = this.colAt.get(node.a.c), c2 = this.colAt.get(node.b.c);
      if (c1 === undefined || c2 === undefined) return null;
      if (node.a.k === 'col') return new Range(this, 0, c1, Math.max(0, this.extent().r), c2);
      const r1 = this.rowAt.get(node.a.r), r2 = this.rowAt.get(node.b.r);
      return r1 === undefined || r2 === undefined ? null : new Range(this, r1, c1, r2, c2);
    }

    // ----- Адреса -----
    id(i, j, absCol, absRow) {
      const col = this.cols[j], row = this.rows[i];
      return col && (i === null || row) ? '{' + (absCol ? '$' : '') + 'c' + col[0] + (i === null ? '' : (absRow ? '$' : '') + 'r' + row) + '}' : '{!}';
    }
    /** «=B5*2» → «={c2r5}*2». shift — сдвиг относительных адресов при вставке и заполнении. */
    toStored(src, dr = 0, dc = 0) {
      const move = (i, abs, d) => (abs ? i : i + d);
      return rebuild(src, tok => {
        const m = tok.m;
        if (tok.t === 'ref') return this.id(move(m[4] - 1, m[3], dr), move(colIndex(m[2]), m[1], dc), m[1], m[3]);
        if (tok.t === 'cols') return this.id(null, move(colIndex(m[2]), m[1], dc), m[1]) + ':' + this.id(null, move(colIndex(m[4]), m[3], dc), m[3]);
        if (tok.t === 'num') return tok.text;
        if (tok.t === 'sep') return ';';
        if (tok.t === 'name') return m[0].toUpperCase();
        if (tok.t === 'err') return '{!}';
      });
    }
    toShown(src) {
      return rebuild(src, tok => {
        const m = tok.m;
        if (tok.t === 'num') return tok.comma ? tok.text.replace('.', ',') : tok.text;
        if (tok.t !== 'id') return;
        const j = this.colAt.get(+m[2]), i = m[4] === undefined ? 0 : this.rowAt.get(+m[4]);
        if (j === undefined || i === undefined) return ERR_TEXT.ref;
        return m[1] + colName(j) + (m[4] === undefined ? '' : m[3] + (i + 1));
      });
    }
    /** Та же формула в другой ячейке: относительные адреса сдвигаются. */
    shifted(src, dr, dc) { return dr || dc ? this.toStored(this.toShown(src), dr, dc) : src; }
    editText(x, f) { return !x ? '' : x.v[0] === '=' ? this.toShown(x.v) : editText(x.v, f); }

    /** Формат для новой формулы: сумма рублей — рубли, дата плюс дни — дата. fmt(r, c) — формат ячейки. */
    guess(node, fmt) {
      if (node.k === 'ref') return fmt(node.r, node.c);
      if (node.k === 'range') { const r = this.range(node); return r && r.rows ? fmt(this.rows[r.r1], this.cols[r.c1][0]) || fmt(this.rows[r.r2], this.cols[r.c1][0]) : ''; }
      if (node.k === 'un') return this.guess(node.x, fmt);
      if (node.k === 'fn') {
        if (node.def.date) return node.def.date;
        const like = node.def.like, arg = like === undefined ? null : node.args[like] || node.args[0];
        return arg ? this.guess(arg, fmt) : '';
      }
      if (node.k !== 'bin' || !'+-*/'.includes(node.op)) return '';
      const a = this.guess(node.a, fmt), b = this.guess(node.b, fmt), dates = f => f[0] === 'd';
      if (dates(a) || dates(b)) return node.op === '-' && dates(a) && dates(b) ? '' : '+-'.includes(node.op) ? a && dates(a) ? a : b : '';
      if (node.op === '/') return a[0] === 'm' && b[0] === 'm' ? '' : a;
      return a[0] === 'm' || !b ? a : b[0] === 'm' || !a ? b : a;
    }
  }

  /**
   * Меняет ссылки в хранимой формуле. one(a) — одиночная, pair(a, b) — края диапазона; a = {c, r, absCol, absRow}, r === null — целый столбец.
   * Ответ: новые {c, r} (для pair — их пара), null — ссылки больше нет, undefined — оставить как есть.
   */
  function rewrite(src, one, pair) {
    const toks = lex(src).filter(t => t.t !== 'space'), next = new Map();
    const ref = t => ({ c: +t.m[2], r: t.m[4] === undefined ? null : +t.m[4], absCol: t.m[1], absRow: t.m[3] });
    const put = (t, a) => { if (a !== undefined) next.set(t.s, a ? '{' + t.m[1] + 'c' + a.c + (a.r === null ? '' : t.m[3] + 'r' + a.r) + '}' : '{!}'); };
    for (let i = 0; i < toks.length; i++) {
      const t = toks[i], colon = toks[i + 1], u = toks[i + 2];
      if (t.t !== 'id') continue;
      if (colon && u && colon.t === 'op' && colon.m[0] === ':' && u.t === 'id') {
        i += 2;
        if (t.m[2] === undefined || u.m[2] === undefined) continue;
        const both = pair(ref(t), ref(u));
        if (both !== undefined) { put(t, both && both[0]); put(u, both && both[1]); }
      } else if (t.m[2] !== undefined) put(t, one(ref(t)));
    }
    return next.size ? rebuild(src, t => next.get(t.s)) : src;
  }

  // ---------- Оформление ячейки: «b;i;ac;fm2₽;cred;gyellow» ----------
  const COLORS = ['red', 'orange', 'yellow', 'green', 'blue', 'violet', 'gray'];
  const styles = new Map();
  /** → {b, i, s, w: перенос по словам, a: l|c|r, f: формат, c: цвет текста, g: заливка} */
  function parseStyle(src) {
    let hit = styles.get(src);
    if (hit) return hit;
    hit = { b: false, i: false, s: false, w: false, a: '', f: '', c: '', g: '' };
    for (const part of (src || '').split(';')) {
      const key = part[0], rest = part.slice(1);
      if ('bisw'.includes(key) && !rest) hit[key] = true;
      else if (key === 'a' && /^[lcr]$/.test(rest)) hit.a = rest;
      else if (key === 'f' && /^(?:[np]\d|m\d.{1,4}|dt?|t|x)$/.test(rest)) hit.f = rest;
      else if ((key === 'c' || key === 'g') && COLORS.includes(rest)) hit[key] = rest;
    }
    if (styles.size > 2000) styles.clear();
    styles.set(src, hit);
    return hit;
  }
  const styleText = o => [o.b && 'b', o.i && 'i', o.s && 's', o.w && 'w', o.a && 'a' + o.a, o.f && 'f' + o.f, o.c && 'c' + o.c, o.g && 'g' + o.g].filter(Boolean).join(';');

  // ---------- Изменения строк и столбцов: одинаково здесь и на сервере (SheetLayout.cs) ----------
  // ['ir', перед какой строкой (0 — в конец), [номера]]   ['ic', перед каким столбцом, [[номер, ширина]]]
  // ['dr', [номера]]  ['dc', [номера]]  ['w', столбец, ширина]  ['fz', строк, столбцов]  ['or', [номера строк в новом порядке]]
  function applyOp(grid, op) {
    const [kind, a, b] = op;
    if (kind === 'ir') {
      const fresh = b.filter(id => !grid.rowAt.has(id)), at = grid.rowAt.get(a) ?? grid.rows.length;
      grid.rows.splice(at, 0, ...fresh);
      if (at < grid.fr) grid.fr += fresh.length;
    } else if (kind === 'ic') {
      const fresh = b.filter(c => !grid.colAt.has(c[0])), at = grid.colAt.get(a) ?? grid.cols.length;
      grid.cols.splice(at, 0, ...fresh.map(c => c.slice()));
      if (at < grid.fc) grid.fc += fresh.length;
    } else if (kind === 'dr') {
      const gone = new Set(a);
      grid.fr -= grid.rows.slice(0, grid.fr).filter(id => gone.has(id)).length;
      grid.rows = grid.rows.filter(id => !gone.has(id));
    } else if (kind === 'dc') {
      const gone = new Set(a);
      grid.fc -= grid.cols.slice(0, grid.fc).filter(c => gone.has(c[0])).length;
      grid.cols = grid.cols.filter(c => !gone.has(c[0]));
      for (const row of grid.cells.values()) for (const id of a) row.delete(id);
    } else if (kind === 'w') {
      const c = grid.cols[grid.colAt.get(a)];
      if (c) c[1] = b;
    } else if (kind === 'fz') { grid.fr = a; grid.fc = b; }
    else if (kind === 'or') {
      const ids = a.filter(id => grid.rowAt.has(id)), places = ids.map(id => grid.rowAt.get(id)).sort((x, y) => x - y);
      ids.forEach((id, i) => { grid.rows[places[i]] = id; });
    }
    grid.reindex();
  }
  /** Сумма порядка строк и столбцов — та же, что SheetLayout.Checksum на сервере. */
  function checksum(grid) {
    let h = 2166136261 | 0;
    const mix = v => { h = Math.imul(h ^ v, 16777619); };
    mix(grid.rows.length);
    for (const id of grid.rows) mix(id);
    for (const [id, width] of grid.cols) { mix(id); mix(width); }
    mix(grid.fr); mix(grid.fc);
    return h;
  }

  const api = {
    Grid, CellError, ERR_HINT, FUNCTIONS: LIST, COLORS, applyOp, checksum, rewrite, parse, parseInput, parseNumber, parseStyle, styleText, literal, asText, tidy,
    format, plain, editText, colName, colIndex, serial, dateOf, dateText, clean, order, lookup: name => FUNCTIONS.get(name.toUpperCase().replace(/Ё/g, 'Е')), lex, rebuild
  };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.CTSheet = api;
})(typeof window === 'undefined' ? globalThis : window);
