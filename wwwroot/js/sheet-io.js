// Таблицы: обмен с Excel и CSV и готовые шаблоны. Всё происходит в браузере: файл на сервер не отправляется.
(function (root) {
  'use strict';
  const node = typeof module !== 'undefined' && module.exports;
  const F = node ? require('./sheet-model.js') : root.CTSheet;
  const L = F.LIMITS;

  // ---------- Текст: буфер обмена и CSV ----------
  /** Разбирает текст с разделителем; кавычки — как в Excel. */
  function parseText(text, sep) {
    const rows = [];
    let line = [], cell = '', quoted = false;
    text = text.replace(/\r\n?/g, '\n');
    if (text.endsWith('\n')) text = text.slice(0, -1);
    for (let i = 0; i < text.length; i++) {
      const ch = text[i];
      if (quoted) {
        if (ch !== '"') cell += ch;
        else if (text[i + 1] === '"') { cell += '"'; i++; }
        else quoted = false;
      } else if (ch === '"' && cell === '') quoted = true;
      else if (ch === sep) { line.push(cell); cell = ''; }
      else if (ch === '\n') { line.push(cell); rows.push(line); line = []; cell = ''; }
      else cell += ch;
    }
    line.push(cell); rows.push(line);
    return rows;
  }
  const quote = (t, sep) => (t.includes(sep) || /["\n]/.test(t) ? '"' + t.replace(/"/g, '""') + '"' : t);
  /** Текст, похожий на формулу, Excel выполнил бы. С апострофом он остаётся текстом. */
  const risky = v => typeof v === 'string' && /^[=@]|^[+-].*[(|!]/.test(v);
  /** Прямоугольник таблицы текстом: значения без пробелов в числах, чтобы Excel понял их как числа. */
  function toText(m, a, sep) {
    const lines = [];
    for (let i = a.r1; i <= a.r2; i++) {
      const line = [];
      for (let j = a.c1; j <= a.c2; j++) { const v = m.g.at(i, j); line.push(quote((risky(v) ? "'" : '') + F.plain(v, F.parseStyle(m.style(i, j)).f), sep)); }
      lines.push(line.join(sep));
    }
    return lines.join('\n');
  }
  function decode(bytes) {
    if (bytes[0] === 0xff && bytes[1] === 0xfe) return new TextDecoder('utf-16le').decode(bytes);
    try { return new TextDecoder('utf-8', { fatal: true }).decode(bytes); }
    catch { return new TextDecoder('windows-1251').decode(bytes); } // так сохраняет русский Excel
  }
  function readCsv(text) {
    const head = text.split('\n', 5).join('\n'), count = ch => head.split(ch).length;
    const sep = ['\t', ';', ','].reduce((best, ch) => (count(ch) > count(best) ? ch : best), ';');
    const rows = parseText(text, sep), width = Math.max(...rows.map(r => r.length));
    if (!text.trim()) throw new Error('В файле нет данных');
    const m = blank(rows.length, Math.min(width, L.cols)), done = m.pasteText(rows, 0, 0);
    m.apply({ ops: [], cells: done.cells });
    fit(m);
    return m;
  }

  // ---------- Zip ----------
  const pipe = async (bytes, stream) => new Uint8Array(await new Response(new Blob([bytes]).stream().pipeThrough(stream)).arrayBuffer());
  /** → функция «дай файл из архива»: байты или null. */
  function unzip(bytes) {
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength), files = new Map();
    let end = bytes.length - 22;
    while (end >= 0 && view.getUint32(end, true) !== 0x06054b50) end--;
    if (end < 0) throw new Error('Это не файл Excel (.xlsx)');
    for (let n = view.getUint16(end + 10, true), at = view.getUint32(end + 16, true); n > 0 && view.getUint32(at, true) === 0x02014b50; n--) {
      const [names, extra, note] = [28, 30, 32].map(o => view.getUint16(at + o, true));
      const name = new TextDecoder().decode(bytes.subarray(at + 46, at + 46 + names)).replace(/\\/g, '/');
      files.set(name.toLowerCase(), { method: view.getUint16(at + 10, true), size: view.getUint32(at + 20, true), full: view.getUint32(at + 24, true), at: view.getUint32(at + 42, true) });
      at += 46 + names + extra + note;
    }
    return async name => {
      const f = files.get(name.toLowerCase());
      if (!f) return null;
      if (f.full > 80e6) throw new Error('Файл слишком большой');
      const from = f.at + 30 + view.getUint16(f.at + 26, true) + view.getUint16(f.at + 28, true), data = bytes.subarray(from, from + f.size);
      return f.method === 0 ? data : pipe(data, new DecompressionStream('deflate-raw'));
    };
  }
  let crcTable = null;
  function crc32(bytes) {
    crcTable ||= Uint32Array.from({ length: 256 }, (_, n) => { for (let k = 0; k < 8; k++) n = n & 1 ? 0xedb88320 ^ (n >>> 1) : n >>> 1; return n; });
    let c = 0xffffffff;
    for (const b of bytes) c = crcTable[(c ^ b) & 255] ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  }
  async function zip(files) {
    const parts = [], central = [], text = new TextEncoder();
    let offset = 0;
    for (const [name, body] of files) {
      const raw = text.encode(body), data = await pipe(raw, new CompressionStream('deflate-raw')), path = text.encode(name);
      const head = new DataView(new ArrayBuffer(26)); // общая часть локального и центрального заголовков
      head.setUint16(0, 20, true); head.setUint16(2, 0x800, true); head.setUint16(4, 8, true); head.setUint32(6, 0x00210000, true);
      head.setUint32(10, crc32(raw), true); head.setUint32(14, data.length, true); head.setUint32(18, raw.length, true); head.setUint16(22, path.length, true);
      const tail = new DataView(new ArrayBuffer(14));
      tail.setUint32(10, offset, true);
      parts.push(new Uint8Array([0x50, 0x4b, 3, 4]), new Uint8Array(head.buffer), path, data);
      central.push(new Uint8Array([0x50, 0x4b, 1, 2, 20, 0]), new Uint8Array(head.buffer), new Uint8Array(tail.buffer), path);
      offset += 30 + path.length + data.length;
    }
    const size = central.reduce((n, p) => n + p.length, 0), end = new DataView(new ArrayBuffer(22));
    end.setUint32(0, 0x06054b50, true); end.setUint16(8, files.length, true); end.setUint16(10, files.length, true); end.setUint32(12, size, true); end.setUint32(16, offset, true);
    return new Blob([...parts, ...central, new Uint8Array(end.buffer)], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' });
  }

  // ---------- Формулы Excel ----------
  // В файле имена функций английские, а у трёх функций без последнего аргумента другой смысл: дописываем его явно.
  const SOFT = { VLOOKUP: [3, 'FALSE', 'ИСТИНА'], MATCH: [2, '0', '1'], WEEKDAY: [1, '2', '1'] };
  const NEW = new Set(['XLOOKUP', 'IFS', 'TEXTJOIN', 'CONCAT', 'DAYS']);
  function convert(src, excel, address) {
    const toks = F.lex(src).filter(t => t.t !== 'space'), frames = [];
    let i = -1;
    return F.rebuild(src, tok => {
      if (tok.t === 'space') return undefined;
      const prev = toks[i++], next = toks[i + 1], top = frames[frames.length - 1];
      if (tok.t === 'id') return address ? address(tok) : undefined;
      if (tok.t === 'open') { frames.push({ def: prev && prev.t === 'name' ? F.lookup(prev.m[0]) : null, n: 1 }); return undefined; }
      if (tok.t === 'sep') { if (top) top.n++; return excel ? ',' : ';'; }
      if (tok.t === 'close') {
        const soft = frames.pop(), rule = soft && soft.def && SOFT[soft.def.en];
        return rule && rule[0] === soft.n ? (excel ? ',' + rule[1] : ';' + rule[2]) + ')' : undefined;
      }
      if (tok.t !== 'name') return undefined;
      if (!next || next.t !== 'open') return excel ? tok.m[0].replace(/^ИСТИНА$/i, 'TRUE').replace(/^ЛОЖЬ$/i, 'FALSE') : tok.m[0].replace(/^TRUE$/i, 'ИСТИНА').replace(/^FALSE$/i, 'ЛОЖЬ');
      const def = F.lookup(tok.m[0]);
      return !def ? undefined : excel ? (NEW.has(def.en) ? '_xlfn.' : '') + def.en : def.ru;
    });
  }
  /** Есть ли в формуле то, чего мы не умеем считать. */
  const unknown = n => !!n && (n.k === 'err' || [n.a, n.b, n.x, ...(n.args || [])].some(x => x && x.k && unknown(x)));
  function fromExcel(g, text, dr, dc) {
    if (/!|\[/.test(text.replace(/"[^"]*"/g, ''))) return null; // другие листы и файлы
    const v = convert(g.toStored('=' + text.replace(/_xlfn\.|_xlws\./g, ''), dr, dc), false);
    return unknown(F.parse(v).ast) ? null : v;
  }

  // ---------- Чтение .xlsx ----------
  const SYMBOLS = [['₽', /₽|руб|р\.|\bRUB\b/i], ['€', /€|EUR/], ['£', /£|GBP/], ['₴', /₴|грн|UAH/], ['₸', /₸|KZT/], ['¥', /¥|CNY|JPY/], ['$', /\$(?!-)|USD/]];
  /** Код формата Excel → наш формат; 'time' — только время. */
  function readFormat(id, code) {
    if (id === 14 || id === 15 || id === 16 || id === 17) return 'd';
    if (id === 22) return 'dt';
    if ((id >= 18 && id <= 21) || (id >= 45 && id <= 47)) return 'time';
    if (id === 49) return 't';
    code = { 1: '0', 2: '0.00', 3: '#,##0', 4: '#,##0.00', 9: '0%', 10: '0.00%', 37: '#,##0', 38: '#,##0', 39: '#,##0.00', 40: '#,##0.00' }[id] || code || '';
    if (code.includes('☑')) return 'x';
    code = code.split(';')[0];
    const money = SYMBOLS.find(s => s[1].test(code.replace(/\[\$-[^\]]*\]/g, ''))), bare = code.replace(/"[^"]*"|\[[^\]]*\]|\\.|_.|\*./g, '');
    const digits = Math.min(4, (/[.](0+)/.exec(bare) || ['', ''])[1].length);
    if (/[ymdhs]/i.test(bare) && !/general/i.test(bare)) return /[yd]/i.test(bare) ? (/h/i.test(bare) ? 'dt' : 'd') : /h|s/i.test(bare) ? 'time' : 'd';
    if (bare.includes('%')) return 'p' + digits;
    if (money && /[0#]/.test(bare)) return 'm' + digits + money[0];
    if (bare === '@') return 't';
    return /,/.test(bare) || digits ? 'n' + digits : '';
  }
  /** Ближайший из наших цветов; серые, чёрный и белый для текста — обычный цвет. */
  function nearest(rgb, fill) {
    if (!rgb) return '';
    const [r, g, b] = rgb.match(/../g).map(x => parseInt(x, 16) / 255), max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
    if (d < 0.06) return fill && max < 0.97 ? 'gray' : '';
    const h = ((max === r ? ((g - b) / d + 6) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4) * 60);
    return h < 14 || h >= 330 ? 'red' : h < 42 ? 'orange' : h < 68 ? 'yellow' : h < 172 ? 'green' : h < 252 ? 'blue' : 'violet';
  }
  async function readXlsx(bytes) {
    const file = unzip(bytes), all = (n, tag) => [...n.getElementsByTagNameNS('*', tag)], first = (n, tag) => n.getElementsByTagNameNS('*', tag)[0];
    const xml = async name => { const data = await file(name); return data && new DOMParser().parseFromString(new TextDecoder().decode(data), 'application/xml'); };
    const book = await xml('xl/workbook.xml');
    if (!book) throw new Error('Это не файл Excel (.xlsx)');
    const links = new Map(all(await xml('xl/_rels/workbook.xml.rels') || book, 'Relationship').map(r => [r.getAttribute('Id'), r.getAttribute('Target')]));
    const path = target => (target[0] === '/' ? target.slice(1) : 'xl/' + target);
    const part = kind => [...links.values()].find(t => t.endsWith(kind));
    const since1904 = /^(1|true)$/.test((first(book, 'workbookPr') || book.documentElement).getAttribute('date1904') || '') ? 1462 : 0;

    const words = await xml(path(part('sharedStrings.xml') || 'sharedStrings.xml'));
    const plainText = n => all(n, 't').filter(t => t.parentNode.localName !== 'rPh').map(t => t.textContent).join('').replace(/_x000D_/g, '').replace(/\r\n?/g, '\n');
    const strings = words ? all(words, 'si').map(plainText) : [];

    const look = await xml(path(part('styles.xml') || 'styles.xml')), theme = await xml(path(part('theme1.xml') || 'theme/theme1.xml'));
    const scheme = theme && first(theme, 'clrScheme') ? [...first(theme, 'clrScheme').children].map(c => c.children[0].getAttribute('lastClr') || c.children[0].getAttribute('val')) : [];
    const colour = c => (!c ? '' : c.getAttribute('rgb') ? c.getAttribute('rgb').slice(-6) : c.getAttribute('theme') ? scheme[[1, 0, 3, 2][c.getAttribute('theme')] ?? +c.getAttribute('theme')] || '' : '');
    const formats = new Map(look ? all(look, 'numFmt').map(n => [+n.getAttribute('numFmtId'), n.getAttribute('formatCode')]) : []);
    const inside = (tag, child) => (look && first(look, tag) ? [...first(look, tag).children].filter(c => c.localName === child) : []);
    const on = (n, tag) => { const x = first(n, tag); return !!x && !/^(0|false)$/.test(x.getAttribute('val') || ''); };
    const fonts = inside('fonts', 'font').map(f => ({ b: on(f, 'b'), i: on(f, 'i'), s: on(f, 'strike'), c: nearest(colour(first(f, 'color')), false) }));
    const fills = inside('fills', 'fill').map(f => { const p = first(f, 'patternFill'); return p && p.getAttribute('patternType') === 'solid' ? nearest(colour(first(p, 'fgColor')), true) : ''; });
    const styles = inside('cellXfs', 'xf').map(x => {
      const id = +x.getAttribute('numFmtId') || 0, font = fonts[+x.getAttribute('fontId')] || {}, line = first(x, 'alignment'), side = line && line.getAttribute('horizontal');
      const f = readFormat(id, formats.get(id));
      return { f, s: F.styleText({ ...font, w: !!line && /^(1|true)$/.test(line.getAttribute('wrapText') || ''), a: { left: 'l', center: 'c', right: 'r' }[side] || '', f: f === 'time' ? '' : f, g: fills[+x.getAttribute('fillId')] || '' }) };
    });

    const sheets = [];
    for (const s of all(book, 'sheet')) {
      const target = links.get(s.getAttributeNS('http://schemas.openxmlformats.org/officeDocument/2006/relationships', 'id') || s.getAttribute('r:id'));
      if (!target || !/worksheet/i.test(target)) continue;
      sheets.push({ name: s.getAttribute('name') || 'Лист', read: async () => readSheet(await xml(path(target))) });
    }
    if (!sheets.length) throw new Error('В файле нет листов с данными');
    return sheets;

    function readSheet(doc) {
      const cells = [];
      let rows = 0, cols = 0, cut = false, lost = 0;
      for (const c of all(doc, 'c')) {
        const p = /^([A-Z]+)(\d+)$/.exec(c.getAttribute('r') || '');
        if (!p) continue;
        const i = p[2] - 1, j = F.colIndex(p[1]);
        if (i >= L.rows || j >= L.cols) { cut = true; continue; }
        const style = styles[+c.getAttribute('s')] || { f: '', s: '' }, kids = [...c.children], f = kids.find(k => k.localName === 'f'), v = kids.find(k => k.localName === 'v');
        if (!f && !v && !kids.length && !style.s) continue;
        cells.push({ i, j, c, style, f, v: v ? v.textContent : '' });
        if (f || v || kids.length) { rows = Math.max(rows, i + 1); cols = Math.max(cols, j + 1); }
      }
      if (!rows) throw new Error('На этом листе нет данных');
      const m = blank(rows + 200, cols + 26), g = m.g, shared = new Map(); // с запасом: формулы ссылаются и на пустые ячейки
      for (const x of cells) {
        if (x.i >= g.rows.length || x.j >= g.cols.length) continue;
        const kind = x.c.getAttribute('t') || 'n';
        let v = '', s = x.style.s;
        if (kind === 's') v = F.asText(strings[+x.v] || '');
        else if (kind === 'inlineStr') v = F.asText(plainText(x.c));
        else if (kind === 'str' || kind === 'e') v = F.asText(x.v);
        else if (kind === 'b') v = x.v === '1' ? 'TRUE' : 'FALSE';
        else if (kind === 'd') v = F.parseInput(x.v).v;
        else if (x.v !== '') {
          const n = Number(x.v) + (/^d/.test(x.style.f) ? since1904 : 0);
          v = x.style.f === 'time' ? F.dateText(n, true).slice(-5) : x.style.f === 't' ? F.asText(String(n)) : String(F.clean(n));
        }
        if (x.f) {
          let text = x.f.textContent, dr = 0, dc = 0;
          const si = x.f.getAttribute('t') === 'shared' ? x.f.getAttribute('si') : null;
          if (si !== null && text) shared.set(si, { text, i: x.i, j: x.j });
          else if (si !== null && shared.has(si)) { const from = shared.get(si); text = from.text; dr = x.i - from.i; dc = x.j - from.j; }
          const formula = text ? fromExcel(g, text, dr, dc) : null;
          if (formula) v = formula; else lost++;
        }
        if (v.length > L.value) { v = v.slice(0, L.value).replace(/[\ud800-\udbff]$/, ''); cut = true; }
        if (v || s) g.set(g.rows[x.i], g.cols[x.j][0], v, s);
      }
      for (const c of all(doc, 'col')) {
        const width = Math.round((+c.getAttribute('width') || 0) * 7 + 5);
        if (width > 5) for (let j = +c.getAttribute('min') - 1; j < Math.min(+c.getAttribute('max'), g.cols.length); j++) g.cols[j][1] = Math.min(L.maxWidth, Math.max(L.minWidth, width));
      }
      if (!all(doc, 'col').length) fit(m);
      const pane = first(doc, 'pane');
      if (pane && /frozen/i.test(pane.getAttribute('state') || '')) F.applyOp(g, ['fz', Math.min(L.frozenRows, +pane.getAttribute('ySplit') || 0), Math.min(L.frozenCols, +pane.getAttribute('xSplit') || 0)]);
      return { model: m, cut, lost };
    }
  }

  // ---------- Запись .xlsx ----------
  const INK = { red: 'C00000', orange: 'C55A11', yellow: '9C6500', green: '2E7D32', blue: '1F5FBF', violet: '7030A0', gray: '7F7F7F' };
  const FILL = { red: 'F8CBCB', orange: 'FCE0C5', yellow: 'FFF2CC', green: 'D5EBD5', blue: 'D6E6F8', violet: 'E6DAF2', gray: 'E4E4E4' };
  const ERRORS = { div0: '#DIV/0!', value: '#VALUE!', ref: '#REF!', name: '#NAME?', na: '#N/A', num: '#NUM!', loop: '#REF!', parse: '#NAME?' };
  // Управляющих знаков в XML быть не может: из-за одного такого Excel отказывается открывать файл.
  const esc = t => t.replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\ufffe\uffff]/g, '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
  function writeFormat(f) {
    const digits = +f[1] ? '.' + '0'.repeat(+f[1]) : '';
    if (f === 'd') return 'dd\\.mm\\.yyyy';
    if (f === 'dt') return 'dd\\.mm\\.yyyy\\ hh:mm';
    if (f === 't') return '@';
    if (f === 'x') return '"☑";"☑";"☐"'; // флажков в Excel нет: он покажет ИСТИНА или ЛОЖЬ, а мы при чтении узнаем флажок
    if (f[0] === 'n') return '#,##0' + digits;
    if (f[0] === 'p') return '0' + digits + '%';
    if (f[0] !== 'm') return '';
    const sign = f.slice(2);
    return /^[$€£¥]/.test(sign) ? '"' + sign + '"#,##0' + digits : '#,##0' + digits + '\\ "' + sign + '"';
  }
  async function writeXlsx(m, name) {
    const g = m.g, used = g.extent(), xfs = [], known = new Map(), fonts = ['<font><sz val="11"/><name val="Calibri"/></font>'], fills = ['<fill><patternFill patternType="none"/></fill>', '<fill><patternFill patternType="gray125"/></fill>'], formats = [];
    const index = (list, item) => { let at = list.indexOf(item); if (at < 0) at = list.push(item) - 1; return at; };
    const styleId = src => {
      if (known.has(src)) return known.get(src);
      const s = F.parseStyle(src), code = s.f ? writeFormat(s.f) : '';
      const font = index(fonts, `<font>${s.b ? '<b/>' : ''}${s.i ? '<i/>' : ''}${s.s ? '<strike/>' : ''}<sz val="11"/>${s.c ? `<color rgb="FF${INK[s.c]}"/>` : ''}<name val="Calibri"/></font>`);
      const fill = s.g ? index(fills, `<fill><patternFill patternType="solid"><fgColor rgb="FF${FILL[s.g]}"/><bgColor indexed="64"/></patternFill></fill>`) : 0;
      const line = (s.a ? ` horizontal="${{ l: 'left', c: 'center', r: 'right' }[s.a]}"` : '') + (s.w ? ' wrapText="1"' : '');
      const id = xfs.push(`<xf numFmtId="${code ? 164 + index(formats, code) : 0}" fontId="${font}" fillId="${fill}" borderId="0" xfId="0" applyNumberFormat="1" applyFont="1" applyFill="1"${line ? ` applyAlignment="1"><alignment${line}/></xf>` : '/>'}`) - 1;
      known.set(src, id);
      return id;
    };
    styleId('');
    const address = tok => { const j = g.colAt.get(+tok.m[2]), i = tok.m[4] === undefined ? 0 : g.rowAt.get(+tok.m[4]); return i === undefined || j === undefined ? '#REF!' : tok.m[1] + F.colName(j) + (tok.m[4] === undefined ? '' : tok.m[3] + (i + 1)); };
    const formula = src => convert(src, true, address).slice(1);
    const rows = [];
    for (let i = 0; i < g.rows.length; i++) {
      const row = g.cells.get(g.rows[i]);
      if (!row) continue;
      const line = [];
      for (const x of [...row.values()].filter(c => g.colAt.has(c.c)).sort((a, b) => g.colAt.get(a.c) - g.colAt.get(b.c))) {
        const at = `r="${F.colName(g.colAt.get(x.c))}${i + 1}" s="${styleId(x.s)}"`;
        if (x.v === '') { line.push(`<c ${at}/>`); continue; }
        const v = g.value(x.r, x.c), f = x.lit === undefined && !F.parse(x.v).bad ? `<f>${esc(formula(x.v))}</f>` : '';
        if (v instanceof F.CellError) line.push(`<c ${at} t="e">${f}<v>${ERRORS[v.code]}</v></c>`);
        else if (typeof v === 'number') line.push(`<c ${at}>${f}<v>${v}</v></c>`);
        else if (typeof v === 'boolean') line.push(`<c ${at} t="b">${f}<v>${v ? 1 : 0}</v></c>`);
        else if (f) line.push(`<c ${at} t="str">${f}<v>${esc(v)}</v></c>`);
        else line.push(`<c ${at} t="inlineStr"><is><t xml:space="preserve">${esc(v)}</t></is></c>`);
      }
      if (line.length) rows.push(`<row r="${i + 1}">${line.join('')}</row>`);
    }
    const corner = F.colName(g.fc) + (g.fr + 1), pane = g.fr || g.fc
      ? `<pane${g.fc ? ` xSplit="${g.fc}"` : ''}${g.fr ? ` ySplit="${g.fr}"` : ''} topLeftCell="${corner}" activePane="${g.fr && g.fc ? 'bottomRight' : g.fr ? 'bottomLeft' : 'topRight'}" state="frozen"/>` : '';
    const main = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main', rel = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships', head = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n';
    const widths = g.cols.slice(0, Math.max(1, used.c + 1)).map((c, j) => `<col min="${j + 1}" max="${j + 1}" width="${((c[1] - 5) / 7).toFixed(2)}" customWidth="1"/>`).join('');
    const tab = (name.replace(/[\\/?*[\]:]/g, ' ').replace(/^'+|'+$/g, '').trim() || 'Лист1').slice(0, 31);
    return zip([
      ['[Content_Types].xml', head + '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>'],
      ['_rels/.rels', head + `<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="${rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>`],
      ['xl/workbook.xml', head + `<workbook xmlns="${main}" xmlns:r="${rel}"><sheets><sheet name="${esc(tab)}" sheetId="1" r:id="rId1"/></sheets><calcPr calcId="0" fullCalcOnLoad="1"/></workbook>`],
      ['xl/_rels/workbook.xml.rels', head + `<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="${rel}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="${rel}/styles" Target="styles.xml"/></Relationships>`],
      ['xl/worksheets/sheet1.xml', head + `<worksheet xmlns="${main}"><sheetViews><sheetView workbookViewId="0">${pane}</sheetView></sheetViews><sheetFormatPr defaultRowHeight="15"/><cols>${widths}</cols><sheetData>${rows.join('')}</sheetData></worksheet>`],
      ['xl/styles.xml', head + `<styleSheet xmlns="${main}">${formats.length ? `<numFmts count="${formats.length}">${formats.map((f, n) => `<numFmt numFmtId="${164 + n}" formatCode="${esc(f)}"/>`).join('')}</numFmts>` : ''}<fonts count="${fonts.length}">${fonts.join('')}</fonts><fills count="${fills.length}">${fills.join('')}</fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="${xfs.length}">${xfs.join('')}</cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>`]
    ]);
  }

  // ---------- Новая таблица ----------
  function blank(rows, cols) {
    const g = new F.Grid();
    g.setLayout({ rows: Array.from({ length: Math.min(L.rows, Math.max(rows, 1)) }, (_, i) => i + 1), cols: Array.from({ length: Math.min(L.cols, Math.max(cols, 1)) }, (_, i) => [i + 1, L.width]) });
    return new F.SheetModel(g);
  }
  /** Ширина столбцов по содержимому (без DOM, поэтому на глаз). */
  function fit(m) {
    const g = m.g, widths = g.cols.map(() => 0);
    for (let i = 0; i < Math.min(g.rows.length, 300); i++) for (let j = 0; j < g.cols.length; j++) {
      const text = F.format(g.at(i, j), F.parseStyle(m.style(i, j)).f);
      widths[j] = Math.max(widths[j], ...text.split('\n').map(line => Math.min(line.length, 42)));
    }
    widths.forEach((n, j) => { g.cols[j][1] = n ? Math.min(340, Math.max(70, n * 8 + 22)) : L.width; });
  }
  /** Что отправить на /Tables/Create: заполненная часть, всё, на что ссылаются формулы, и запас пустых строк и столбцов. */
  function pack(m) {
    const g = m.g, used = g.extent(), cells = [];
    let last = Math.max(99, used.r + 30), side = Math.max(25, used.c + 5);
    m.formulas((x, p) => { for (const a of [...p.refs, ...p.ranges.flatMap(n => [n.a, n.b])]) { last = Math.max(last, g.rowAt.get(a.r) || 0); side = Math.max(side, g.colAt.get(a.c) || 0); } });
    const rowNo = new Map(g.rows.map((id, i) => [id, i + 1])), colNo = new Map(g.cols.map((c, j) => [c[0], j + 1]));
    const point = a => ({ c: colNo.get(a.c) || 0, r: a.r === null ? null : rowNo.get(a.r) || 0 });
    for (const row of g.cells.values()) for (const x of row.values()) cells.push([rowNo.get(x.r), colNo.get(x.c), x.lit === undefined ? F.rewrite(x.v, point, (a, b) => [point(a), point(b)]) : x.v, x.s]);
    const cols = Array.from({ length: Math.min(L.cols, side + 1) }, (_, j) => (g.cols[j] ? g.cols[j][1] : L.width));
    return { rows: Math.min(L.rows, last + 1), cols, fr: g.fr, fc: g.fc, cells };
  }

  const TEMPLATES = [
    { key: 'budget', name: 'Бюджет', about: 'План и факт, разница и прибыль', widths: [230, 130, 130, 130, 110], fr: 1, rows: [
      ['Статья', 'План', 'Факт', 'Разница', 'Выполнено'],
      ['Продажи', '300000', '', '=C2-B2', '=ЕСЛИ(B2=0;"";C2/B2)'], ['Услуги', '80000', '', '=C3-B3', '=ЕСЛИ(B3=0;"";C3/B3)'],
      ['Итого доходов', '=СУММ(B2:B3)', '=СУММ(C2:C3)', '=C4-B4', '=ЕСЛИ(B4=0;"";C4/B4)'], [''],
      ['Зарплата', '150000', '', '=C6-B6', '=ЕСЛИ(B6=0;"";C6/B6)'], ['Аренда', '45000', '', '=C7-B7', '=ЕСЛИ(B7=0;"";C7/B7)'], ['Реклама', '30000', '', '=C8-B8', '=ЕСЛИ(B8=0;"";C8/B8)'], ['Налоги', '25000', '', '=C9-B9', '=ЕСЛИ(B9=0;"";C9/B9)'], ['Прочее', '10000', '', '=C10-B10', '=ЕСЛИ(B10=0;"";C10/B10)'],
      ['Итого расходов', '=СУММ(B6:B10)', '=СУММ(C6:C10)', '=C11-B11', '=ЕСЛИ(B11=0;"";C11/B11)'], [''], ['Прибыль', '=B4-B11', '=C4-C11', '=C13-B13']],
      styles: { 'A1:E1': 'b;gblue', 'B2:D13': 'fm0₽', 'E2:E11': 'fp0', 'A4:E4': 'b;ggreen', 'A11:E11': 'b;gorange', 'A13:E13': 'b;gyellow' } },
    { key: 'salary', name: 'Зарплата', about: 'Оклад, отработанные дни, премия и НДФЛ', widths: [200, 110, 120, 120, 110, 120, 110, 120], fr: 1, rows: [
      ['Сотрудник', 'Оклад', 'Дней по плану', 'Отработано', 'Премия', 'Начислено', 'НДФЛ 13%', 'К выплате'],
      ...[['Сотрудник 1', '60000', '22', '22', '5000'], ['Сотрудник 2', '55000', '22', '20', ''], ['Сотрудник 3', '48000', '22', '22', '']].map((r, i) => [...r, `=ОКРУГЛ(B${i + 2}*D${i + 2}/C${i + 2}+E${i + 2};2)`, `=ОКРУГЛ(F${i + 2}*13%;0)`, `=F${i + 2}-G${i + 2}`]),
      ['Итого', '=СУММ(B2:B4)', '', '', '=СУММ(E2:E4)', '=СУММ(F2:F4)', '=СУММ(G2:G4)', '=СУММ(H2:H4)']],
      styles: { 'A1:H1': 'b;gblue;w', 'B2:B5': 'fm0₽', 'E2:E5': 'fm0₽', 'F2:F5': 'fm2₽', 'G2:G5': 'fm0₽', 'H2:H5': 'fm2₽', 'A5:H5': 'b;gyellow' } },
    { key: 'stock', name: 'Склад', about: 'Приход, расход, остаток и что пора заказать', widths: [220, 110, 110, 100, 100, 100, 130, 120], fr: 1, rows: [
      ['Товар', 'Артикул', 'Цена', 'Приход', 'Расход', 'Остаток', 'На сумму', 'Минимум', 'Заказать'],
      ...[['Товар 1', 'А-001', '450', '40', '35', '10'], ['Товар 2', 'А-002', '1200', '25', '8', '5'], ['Товар 3', 'А-003', '90', '200', '120', '50']].map((r, i) => [...r.slice(0, 5), `=D${i + 2}-E${i + 2}`, `=F${i + 2}*C${i + 2}`, r[5], `=ЕСЛИ(F${i + 2}<H${i + 2};"Да";"")`]),
      ['Итого', '', '', '=СУММ(D2:D4)', '=СУММ(E2:E4)', '=СУММ(F2:F4)', '=СУММ(G2:G4)']],
      styles: { 'A1:I1': 'b;gblue', 'C2:C4': 'fm0₽', 'G2:G5': 'fm0₽', 'I2:I4': 'b;ac;cred', 'A5:I5': 'b;gyellow' } },
    { key: 'deals', name: 'Клиенты и сделки', about: 'Кто, на какой стадии и на какую сумму', widths: [200, 150, 220, 120, 130, 110, 200], fr: 1, rows: [
      ['Клиент', 'Телефон', 'Сделка', 'Сумма', 'Стадия', 'Связаться', 'Заметка'],
      ['Клиент 1', '', 'Поставка', '120000', 'Переговоры', '', ''], ['Клиент 2', '', 'Обслуживание', '45000', 'Оплачено', '', ''], ['Клиент 3', '', 'Разовый заказ', '18000', 'Новый', '', ''],
      ['Всего', '', '', '=СУММ(D2:D4)'], ['Оплачено', '', '', '=СУММЕСЛИ(E2:E4;"Оплачено";D2:D4)']],
      styles: { 'A1:G1': 'b;gblue', 'D2:D6': 'fm0₽', 'F2:F4': 'fd', 'G2:G4': 'w', 'A5:G5': 'b;gyellow', 'A6:G6': 'b;ggreen' } },
    { key: 'shifts', name: 'График смен', about: 'Часы по дням и итог за неделю', widths: [200, 70, 70, 70, 70, 70, 70, 70, 100], fr: 1, fc: 1, rows: [
      ['Сотрудник', 'Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Вс', 'Часов'],
      ['Сотрудник 1', '8', '8', '8', '8', '8', '', '', '=СУММ(B2:H2)'], ['Сотрудник 2', '', '', '12', '12', '', '', '12', '=СУММ(B3:H3)'], ['Сотрудник 3', '12', '', '', '', '12', '12', '', '=СУММ(B4:H4)'],
      ['Всего часов', ...'BCDEFGHI'].map((c, j) => (j ? `=СУММ(${c}2:${c}4)` : c))],
      styles: { 'A1:I1': 'b;gblue', 'B1:I5': 'ac', 'I2:I4': 'b;ac', 'A5:I5': 'b;gyellow' } },
    { key: 'todo', name: 'Список дел', about: 'Галочки, сроки и сколько осталось', widths: [90, 320, 170, 110, 120], fr: 1, rows: [
      ['Готово', 'Что сделать', 'Кто', 'Срок', 'Осталось дней'],
      ...[1, 2, 3, 4, 5].map(n => ['ЛОЖЬ', n === 1 ? 'Пример задачи' : '', '', '', `=ЕСЛИ(ИЛИ(A${n + 1};D${n + 1}="");"";D${n + 1}-СЕГОДНЯ())`]),
      ['=СЧЁТЕСЛИ(A2:A6;ИСТИНА)', 'сделано', '', '', '']],
      styles: { 'A1:E1': 'b;gblue', 'A2:A6': 'ac;fx', 'B2:B6': 'w', 'D2:D6': 'fd', 'E2:E6': 'ac', 'A7:E7': 'b;ac;gyellow', 'B7:B7': 'b;gyellow' } },
  ];
  /** Шаблон → модель таблицы. */
  function template(key) {
    const t = TEMPLATES.find(x => x.key === key);
    if (!t) return blank(100, 26);
    const m = blank(t.rows.length, Math.max(t.widths.length, ...t.rows.map(r => r.length))), g = m.g;
    t.widths.forEach((w, j) => { g.cols[j][1] = w; });
    m.apply({ ops: [], cells: m.pasteText(t.rows, 0, 0).cells.map(([r, c, v]) => [r, c, v, '']) });
    for (const [range, style] of Object.entries(t.styles)) {
      const [, c1, r1, c2, r2] = /^([A-Z]+)(\d+):([A-Z]+)(\d+)$/.exec(range), add = F.parseStyle(style);
      m.apply(m.restyle({ r1: r1 - 1, c1: F.colIndex(c1), r2: r2 - 1, c2: F.colIndex(c2) }, s => { for (const k in add) if (add[k]) s[k] = add[k]; }));
    }
    F.applyOp(g, ['fz', t.fr || 0, t.fc || 0]);
    return m;
  }

  function save(blob, name) {
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = name.replace(/[\\/:*?"<>|\u0000-\u001f]+/g, ' ').trim() || 'Таблица';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 60000);
  }
  /** Файл с диска → [{name, read: () => {model, cut, lost}}]. */
  async function open(file) {
    if (file.size > 15 * 1024 * 1024) throw new Error('Файл больше 15 МБ');
    const bytes = new Uint8Array(await file.arrayBuffer()), ext = (/\.([^.]+)$/.exec(file.name.toLowerCase()) || [])[1];
    if (ext === 'xls') throw new Error('Старый формат .xls не поддерживается. Откройте файл в Excel и сохраните как .xlsx');
    if (ext === 'xlsx' || ext === 'xlsm' || (bytes[0] === 0x50 && bytes[1] === 0x4b)) {
      try { return await readXlsx(bytes); }
      catch (e) { throw e.constructor === Error ? e : new Error('Не удалось прочитать файл. Возможно, он повреждён или защищён паролем'); }
    }
    if (!/^(csv|tsv|txt)$/.test(ext || '')) throw new Error('Подойдёт файл .xlsx или .csv');
    return [{ name: file.name.replace(/\.[^.]+$/, ''), read: async () => ({ model: readCsv(decode(bytes)), cut: false, lost: 0 }) }];
  }

  F.io = { parseText, toText, readCsv, open, readXlsx, writeXlsx, convert, fromExcel, readFormat, blank, fit, pack, template, TEMPLATES, save };
  if (node) module.exports = F;
})(typeof window === 'undefined' ? globalThis : window);
