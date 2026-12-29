// Таблица на экране: размеры, отрисовка видимой части, что под указателем. Что выделено и что вводят, решает sheet.js.
(() => {
  'use strict';
  const F = window.CTSheet;
  if (!F) return;
  const touch = matchMedia('(pointer: coarse)').matches;
  const ROW = touch ? 36 : 28, HEAD = touch ? 34 : 26, LINE = 18, PAD = 6, BUFFER = 10, MAX_LINES = 30;
  const esc = t => String(t).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
  const place = (x, y, w, h) => `left:${x}px;top:${y}px;width:${w}px;height:${h}px`;

  class SheetView {
    /** box — прокручиваемая область. Закреплённые строки и столбцы лежат в липких частях: прокрутка идёт без участия скрипта. */
    constructor(box, model) {
      this.m = model; this.box = box; this.marks = [];
      const area = '<div class="sh-area"><div class="sh-cells"></div><div class="sh-marks"></div></div>';
      box.innerHTML = '<div class="sh-canvas"><div class="sh-pane p-corner"><div class="sh-all"></div><div class="sh-hx"></div><div class="sh-hy"></div>' + area +
        '</div><div class="sh-pane p-top"><div class="sh-hx"></div>' + area + '</div><div class="sh-pane p-left"><div class="sh-hy"></div>' + area + '</div><div class="sh-pane p-body">' + area + '</div></div>';
      this.canvas = box.firstChild;
      this.panes = [...this.canvas.children].map((el, n) => ({
        el, left: n % 2 === 0, top: n < 2, area: el.querySelector('.sh-area'), cells: el.querySelector('.sh-cells'), marks: el.querySelector('.sh-marks'), hx: el.querySelector('.sh-hx'), hy: el.querySelector('.sh-hy')
      }));
      this.pen = document.createElement('canvas').getContext('2d');
      this.fonts();
      this.layout();
    }

    // ----- Ширина текста -----
    fonts() {
      const style = getComputedStyle(this.box);
      this.font = style.fontSize + ' ' + style.fontFamily;
      this.widths = new Map(); this.wraps = new Map();
      this.digit = [this.raw('0', false), this.raw('0', true)];
    }
    raw(text, bold) { this.pen.font = (bold ? '700 ' : '') + this.font; return this.pen.measureText(text).width; }
    width(text, bold) {
      const key = (bold ? 'b' : 'n') + text;
      let w = this.widths.get(key);
      if (w === undefined) {
        if (this.widths.size > 30000) this.widths.clear();
        this.widths.set(key, w = this.raw(text, bold));
      }
      return w;
    }
    /** Числа набраны цифрами одной ширины, поэтому считаем их отдельно. */
    number(text, bold) { const rest = text.replace(/\d/g, ''); return (text.length - rest.length) * this.digit[bold ? 1 : 0] + this.width(rest, bold); }
    /** Делит текст на строки шириной до w: по словам, а длинное слово — по буквам. */
    wrap(text, w, bold) {
      const key = w + (bold ? 'b' : 'n') + text;
      let lines = this.wraps.get(key);
      if (lines) return lines;
      lines = [];
      for (const part of text.split('\n')) {
        let line = '';
        for (const word of part.split(/(?<=[\s-])/)) {
          if (this.width((line + word).trimEnd(), bold) <= w) { line += word; continue; }
          if (line) { lines.push(line.trimEnd()); line = ''; }
          let rest = word;
          while (rest.length > 1 && this.width(rest.trimEnd(), bold) > w) {
            let n = 1;
            while (n < rest.length && this.raw(rest.slice(0, n + 1), bold) <= w) n++;
            lines.push(rest.slice(0, n)); rest = rest.slice(n);
          }
          line = rest;
        }
        lines.push(line.trimEnd());
        if (lines.length >= MAX_LINES) break;
      }
      if (this.wraps.size > 8000) this.wraps.clear();
      this.wraps.set(key, lines = lines.slice(0, MAX_LINES));
      return lines;
    }

    // ----- Размеры -----
    layout() {
      const g = this.m.g, rows = g.rows.length, cols = g.cols.length, tall = new Map();
      this.left = new Float64Array(cols + 1);
      for (let j = 0; j < cols; j++) this.left[j + 1] = this.left[j] + g.cols[j][1];
      for (const [id, row] of g.cells) for (const x of row.values()) {
        const style = F.parseStyle(x.s), j = g.colAt.get(x.c), v = style.w && j !== undefined ? g.value(x.r, x.c) : null;
        if (v === null || v === '') continue;
        const lines = this.wrap(F.format(v, style.f), g.cols[j][1] - 1 - PAD * 2, style.b).length;
        if (lines > (tall.get(id) || 1)) tall.set(id, lines);
      }
      this.top = new Float64Array(rows + 1);
      for (let i = 0; i < rows; i++) this.top[i + 1] = this.top[i] + ROW + LINE * ((tall.get(g.rows[i]) || 1) - 1);
      this.side = rows > 999 ? 54 : 44;
      // Закреплённое занимает не больше 60% окна, иначе на телефоне остальное не увидеть.
      this.fr = g.fr; this.fc = g.fc;
      while (this.fr > 0 && this.top[this.fr] > (this.box.clientHeight - HEAD) * 0.6) this.fr--;
      while (this.fc > 0 && this.left[this.fc] > (this.box.clientWidth - this.side) * 0.6) this.fc--;
      const fw = this.fw = this.left[this.fc], fh = this.fh = this.top[this.fr], w = this.left[cols] - fw, h = this.top[rows] - fh;
      this.canvas.style.gridTemplateColumns = `${this.side + fw}px ${w + 40}px`;
      this.canvas.style.gridTemplateRows = `${HEAD + fh}px ${h + 40}px`;
      for (const p of this.panes) {
        Object.assign(p, { r1: p.top ? 0 : this.fr, r2: p.top ? this.fr - 1 : rows - 1, c1: p.left ? 0 : this.fc, c2: p.left ? this.fc - 1 : cols - 1, x: p.left ? 0 : fw, y: p.top ? 0 : fh });
        p.area.style.cssText = place(p.left ? this.side : 0, p.top ? HEAD : 0, p.left ? fw : w, p.top ? fh : h);
        if (p.hx) p.hx.style.cssText = place(p.left ? this.side : 0, 0, p.left ? fw : w, HEAD);
        if (p.hy) p.hy.style.cssText = place(0, p.top ? HEAD : 0, this.side, p.top ? fh : h);
      }
      this.canvas.classList.toggle('fz-r', this.fr > 0);
      this.canvas.classList.toggle('fz-c', this.fc > 0);
      this.win = null;
    }
    find(list, at) {
      let lo = 0, hi = list.length - 2;
      while (lo < hi) { const mid = (lo + hi + 1) >> 1; if (list[mid] <= at) lo = mid; else hi = mid - 1; }
      return Math.max(0, lo);
    }
    rowAt(y) { return this.find(this.top, y); }
    colAt(x) { return this.find(this.left, x); }

    // ----- Отрисовка -----
    /** Рисует видимую часть с запасом. false — перерисовка не понадобилась. */
    paint(force) {
      const b = this.box, g = this.m.g, y = this.fh + b.scrollTop, x = this.fw + b.scrollLeft, w = this.win;
      const r1 = this.rowAt(y), r2 = this.rowAt(y + b.clientHeight), c1 = this.colAt(x), c2 = this.colAt(x + b.clientWidth);
      if (!force && w && r1 >= w.r1 && r2 <= w.r2 && c1 >= w.c1 && c2 <= w.c2) return false;
      this.win = { r1: Math.max(this.fr, r1 - BUFFER), r2: Math.min(g.rows.length - 1, r2 + BUFFER), c1: Math.max(this.fc, c1 - 3), c2: Math.min(g.cols.length - 1, c2 + 3) };
      this.ids = g.cols.map(c => c[0]);
      for (const p of this.panes) p.cells.innerHTML = this.html(p);
      return true;
    }
    span(p) {
      const w = this.win;
      return { r1: p.top ? 0 : w.r1, r2: p.top ? this.fr - 1 : w.r2, c1: p.left ? 0 : w.c1, c2: p.left ? this.fc - 1 : w.c2 };
    }
    html(p) {
      const { r1, r2, c1, c2 } = this.span(p), g = this.m.g, L = this.left, T = this.top;
      if (r2 < r1 || c2 < c1) return '';
      const x0 = L[c1] - p.x, y0 = T[r1] - p.y, w = L[c2 + 1] - L[c1], h = T[r2 + 1] - T[r1];
      let lines = '', fills = '', texts = '';
      for (let j = c1; j <= c2; j++) lines += `<i class="ln" style="${place(L[j + 1] - p.x - 1, y0, 1, h)}"></i>`;
      for (let i = r1; i <= r2; i++) lines += `<i class="ln" style="${place(x0, T[i + 1] - p.y - 1, w, 1)}"></i>`;
      for (let i = r1; i <= r2; i++) {
        const row = g.cells.get(g.rows[i]);
        if (!row) continue;
        const y = T[i] - p.y, height = T[i + 1] - T[i] - 1;
        // Длинный текст виден и тогда, когда его ячейка уже ушла за край.
        for (let j = Math.max(p.c1, c1 - 8); j <= Math.min(p.c2, c2 + 8); j++) {
          const cell = row.get(this.ids[j]);
          if (!cell) continue;
          const style = F.parseStyle(cell.s), at = L[j] - p.x, wide = L[j + 1] - L[j] - 1;
          if (style.g) fills += `<i class="k-${style.g}" style="${place(at, y, wide, height)}"></i>`;
          texts += this.text(p, row, j, cell, style, at, y, wide, height);
        }
      }
      return lines + fills + texts;
    }
    text(p, row, j, cell, style, x, y, w, h) {
      const v = this.m.g.value(cell.r, cell.c);
      let cls = 'tx' + (style.b ? ' b' : '') + (style.i ? ' i' : '') + (style.s ? ' s' : '') + (style.c ? ' c-' + style.c : '');
      if (style.f === 'x' && (v === null || typeof v === 'boolean')) return `<div class="ck${v ? ' on' : ''} a-${style.a || 'c'}" style="${place(x, y, w, Math.min(h, ROW - 1))}"><i></i></div>`;
      if (v === null || v === '') return '';
      const number = typeof v === 'number', room = w - PAD * 2 + 1;
      let text = F.format(v, style.f), clear = '';
      const side = style.a || (number ? 'r' : typeof v === 'string' ? 'l' : 'c');
      if (v instanceof F.CellError) cls += ' err'; else if (number) cls += ' n';
      if (style.w) text = this.wrap(text, w - PAD * 2, style.b).join('\n');
      else {
        text = text.replace(/\n/g, ' ');
        if (number) text = this.fit(v, text, style, room);
        else if (typeof v === 'string') {
          let need = this.width(text, style.b) - room;
          if (need > 0) {
            const free = k => { const c = k >= p.c1 && k <= p.c2 ? row.get(this.ids[k]) : 1; if (!c) return true; if (c === 1) return false; const s = F.parseStyle(c.s), t = this.m.g.value(c.r, c.c); if (s.g) clear = null; return s.f !== 'x' && (t === null || t === ''); };
            const L = this.left, wide = k => L[k + 1] - L[k];
            let from = j, to = j, start = x;
            if (side === 'c') need /= 2;
            for (let n = need; side !== 'r' && n > 0 && free(to + 1);) { to++; n -= wide(to); w += wide(to); }
            const right = w;
            for (let n = need; side !== 'l' && n > 0 && free(from - 1);) { from--; n -= wide(from); start -= wide(from); w += wide(from); }
            // Текст по центру остаётся по центру своей ячейки, даже если вправо и влево место разное.
            if (side === 'c' && (from < j || to > j)) { const l = x - start, r = right - (L[j + 1] - L[j] - 1); cls += ' over'; clear = clear === null || style.g ? '' : ' clear'; return `<div class="${cls + clear} a-c" style="${place(start, y, w, h)};padding-left:${PAD + Math.max(0, l - r)}px;padding-right:${PAD + Math.max(0, r - l)}px">${esc(text)}</div>`; }
            x = start;
            if (from < j || to > j) clear = clear === null || style.g ? '' : ' clear';
          }
        }
      }
      return `<div class="${cls}${clear || ''} a-${side}" style="${place(x, y, w, h)}">${esc(text)}</div>`;
    }
    /** Число целиком или ничего: обрезанное число читалось бы как другое. */
    fit(v, text, style, room) {
      if (this.number(text, style.b) <= room) return text;
      if (!style.f && !Number.isInteger(v)) for (let d = 8; d >= 0; d--) { const t = F.format(Number(v.toFixed(d)), ''); if (this.number(t, style.b) <= room) return t; }
      return '###';
    }

    /** Буквы и номера; выделенные — ярче. */
    heads(a, whole) {
      const g = this.m.g, L = this.left, T = this.top;
      for (const p of this.panes) {
        const s = this.span(p);
        if (p.hx) {
          let html = '';
          for (let j = s.c1; j <= s.c2; j++) html += `<div class="hd${j >= a.c1 && j <= a.c2 ? (whole === 'col' || whole === 'all' ? ' on all' : ' on') : ''}" style="left:${L[j] - p.x}px;width:${L[j + 1] - L[j]}px">${F.colName(j)}<i class="rz" data-col="${j}"></i></div>`;
          p.hx.innerHTML = html;
        }
        if (p.hy) {
          let html = '';
          for (let i = s.r1; i <= s.r2; i++) html += `<div class="hd${i >= a.r1 && i <= a.r2 ? (whole === 'row' || whole === 'all' ? ' on all' : ' on') : ''}" style="top:${T[i] - p.y}px;height:${T[i + 1] - T[i]}px">${i + 1}</div>`;
          p.hy.innerHTML = html;
        }
      }
    }
    /** Рамки: [{a: прямоугольник, cls, color, html}] */
    frames(marks) {
      const L = this.left, T = this.top;
      for (const p of this.panes) {
        let html = '';
        for (const { a, cls, color, html: inner } of marks) {
          if (a.r2 < p.r1 || a.r1 > p.r2 || a.c2 < p.c1 || a.c1 > p.c2) continue;
          const x = L[a.c1] - p.x, y = T[a.r1] - p.y, x0 = x === 0 ? 0 : x - 1, y0 = y === 0 ? 0 : y - 1;
          html += `<div class="mk ${cls}" style="${place(x0, y0, x + L[a.c2 + 1] - L[a.c1] - x0, y + T[a.r2 + 1] - T[a.r1] - y0)}${color ? ';--k:' + color : ''}">${inner || ''}</div>`;
        }
        p.marks.innerHTML = html;
      }
    }

    // ----- Координаты -----
    /** Что под точкой экрана; за краем — ближайшая ячейка. head: '' | row | col | all */
    hit(cx, cy) {
      const b = this.box, r = b.getBoundingClientRect(), x = cx - r.left - b.clientLeft, y = cy - r.top - b.clientTop;
      const sx = x - this.side + (x < this.side + this.fw ? 0 : b.scrollLeft), sy = y - HEAD + (y < HEAD + this.fh ? 0 : b.scrollTop);
      const i = this.rowAt(Math.max(0, sy)), j = this.colAt(Math.max(0, sx));
      return { i, j, head: x < this.side ? (y < HEAD ? 'all' : 'row') : y < HEAD ? 'col' : '', dx: sx - this.left[j], dy: sy - this.top[i], outside: sx > this.left[this.left.length - 1] || sy > this.top[this.top.length - 1], bar: x > b.clientWidth || y > b.clientHeight, x, y };
    }
    /** Место ячейки внутри окна прокрутки. hidden — она под закреплённой частью или шапкой. */
    cell(i, j) {
      const b = this.box, x = this.side + this.left[j] - (j < this.fc ? 0 : b.scrollLeft), y = HEAD + this.top[i] - (i < this.fr ? 0 : b.scrollTop);
      const w = this.left[j + 1] - this.left[j], h = this.top[i + 1] - this.top[i];
      return { x, y, w, h, hidden: (j >= this.fc && x + w <= this.side + this.fw) || (i >= this.fr && y + h <= HEAD + this.fh) || x > b.clientWidth || y > b.clientHeight };
    }
    /** Верхний левый (end — нижний правый) угол ячейки внутри окна; null — он за краем или под закреплённой частью. */
    corner(i, j, end) {
      const b = this.box, c = this.cell(i, j), x = c.x + (end ? c.w : 0), y = c.y + (end ? c.h : 0);
      return (j >= this.fc && x < this.side + this.fw) || (i >= this.fr && y < HEAD + this.fh) || x > b.clientWidth || y > b.clientHeight ? null : { x, y };
    }
    /** Прокручивает так, чтобы ячейка была видна целиком. −1 — в эту сторону не прокручивать; room — место справа от столбца. */
    reveal(i, j, room = 0) {
      const b = this.box, w = b.clientWidth - this.side - this.fw, h = b.clientHeight - HEAD - this.fh;
      if (j >= this.fc) {
        const x1 = this.left[j] - this.fw, x2 = this.left[j + 1] - this.fw;
        if (x1 < b.scrollLeft || x2 - x1 > w) b.scrollLeft = x1; else if (x2 + room > b.scrollLeft + w) b.scrollLeft = Math.min(x1, x2 + room - w);
      }
      if (i >= this.fr) {
        const y1 = this.top[i] - this.fh, y2 = this.top[i + 1] - this.fh;
        if (y1 < b.scrollTop || y2 - y1 > h) b.scrollTop = y1; else if (y2 > b.scrollTop + h) b.scrollTop = y2 - h;
      }
    }
    /** Сколько строк помещается в окно — для PageUp и PageDown. */
    get page() { return Math.max(1, Math.floor((this.box.clientHeight - HEAD - this.fh) / ROW) - 1); }
    /** Ширина столбца по самому длинному значению. */
    best(j) {
      const g = this.m.g, id = g.cols[j][0];
      let w = this.width(F.colName(j), true) + 20;
      for (const row of g.cells.values()) {
        const x = row.get(id), v = x ? g.value(x.r, x.c) : null;
        if (v === null || v === '') continue;
        const style = F.parseStyle(x.s), text = F.format(v, style.f);
        for (const line of text.split('\n')) w = Math.max(w, Math.ceil(typeof v === 'number' ? this.number(line, style.b) : this.width(line, style.b)) + PAD * 2 + 2);
        if (w >= F.LIMITS.maxWidth) break;
      }
      return Math.min(F.LIMITS.maxWidth, Math.max(F.LIMITS.minWidth, w));
    }
  }

  Object.assign(F, { SheetView, touch, esc });
})();
