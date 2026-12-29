// Помощники для проверок редактора таблиц: const h = require('./sheet-kit.cjs')(k, p). Ячейки называются как на экране: 'B3'.
const { assert } = require('./kit.cjs');

module.exports = (k, p) => {
  const h = {
    ready: async () => { await p.waitForFunction(() => window.CTSheet && CTSheet.page); await h.frame(); },
    /** Создаёт таблицу через окно «Новая таблица» и открывает её; kind — название заготовки. Возвращает номер таблицы. */
    create: async (name, kind) => {
      await p.goto('/Tables/Index#new'); await p.waitForSelector('#sl-new.open');
      if (kind) await p.click(`#sl-form .sl-kind:has-text("${kind}")`);
      if (name) await p.fill('#sl-form [name=name]', name);
      return h.submit();
    },
    submit: async () => { await p.click('#sl-form [type=submit]'); await p.waitForURL('**/Tables/Open/**'); await h.ready(); return +p.url().match(/Open\/(\d+)/)[1]; },
    frame: () => p.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))),

    // ----- Где ячейка на экране -----
    show: async a => { await p.evaluate(a => { const m = /^([A-Z]+)(\d+)$/.exec(a); CTSheet.page.view.reveal(m[2] - 1, CTSheet.colIndex(m[1])); }, a); await h.frame(); },
    spot: (a, fx = 0.5, fy = 0.5) => p.evaluate(([a, fx, fy]) => {
      const m = /^([A-Z]+)(\d+)$/.exec(a), c = CTSheet.page.view.cell(m[2] - 1, CTSheet.colIndex(m[1])), r = document.getElementById('sh-grid').getBoundingClientRect();
      return [r.left + c.x + c.w * fx, r.top + c.y + c.h * fy];
    }, [a, fx, fy]),
    at: async a => { await h.show(a); return h.spot(a); },
    /** Заголовок столбца и номер строки. */
    head: (col, fx = 0.5) => p.evaluate(([col, fx]) => { const c = CTSheet.page.view.cell(0, CTSheet.colIndex(col)), r = document.getElementById('sh-grid').getBoundingClientRect(); return [r.left + c.x + c.w * fx, r.top + 12]; }, [col, fx]),
    row: n => p.evaluate(n => { const c = CTSheet.page.view.cell(n - 1, 0), r = document.getElementById('sh-grid').getBoundingClientRect(); return [r.left + 16, r.top + c.y + c.h / 2]; }, n),

    // ----- Действия -----
    click: async a => { await p.mouse.click(...await h.at(a)); await h.frame(); },
    dbl: async a => { await p.mouse.dblclick(...await h.at(a)); await h.frame(); },
    drag: async (from, to) => { await p.mouse.move(...from); await p.mouse.down(); await p.mouse.move(...to, { steps: 6 }); await h.frame(); await p.mouse.up(); await h.frame(); },
    range: async (a, b) => { await h.show(b); await h.show(a); await h.drag(await h.spot(a), await h.spot(b)); },
    /** Тянет маркер заполнения выделенного до ячейки. */
    fill: async a => { const c = await p.locator('.fh').first().boundingBox(); await h.drag([c.x + 4, c.y + 4], await h.at(a)); },
    type: async (text, key = 'Enter') => { await p.keyboard.type(text); if (key) await p.keyboard.press(key); },
    key: async (...keys) => { for (const x of keys) await p.keyboard.press(x); await h.frame(); },
    right: async a => { const [x, y] = Array.isArray(a) ? a : await h.at(a); await p.mouse.click(x, y, { button: 'right' }); await p.waitForSelector('.sh-menu'); },
    menu: async text => { await p.locator('.sh-menu button', { hasText: text }).first().click(); await h.frame(); },
    tool: async act => { await p.click(`.sh-main [data-do="${act}"]`); await h.frame(); },
    toast: async re => { const t = p.locator('.ct-toast', { hasText: re }).first(); await t.waitFor(); await t.click(); },

    // ----- Что в таблице -----
    /** Что показано в ячейке; неразрывные пробелы заменены обычными. */
    val: a => p.evaluate(a => { const F = CTSheet, m = /^([A-Z]+)(\d+)$/.exec(a), M = F.page.model, i = m[2] - 1, j = F.colIndex(m[1]); return F.format(M.g.at(i, j), F.parseStyle(M.style(i, j)).f).replace(/\u00a0|\u202f/g, ' '); }, a),
    /** Что в ней записано: формула или значение. */
    raw: a => p.evaluate(a => { const F = CTSheet, m = /^([A-Z]+)(\d+)$/.exec(a), M = F.page.model, x = M.raw(m[2] - 1, F.colIndex(m[1])); return x ? M.g.editText(x, F.parseStyle(x.s).f) : ''; }, a),
    style: a => p.evaluate(a => { const m = /^([A-Z]+)(\d+)$/.exec(a); return CTSheet.page.model.style(m[2] - 1, CTSheet.colIndex(m[1])); }, a),
    width: col => p.evaluate(col => CTSheet.page.model.g.cols[CTSheet.colIndex(col)][1], col),
    addr: async () => { await h.frame(); return p.inputValue('#sh-addr'); },
    /** Вся таблица: по каждой ячейке — запись, показ и оформление. */
    all: () => p.evaluate(() => {
      const F = CTSheet, m = F.page.model, g = m.g, end = g.extent(), cells = {};
      for (let i = 0; i <= end.r; i++) for (let j = 0; j <= end.c; j++) { const x = m.raw(i, j); if (x) cells[F.colName(j) + (i + 1)] = [g.editText(x, F.parseStyle(x.s).f), F.format(g.at(i, j), F.parseStyle(x.s).f), x.s].map(t => t.replace(/\u00a0|\u202f/g, ' ')); }
      return { cells, widths: g.cols.slice(0, end.c + 1).map(c => c[1]), frozen: [g.fr, g.fc] };
    }),
    saved: () => p.waitForFunction(() => { const s = CTSheet.page.sync; return !s.dirty && !s.sent && s.kind === 'saved'; }),
    /** Ждёт сохранения и сверяет: в браузере и в базе одно и то же. */
    same: async id => {
      await h.saved();
      const mine = await p.evaluate(() => { const g = CTSheet.page.model.g, cells = []; for (const row of g.cells.values()) for (const x of row.values()) cells.push([x.r, x.c, x.v, x.s].join('|')); return { sum: CTSheet.checksum(g), cells: cells.sort(), rev: CTSheet.page.sync.rev }; });
      const cells = k.all('SELECT RowId, ColId, Value, Style FROM OrgSheetCells WHERE SheetId=?', id).map(c => [c.RowId, c.ColId, c.Value, c.Style].join('|')).sort(), sheet = k.one('SELECT * FROM OrgSheets WHERE Id=?', id);
      assert.deepEqual(mine.cells, cells); assert.equal(mine.rev, sheet.Rev); assert.equal(sheet.Cells, cells.length, 'счётчик ячеек');
      return mine;
    }
  };
  return h;
};
