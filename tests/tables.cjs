// Редактор таблиц на компьютере: ввод, формулы, буфер обмена, строки и столбцы, оформление, сортировка, сохранение, Excel, CSV и печать.
const { run, assert, sleep, step } = require('./kit.cjs');
const fs = require('node:fs'), path = require('node:path');

run(async k => {
  const p = await k.page({ permissions: ['clipboard-read', 'clipboard-write'], acceptDownloads: true }), h = require('./sheet-kit.cjs')(k, p);
  await k.create(p, 'Анна Смирнова', 'anna', 'Альфа');
  const id = await h.create('Проверка');

  // ----- Ввод подряд: Enter вниз, Tab вправо, Enter после Tab — в начальный столбец -----
  await h.type('Товар', 'Tab'); await h.type('Цена', 'Tab'); await h.type('Штук', 'Tab'); await h.type('Сумма');
  assert.equal(await h.addr(), 'A2');
  await h.type('Чай', 'Tab'); await h.type('150,50', 'Tab'); await h.type('2', 'Tab'); await h.type('=B2*C2');
  await h.type('Кофе', 'Tab'); await h.type('1 200 ₽', 'Tab'); await h.type('3', 'Tab');
  assert.equal(await h.val('D2'), '301'); assert.equal(await h.val('B3'), '1 200 ₽');
  // Ячейки в формулу выбирают мышью и стрелками, имя функции — из подсказки
  await h.key('='); await h.click('B3'); await h.key('*', 'ArrowLeft'); assert.equal(await p.inputValue('#sh-edit'), '=B3*C3');
  await h.key('Enter'); assert.equal(await h.val('D3'), '3 600 ₽'); assert.equal(await h.addr(), 'A4');
  await h.click('D4'); await h.type('=сум', ''); await p.waitForSelector('#sh-tips button.on'); await h.key('Tab');
  await h.range('D2', 'D3'); await k.shot(p, 'tables-formula'); await h.key('Enter');
  assert.equal(await h.raw('D4'), '=СУММ(D2:D3)'); assert.equal(await h.val('D4'), '3 901 ₽');
  step('ввод и формулы');

  // ----- Правка, отмена и возврат -----
  await h.click('A2'); await h.key('F2'); await h.type(' чёрный'); await h.dbl('A3'); await h.key('End'); await h.type(' в зёрнах');
  await h.click('A2'); await p.click('#sh-fx'); await h.key('End'); await h.type(', 100 г');
  await h.click('A3'); await h.type('ошибка', 'Escape');
  assert.deepEqual([await h.val('A2'), await h.val('A3')], ['Чай чёрный, 100 г', 'Кофе в зёрнах']);
  await h.click('D2'); await h.key('F2', 'F4'); assert.equal(await p.inputValue('#sh-edit'), '=B2*$C$2'); await h.key('Escape');
  await h.click('A5'); await h.type('Скидка', ''); await h.click('B5'); await h.type('15%'); assert.equal(await h.val('A5'), 'Скидка', 'щелчок в другую ячейку сохраняет введённое');
  await h.key('Control+z', 'Control+z'); assert.equal(await h.val('A5') + await h.val('B5'), '');
  await h.key('Control+y', 'Control+Shift+z'); assert.equal(await h.val('A5') + await h.val('B5'), 'Скидка15%');
  await p.evaluate(() => document.getElementById('sh-edit').dispatchEvent(new KeyboardEvent('keydown', { key: 'я', code: 'KeyZ', ctrlKey: true, bubbles: true, cancelable: true })));
  assert.equal(await h.val('B5'), '', 'Ctrl+Я — та же отмена'); await h.key('Control+y');
  step('правка и отмена');

  // ----- Буфер обмена: формулы сдвигаются, вырезанные ячейки ведут ссылки за собой -----
  await h.click('D2'); await h.key('Control+c'); await h.click('E2'); await h.key('Control+v'); assert.equal(await h.raw('E2'), '=C2*D2'); await h.key('Control+z');
  await h.range('B2', 'B3'); await h.key('Control+x'); await h.click('F2'); await h.key('Control+v');
  assert.equal(await h.raw('D2'), '=F2*C2'); assert.equal(await h.val('B2') + await h.val('F2'), '150,5'); assert.equal(await h.val('D4'), '3 901 ₽');
  await h.key('Control+z'); assert.equal(await h.raw('D2'), '=B2*C2'); assert.equal(await h.val('B3'), '1 200 ₽');
  await p.evaluate(() => navigator.clipboard.writeText('Имя\tЧасы\nПётр\t8,5\n"Две\nстроки"\t10'));
  await h.click('H1'); await h.key('Control+v'); assert.equal(await h.val('I2'), '8,5'); assert.equal(await h.val('H3'), 'Две\nстроки'); assert.equal(await h.addr(), 'H1:I3');
  await h.range('A2', 'D2'); await h.key('Control+c'); assert.equal((await p.evaluate(() => navigator.clipboard.readText())).trim(), 'Чай чёрный, 100 г\t150,5\t2\t301');
  await h.click('C2'); await h.key('Control+c'); await h.range('C6', 'D8'); await h.key('Control+v'); assert.equal(await h.val('D8'), '2', 'одно значение на всё выделенное'); await h.key('Control+z', 'Escape');
  await h.same(id);
  step('буфер обмена');

  // ----- Маркер заполнения -----
  await h.click('K1'); await h.type('1'); await h.type('2'); await h.range('K1', 'K2'); await h.fill('K6'); assert.equal(await h.val('K6'), '6');
  await h.click('L1'); await h.type('=K1*10'); await h.click('L1'); const mark = await p.locator('.fh').first().boundingBox(); await p.mouse.dblclick(mark.x + 4, mark.y + 4); await h.frame();
  assert.equal(await h.val('L6') + '|' + await h.val('L7'), '60|', 'двойной щелчок — до конца соседнего столбца');
  await h.click('M1'); await h.type('понедельник'); await h.click('M1'); await h.fill('M4'); assert.equal(await h.val('M4'), 'четверг');
  // ----- Строки и столбцы: суммы растягиваются -----
  await h.right('A3'); await h.menu('Вставить строку ниже'); assert.equal(await h.raw('D5'), '=СУММ(D2:D4)'); assert.equal(await h.raw('D4'), '=B4*C4', 'формула продолжилась');
  await h.click('B4'); await h.type('100', 'Tab'); await h.type('1'); assert.equal(await h.val('D5'), '4 001 ₽');
  await h.right(await h.row(4)); await h.menu('Удалить строку 4'); assert.equal(await h.raw('D4'), '=СУММ(D2:D3)'); assert.equal(await h.val('D4'), '3 901 ₽');
  await h.right(await h.head('C')); await h.menu('Вставить столбец слева'); assert.equal(await h.raw('E2'), '=B2*D2'); await h.key('Control+z'); assert.equal(await h.raw('D2'), '=B2*C2');
  step('заполнение, строки и столбцы');

  // ----- Оформление, форматы и ширина -----
  await h.range('A1', 'D1'); await h.key('Control+b'); await h.tool('paint'); await p.click('.sh-colours [title="Синий"]'); await h.tool('ac'); assert.equal(await h.style('D1'), 'b;ac;gblue');
  await h.range('D2', 'D4'); await p.selectOption('#sh-format', 'm₽'); await h.tool('extra'); assert.equal(await h.val('D4'), '3 901,0 ₽'); await h.tool('less');
  await h.click('F6'); await h.type('=1/3'); await h.click('F6'); await p.selectOption('#sh-format', 'p'); assert.match(await h.val('F6'), /^33(,\d+)?%$/);
  await h.click('F7'); await h.type('=1/0'); await h.click('F7'); assert.match(await p.innerText('#sh-stat'), /ДЕЛ\/0/);
  const edge = await h.head('A', 1), before = await h.width('A'); await h.drag(edge, [edge[0] + 60, edge[1]]); assert.equal(await h.width('A'), before + 60);
  await p.mouse.dblclick(...await h.head('A', 1)); await h.frame(); assert.notEqual(await h.width('A'), before + 60, 'двойной щелчок — ширина по содержимому');
  // ----- Итоги -----
  await h.click('K7'); await h.key('Alt+='); assert.equal(await p.inputValue('#sh-edit'), '=СУММ(K1:K6'); await h.key('Enter'); assert.equal(await h.val('K7'), '21');
  await h.range('L1', 'L6'); assert.match(await p.innerText('#sh-stat'), /Сумма: 210/); await h.tool('sum'); await h.menu('Среднее'); assert.equal(await h.raw('L7'), '=СРЗНАЧ(L1:L6)');
  step('оформление и итоги');

  // ----- Сортировка не трогает шапку и итог; закрепление, поиск, адрес, флажок -----
  await h.click('A2'); await h.tool('sort'); await h.menu('По возрастанию'); assert.deepEqual([await h.val('A1'), await h.val('A2'), await h.val('D4')], ['Товар', 'Кофе в зёрнах', '3 901 ₽']); await h.toast(/отсортированы/);
  await h.click('A1'); await h.tool('freeze'); await h.menu('Закрепить верхнюю строку'); await p.mouse.move(600, 500); await p.mouse.wheel(0, 900); await sleep(400);
  assert(await p.isVisible('.p-top .tx:has-text("Товар")'), 'закреплённая строка на месте'); await k.shot(p, 'tables-frozen'); await h.key('Control+Home');
  await h.key('Control+f'); await p.keyboard.type('чай'); await h.frame(); assert.equal(await p.innerText('#sh-find-n'), '1 из 1'); assert.equal(await h.addr(), 'A3'); await h.key('Escape');
  await p.click('#sh-addr'); await h.type('к5:L6'); assert.equal(await h.addr(), 'K5:L6'); await h.key('Delete'); assert.equal(await h.val('L6'), '');
  await h.click('N1'); await p.selectOption('#sh-format', 'x'); await h.click('N1'); assert.equal(await h.val('N1'), 'ИСТИНА'); await h.key('Space'); assert.equal(await h.val('N1'), 'ЛОЖЬ');
  await h.click('A8'); await h.type('первая', 'Alt+Enter'); await h.type('вторая'); assert.equal(await h.val('A8') + '|' + await h.style('A8'), 'первая\nвторая|w');
  await k.shot(p, 'tables-all');
  step('сортировка, закрепление и поиск');

  // ----- После перезагрузки всё на месте, недописанное сохраняется при уходе -----
  const state = await h.same(id); await p.reload(); await h.ready();
  const again = await h.same(id); assert.deepEqual(again.cells, state.cells); assert.equal(again.sum, state.sum);
  await h.click('A9'); await h.type('недописанное', ''); await p.click('.sb a[href="/Tasks/Index"]'); await p.waitForURL('**/Tasks/Index');
  await k.until(() => k.count("OrgSheetCells WHERE SheetId=? AND Value='недописанное'", id) === 1, 'правка при уходе');
  step('сохранение');

  // ----- Заготовки: Excel туда и обратно -----
  const file = name => path.join(k.dir, name);
  const save = async kind => { await p.click('#sh-more'); const wait = p.waitForEvent('download'); await h.menu(kind); const d = await wait; await d.saveAs(file(d.suggestedFilename())); return d.suggestedFilename(); };
  const take = async name => {
    await p.goto('/Tables/Index#new'); await p.waitForSelector('#sl-new.open'); await p.click('#sl-form .sl-kind:has-text("Из файла")');
    await p.setInputFiles('#sl-form [type=file]', file(name));
    await p.waitForFunction(() => /\.(xlsx|csv)$/.test(document.getElementById('sl-file-name').textContent) && !document.querySelector('#sl-form [type=submit]').disabled);
  };
  for (const kind of ['Бюджет', 'Зарплата', 'Склад', 'Клиенты и сделки', 'График смен', 'Список дел']) {
    await h.create('', kind); const mine = await h.all(); await k.shot(p, 'tables-' + kind);
    assert.equal(await save('Excel'), kind + '.xlsx');
    await take(kind + '.xlsx'); assert.equal(await p.inputValue('#sl-form [name=name]'), kind); assert.equal(await p.isVisible('#sl-note'), false); await h.submit();
    const back = await h.all(); assert.deepEqual(back.cells, mine.cells, kind); assert.deepEqual(back.frozen, mine.frozen);
    back.widths.forEach((w, j) => assert(Math.abs(w - mine.widths[j]) <= 1, 'ширина столбца'));
  }
  step('заготовки и Excel');

  // ----- Файл из самого Excel: два листа, общие и чужие формулы, даты, цвета темы -----
  fs.writeFileSync(file('Отчёт.xlsx'), workbook());
  await take('Отчёт.xlsx'); assert.equal(await p.locator('#sl-pages option').count(), 2); assert.equal(await p.inputValue('#sl-form [name=name]'), 'Отчёт — Продажи');
  assert.match(await p.innerText('#sl-note'), /1 формула из Excel здесь не считается/); await h.submit(); await k.shot(p, 'tables-excel');
  const book = await h.all(), look = (part, ...names) => names.map(a => book.cells[a][part]);
  assert.deepEqual(look(1, 'B1', 'G1', 'A2', 'B2', 'C2', 'F2', 'B3', 'D3', 'B4', 'B5', 'C5', 'D5', 'E5', 'F5', 'C6'), ['Клиент ', '20,00%', '01.01.2026', 'ООО "Ромашка"', '1 000,50 ₽', '12:00', '007', '400,00 ₽', '=не формула', 'Больше 5 000', '6 000,50 ₽', '84', 'ИСТИНА', '1000,5', '2000']);
  assert.deepEqual(look(0, 'D3', 'F5', 'C6'), ['=ОКРУГЛ(C3*$G$1;2)', '=СРЗНАЧЕСЛИМН(C:C;B:B;"ООО*")', '=ЕСЛИОШИБКА(ВПР("007";B2:C4;2;0);0)']);
  assert.deepEqual(look(2, 'A1', 'G1'), ['b;w;ac;gblue', 'fp2;cred']); assert.deepEqual(book.frozen, [1, 0]); assert.deepEqual(book.widths.slice(0, 3), [94, 215, 110]);
  await save('CSV'); await p.goto('/Tables/Index'); const csv = fs.readdirSync(k.dir).find(x => x.endsWith('.csv'));
  await take(csv); await h.submit(); assert.deepEqual([await h.val('A2'), await h.val('B3'), await h.val('B4'), await h.val('C5')], ['01.01.2026', '007', '=не формула', '6000,5']);
  fs.writeFileSync(file('плохой.xlsx'), 'это не архив'); await p.goto('/Tables/Index#new'); await p.click('#sl-form .sl-kind:has-text("Из файла")'); await p.setInputFiles('#sl-form [type=file]', file('плохой.xlsx'));
  await p.waitForSelector('#sl-note:not([hidden])');
  step('файл из Excel и CSV');

  // ----- Печать -----
  await h.create('', 'Зарплата'); const pdf = await p.pdf({ preferCSSPageSize: true }); assert(pdf.length > 5000); assert.equal(await p.locator('.sh-print').count(), 0, 'печатный лист убран');
  step('печать');
});

