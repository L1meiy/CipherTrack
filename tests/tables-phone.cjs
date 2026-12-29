// Таблицы на телефоне: касания, ввод с клавиатурой на пол-экрана, ручки выделения, долгое нажатие, прокрутка пальцем.
const { run, assert, sleep, step } = require('./kit.cjs');

run(async k => {
  const p = await k.phone(), h = require('./sheet-kit.cjs')(k, p), cdp = await p.context().newCDPSession(p);
  const touch = (type, ...points) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y]) => ({ x, y })) });
  const spot = async a => (Array.isArray(a) ? a : h.at(a)), focused = () => p.evaluate(() => document.activeElement.id);
  const tap = async a => { await p.touchscreen.tap(...await spot(a)); await h.frame(); };
  const press = async a => { await touch('touchStart', await spot(a)); await sleep(700); await touch('touchEnd'); await p.waitForSelector('.sh-menu'); await h.frame(); };
  const slide = async (from, to, steps = 8) => {
    await touch('touchStart', from);
    for (let n = 1; n <= steps; n++) { await touch('touchMove', from.map((v, i) => v + (to[i] - v) * n / steps)); await sleep(16); }
    await touch('touchEnd'); await h.frame();
  };
  const middle = async selector => { const b = await p.locator(selector).first().boundingBox(); return [b.x + b.width / 2, b.y + b.height / 2]; };
  const tool = async act => { const b = p.locator(`[data-do=${act}]`).first(); await b.scrollIntoViewIfNeeded(); await b.tap(); await h.frame(); };
  const away = async () => { await p.touchscreen.tap(380, 836); await h.frame(); assert.equal(await p.locator('.sh-menu').count(), 0); };

  await k.create(p, 'Анна Смирнова', 'anna', 'Альфа');
  await p.goto('/Tables/Index'); await k.shot(p, 'phone-tables');
  const id = await h.create('', 'Бюджет'); await k.shot(p, 'phone-sheet');
  assert(await p.evaluate(() => CTSheet.touch), 'сенсорный режим');
  assert(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth && document.body.scrollHeight <= innerHeight + 1), 'страница не шире и не выше экрана');

  // ----- Первое касание выделяет, второе открывает клавиатуру -----
  await tap('B3'); assert.equal(await h.addr(), 'B3'); assert.notEqual(await focused(), 'sh-fx');
  await tap('B3'); assert.equal(await focused(), 'sh-fx'); await p.keyboard.press('Control+A'); await p.keyboard.type('12500'); await p.tap('#sh-ok'); await h.frame();
  assert.equal(await h.raw('B3'), '12500'); assert.notEqual(await focused(), 'sh-fx');
  await tap('B4'); await tap('B4'); await p.keyboard.press('Control+A'); await h.type('700');
  assert.deepEqual([await h.raw('B4'), await h.addr(), await focused()], ['700', 'B5', 'sh-fx'], 'Enter — следующая строка, клавиатура остаётся');
  await p.keyboard.press('Control+A'); await p.keyboard.type('55'); await tap('D8'); assert.deepEqual([await h.raw('B5'), await h.addr()], ['55', 'D8'], 'касание другой ячейки сохраняет ввод');
  // Ячейки в формулу — касанием, функция — из подсказки
  await tap('G3'); await tap('G3'); await p.keyboard.type('='); await tap('B3'); await p.keyboard.type('+'); await tap('B4'); assert.equal(await p.inputValue('#sh-fx'), '=B3+B4'); await k.shot(p, 'phone-formula');
  await p.tap('#sh-ok'); await h.frame(); assert.equal(await h.val('G3'), '13 200 ₽');
  await tap('G4'); await tap('G4'); await p.keyboard.type('=сум'); await p.locator('.sh-tips button').first().tap(); await h.frame(); await tap('B3'); await p.tap('#sh-ok'); await h.frame(); assert.equal(await h.raw('G4'), '=СУММ(B3)');
  step('ввод');

  // ----- Ручки выделения, меню долгим нажатием, прокрутка -----
  await tap('B3'); await slide(await middle('.th.z'), await h.spot('C6')); assert.equal(await h.addr(), 'B3:C6');
  await slide(await middle('.th.a'), await h.spot('B2')); assert.equal(await h.addr(), 'B2:C6');
  await press('C4'); assert.equal(await h.addr(), 'B2:C6', 'меню на выделенном не сбрасывает выделение'); await k.shot(p, 'phone-menu'); await away();
  await press('D9'); assert.equal(await h.addr(), 'D9'); await h.menu('Вставить строку выше'); await h.saved();
  await p.evaluate(() => { document.getElementById('sh-grid').scrollTop = 0; }); await slide([200, 600], [200, 300], 10); await sleep(500);
  assert(await p.evaluate(() => document.getElementById('sh-grid').scrollTop) > 150, 'таблица прокрутилась'); assert.equal(await p.locator('.sh-menu').count(), 0);
  step('выделение и прокрутка');

  // ----- Панель: полужирный, цвет, сортировка, поиск; ширина столбца пальцем -----
  await tap('B4'); const plain = await h.style('B4'); await tool('b'); assert.notEqual(await h.style('B4'), plain); await tool('b'); assert.equal(await h.style('B4'), plain);
  await tool('paint'); await p.locator('.sh-colours button').nth(4).tap(); await h.frame(); assert.match(await h.style('B4'), /g[a-z]+/);
  await tool('sort'); await p.waitForSelector('.sh-menu'); await away();
  await tool('find'); await p.keyboard.type('аренда'); await p.waitForFunction(() => /1 из/.test(document.getElementById('sh-find-n').textContent)); await p.locator('[data-find="0"]').tap();
  await p.evaluate(() => { document.getElementById('sh-grid').scrollLeft = 0; }); await h.frame(); await tap(await h.head('B')); assert.equal(await h.addr(), 'B:B');
  const was = await h.width('B'), grip = await middle('.rz[data-col="1"]'); await slide(grip, [grip[0] + 60, grip[1]]); assert(Math.abs(await h.width('B') - was - 60) <= 2, 'ширина столбца');
  step('панель');

  // ----- Клавиатура закрывает пол-экрана: ячейка остаётся на виду -----
  await p.evaluate(() => { document.getElementById('sh-grid').scrollTop = 400; }); await h.frame();
  const low = await p.evaluate(() => { const v = CTSheet.page.view, b = document.getElementById('sh-grid'); return v.rowAt(v.fh + b.scrollTop + b.clientHeight - 60); });
  await tap('B' + low); await tap('B' + low);
  await p.evaluate(() => { Object.defineProperty(visualViewport, 'height', { configurable: true, get: () => 460 }); visualViewport.dispatchEvent(new Event('resize')); }); await h.frame(); await sleep(200);
  const bottom = (await h.spot('B' + low, 0.5, 1))[1]; assert(bottom <= 461, 'ячейка над клавиатурой: ' + bottom);
  await p.tap('#sh-ok'); await p.evaluate(() => { delete visualViewport.height; visualViewport.dispatchEvent(new Event('resize')); }); await h.frame(); assert.equal(await p.evaluate(() => document.body.style.height), '');
  await h.same(id);
  step('экранная клавиатура');

  // ----- Флажок переключается касанием; таблица помещается на маленьком и повёрнутом экране -----
  await h.create('', 'Список дел'); await tap('A2'); assert.equal(await h.val('A2'), 'ИСТИНА'); await tap('A2'); assert.equal(await h.val('A2'), 'ЛОЖЬ');
  for (const [width, height] of [[844, 390], [320, 640]]) {
    await p.setViewportSize({ width, height }); await h.frame(); await sleep(300); await k.shot(p, 'phone-' + width);
    assert(await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth && document.getElementById('sh-grid').clientHeight > 100), 'помещается ' + width + '×' + height);
  }
  step('флажок и размеры экрана');
});
