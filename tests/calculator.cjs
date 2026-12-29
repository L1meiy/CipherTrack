// Калькулятор в браузере: клавиатура, кнопки, история, буфер обмена, вставка в поле и ячейку, быстрый переход, телефон. Сама арифметика — в calc.cjs.
const { run, assert, sleep, step } = require('./kit.cjs');

run(async k => {
  const p = await k.page({ permissions: ['clipboard-read', 'clipboard-write'] }), plain = s => s.replace(/[\u00a0\u202f]/g, ' ');
  const val = async (q = p) => plain(await q.inputValue('.cc-in')), out = async () => plain(await p.innerText('.cc-out')), clip = () => p.evaluate(() => navigator.clipboard.readText());
  const type = async (text, ...keys) => { await p.keyboard.type(text); for (const x of keys) await p.keyboard.press(x); };
  const opened = (q = p) => q.waitForSelector('.ct-calc:not([hidden])'), closed = (q = p) => q.locator('.ct-calc:not([hidden])').count().then(n => n === 0);
  await k.create(p, 'Анна Смирнова', 'anna', 'Альфа');
  const asked = []; p.on('request', r => { if (/calc\./.test(r.url())) asked.push(r.url()); });
  await p.goto('/Finance/Index'); await sleep(300); assert.equal(asked.length, 0, 'пока калькулятор не нужен, он не загружается');
  await p.click('.tb-calc'); await opened(); assert(asked.length && asked.every(u => /\?v=/.test(u)), 'адреса с версией');

  // ----- Клавиатура и кнопки -----
  await type('1250000+15%'); assert.equal(await val(), '1 250 000 + 15%'); assert.equal(await out(), '= 1 437 500'); await k.shot(p, 'calc-live');
  await type('', 'Enter'); assert.equal(await val(), '1 437 500'); assert.equal(await out(), '1 250 000 + 15% =');
  await type('/3='); assert.equal(await val(), '479 166,6666666667'); await type('*3='); assert.equal(await val(), '1 437 500', 'ответ помнит точную дробь');
  await type('5'); assert.equal(await val(), '5', 'цифра после ответа — новый пример'); await type('', 'Backspace');
  await type('5/0='); assert.equal(await out(), 'На ноль делить нельзя'); await type('', 'Backspace'); await type('2='); assert.equal(await val(), '2,5'); await type('', 'Escape'); assert.equal(await val(), '');
  await type('1234567+1', ...Array(6).fill('ArrowLeft')); await type('9'); assert.equal(await val(), '12 345 967 + 1', 'правка в середине'); await type('', 'Delete'); assert.equal(await val(), '1 234 597 + 1'); await type('', 'Escape');
  const press = async (q, ...keys) => { for (const x of keys) await q.click(`.cc-keys [data-k="${x}"]`); };
  await press(p, '()', '2', '+', '3', '()', '×', '4', ',', '5', '='); assert.equal(await val(), '22,5'); await press(p, '+', '×', '2'); assert.equal(await val(), '22,5 × 2', 'знак заменяется'); await press(p, 'C'); assert.equal(await val(), '');
  step('ввод');

  // ----- История и буфер обмена -----
  await p.click('.cc-list button:first-child'); assert.equal(await val(), '1 437 500'); await type('-'); await p.locator('.cc-list button').nth(3).click(); assert.equal(await val(), '1 437 500 − 2,5'); await type('', 'Escape');
  await type('10/4'); await p.click('[data-calc-copy]'); await sleep(200); assert.equal(await clip(), '2,5'); await p.focus('.cc-in'); await type('', 'End'); await type('+1', 'Control+C'); await sleep(100); assert.equal(await clip(), '3,5');
  await p.evaluate(() => navigator.clipboard.writeText('Итого: 1 500.50 руб.')); await type('', 'Control+A', 'Control+V'); await sleep(100); assert.equal(await val(), '1 500,50'); await type('', 'Escape');
  step('история и буфер обмена');

  // ----- Ответ — в поле формы; окно формы не закрывается -----
  await type('10/3'); await p.locator('[data-modal-open="fin-add"]').first().click(); await p.click('#fin-amount'); await sleep(250); await k.shot(p, 'calc-field');
  await p.click('[data-calc-into]'); assert.equal(await p.inputValue('#fin-amount'), '3,33'); assert.equal(await p.locator('.modal-ov.open').count(), 1); await type('', 'Escape'); await sleep(300);
  // На другой странице калькулятор открыт с тем же примером, но фокус не отбирает; его можно перетащить
  await p.goto('/Notes/Index'); await opened(); assert.equal(await val(), '10 ÷ 3'); assert.notEqual(await p.evaluate(() => document.activeElement.className), 'cc-in');
  const box = () => p.locator('.ct-calc').boundingBox(), drag = async (x, y) => { const b = await box(); await p.mouse.move(b.x + 60, b.y + 20); await p.mouse.down(); await p.mouse.move(x, y, { steps: 5 }); await p.mouse.up(); return box(); };
  const moved = await drag(300, 250); assert(Math.abs(moved.x - 240) < 2 && Math.abs(moved.y - 230) < 2, JSON.stringify(moved));
  const corner = await drag(3000, 3000); assert(corner.x + corner.width <= 1280 && corner.y + corner.height <= 800, 'из окна не уходит'); await p.reload(); await opened(); assert.equal(Math.round((await box()).x), Math.round(corner.x));
  await p.click('[data-calc-close]'); await p.reload(); await sleep(400); assert.equal(await p.locator('.ct-calc').count(), 0, 'закрытый остаётся закрытым');
  step('поле и окно');

  // ----- Быстрый переход: пример считается прямо в строке поиска -----
  await type('', 'Control+K'); await type('1200*3 + 10%'); await p.waitForFunction(() => /3.960/.test(document.querySelector('.cp-item')?.textContent || '')); await k.shot(p, 'calc-palette'); await type('', 'Enter'); await sleep(200); assert.equal(await clip(), '3960');
  await type('', 'Control+K'); await type('кальк', 'Enter'); await opened(); await p.click('[data-calc-close]');
  step('быстрый переход');

  // ----- Ответ — в ячейку таблицы и в недописанную формулу -----
  const h = require('./sheet-kit.cjs')(k, p); await h.create('Т'); await h.click('B2'); await p.click('.tb-calc'); await opened(); await p.focus('.cc-in'); await type('', 'Escape'); await type('99,5*2');
  assert.equal(await p.innerText('[data-calc-into]'), 'В ячейку B2'); await p.click('[data-calc-into]'); await h.frame(); assert.equal(await h.raw('B2'), '199');
  await h.click('C3'); assert.equal(await p.innerText('[data-calc-into]'), 'В ячейку C3', 'подпись идёт за выделением'); await type('=B2*'); await p.focus('.cc-in'); await type('', 'Control+A'); await type('1/8'); await p.click('[data-calc-into]'); assert.equal(await p.inputValue('#sh-fx'), '=B2*0,125'); await type('', 'Enter'); await h.frame(); assert.equal(await h.val('C3'), '24,875'); await h.saved();
  await p.click('.tb-logout'); await p.waitForURL(u => u.pathname === '/'); assert.deepEqual(await p.evaluate(() => Object.keys(sessionStorage).filter(x => /calc/.test(x))), [], 'после выхода расчётов не остаётся');
  step('таблица');

  // ----- Телефон -----
  const m = await k.phone(); await k.login(m, 'anna'); await m.goto('/Finance/Index'); assert.equal(await m.locator('.tb-calc').isVisible(), false);
  await m.tap('.tb-burger'); await sleep(350); await m.locator('.sb [data-calc]').scrollIntoViewIfNeeded(); await m.tap('.sb [data-calc]'); await opened(m); await sleep(350); assert.equal(await m.evaluate(() => document.body.classList.contains('sb-open')), false, 'меню закрылось');
  await press(m, '1', '2', '5', '0', '×', '3', '+', '1', '0', '%', '='); assert.equal(await val(m), '4 125'); await press(m, '÷', '7'); assert.notEqual(await m.evaluate(() => document.activeElement.className), 'cc-in', 'клавиатура телефона не поднимается'); await k.shot(m, 'calc-phone');
  await m.tap('[data-calc-close]'); await m.locator('[data-modal-open="fin-add"]').first().tap(); await m.tap('#fin-amount'); await sleep(200); await m.evaluate(() => CT.calc()); await opened(m); await sleep(300); await m.tap('[data-calc-into]'); await sleep(200);
  assert.equal(await m.inputValue('#fin-amount'), '589,29'); assert(await closed(m), 'окно уступает место полю');
  for (const [width, height] of [[320, 568], [360, 640], [844, 390], [667, 375], [1024, 600]]) {
    await m.setViewportSize({ width, height }); await m.evaluate(() => { if (!CT.calculator.opened) CT.calc(); }); await opened(m); await sleep(250);
    assert(await m.evaluate(() => { const b = document.querySelector('.ct-calc').getBoundingClientRect(), keys = document.querySelector('.cc-keys').getBoundingClientRect(); return b.left >= 0 && b.top >= 0 && b.right <= innerWidth && b.bottom <= innerHeight && keys.bottom <= b.bottom; }), 'помещается ' + width + '×' + height);
  }
  step('телефон');
});
