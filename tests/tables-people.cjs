// Одна таблица у нескольких человек: правки сразу у всех, обрыв связи, доступ, другая организация, выход из аккаунта и исключение.
// STEPS — сколько случайных действий делает каждое окно в последней части (по умолчанию 80).
const { run, assert, sleep, step } = require('./kit.cjs');
const kit = require('./sheet-kit.cjs');

run(async k => {
  const small = { viewport: { width: 1200, height: 760 } }, a = await k.page(small), b = await k.page(small), A = kit(k, a), B = kit(k, b);
  await k.create(a, 'Анна Смирнова', 'anna', 'Альфа'); const alfa = k.org('Альфа');
  await k.register(b, 'Борис Котов', 'boris', alfa.InviteCode); await k.register(await k.page(), 'Вера', 'vera', alfa.InviteCode);
  const id = await A.create('Склад 🎉 №1', 'Склад'), url = '/Tables/Open/' + id; assert.equal(k.one('SELECT Name FROM OrgSheets').Name, 'Склад 🎉 №1');
  const at = (p, r, c, v) => p.waitForFunction(([r, c, v]) => CTSheet.page.model.g.at(r, c) === v, [r, c, v]); // строка и столбец — с нуля
  const count = v => k.count('OrgSheetCells WHERE SheetId=? AND Value=?', id, v);
  await b.goto(url); await B.ready();

  // ----- Видят друг друга и правки -----
  await a.waitForSelector('#sh-people .sh-face'); assert.match(await a.getAttribute('#sh-people .sh-face', 'title'), /Борис Котов/);
  await B.click('C3'); await a.waitForSelector('.mk.who'); await k.shot(a, 'sheet-people');
  await A.click('D2'); await A.type('100'); await at(b, 1, 5, 65);
  // Анна вставляет строку выше, пока Борис пишет: его текст попадает в свою строку
  await B.click('A4'); await B.type('Товар 3 (новый)', '');
  await A.right('A2'); await A.menu('Вставить строку выше'); await A.saved(); await at(b, 4, 0, 'Товар 3');
  await B.key('Enter'); assert.equal(await B.val('A5'), 'Товар 3 (новый)'); assert.equal(await B.addr(), 'A6'); await at(a, 4, 0, 'Товар 3 (новый)');
  // Удаляет строку, в которой Борис пишет, и возвращает её
  await B.click('A3'); await B.type('пишу сюда', ''); await A.right(await A.row(3)); await A.menu('Удалить строку 3'); await B.toast(/удалил коллега/);
  await A.key('Control+z'); await at(b, 2, 0, 'Товар 1');
  await A.click('J1'); await B.click('K1');
  await Promise.all([[A, 'а'], [B, 'б']].map(async ([h, letter]) => { for (let i = 1; i <= 12; i++) await h.type(letter + i); }));
  await A.saved(); await B.saved(); await sleep(400); const [mine, his] = [await A.same(id), await B.same(id)]; assert.deepEqual(mine.cells, his.cells); assert.equal(mine.sum, his.sum);
  step('правки сразу у всех');

  // ----- Обрыв связи -----
  await b.context().setOffline(true); await B.click('B9'); await B.type('без связи'); await b.waitForSelector('#sh-status.offline');
  await A.click('C9'); await A.type('а я онлайн'); await A.saved();
  await b.context().setOffline(false); await B.saved(); await at(b, 8, 2, 'а я онлайн'); await at(a, 8, 1, 'без связи');
  step('обрыв связи');

  // ----- Доступ -----
  await a.click('#sh-access'); await A.menu('Команда только смотрит'); await b.waitForSelector('#sheet.ro');
  assert.equal(await b.innerText('#sh-access'), 'Только просмотр'); assert.equal(await b.isVisible('[data-do=b]'), false);
  await B.click('B9'); await B.type('нельзя'); await sleep(300); assert.equal(await B.val('B9'), 'без связи'); await k.shot(b, 'sheet-readonly');
  const send = (path, body) => b.evaluate(async ([path, body]) => (await fetch(path, body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {})).status, [path, body]);
  assert.equal(await send('/Tables/Save/' + id, { tab: 'x', ops: [], cells: [[1, 1, 'взлом', '']] }), 403);
  await a.click('#sh-access'); await A.menu('Меняет вся команда'); await b.waitForSelector('#sheet:not(.ro)'); await B.click('B9'); await B.type('снова можно'); await at(a, 8, 1, 'снова можно');
  await a.fill('#sh-name', 'Склад на январь'); await a.press('#sh-name', 'Enter'); await b.waitForFunction(() => document.querySelector('#sh-name').value === 'Склад на январь');
  await a.click('#sh-access'); await A.menu('Только я и администраторы'); await b.waitForSelector('#sh-gone:not([hidden])'); await k.shot(b, 'sheet-closed');
  await b.goto(url); assert.match(b.url(), /Tables\/Index/);
  assert.deepEqual([await send('/Tables/Data/' + id), await send('/Tables/Save/' + id, { tab: 'x', ops: [], cells: [] })], [404, 404]);
  await a.click('#sh-access'); await A.menu('Меняет вся команда'); await A.toast(/Меняет вся команда/);
  step('доступ');

  // ----- Борис открыл другую организацию в соседней вкладке: таблица остаётся в своей -----
  const v = await k.page(); await k.create(v, 'Галина', 'galina', 'Бета'); const beta = k.org('Бета');
  await b.goto(url); await B.ready(); const b2 = await k.page({ ctx: b.context() }); await b2.goto('/Orgs/Index');
  await k.post(b2, '/Orgs/JoinByCode', { inviteCode: beta.InviteCode }); assert.equal(k.user('boris').OrgCode, beta.InviteCode);
  await B.toast(/из «Альфа»/); assert(b.url().endsWith(url)); await B.click('B10'); await B.type('из первой организации'); await B.saved(); assert.equal(count('из первой организации'), 1);
  assert.equal((await k.post(b, '/Tables/Update/' + id, { name: 'чужое имя' }, { Accept: 'application/json' })).status, 400);
  await k.post(b, '/Tables/Copy', { id }, { 'X-Org': String(alfa.Id) }); const copy = k.one('SELECT * FROM OrgSheets ORDER BY Id DESC'); assert.deepEqual([copy.OrganizationId, copy.CreatedById], [alfa.Id, k.user('boris').Id]);
  await k.post(b, '/Tables/Delete', { id: copy.Id }); assert.equal(k.count('OrgSheets'), 1);
  assert(k.all("SELECT OrganizationId FROM Logs WHERE Action LIKE 'SHEET%'").every(l => l.OrganizationId === alfa.Id), 'в журнале своей организации');
  await k.post(b2, '/Orgs/Switch', { id: beta.Id, to: '/Tasks/Index' }); await b2.goto(url); await kit(k, b2).ready(); assert.equal(await k.openOrg(b2), 'Альфа', 'ссылка открывает нужную организацию');
  await v.goto(url); assert.match(v.url(), /Tables\/Index/, 'чужому не открывается');
  step('другая организация');

  // ----- Вышли из аккаунта в соседней вкладке: ввод ждёт, под чужим именем не сохраняется -----
  await k.logout(b2); await sleep(500); await B.click('A11'); await B.type('после выхода'); await b.waitForFunction(() => /вышли из аккаунта/.test(document.getElementById('sh-status').textContent)); assert.equal(count('после выхода'), 0);
  await k.login(b2, 'boris'); await B.saved(); await B.same(id); await at(a, 10, 0, 'после выхода');
  await k.logout(b2); await k.login(b2, 'vera'); await B.click('A12'); await B.type('чужое'); await b.waitForSelector('#sh-gone:not([hidden])'); assert.equal(count('чужое'), 0); await k.shot(b, 'sheet-stale');
  await b.click('#sh-gone a'); await b.waitForFunction(() => window.CTSheet && CTSheet.page && document.getElementById('sh-gone').hidden); assert.equal(await b.evaluate(() => +document.querySelector('.sb').dataset.me), k.user('vera').Id);
  await B.click('A13'); await b.keyboard.type('недописано'); await k.post(a, '/Roles/KickMember', { userId2: k.user('vera').Id }); assert(!k.member('vera', 'Альфа'));
  await b.waitForSelector('#sh-gone:not([hidden])'); assert.equal(await send('/Tables/Data/' + id), 404); await b.close(); await b2.close();
  step('выход из аккаунта и исключение');

  // ----- Четыре окна, три человека, случайные правки и обрывы связи: в конце у всех одно и то же -----
  const pages = [a, await k.page({ ctx: a.context() })];
  for (const login of ['boris', 'dina']) {
    const p = await k.page(); if (login === 'boris') { await k.login(p, login); await p.goto('/Orgs/Open?id=' + alfa.Id); } else await k.register(p, 'Дина', login, alfa.InviteCode);
    pages.push(p);
  }
  const kits = pages.map(p => kit(k, p)); for (const p of pages.slice(1)) await p.goto(url); for (const h of kits) await h.ready();
  for (let round = 0; round < 2; round++) {
    const jobs = pages.map((p, n) => p.evaluate(chaos, [Number(process.env.STEPS) || 80, 77 + round * 1000 + n * 131]));
    const off = pages[2 + round].context(); await sleep(700); await off.setOffline(true); await sleep(2500); await off.setOffline(false);
    await Promise.all(jobs); for (const h of kits) await h.saved(); await sleep(3200); for (const h of kits) await h.saved();
    const seen = []; for (const h of kits) { const s = await h.same(id); seen.push(s.rev + '/' + s.sum); } assert.equal(new Set(seen).size, 1, seen.join(' '));
    const shown = await Promise.all(pages.map(p => p.evaluate(() => { const g = CTSheet.page.model.g, out = []; for (let i = 0; i < g.rows.length; i++) for (let j = 0; j < g.cols.length; j++) { const v = g.at(i, j); if (v !== null) out.push(i + ':' + j + '=' + v); } return out.join('|'); })));
    assert.equal(new Set(shown).size, 1, 'значения формул у всех одинаковы');
  }
  step('случайные правки в четырёх окнах');

  // ----- Копия и удаление -----
  await a.click('#sh-more'); await A.menu('Создать копию'); await a.waitForURL(u => /Open\/\d+$/.test(u.href) && !u.href.endsWith('/' + id)); await A.ready(); assert.equal(await a.inputValue('#sh-name'), 'Склад на январь — копия');
  await a.goto(url); await A.ready(); await a.click('#sh-more'); await A.menu('Удалить таблицу'); await a.waitForURL('**/Tables/Index'); await k.shot(a, 'sheet-list');
  await pages[2].waitForSelector('#sh-gone:not([hidden])'); assert.equal(k.count('OrgSheetCells WHERE SheetId=?', id), 0);
  step('копия и удаление');
});

