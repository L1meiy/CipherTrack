// Действия раздела «Таблицы»: node tests/sheet-model.cjs — браузер и сервер не нужны.
'use strict';
const path = require('path');
const F = require(path.join(__dirname, '..', 'wwwroot', 'js', 'sheet-model.js'));

let checks = 0, failed = 0;
function is(actual, expected, what) {
  checks++;
  const a = JSON.stringify(actual), b = JSON.stringify(expected);
  if (a === b) return;
  failed++;
  console.error(`✗ ${what}\n    получилось: ${a}\n    ожидалось:  ${b}`);
}
function sheet(rows, fr = 0) {
  const g = new F.Grid(), m = new F.SheetModel(g);
  g.setLayout({ rows: Array.from({ length: rows.length + 6 }, (_, i) => i + 1), cols: Array.from({ length: Math.max(8, rows[0].length + 2) }, (_, i) => [i + 1, 100]), fr, fc: 0 });
  rows.forEach((line, i) => line.forEach((t, j) => { if (t) { const [v, s] = m.typed(t, ''); g.set(g.rows[i], g.cols[j][0], v, s); } }));
  return m;
}
const spaces = t => t.replace(/[\u00a0\u202f]/g, ' ');
const at = a => { const p = /^([A-Z]+)(\d+)$/.exec(a); return [p[2] - 1, F.colIndex(p[1])]; };
const box = a => { const [x, y] = a.split(':'), [r1, c1] = at(x), [r2, c2] = at(y || x); return { r1, c1, r2, c2 }; };
/** Как ячейки видит человек: формулы — формулами, остальное — значениями. */
const see = (m, a) => { const b = box(a), out = []; for (let i = b.r1; i <= b.r2; i++) { const line = []; for (let j = b.c1; j <= b.c2; j++) { const x = m.raw(i, j); line.push(x ? m.g.editText(x, F.parseStyle(x.s).f) : ''); } out.push(line.join('|')); } return out; };
const val = (m, a) => { const v = m.g.at(...at(a)); return v instanceof F.CellError ? v.toString() : v; };
const snap = m => JSON.stringify([m.g.layout(), [...m.g.cells].map(([r, row]) => [r, [...row.values()].map(x => [x.c, x.v, x.s]).sort((a, b) => a[0] - b[0])]).filter(r => r[1].length).sort((a, b) => a[0] - b[0])]);
/** Выполняет действие, проверяет, что отмена возвращает всё как было, и оставляет таблицу после действия. */
function act(m, change, what) {
  const before = snap(m), undo = m.apply(change), after = snap(m), redo = m.apply(undo);
  is(snap(m), before, what + ': отмена');
  m.apply(redo);
  is(snap(m), after, what + ': повтор');
}

const shop = () => sheet([['Товар', 'Цена', 'Кол-во', 'Сумма'], ['Чай', '120', '2', '=B2*C2'], ['Кофе', '350', '1', '=B3*C3'], ['Сахар', '80', '3', '=B4*C4'], ['Итого', '', '=СУММ(C2:C4)', '=СУММ(D2:D4)']]);

