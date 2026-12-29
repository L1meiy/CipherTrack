// Калькулятор: окно поверх любой страницы. Выражение разбирает сам, без eval. Загружается при первом открытии (CT.calc в ui.js).
(function (root) {
  'use strict';
  const node = typeof module !== 'undefined' && module.exports;

  // ---------- Счёт ----------
  // Выражение хранится одной строкой без пробелов: цифры, запятая, + − × ÷ ^ % ( ) и e в очень больших числах.
  const BINARY = '+−×÷^', WIDE = '+−×÷', LONGEST = 160;
  /** Число из чужого текста: «1 250.50», «1,250.50» и «1.250.000» — точка или запятая бывает и разделителем разрядов. */
  function number(s) {
    const last = Math.max(s.lastIndexOf('.'), s.lastIndexOf(','));
    if (last < 0) return s;
    if (!(s.includes('.') && s.includes(',')) && s.split(s[last]).length > 2) return s.replace(/[.,]/g, '');
    return (s.slice(0, last).replace(/[.,]/g, '') || '0') + ',' + s.slice(last + 1);
  }
  const SAME = { '*': '×', '·': '×', x: '×', X: '×', х: '×', Х: '×', '/': '÷', ':': '÷', '-': '−', '–': '−', '—': '−', '.': ',' };
  /** Знак с клавиатуры → знак калькулятора; пусто — такого в нём нет. */
  const sign = ch => (/^[\d,+−×÷^%()]$/.test(ch) ? ch : SAME[ch] || '');
  /** Любой текст → выражение: «Итого: 1 250.50 ₽ * 3» → «1250,50×3». Двоеточие, «х» и дефис внутри слов — не знаки. */
  const tidy = text => String(text).replace(/\s/g, '').replace(/(?<=\p{L})[-–—](?=\p{L})/gu, '').replace(/[*·]|(?<=[\d)%])[xх](?=[\d(.,+−-])/gi, '×').replace(/\/|(?<=[\d)%]):(?=[\d(.,+−-])/g, '÷')
    .replace(/[-–—]/g, '−').replace(/\d[\d.,]*|[.,]\d[\d.,]*/g, number).replace(/[^\d,+−×÷^%()e]/g, '').replace(/(?<!\d),(?!\d)|e(?![+−]?\d)|(?<![\d,])e/g, '').slice(0, LONGEST);

  // Считаем точно: число — дробь из двух целых {n, d}. Поэтому 0,1 + 0,2 — ровно 0,3, 1 ÷ 3 × 3 — ровно 1, и суммы сходятся до копейки.
  const DIGITS = 16, fail = text => { throw new Error(text); };
  const ten = k => 10n ** BigInt(k), bits = n => n.toString(16).length * 4;
  function make(n, d = 1n) {
    if (!d) fail('На ноль делить нельзя');
    let a = n < 0n ? -n : n, b = d < 0n ? -d : d;
    while (b) [a, b] = [b, a % b];
    if (d < 0n) a = -a;
    n /= a; d /= a;
    return bits(n) + bits(d) > 9000 ? fail('Результат не помещается') : { n, d };
  }
  /** «1234,5» или «1,5e+21» → дробь. */
  function parse(text) {
    const [, whole, rest = '', power = '0'] = /^(\d*),?(\d*)(?:e([+−]?\d+))?$/.exec(text), k = Number(power.replace('−', '-')) - rest.length;
    if (Math.abs(k) > 1000) fail('Результат не помещается');
    return k < 0 ? make(BigInt(whole + rest), ten(-k)) : make(BigInt(whole + rest) * ten(k));
  }
  function power(a, b) {
    if (!a.n && b.n < 0n) fail('На ноль делить нельзя');
    const k = Number(b.n < 0n ? -b.n : b.n);
    if (b.d === 1n && (bits(a.n) + bits(a.d)) * k < 9000) return b.n < 0n ? make(a.d ** BigInt(k), a.n ** BigInt(k)) : make(a.n ** BigInt(k), a.d ** BigInt(k));
    const r = Number(decimal(a)) ** Number(decimal(b)); // корни и огромные степени — приближённо
    if (Number.isNaN(r)) fail('Так посчитать нельзя');
    if (!Number.isFinite(r)) fail('Результат не помещается');
    const v = parse(Math.abs(r).toPrecision(15).replace('.', ',').replace('-', '−'));
    return r < 0 ? { n: -v.n, d: v.d } : v;
  }
  /** Значение выражения. null — считать нечего; ошибка — с текстом для человека. known(число) — точная дробь за округлённым ответом. */
  function evaluate(source, known = () => null) {
    const text = tidy(source).replace(/[+−×÷^(]+$/, ''); // недописанный хвост не мешает
    if (!text) return null;
    let at = 0;
    const take = ch => text[at] === ch && ++at > 0, times = (a, b) => make(a.n * b.n, a.d * b.d);
    function sum() {
      let left = product().v;
      for (;;) {
        const sign = take('+') ? 1n : take('−') ? -1n : 0n;
        if (!sign) return left;
        const p = product(), b = p.percent ? times(left, p.v) : p.v; // 200 + 10% — это 220
        left = make(left.n * b.d + sign * b.n * left.d, left.d * b.d);
      }
    }
    function product() {
      let { v, percent } = factor();
      for (;;) {
        const divide = take('÷');
        if (!divide && !take('×') && !/[\d,(]/.test(text[at] || ' ')) return { v, percent }; // 2(3+4) — тоже умножение
        const b = factor().v;
        v = divide ? make(v.n * b.d, v.d * b.n) : times(v, b); percent = false;
      }
    }
    function factor() {
      if (take('−')) { const p = factor(); return { v: { n: -p.v.n, d: p.v.d }, percent: p.percent }; }
      if (take('+')) return factor();
      let v = atom(), percent = false;
      while (take('%')) { v = make(v.n, v.d * 100n); percent = true; }
      if (take('^')) { v = power(v, factor().v); percent = false; }
      return { v, percent };
    }
    function atom() {
      if (take('(')) { const v = sum(); take(')'); return v; } // незакрытую скобку закрываем сами
      const m = /^(?:\d+(?:,\d*)?|,\d+)(?:e[+−]?\d+)?/.exec(text.slice(at)) || fail('Выражение не закончено');
      at += m[0].length;
      return known(m[0]) || parse(m[0]);
    }
    const v = sum();
    if (at < text.length) fail('Лишняя скобка');
    return v;
  }
  /** Есть что считать: не просто число. */
  const isSum = text => /[+−×÷^%(]/.test(text.slice(1)) || text[0] === '(';

  /** Дробь → запись с точкой: шестнадцать значащих цифр, очень большие и очень маленькие — со степенью: 1.5e+21. */
  function decimal({ n, d }) {
    if (!n) return '0';
    const sign = n < 0n ? '-' : '';
    if (n < 0n) n = -n;
    let p = String(n).length - String(d).length; // порядок: 10^p ≤ n/d < 10^(p+1)
    if (p >= 0 ? n < d * ten(p) : n * ten(-p) < d) p--;
    const k = DIGITS - 1 - p, up = k >= 0 ? n * ten(k) : n, down = k >= 0 ? d : d * ten(-k);
    let s = String((2n * up + down) / (2n * down)); // до ближайшего
    if (s.length > DIGITS) p++;
    s = s.replace(/0+$/, '');
    if (p >= DIGITS || p < -9) return sign + s[0] + (s.length > 1 ? '.' + s.slice(1, 11).replace(/0+$/, '') : '') + 'e' + (p < 0 ? '-' : '+') + Math.abs(p);
    if (p < 0) return sign + '0.' + '0'.repeat(-p - 1) + s;
    return sign + s.slice(0, p + 1).padEnd(p + 1, '0') + (s.length > p + 1 ? '.' + s.slice(p + 1) : '');
  }
  const grouped = whole => whole.replace(/\B(?=(\d{3})+$)/g, '\u00a0');
  /** Для вставки в другие программы: «-1234,5». */
  const plain = v => decimal(v).replace('.', ',');
  /** Для глаз: «−1 234,5». */
  const show = v => plain(v).replace(/\d+/, grouped).replace(/-/g, '−');
  /** До копеек: 10 ÷ 3 → «3,33». */
  function money({ n, d }) { const q = (200n * (n < 0n ? -n : n) + d) / (2n * d); return plain(make(n < 0n ? -q : q, 100n)); }
  /** Точная дробь, если запись её округлила: «1/3». Пустая строка — запись и так точна. */
  function exact(v) { const w = parse(tidy(plain(v)).replace(/^−/, '')); return (v.n < 0n ? -v.n : v.n) === w.n && v.d === w.d || bits(v.n) + bits(v.d) > 1200 ? '' : (v.n < 0n ? -v.n : v.n) + '/' + v.d; }
  /** «1250000+15%» → «1 250 000 + 15%» */
  function pretty(raw) {
    let out = '';
    for (const m of raw.matchAll(/(\d+)((?:,\d*)?(?:e[+−]?\d+)?)|\D/g)) {
      const s = m[0];
      if (m[1]) out += grouped(m[1]) + m[2];
      else out += WIDE.includes(s) && m.index && !(BINARY + '(').includes(raw[m.index - 1]) ? ' ' + s + ' ' : s;
    }
    return out;
  }

  // ---------- Нажатия ----------
  /** Клавиша k при выделении a…b. Возвращает новое выражение и место курсора или null, если она здесь не к месту. */
  function key(text, a, b, k) {
    let before = text.slice(0, a);
    const after = text.slice(b), prev = before.slice(-1);
    if (k === 'back' || k === 'del') {
      if (a === b && k === 'back') before = before.slice(0, -1);
      return { text: before + (a === b && k === 'del' ? after.slice(1) : after), at: before.length };
    }
    const count = ch => before.split(ch).length - 1;
    if (k === '()') k = count('(') > count(')') && /[\d,%)]/.test(prev) ? ')' : '(';
    const around = /[\d,]*$/.exec(before)[0] + /^[\d,]*/.exec(after)[0]; // число под курсором
    if (/^[\d,(]$/.test(k) && /[)%]$/.test(before) || (k === '(' && /[\d,]$/.test(before))) before += '×'; // 2( — это 2×(
    if (/^\d$/.test(k)) {
      if (/(^|[^\d,])0$/.test(before)) before = before.slice(0, -1); // «05» → «5»
      if (around.replace(',', '').length >= DIGITS - 1) return null;
    } else if (k === ',') {
      if (around.includes(',') || /e[+−]?\d*$/.test(before)) return null;
      if (!/\d$/.test(before)) k = '0,';
    } else if (k === '%') {
      if (!/[\d,)%]/.test(prev)) return null;
    } else if (k === ')') {
      if (count('(') <= count(')') || !/[\d,%)]/.test(prev)) return null;
    } else if (BINARY.includes(k)) {
      // Второй знак подряд заменяет первый; минус после × и ÷ — это отрицательное число.
      if (k !== '−' || /[+−]$/.test(before)) before = before.replace(/[+−×÷^]+$/, '');
      if (k !== '−' && (!before || before.endsWith('('))) return null;
    } else if (k !== '(') return null;
    const next = before + k + after;
    return next.length > LONGEST ? null : { text: next, at: before.length + k.length };
  }
  /** Число целиком (из истории) на место курсора; отрицательное после знака — в скобках. */
  function put(text, a, b, raw) {
    const before = text.slice(0, a), piece = raw[0] === '−' && /[+−×÷^]$/.test(before) ? '(' + raw + ')' : raw;
    return { text: before + piece + text.slice(b), at: a + piece.length };
  }

  const calculator = { evaluate, decimal, exact, money, tidy, sign, show, plain, pretty, key, put, isSum };
  if (node) { module.exports = calculator; return; }

  // ---------- Окно ----------
  const CT = root.CT, SMALL = matchMedia('(max-width:760px),(max-height:480px)'); // панель у края экрана, как в calc.css
  const STORE = 'ct-calc:' + ((document.querySelector('.sb[data-me]') || { dataset: {} }).dataset.me || 0);
  const KEYS = [['C', 'Очистить'], ['()', 'Скобка'], ['%', 'Процент'], ['÷', 'Разделить'], '7', '8', '9', ['×', 'Умножить'], '4', '5', '6', ['−', 'Минус'], '1', '2', '3', ['+', 'Плюс'], '0', [',', 'Запятая'], ['back', 'Стереть'], ['=', 'Равно']];
  const icon = path => `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${path}</svg>`;
  const BACK = icon('<path d="M20 5H9l-7 7 7 7h11a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2Z"/><path d="m17 9-6 6"/><path d="m11 9 6 6"/>');

  // text и at — выражение и курсор; done — показан результат, и новое число начнёт новый пример; last — чем он получен.
  let state = { open: false, text: '', at: 0, done: false, last: '', list: [], x: null, y: null }, error = '', panel = null, input, out, list, into;
  try { state = { ...state, ...JSON.parse(sessionStorage.getItem(STORE)) }; } catch { /* нет доступа к хранилищу */ }
  const save = () => { try { sessionStorage.setItem(STORE, JSON.stringify(state)); } catch { /* приватный режим */ } };

  function build() {
    panel = document.createElement('section');
    panel.className = 'ct-calc'; panel.hidden = true;
    panel.setAttribute('role', 'dialog'); panel.setAttribute('aria-label', 'Калькулятор');
    panel.innerHTML = `<header><strong>Калькулятор</strong>
        <button type="button" data-calc-wipe title="Очистить историю" aria-label="Очистить историю">${icon('<path d="M3 6h18"/><path d="M8 6V4h8v2"/><path d="m19 6-1 14H6L5 6"/>')}</button>
        <button type="button" data-calc-close title="Закрыть (Esc)" aria-label="Закрыть калькулятор">${icon('<path d="M18 6 6 18"/><path d="m6 6 12 12"/>')}</button></header>
      <div class="cc-list" role="group" aria-label="История"></div>
      <input class="cc-in" inputmode="none" autocomplete="off" autocorrect="off" spellcheck="false" aria-label="Выражение" placeholder="0">
      <output class="cc-out" aria-live="polite"></output>
      <div class="cc-use"><button type="button" class="btn sm" data-calc-copy>Копировать</button><button type="button" class="btn sm" data-calc-into title="Вставить результат туда, где был курсор"><span></span></button></div>
      <div class="cc-keys">${KEYS.map(k => { const [v, name] = Array.isArray(k) ? k : [k, '']; return `<button type="button" data-k="${v}"${name ? ` aria-label="${name}" title="${name}"` : ''} class="${v === '=' ? 'eq' : /\d|,/.test(v) ? 'num' : 'op'}">${v === 'back' ? BACK : v === '()' ? '( )' : v}</button>`; }).join('')}</div>`;
    document.body.append(panel);
    input = panel.querySelector('.cc-in'); out = panel.querySelector('.cc-out'); list = panel.querySelector('.cc-list'); into = panel.querySelector('[data-calc-into]');
    panel.addEventListener('mousedown', e => { if (e.target.closest('button')) e.preventDefault(); }); // курсор остаётся в выражении
    panel.addEventListener('click', onClick);
    panel.addEventListener('keydown', onKey);
    panel.addEventListener('pointerenter', aim);
    document.addEventListener('focusin', aim);
    input.addEventListener('beforeinput', onInput);
    input.addEventListener('input', () => { const r = read(); write(tidy(r.text), r.a); }); // всё, что не перехватили: ввод голосом, перетаскивание
    input.addEventListener('paste', e => { e.preventDefault(); paste(e.clipboardData.getData('text')); });
    for (const type of ['copy', 'cut']) input.addEventListener(type, e => {
      if (input.selectionStart === input.selectionEnd && type === 'cut') return;
      e.preventDefault();
      const r = read(), part = r.text.slice(r.a, r.b), v = value();
      e.clipboardData.setData('text/plain', v !== null && (!part || (part === r.text && !isSum(part))) ? plain(v) : pretty(part)); // ничего не выделено — копируем ответ
      if (type === 'cut') press('back');
    });
    panel.querySelector('header').addEventListener('pointerdown', drag);
    addEventListener('resize', () => { if (state.open) place(); });
  }

  /** Выражение без пробелов и выделение в нём. */
  function read() {
    const bare = t => t.replace(/\s/g, ''), v = input.value;
    return { text: bare(v), a: bare(v.slice(0, input.selectionStart)).length, b: bare(v.slice(0, input.selectionEnd)).length };
  }
  function write(text, at) {
    Object.assign(state, { text, at });
    const shown = input.value = pretty(text);
    let k = 0;
    for (let n = 0; n < at && k < shown.length; k++) if (!/\s/.test(shown[k])) n++;
    if (at && WIDE.includes(shown[k - 1]) && /\s/.test(shown[k] || '')) k++; // после знака — за пробелом
    input.setSelectionRange(k, k);
    if (at === text.length) input.scrollLeft = input.scrollWidth; // видно конец длинного выражения
    input.classList.toggle('small', input.value.length > 17);
    live(); save();
  }
  /** Ответ из истории, поставленный в новый пример, участвует в нём без округления. */
  function known(text) {
    const line = state.list.findLast(l => l[2] && l[1].replace('−', '') === text), [n, d] = line ? line[2].split('/') : [];
    return line ? { n: BigInt(n), d: BigInt(d) } : null;
  }
  function value() { try { return evaluate(state.text, known); } catch { return null; } }
  function live() {
    const v = value();
    out.className = 'cc-out' + (error ? ' err' : state.done ? ' past' : '');
    out.textContent = error || (state.done ? state.last : v !== null && isSum(state.text) ? '= ' + show(v) : '');
    panel.querySelector('[data-calc-copy]').disabled = into.disabled = v === null;
  }
  function press(k) {
    error = '';
    if (k === '=') return equals();
    if (k === 'C') { state.done = false; return write('', 0); }
    let { text, a, b } = read();
    if (state.done && /^[\d,(]/.test(k)) { text = ''; a = b = 0; }
    const next = key(text, a, b, k);
    state.done = false;
    if (next) write(next.text, next.at); else live();
  }
  function equals() {
    let v;
    try { v = evaluate(state.text, known); } catch (e) { error = e.message; live(); return; }
    if (v === null) return;
    const raw = tidy(plain(v));
    if (isSum(state.text)) { state.list = [...state.list, [state.text, raw, exact(v)]].slice(-30); state.last = pretty(state.text) + ' ='; paintList(); } else state.last = '';
    state.done = true;
    write(raw, raw.length);
  }
  function paste(text) {
    const piece = tidy(text);
    if (!piece) return;
    const r = state.done ? { text: '', a: 0, b: 0 } : read();
    error = ''; state.done = false;
    write((r.text.slice(0, r.a) + piece + r.text.slice(r.b)).slice(0, LONGEST), Math.min(LONGEST, r.a + piece.length));
  }
  function paintList() {
    list.textContent = '';
    for (const [text, raw] of state.list) {
      const b = document.createElement('button'), what = document.createElement('span'), res = document.createElement('b');
      b.type = 'button'; b.title = 'Подставить результат'; b.dataset.v = raw;
      what.textContent = pretty(text); res.textContent = '= ' + pretty(raw);
      b.append(what, res); list.append(b);
    }
    list.scrollTop = list.scrollHeight;
    panel.querySelector('[data-calc-wipe]').hidden = !state.list.length;
  }

  // ----- Куда вставить результат: ячейка открытой таблицы или поле, где в последний раз был курсор -----
  function target() {
    if (CT.calcTarget) { const t = CT.calcTarget(); return t && { label: t.label, put: v => t.put(plain(v)) }; }
    const f = CT.lastField && CT.lastField();
    if (!f) return null;
    const label = f.getAttribute('aria-label') || (f.labels && f.labels[0] && f.labels[0].innerText.trim().split('\n')[0]) || f.placeholder || '';
    return { label: label ? 'В «' + (label.length > 22 ? label.slice(0, 21).trim() + '…' : label) + '»' : 'Вставить в поле', put: v => fill(f, v) };
  }
  /** Подпись кнопки идёт за курсором: перешли в другое поле или ячейку — она это показывает. */
  function aim() {
    if (!panel || !state.open) return;
    const t = target();
    into.hidden = !t;
    if (t) into.firstElementChild.textContent = t.label;
  }
  function fill(f, v) {
    f.focus({ preventScroll: true });
    if (f.isContentEditable) { document.execCommand('insertText', false, show(v)); return; }
    if (f.type === 'number') f.value = decimal(v);
    else if (f.inputMode === 'decimal') f.value = money(v);
    else f.setRangeText(show(v), f.selectionStart, f.selectionEnd, 'end');
    for (const type of ['input', 'change']) f.dispatchEvent(new Event(type, { bubbles: true }));
  }

  function onClick(e) {
    const b = e.target.closest('button');
    if (!b) return;
    if (b.dataset.k) press(b.dataset.k);
    else if (b.dataset.v !== undefined) {
      const r = state.done ? { text: '', a: 0, b: 0 } : read(), next = put(r.text, r.a, r.b, b.dataset.v);
      error = ''; state.done = false;
      write(next.text, next.at);
    } else if ('calcClose' in b.dataset) close();
    else if ('calcWipe' in b.dataset) { state.list = []; paintList(); save(); }
    else if ('calcCopy' in b.dataset) CT.copy(plain(value())).catch(() => {});
    else if (b === into) { const t = target(), v = value(); if (t && v !== null) { if (SMALL.matches) close(); t.put(v); } return; }
    if (!SMALL.matches && state.open) input.focus({ preventScroll: true });
  }
  function onKey(e) {
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); if (state.text) press('C'); else close(); return; }
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.target !== input && (e.key === 'Enter' || e.key === ' ' || e.key === 'Tab')) return; // кнопка под фокусом
    if (e.key === 'Enter' || e.key === '=') { e.preventDefault(); press('='); return; }
    if (e.target !== input && e.key.length === 1) { e.preventDefault(); input.focus(); if (sign(e.key)) press(sign(e.key)); }
  }
  function onInput(e) {
    if (e.inputType === 'insertText' && e.data) { e.preventDefault(); for (const ch of e.data.length > 1 ? tidy(e.data) : sign(e.data)) press(ch); }
    else if (e.inputType === 'deleteContentBackward') { e.preventDefault(); press('back'); }
    else if (e.inputType === 'deleteContentForward') { e.preventDefault(); press('del'); }
  }

  // ----- Место на экране -----
  function place() {
    if (SMALL.matches || state.x === null) { panel.style.left = panel.style.top = ''; panel.classList.remove('moved'); return; }
    panel.classList.add('moved');
    panel.style.left = Math.max(8, Math.min(state.x, innerWidth - panel.offsetWidth - 8)) + 'px';
    panel.style.top = Math.max(8, Math.min(state.y, innerHeight - panel.offsetHeight - 8)) + 'px';
  }
  function drag(e) {
    if (e.target.closest('button') || SMALL.matches || e.button) return;
    const head = e.currentTarget, r = panel.getBoundingClientRect(), dx = e.clientX - r.left, dy = e.clientY - r.top;
    const move = m => { state.x = m.clientX - dx; state.y = m.clientY - dy; place(); };
    head.setPointerCapture(e.pointerId);
    head.addEventListener('pointermove', move);
    head.addEventListener('lostpointercapture', () => { head.removeEventListener('pointermove', move); if (state.x !== null) Object.assign(state, { x: panel.offsetLeft, y: panel.offsetTop }); save(); }, { once: true });
  }
  function open(quiet) {
    if (!panel) { build(); paintList(); }
    state.open = true; panel.hidden = false;
    write(state.text, Math.min(state.at, state.text.length));
    place(); aim();
    list.scrollTop = list.scrollHeight;
    if (!quiet && !SMALL.matches) input.focus({ preventScroll: true });
    for (const b of document.querySelectorAll('[data-calc]')) b.setAttribute('aria-expanded', 'true');
  }
  function close() {
    state.open = false; panel.hidden = true; save();
    for (const b of document.querySelectorAll('[data-calc]')) b.setAttribute('aria-expanded', 'false');
  }
  CT.calculator = {
    open, close, aim, get opened() { return state.open && !!panel; },
    /** Ответ для строки быстрого перехода: «1200*3» → {text, shown, plain} или null. */
    answer(q) { const raw = tidy(q); let v = null; try { v = evaluate(raw); } catch { /* не выражение */ } return v === null || !isSum(raw) ? null : { text: pretty(raw), shown: show(v), plain: plain(v) }; }
  };
})(typeof window === 'undefined' ? globalThis : window);