/** Книга, какой её пишет Excel; архив без сжатия — такие тоже бывают. */
function workbook() {
  const ns = 'xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"', rel = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships/';
  const accents = ['4472C4', 'ED7D31', 'A5A5A5', 'FFC000', '5B9BD5', '70AD47'].map((c, n) => `<a:accent${n + 1}><a:srgbClr val="${c}"/></a:accent${n + 1}>`).join('');
  return zip({
    'xl/workbook.xml': `<workbook ${ns}><sheets><sheet name="Продажи" sheetId="1" r:id="rId1"/><sheet name="Второй лист" sheetId="2" r:id="rId2"/></sheets></workbook>`,
    'xl/_rels/workbook.xml.rels': `<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="${rel}worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="${rel}worksheet" Target="/xl/worksheets/sheet2.xml"/><Relationship Id="rId3" Type="${rel}styles" Target="styles.xml"/><Relationship Id="rId4" Type="${rel}sharedStrings" Target="sharedStrings.xml"/><Relationship Id="rId5" Type="${rel}theme" Target="theme/theme1.xml"/></Relationships>`,
    'xl/theme/theme1.xml': `<a:theme xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><a:themeElements><a:clrScheme name="Office"><a:dk1><a:sysClr val="windowText" lastClr="000000"/></a:dk1><a:lt1><a:sysClr val="window" lastClr="FFFFFF"/></a:lt1><a:dk2><a:srgbClr val="44546A"/></a:dk2><a:lt2><a:srgbClr val="E7E6E6"/></a:lt2>${accents}</a:clrScheme></a:themeElements></a:theme>`,
    'xl/sharedStrings.xml': `<sst ${ns}><si><t>Дата</t></si><si><r><t>Кли</t></r><r><rPr><b/></rPr><t xml:space="preserve">ент </t></r></si><si><t>Сумма</t></si><si><t>ООО &quot;Ромашка&quot;</t></si><si><t>007</t></si><si><t>НДС</t></si></sst>`,
    'xl/styles.xml': `<styleSheet ${ns}><numFmts count="2"><numFmt numFmtId="164" formatCode="#,##0.00\\ &quot;₽&quot;"/><numFmt numFmtId="165" formatCode="[$-419]d\\ mmm;@"/></numFmts>
      <fonts count="3"><font><sz val="11"/><color theme="1"/></font><font><b/><color theme="0"/></font><font><color rgb="FFFF0000"/></font></fonts>
      <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor theme="4"/></patternFill></fill></fills>
      <cellXfs count="7"><xf numFmtId="0" fontId="0" fillId="0"/><xf numFmtId="0" fontId="1" fillId="2" applyAlignment="1"><alignment horizontal="center" wrapText="1"/></xf><xf numFmtId="14" fontId="0" fillId="0"/><xf numFmtId="164" fontId="0" fillId="0"/><xf numFmtId="10" fontId="2" fillId="0"/><xf numFmtId="165" fontId="0" fillId="0"/><xf numFmtId="20" fontId="0" fillId="0"/></cellXfs></styleSheet>`,
    'xl/worksheets/sheet1.xml': `<worksheet ${ns}><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" state="frozen"/></sheetView></sheetViews><cols><col min="1" max="1" width="12.7" customWidth="1"/><col min="2" max="2" width="30" customWidth="1"/></cols><sheetData>
      <row r="1"><c r="A1" s="1" t="s"><v>0</v></c><c r="B1" s="1" t="s"><v>1</v></c><c r="C1" s="1" t="s"><v>2</v></c><c r="D1" s="1" t="s"><v>5</v></c><c r="G1" s="4"><v>0.2</v></c></row>
      <row r="2"><c r="A2" s="2"><v>46023</v></c><c r="B2" t="s"><v>3</v></c><c r="C2" s="3"><v>1000.5</v></c><c r="D2" s="3"><f t="shared" ref="D2:D4" si="0">ROUND(C2*$G$1,2)</f><v>200.1</v></c><c r="F2" s="6"><v>0.5</v></c></row>
      <row r="3"><c r="A3" s="5"><v>46024</v></c><c r="B3" t="s"><v>4</v></c><c r="C3" s="3"><v>2000</v></c><c r="D3" s="3"><f t="shared" si="0"/><v>400</v></c></row>
      <row r="4"><c r="A4" s="2"><v>46025</v></c><c r="B4" t="inlineStr"><is><t>=не формула</t></is></c><c r="C4" s="3"><v>3000</v></c><c r="D4" s="3"><f t="shared" si="0"/><v>600</v></c></row>
      <row r="5"><c r="B5" t="str"><f>IF(SUM(C2:C4)&gt;5000,"Больше 5 000","Меньше")</f><v>Больше 5 000</v></c><c r="C5" s="3"><f>SUM(C2:C4)</f><v>6000.5</v></c><c r="D5"><f>'Второй лист'!A1*2</f><v>84</v></c><c r="E5" t="b"><v>1</v></c><c r="F5"><f>AVERAGEIFS(C:C,B:B,"ООО*")</f><v>1000.5</v></c></row>
      <row r="6"><c r="C6"><f>IFERROR(VLOOKUP("007",B2:C4,2,0),0)</f><v>2000</v></c></row></sheetData></worksheet>`,
    'xl/worksheets/sheet2.xml': `<worksheet ${ns}><sheetData><row r="1"><c r="A1"><v>42</v></c></row></sheetData></worksheet>`
  });
}
function zip(files) {
  const parts = [], list = []; let at = 0;
  for (const [name, text] of Object.entries(files)) {
    const data = Buffer.from('<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n' + text), n = Buffer.from(name), crc = require('node:zlib').crc32(data), head = Buffer.alloc(30), entry = Buffer.alloc(46);
    head.writeUInt32LE(0x04034b50, 0); head.writeUInt16LE(20, 4); head.writeUInt32LE(crc, 14); head.writeUInt32LE(data.length, 18); head.writeUInt32LE(data.length, 22); head.writeUInt16LE(n.length, 26);
    entry.writeUInt32LE(0x02014b50, 0); entry.writeUInt16LE(20, 4); entry.writeUInt16LE(20, 6); entry.writeUInt32LE(crc, 16); entry.writeUInt32LE(data.length, 20); entry.writeUInt32LE(data.length, 24); entry.writeUInt16LE(n.length, 28); entry.writeUInt32LE(at, 42);
    parts.push(head, n, data); list.push(entry, n); at += 30 + n.length + data.length;
  }
  const size = list.reduce((sum, b) => sum + b.length, 0), end = Buffer.alloc(22), count = Object.keys(files).length;
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(count, 8); end.writeUInt16LE(count, 10); end.writeUInt32LE(size, 12); end.writeUInt32LE(at, 16);
  return Buffer.concat([...parts, ...list, end]);
}