// ---------- Строки и столбцы ----------
{
  const m = shop();
  act(m, m.insertRows(4, 1), 'строка перед итогом');
  is(see(m, 'A5:D6'), ['|||=B5*C5', 'Итого||=СУММ(C2:C5)|=СУММ(D2:D5)'], 'новая строка считается и попадает в итог');
  act(m, m.insertRows(2, 2), 'две строки в середину');
  is(see(m, 'D2:D8'), ['=B2*C2', '=B3*C3', '=B4*C4', '=B5*C5', '=B6*C6', '=B7*C7', '=СУММ(D2:D7)'], 'формулы столбца в новых строках');
  act(m, m.insertRows(0, 1), 'строка над шапкой'); is(see(m, 'A1:D2'), ['|||', 'Товар|Цена|Кол-во|Сумма'], 'шапка не копируется');
}
{
  const m = shop();
  act(m, m.deleteRows(3, 3), 'удалить последнюю строку диапазона'); is(see(m, 'C4:D4'), ['=СУММ(C2:C3)|=СУММ(D2:D3)'], 'диапазон сжался'); is(val(m, 'D4'), 590, 'и сумма верна');
  act(m, m.deleteRows(1, 1), 'удалить первую'); is(see(m, 'D3'), ['=СУММ(D2:D2)'], 'сжался сверху');
  act(m, m.deleteRows(1, 1), 'удалить единственную'); is(val(m, 'D2'), '#ССЫЛКА!', 'диапазона больше нет');
}
{
  const m = shop(); act(m, m.deleteCols(1, 1), 'удалить столбец'); is(val(m, 'C2'), '#ССЫЛКА!', 'формула видит потерю'); is(see(m, 'C2'), ['=#ССЫЛКА!*B2'], 'и показывает её');
  const n = sheet([['Янв', 'Фев', 'Мар', 'Итого'], ['1', '2', '3', '=СУММ(A2:C2)']]);
  act(n, n.insertCols(3, 1), 'столбец перед итогом'); is(see(n, 'E2'), ['=СУММ(A2:D2)'], 'итог по строке растянулся');
  act(n, n.deleteCols(0, 1), 'удалить первые столбцы'); is(see(n, 'C2'), ['=СУММ(A2:B2)'], 'итог по строке сжался');
}
{
  const m = sheet([['Дата', 'Приход', 'Остаток'], ['1', '10', '=B2'], ['2', '20', '=C2+B3'], ['3', '30', '=C3+B4']], 1);
  act(m, m.insertRows(4, 1), 'остаток с переносом'); is(see(m, 'C5'), ['=C4+B5'], 'формула ссылается на строку выше'); is(m.g.fr, 1, 'закрепление на месте');
  act(m, { ops: [['fz', 2, 1]], cells: [] }, 'закрепить'); act(m, m.deleteRows(1, 1), 'удалить закреплённую'); is([m.g.fr, m.g.fc], [1, 1], 'закрепление уменьшилось');
}

// ---------- Сортировка ----------
{
  const m = shop(), a = m.list(2, 1);
  is(a, box('A2:D4'), 'шапка и итог не сортируются');
  act(m, m.sort(a, 1, false), 'сортировка по цене'); is(see(m, 'A2:D5'), ['Сахар|80|3|=B2*C2', 'Чай|120|2|=B3*C3', 'Кофе|350|1|=B4*C4', 'Итого||=СУММ(C2:C4)|=СУММ(D2:D4)'], 'строки поменялись, итог на месте');
  is(val(m, 'D5'), 830, 'итог верен'); is(m.sort(m.list(2, 1), 1, false), null, 'повторная сортировка ничего не меняет');
  act(m, m.sort(m.list(0, 0), 0, true), 'сортировка по названию из шапки'); is(see(m, 'A2:A4'), ['Чай', 'Сахар', 'Кофе'], 'по убыванию');
}
{
  const m = sheet([['', '']]);
  is([m.typed('раз\nдва', 'b'), m.typed('раз\nдва', 'ft'), m.typed('=1+\n2', ''), m.typed('раз\n', '')], [['раз\nдва', 'b;w'], ['раз\nдва', 'w;ft'], ['=1+\n2', ''], ['раз\n', '']], 'несколько строк в ячейке включают перенос');
}
{
  const m = sheet([['Статья', 'Сумма'], ['Б', '2'], ['А', '1'], ['Доходы', '=СУММ(B2:B3)'], ['Г', '4'], ['В', '3'], ['Расходы', '=СУММ(B5:B6)'], ['Прибыль', '=B4-B7']]);
  is([m.list(1, 0), m.list(3, 0), m.list(5, 1), m.list(6, 0)], [box('A2:B3'), box('A2:B3'), box('A5:B6'), box('A5:B6')], 'список кончается строкой «Итого»');
  act(m, m.sort(m.list(5, 0), 0, false), 'сортировка второго списка'); is(see(m, 'A5:B7'), ['В|3', 'Г|4', 'Расходы|=СУММ(B5:B6)'], 'итоги не сдвинулись');
}
{
  const m = sheet([['Имя', 'Балл', '', 'Курс'], ['Б', '2', '', '90'], ['А', '=B2+1', '', '100'], ['В', '', '', '']]);
  act(m, m.sort(m.list(1, 0), 0, false), 'сортировка рядом с другим блоком'); is(see(m, 'A2:D4'), ['А|=B3+1||90', 'Б|2||100', 'В|||'].map((s, i) => (i ? s : 'А|=B1+1||90')), 'соседний блок не тронут, относительный адрес сдвинулся, как в Excel');
}
{
  const m = sheet([['5'], [''], ['1'], ['x'], ['=1/0'], ['ИСТИНА']]);
  act(m, m.sort(box('A1:A6'), 0, true), 'разные типы по убыванию'); is([1, 2, 3, 4, 5, 6].map(n => val(m, 'A' + n)), [true, 'x', 5, 1, '#ДЕЛ/0!', null], 'пустые всегда внизу');
}

