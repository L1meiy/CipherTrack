// Список таблиц: новая — пустая, из примера или из файла Excel — и настройки готовых.
(() => {
  'use strict';
  const CT = window.CT, id = x => document.getElementById(x);

  const settings = id('sl-edit');
  document.addEventListener('click', e => {
    const b = e.target.closest('[data-sheet-edit]');
    if (!b) return;
    const f = settings.querySelector('form').elements;
    f.id.value = b.dataset.sheetEdit; f.name.value = b.dataset.name; f.access.value = b.dataset.access;
    CT.openModal('sl-edit');
  });

  const form = id('sl-form');
  if (!form) return;
  const io = window.CTSheet.io, input = form.querySelector('[type=file]'), drop = form.querySelector('.dc-drop'), pages = id('sl-pages'), note = id('sl-note'), submit = form.querySelector('[type=submit]');
  const KINDS = [{ key: 'blank', name: 'Пустая', about: 'Чистый лист' }, ...io.TEMPLATES, { key: 'file', name: 'Из файла', about: 'Excel или CSV с компьютера' }];
  const field = form.elements.name;
  let book = null, page = null, named = '', reading = 0;

  const card = k => { const b = document.createElement('b'), small = document.createElement('small'); b.textContent = k.name; small.textContent = k.about; return [b, small]; };
  for (const k of KINDS) {
    const label = document.createElement('label'), radio = Object.assign(document.createElement('input'), { type: 'radio', name: 'kind', value: k.key });
    label.className = 'sl-kind'; label.append(radio, ...card(k));
    id('sl-kinds').append(label);
  }
  /** Название из примера или файла подставляем, пока человек не написал своё. */
  function suggest(name) { if (field.value === '' || field.value === named) field.value = named = name; }
  function choose(key) {
    form.elements.kind.value = key;
    id('sl-file').hidden = key !== 'file';
    suggest(key === 'blank' ? '' : key === 'file' ? (page && page.title) || '' : KINDS.find(k => k.key === key).name);
  }
  choose('blank');
  form.addEventListener('change', e => { if (e.target.name === 'kind') choose(e.target.value); });
  const start = id('sl-start');
  if (start) for (const k of KINDS) {
    const b = Object.assign(document.createElement('button'), { type: 'button', className: 'sl-kind' });
    b.append(...card(k));
    b.addEventListener('click', () => { choose(k.key); CT.openModal('sl-new'); });
    start.append(b);
  }
  if (location.hash === '#new') { history.replaceState(null, '', location.pathname + location.search); CT.openModal('sl-new'); }
  window.addEventListener('hashchange', () => { if (location.hash === '#new') { history.replaceState(null, '', location.pathname + location.search); CT.openModal('sl-new'); } });

  // ----- Файл -----
  const plural = (n, one, few, many) => (n % 10 === 1 && n % 100 !== 11 ? one : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 10 || n % 100 >= 20) ? few : many);
  function tell(text) { note.textContent = text; note.hidden = !text; }
  async function take(file) {
    if (!file) return;
    const turn = ++reading;
    book = page = null; pages.hidden = true; tell('');
    id('sl-file-name').textContent = 'Читаю «' + file.name + '»…';
    try {
      const sheets = await io.open(file);
      if (turn !== reading) return;
      book = { sheets, title: file.name.replace(/\.[^.]+$/, '') };
      const select = pages.querySelector('select');
      select.textContent = '';
      sheets.forEach((s, n) => select.add(new Option(s.name, n)));
      pages.hidden = sheets.length < 2;
      id('sl-file-name').textContent = file.name;
      await read(0);
      id('sl-file').scrollIntoView({ block: 'end' }); // выбор листа и примечание — под самим файлом
    } catch (e) { if (turn === reading) { id('sl-file-name').textContent = 'Выберите файл или перетащите его сюда'; tell(e.message); } }
  }
  async function read(n) {
    const turn = reading, sheet = book.sheets[n];
    page = null; submit.disabled = true;
    try {
      const { model, cut, lost } = await sheet.read();
      if (turn !== reading) return;
      page = { model, title: book.sheets.length > 1 ? book.title + ' — ' + sheet.name : book.title };
      suggest(page.title);
      tell([cut && 'Файл больше, чем помещается: взяты первые 5000 строк и 100 столбцов.', lost && lost + plural(lost, ' формула из Excel здесь не считается: вместо неё', ' формулы из Excel здесь не считаются: вместо них', ' формул из Excel здесь не считаются: вместо них') + ' поставлены готовые значения.'].filter(Boolean).join(' '));
    } finally { submit.disabled = false; }
  }
  input.addEventListener('change', () => { take(input.files[0]); input.value = ''; });
  pages.querySelector('select').addEventListener('change', e => read(+e.target.value).catch(err => tell(err.message)));
  for (const type of ['dragenter', 'dragover']) drop.addEventListener(type, e => { e.preventDefault(); drop.classList.add('over'); });
  for (const type of ['dragleave', 'drop']) drop.addEventListener(type, () => drop.classList.remove('over'));
  drop.addEventListener('drop', e => { e.preventDefault(); take(e.dataTransfer.files[0]); });

  form.addEventListener('submit', async e => {
    e.preventDefault();
    const kind = form.elements.kind.value, name = field.value.trim();
    if (!name) { CT.toast('Введите название таблицы', 'err'); field.focus(); return; }
    if (kind === 'file' && !page) { CT.toast('Выберите файл Excel или CSV', 'err'); return; }
    submit.disabled = true;
    try {
      const data = { name, access: form.elements.access.value, ...io.pack(kind === 'file' ? page.model : io.template(kind)) };
      const r = await fetch('/Tables/Create', { method: 'POST', headers: { 'Content-Type': 'application/json', Accept: 'application/json' }, body: JSON.stringify(data) });
      const answer = (r.headers.get('content-type') || '').includes('json') ? await r.json() : {};
      if (!r.ok || !answer.url) throw Object.assign(new Error(answer.error || 'Не удалось создать таблицу. Обновите страницу и повторите'), { shown: true });
      location.href = answer.url;
    } catch (err) {
      submit.disabled = false;
      CT.toast(err.shown ? err.message : 'Нет связи с сервером. Повторите', 'err');
    }
  });
  window.addEventListener('pageshow', () => { submit.disabled = false; }); // вернулись кнопкой «Назад»
})();