/** Случайные действия человека в открытой таблице. */
async function chaos([steps, seed]) {
  const rnd = n => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return Math.floor(seed / 65536) % n; };
  const page = CTSheet.page, m = page.model, g = m.g;
  const TEXTS = ['', 'Привет, мир', 'эмодзи 🎉👨‍👩‍👧 и é', 'две\nстроки', '"кавычки"; \\ слэш <b>&amp;', '=A1+B2', '=СУММ(A1:C5)', '=ЕСЛИ(B2>5;"да 🎈";"нет")', '15%', '1 250,50 ₽', '31.12.2026', '007', "'=текст", 'ИСТИНА', '\t', 'x'.repeat(300)], text = () => TEXTS[rnd(TEXTS.length)];
  for (let n = 0; n < steps; n++) {
    const rows = g.rows.length, cols = g.cols.length, i = rnd(Math.min(rows, 14)), j = rnd(Math.min(cols, 8)), what = rnd(26);
    let c = null;
    if (what < 11) c = { ops: [], cells: [[g.rows[i], m.colId(j), ...m.typed(text() + (rnd(3) ? '' : ' ' + rnd(1000)), m.style(i, j))]] };
    else if (what === 11) c = m.insertRows(i, 1 + rnd(3));
    else if (what === 12 && rows > 12) c = m.deleteRows(i, Math.min(rows - 1, i + rnd(3)));
    else if (what === 13 && cols < 40) c = m.insertCols(j, 1 + rnd(2));
    else if (what === 14 && cols > 6) c = m.deleteCols(j, j);
    else if (what === 15) c = { ops: [['w', m.colId(j), 60 + rnd(200)]], cells: [] };
    else if (what === 16) c = { ops: [['fz', rnd(3), rnd(3)]], cells: [] };
    else if (what === 17) c = m.sort({ r1: 0, r2: Math.min(rows - 1, 11), c1: 0, c2: Math.min(cols - 1, 6) }, j, !!rnd(2));
    else if (what === 18) c = m.pasteText(Array.from({ length: 1 + rnd(4) }, () => Array.from({ length: 1 + rnd(3) }, text)), i, j);
    else if (what === 19) c = m.restyle({ r1: i, r2: i + 2, c1: j, c2: j + 1 }, s => { s.b = !s.b; s.g = ['', 'red', 'blue'][rnd(3)]; });
    else if (what === 20) c = m.clear({ r1: i, r2: i + rnd(3), c1: j, c2: j + rnd(2) });
    else if (what === 21) c = m.move({ r1: i, r2: i + 1, c1: j, c2: j + 1 }, rnd(12), rnd(6));
    else if (what === 22) c = m.fill({ r1: i, r2: i + 1, c1: j, c2: j }, { r1: i, r2: i + 4, c1: j, c2: j });
    else document.querySelector(`[data-do=${what === 25 ? 'redo' : 'undo'}]`).click();
    if (c) page.run(c);
    if (rnd(3)) await new Promise(done => setTimeout(done, rnd(90)));
  }
}