// ---------- Протягивание ----------
const pull = (rows, src, dst, seeRange) => { const m = sheet(rows); act(m, m.fill(box(src), box(dst)), `протянуть ${src} до ${dst}`); return see(m, seeRange || dst); };
is(pull([['1'], ['2']], 'A1:A2', 'A1:A5'), ['1', '2', '3', '4', '5'], 'ряд чисел'); is(pull([['5']], 'A1:A1', 'A1:A3'), ['5', '5', '5'], 'одно число копируется');
is(pull([['01.01.2026']], 'A1', 'A1:A3'), ['01.01.2026', '02.01.2026', '03.01.2026'], 'даты по дням'); is(pull([['31.12.2025'], ['07.01.2026']], 'A1:A2', 'A1:A3'), ['31.12.2025', '07.01.2026', '14.01.2026'], 'даты по неделям');
is(pull([['Ноябрь']], 'A1', 'A1:C1'), ['Ноябрь|Декабрь|Январь'], 'месяцы вправо'); is(pull([['ПН']], 'A1', 'A1:A3'), ['ПН', 'ВТ', 'СР'], 'дни недели'); is(pull([['Задача 9']], 'A1', 'A1:A3'), ['Задача 9', 'Задача 10', 'Задача 11'], 'номер в тексте');
is(pull([["'007"]], 'A1', 'A1:A2'), ["'007", "'008"].map(s => s.replace("'", '')), 'нули впереди'); is(pull([['', ''], ['', ''], ['3'], ['5']], 'A3:A4', 'A1:A4'), ['-1', '1', '3', '5'], 'вверх');
is(pull([['1', '2', '=A1+B1'], ['3', '4']], 'C1', 'C1:C2'), ['=A1+B1', '=A2+B2'], 'формула вниз'); is(pull([['1', '=$A$1*2']], 'B1', 'B1:D1'), ['=$A$1*2|=$A$1*2|=$A$1*2'], 'закреплённый адрес'); is(pull([['а'], ['б']], 'A1:A2', 'A1:A5'), ['а', 'б', 'а', 'б', 'а'], 'повтор текста');

// ---------- Буфер ----------
{
  const m = shop();
  act(m, m.paste(m.copy(box('D2:D2')), box('E2:E4')), 'формула в выделение'); is(see(m, 'E2:E4'), ['=C2*D2', '=C3*D3', '=C4*D4'], 'повторилась со сдвигом');
  const c = m.paste(m.copy(box('A1:D5')), box('A10:A10')); is(c.area, box('A10:D14'), 'вставка выросла вниз'); act(m, c, 'вставка за край'); is(see(m, 'D14'), ['=СУММ(D11:D13)'], 'адреса новых строк'); is(val(m, 'D14'), 830, 'и сумма');
  act(m, m.move(box('B2:B4'), 1, 6), 'перенос столбца цен'); is(see(m, 'D2:D5'), ['=G2*C2', '=G3*C3', '=G4*C4', '=СУММ(D2:D4)'], 'формулы нашли новое место'); is(val(m, 'B2'), null, 'старое место пустое');
  act(m, m.move(box('D2:D4'), 5, 3), 'перенос диапазона целиком'); is(see(m, 'D5'), ['=СУММ(D6:D8)'], 'сумма следует за ним'); is(see(m, 'D6'), ['=G2*C2'], 'а сами формулы не меняются');
}
{
  const m = sheet([['']]);
  act(m, m.pasteText([['Имя', '1 200 ₽', '15%'], ['=B1*C1', '01.02.2026', '007']], 0, 0), 'вставка текста');
  is(see(m, 'A1:C2').map(spaces), ['Имя|1200|15%', '=B1*C1|01.02.2026|007'], 'значения разобраны'); is([m.style(0, 1), m.style(0, 2), m.style(1, 0), m.style(1, 1)], ['fm0₽', 'fp0', 'fm0₽', 'fd'], 'и форматы тоже'); is(val(m, 'A2'), 180, 'формула посчитана');
  is(m.typed('20', 'fp0')[0], '0.2', 'в процентной ячейке 20 — это 20%'); is(m.typed('5', 'fd'), ['5', ''], 'число в ячейке с датой'); is(m.typed('=5', 'ft'), ["'=5", 'ft'], 'текстовая ячейка'); is(m.typed('=СУММ(A1:A2', '')[0], '=СУММ({c1r1}:{c1r2})', 'забытая скобка');
  const big = m.pasteText(Array.from({ length: 6000 }, () => ['x']), 0, 0); is(m.refusal(big), null, 'лишние строки не вставляются'); is(big.cells.length, 5000, 'помещается ровно лимит');
  is(m.refusal({ ops: [['ir', 0, Array.from({ length: 5000 }, (_, i) => 5e6 + i)]], cells: [] }), 'В таблице может быть не больше 5000 строк', 'лимит строк'); is(typeof m.refusal(m.deleteRows(0, m.g.rows.length - 1)), 'string', 'все строки удалить нельзя');
}

// ---------- Оформление ----------
{
  const m = shop();
  act(m, m.restyle(box('A1:D1'), s => { s.b = true; }), 'жирная шапка'); is(m.style(0, 3), 'b', 'стало жирным'); act(m, m.clear(box('A1:D5')), 'очистить'); is([m.g.extent().r, m.style(0, 0)], [-1, 'b'], 'значений нет, оформление осталось');
  is(m.restyle({ r1: 0, c1: 0, r2: 4999, c2: 99 }, s => { s.i = true; }).cells.length < 10, true, 'вся таблица — только заполненная часть');
}

// ---------- Случайные действия: отмена всегда возвращает прежнюю таблицу, а вторая копия, получив те же действия, совпадает с первой ----------
{
  let seed = 7;
  const rnd = n => { seed = (seed * 1103515245 + 12345) % 2147483648; return Math.floor(seed / 2147483648 * n); };
  const m = shop(), copy = shop(), history = [], start = snap(m);
  const rect = () => { const r1 = rnd(m.g.rows.length), c1 = rnd(m.g.cols.length); return { r1, c1, r2: Math.min(m.g.rows.length - 1, r1 + rnd(4)), c2: Math.min(m.g.cols.length - 1, c1 + rnd(3)) }; };
  const words = ['5', '12,5', 'текст', '=B2*C2', '=СУММ(A1:C4)', '=A1&"!"', '01.02.2026', '', '=СУММ(B:B)', '=$A$1+B3'];
  for (let n = 0; n < 1500; n++) {
    const a = rect(), kind = rnd(11), g = m.g;
    const change = kind === 0 ? m.insertRows(a.r1, 1 + rnd(3)) : kind === 1 ? m.insertCols(a.c1, 1) : kind === 2 && g.rows.length > 8 ? m.deleteRows(a.r1, a.r2) : kind === 3 && g.cols.length > 6 ? m.deleteCols(a.c1, a.c1)
      : kind === 4 ? m.sort(a, a.c1, rnd(2) === 1) : kind === 5 ? m.fill(a, { ...a, r2: Math.min(g.rows.length - 1, a.r2 + 3) }) : kind === 6 ? m.paste(m.copy(a), rect()) : kind === 7 ? m.move(a, rnd(g.rows.length), rnd(g.cols.length))
      : kind === 8 ? m.restyle(a, s => { s.b = !s.b; }) : kind === 9 ? { ops: [['fz', rnd(3), rnd(2)]], cells: [] } : m.pasteText([[words[rnd(words.length)]]], a.r1, a.c1);
    if (!change || m.refusal(change)) continue;
    const plain = JSON.parse(JSON.stringify({ ops: change.ops, cells: change.cells }));
    history.push(m.apply(change));
    copy.apply(plain);
    if (snap(m) !== snap(copy) || F.checksum(m.g) !== F.checksum(copy.g)) { is(n, -1, 'копия разошлась на шаге'); break; }
    for (let i = 0; i < 3; i++) m.g.at(rnd(g.rows.length), rnd(g.cols.length));
  }
  while (history.length) m.apply(history.pop());
  is(snap(m), start, 'отмена всех случайных действий');
}

console.log(failed ? `Действия с таблицей: ошибок ${failed} из ${checks}` : `Действия с таблицей: все проверки пройдены (${checks})`);
process.exit(failed ? 1 : 0);
