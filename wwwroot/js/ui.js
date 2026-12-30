// CipherTrack UI: уведомления, копирование, модальные окна и мелкие анимации.
// Подключается на каждой странице приложения: <script src="~/js/ui.js" asp-append-version="true" defer></script>
(function () {
  'use strict';
  if (window.CT && window.CT.__ready) return;

  // Антиподделка запросов: сервер проверяет токен на каждом POST.
  // Токен берём из любого скрытого поля страницы и добавляем в fetch-запросы
  // и в POST-формы, где его нет (в том числе созданные из скрипта).
  function csrfToken() {
    var el = document.querySelector('input[name="__RequestVerificationToken"]');
    return el ? el.value : '';
  }
  function sameOrigin(url) {
    try { return new URL(url, location.href).origin === location.origin; } catch (e) { return false; }
  }
  // Организация, для которой открыта страница. Уходит с каждым POST: если в соседней вкладке открыли другую,
  // сервер откажет, а не запишет задачу или документ не в ту команду.
  function pageOrg() {
    var sb = document.querySelector('.sb[data-org]');
    return (sb && sb.getAttribute('data-org')) || '';
  }
  function addHidden(form, name, value) {
    if (!value || form.querySelector('input[name="' + name + '"]')) return;
    var i = document.createElement('input');
    i.type = 'hidden'; i.name = name; i.value = value;
    form.appendChild(i);
  }
  function ensureFormToken(form) {
    if (!form || String(form.method).toLowerCase() !== 'post') return;
    if (!sameOrigin(form.action || location.href)) return;
    addHidden(form, '__RequestVerificationToken', csrfToken());
    addHidden(form, '__org', pageOrg());
  }
  if (window.fetch && !window.fetch.__ct) {
    var nativeFetch = window.fetch;
    var wrapped = function (input, init) {
      init = init || {};
      var method = String(init.method || (input && input.method) || 'GET').toUpperCase();
      var url = typeof input === 'string' ? input : (input && input.url) || '';
      if (method !== 'GET' && method !== 'HEAD' && sameOrigin(url)) {
        var t = csrfToken(), org = pageOrg();
        if (t || org) {
          var h = new Headers(init.headers || (input && input.headers) || {});
          if (t && !h.has('RequestVerificationToken')) h.set('RequestVerificationToken', t);
          if (org && !h.has('X-Org')) h.set('X-Org', org);
          init = Object.assign({}, init, { headers: h });
        }
      }
      return nativeFetch.call(this, input, init);
    };
    wrapped.__ct = true;
    window.fetch = wrapped;
  }
  var nativeSubmit = HTMLFormElement.prototype.submit;
  HTMLFormElement.prototype.submit = function () { ensureFormToken(this); return nativeSubmit.call(this); };
  document.addEventListener('submit', function (e) { ensureFormToken(e.target); }, true);

  var ICONS = {
    ok: '<circle cx="12" cy="12" r="10"/><path d="m9 12 2 2 4-4"/>',
    err: '<circle cx="12" cy="12" r="10"/><path d="m15 9-6 6"/><path d="m9 9 6 6"/>',
    info: '<circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>'
  };
  var reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  function toastHost() {
    var host = document.querySelector('.ct-toasts');
    if (!host) {
      host = document.createElement('div');
      host.className = 'ct-toasts';
      host.setAttribute('aria-live', 'polite');
      document.body.appendChild(host);
    }
    return host;
  }

  function toast(text, kind) {
    kind = kind === 'ok' || kind === 'err' ? kind : 'info';
    var el = document.createElement('div');
    el.className = 'ct-toast ' + kind;
    el.setAttribute('role', kind === 'err' ? 'alert' : 'status');
    el.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + ICONS[kind] + '</svg>';
    var span = document.createElement('span');
    span.textContent = String(text == null ? '' : text); // только текст: без HTML из данных
    el.appendChild(span);
    toastHost().appendChild(el);
    var timer = setTimeout(close, kind === 'err' ? 6000 : 3500);
    function close() {
      clearTimeout(timer);
      el.classList.add('hide');
      setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, reduceMotion ? 0 : 220);
    }
    el.addEventListener('click', close);
    return el;
  }

  function copy(text) {
    text = String(text == null ? '' : text);
    var done = function () { toast('Скопировано', 'ok'); };
    var fail = function () { toast('Не удалось скопировать', 'err'); throw new Error('copy failed'); };
    if (navigator.clipboard && window.isSecureContext) {
      return navigator.clipboard.writeText(text).then(done, function () { return legacyCopy(text) ? done() : fail(); });
    }
    return legacyCopy(text) ? Promise.resolve().then(done) : Promise.reject(new Error('copy failed')).catch(fail);
  }

  function legacyCopy(text) {
    var ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    var ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    document.body.removeChild(ta);
    return ok;
  }

  function openModal(id) {
    var ov = document.getElementById(id);
    if (!ov) return;
    clearTimeout(ov._ctCloseTimer);
    ov.classList.remove('closing');
    ov.classList.add('open');
    var focusable = ov.querySelector('input:not([type=hidden]),select,textarea,button:not(.modal-x)');
    if (focusable) setTimeout(function () { focusable.focus(); }, 30);
  }

  function closeModal(id) {
    var ov = typeof id === 'string' ? document.getElementById(id) : id;
    if (!ov || !ov.classList.contains('open')) return;
    if (reduceMotion) { ov.classList.remove('open'); return; }
    // Короткая анимация закрытия, затем окно скрывается.
    ov.classList.add('closing');
    clearTimeout(ov._ctCloseTimer);
    ov._ctCloseTimer = setTimeout(function () { ov.classList.remove('open', 'closing'); }, 160);
  }

  function animateCount(el) {
    var raw = el.getAttribute('data-count');
    var target = parseFloat(String(raw).replace(',', '.'));
    if (!isFinite(target)) return;
    var decimals = (String(raw).split(/[.,]/)[1] || '').length;
    var fmt = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: decimals, maximumFractionDigits: decimals }).format;
    if (reduceMotion || target === 0) { el.textContent = fmt(target); return; }
    var start = null, duration = 700;
    function step(ts) {
      if (start === null) start = ts;
      var p = Math.min(1, (ts - start) / duration);
      var eased = 1 - Math.pow(1 - p, 3);
      el.textContent = fmt(target * eased);
      if (p < 1) requestAnimationFrame(step);
    }
    requestAnimationFrame(step);
  }

  window.CT = { __ready: true, toast: toast, copy: copy, openModal: openModal, closeModal: closeModal };

  function init() {
    startGlobalNotify();
    setupOrgs();
    setupDrawer();
    setupNotices();
    setupDrafts();
    setupCalc();
    restoreScroll();

    // Числа [data-count] плавно «набегают» при загрузке.
    document.querySelectorAll('[data-count]').forEach(animateCount);

    // Серверные сообщения: <div class="ct-flash" data-kind="ok">Текст</div> превращаются в уведомления.
    document.querySelectorAll('.ct-flash[data-kind]').forEach(function (el) {
      var text = el.textContent.trim();
      if (text) toast(text, el.getAttribute('data-kind'));
      el.parentNode.removeChild(el);
    });
  }

  // Формы с data-confirm спрашивают подтверждение перед отправкой.
  document.addEventListener('submit', function (e) {
    var form = e.target;
    if (!(form instanceof HTMLFormElement)) return;
    var question = form.getAttribute('data-confirm') || (e.submitter && e.submitter.getAttribute('data-confirm'));
    if (question && !window.confirm(question)) {
      e.preventDefault();
      e.stopImmediatePropagation();
    }
  }, true);

  document.addEventListener('click', function (e) {
    // Кнопка «показать пароль»: <button data-toggle-pass="inputId">
    var eye = e.target.closest && e.target.closest('[data-toggle-pass]');
    if (eye) {
      var field = document.getElementById(eye.getAttribute('data-toggle-pass'));
      if (field) {
        var show = field.type === 'password';
        field.type = show ? 'text' : 'password';
        eye.classList.toggle('on', show);
        eye.setAttribute('aria-label', show ? 'Скрыть пароль' : 'Показать пароль');
        eye.title = eye.getAttribute('aria-label');
      }
      return;
    }
    var opener = e.target.closest && e.target.closest('[data-modal-open]');
    if (opener) {
      e.preventDefault();
      openModal(opener.getAttribute('data-modal-open'));
      return;
    }
    var closer = e.target.closest && e.target.closest('[data-modal-close]');
    if (closer) {
      e.preventDefault();
      var target = closer.getAttribute('data-modal-close');
      closeModal(target || closer.closest('.modal-ov'));
      return;
    }
    // Клик по затемнению вокруг окна закрывает его.
    if (e.target.classList && e.target.classList.contains('modal-ov') && e.target.classList.contains('open')) {
      closeModal(e.target);
    }
  });

  document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape') return;
    var open = document.querySelectorAll('.modal-ov.open');
    if (open.length) closeModal(open[open.length - 1]);
  });


  // ---------- Калькулятор: загружается, когда понадобился ----------
  var CALC_ICON = '<rect width="16" height="20" x="4" y="2" rx="2"/><path d="M8 6h8v4H8z"/><path d="M8 14h.01M12 14h.01M16 14h.01M8 18h.01M12 18h.01M16 18h.01"/>';
  var lastField = null, calcLoading = null;
  // Поле, где в последний раз был курсор: туда калькулятор вставит результат.
  document.addEventListener('focusin', function (e) {
    var f = e.target;
    if (!f.matches || f.closest('.ct-calc,.cp-ov') || f.readOnly || f.disabled) return;
    if (f.isContentEditable || f.matches('textarea,input:not([type]),input[type=text],input[type=number],input[type=search],input[type=tel]')) lastField = f;
  });
  window.CT.lastField = function () { return lastField && lastField.isConnected && lastField.getClientRects().length ? lastField : null; };
  function calcButton() { return document.querySelector('[data-calc][data-js]'); }
  function calcLoad() {
    if (window.CT.calculator) return Promise.resolve(window.CT.calculator);
    calcLoading = calcLoading || new Promise(function (done, fail) {
      var b = calcButton(), css = document.createElement('link'), js = document.createElement('script'), left = 2;
      css.rel = 'stylesheet'; css.href = b.getAttribute('data-css'); js.src = b.getAttribute('data-js');
      css.onload = js.onload = function () { if (!--left) done(window.CT.calculator); };
      css.onerror = js.onerror = function () { calcLoading = null; css.remove(); js.remove(); fail(new Error('calc')); };
      document.head.append(css, js);
    });
    return calcLoading;
  }
  function calc() {
    calcLoad().then(function (c) { if (c.opened) c.close(); else c.open(); }, function () { toast('Калькулятор не загрузился. Проверьте связь и повторите', 'err'); });
  }
  window.CT.calc = calc;
  document.addEventListener('click', function (e) {
    if (e.target.closest && e.target.closest('[data-calc]')) { e.preventDefault(); calc(); }
  });
  // Перешли в другой раздел — открытый калькулятор остаётся с тем же примером.
  function setupCalc() {
    var state = null;
    try { state = JSON.parse(sessionStorage.getItem('ct-calc:' + document.querySelector('.sb').getAttribute('data-me'))); } catch (e) { /* меню нет или хранилище закрыто */ }
    if (state && state.open && calcButton()) calcLoad().then(function (c) { c.open(true); }, function () { /* откроют сами */ });
  }

  // ---------- Быстрый переход: Ctrl+K (или Ctrl+Л в русской раскладке) ----------
  var palette = null, cpItems = [], cpSel = 0;
  var CP_SEARCH = '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>';
  function cpCommands() {
    var list = [];
    document.querySelectorAll('.sb a.sb-item').forEach(function (a) {
      var label = (a.querySelector('.sb-label') || a).textContent.trim();
      var svg = a.querySelector('svg');
      list.push({ label: label, href: a.getAttribute('href'), icon: svg ? svg.innerHTML : CP_SEARCH, kind: 'раздел' });
    });
    list.push({ label: 'Новая заметка', href: '/Notes/Index#new', icon: '<path d="M5 12h14"/><path d="M12 5v14"/>', kind: 'действие' });
    if (document.querySelector('.sb a.sb-item[href="/Tasks/Index"]'))
      list.push({ label: 'Новая задача', href: '/Tasks/Index#new', icon: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="m9 12 2 2 4-4"/>', kind: 'действие' });
    if (document.querySelector('.sb a.sb-item[href="/Tables/Index"]'))
      list.push({ label: 'Новая таблица', href: '/Tables/Index#new', icon: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M3 9h18M3 15h18M9 3v18"/>', kind: 'действие' });
    if (document.querySelector('.sb a.sb-item[href="/Calendar/Index"]'))
      list.push({ label: 'Новая встреча', href: '/Calendar/Index#new', icon: '<rect width="18" height="16" x="3" y="5" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>', kind: 'действие' });
    if (calcButton()) list.push({ label: 'Калькулятор', run: calc, icon: CALC_ICON, kind: 'действие' });
    list.push({ label: 'Сменить пароль', href: '/Profile/Index#profile-edit', icon: '<rect width="18" height="11" x="3" y="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>', kind: 'действие' });
    (orgList && !orgList.inspecting ? orgList.items : []).forEach(function (o) {
      if (String(o.id) !== pageOrg()) list.push({ label: 'Открыть «' + o.name + '»', run: function () { orgSwitch(o.id); }, icon: ORG_ICON, kind: 'организация' });
    });
    list.push({ label: 'Выйти из аккаунта', action: 'logout', icon: '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><path d="m16 17 5-5-5-5"/><path d="M21 12H9"/>', kind: 'действие' });
    return list;
  }
  function cpBuild() {
    palette = document.createElement('div');
    palette.className = 'cp-ov';
    palette.innerHTML = '<div class="cp" role="dialog" aria-modal="true" aria-label="Быстрый переход">' +
      '<div class="cp-in"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + CP_SEARCH + '</svg>' +
      '<input type="text" placeholder="Раздел, действие или пример: 1200 + 20%" aria-label="Поиск раздела"><kbd>Esc</kbd></div>' +
      '<div class="cp-list" role="listbox"></div>' +
      '<div class="cp-foot"><span>↑↓ выбрать</span><span>Enter открыть</span><span>Ctrl+K открыть/закрыть</span></div></div>';
    document.body.appendChild(palette);
    var input = palette.querySelector('input');
    input.addEventListener('input', function () { cpSel = 0; cpRender(input.value); });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'ArrowDown') { e.preventDefault(); cpSel = Math.min(cpSel + 1, cpItems.length - 1); cpMark(); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); cpSel = Math.max(cpSel - 1, 0); cpMark(); }
      else if (e.key === 'Enter') { e.preventDefault(); cpRun(cpItems[cpSel]); }
      else if (e.key === 'Escape') { e.preventDefault(); cpClose(); }
    });
    palette.addEventListener('mousedown', function (e) { if (e.target === palette) cpClose(); });
  }
  function cpRender(q) {
    var list = palette.querySelector('.cp-list');
    q = (q || '').trim().toLowerCase();
    cpItems = cpCommands().filter(function (c) { return !q || c.label.toLowerCase().indexOf(q) !== -1; });
    // Набрали пример — сразу показываем ответ.
    if (/\d[\s)]*[-−+*×\/÷:^%(xх]/i.test(q) && /^[\d\s.,()%^+\-−*×\/÷:xх=]+$/i.test(q) && calcButton()) {
      var sum = window.CT.calculator && window.CT.calculator.answer(q);
      if (sum) cpItems.unshift({ label: sum.text + ' = ' + sum.shown, run: function () { copy(sum.plain); }, icon: CALC_ICON, kind: 'копировать' });
      else if (!window.CT.calculator) calcLoad().then(function () { if (palette.classList.contains('open')) cpRender(palette.querySelector('input').value); }, function () { /* без ответа */ });
    }
    list.textContent = '';
    if (!cpItems.length) { var em = document.createElement('div'); em.className = 'cp-empty'; em.textContent = 'Ничего не найдено'; list.appendChild(em); return; }
    cpItems.forEach(function (c, i) {
      var b = document.createElement('button');
      b.type = 'button'; b.className = 'cp-item'; b.setAttribute('role', 'option');
      var ico = document.createElement('span'); ico.className = 'cp-ico';
      ico.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + c.icon + '</svg>';
      var t = document.createElement('span'); t.textContent = c.label;
      var k = document.createElement('small'); k.textContent = c.kind;
      b.appendChild(ico); b.appendChild(t); b.appendChild(k);
      b.addEventListener('mousemove', function () { if (cpSel !== i) { cpSel = i; cpMark(); } });
      b.addEventListener('click', function () { cpRun(c); });
      list.appendChild(b);
    });
    cpMark();
  }
  function cpMark() {
    palette.querySelectorAll('.cp-item').forEach(function (b, i) {
      b.classList.toggle('sel', i === cpSel);
      if (i === cpSel) b.scrollIntoView({ block: 'nearest' });
    });
  }
  function cpRun(c) {
    if (!c) return;
    cpClose();
    if (c.run) { c.run(); return; }
    if (c.action === 'logout') {
      var f = document.querySelector('form[action="/Auth/Logout"]');
      if (f) f.requestSubmit();
      return;
    }
    location.href = c.href;
  }
  function cpOpen() {
    if (!document.querySelector('.sb')) return; // только внутри приложения
    if (!palette) cpBuild();
    palette.classList.add('open');
    var input = palette.querySelector('input');
    input.value = ''; cpSel = 0; cpRender('');
    input.focus(); // сразу: первые буквы могут набрать тут же
    setTimeout(function () { input.focus(); }, 10);
  }
  function cpClose() { if (palette) palette.classList.remove('open'); }
  document.addEventListener('keydown', function (e) {
    if ((e.ctrlKey || e.metaKey) && (e.code === 'KeyK')) {
      e.preventDefault();
      if (palette && palette.classList.contains('open')) cpClose(); else cpOpen();
    }
  });
  document.addEventListener('click', function (e) {
    if (e.target.closest && e.target.closest('[data-palette]')) { e.preventDefault(); cpOpen(); }
  });

  // Своё меню правой кнопки не нужно: в приложении браузерное меню только мешает (кроме полей ввода).
  document.addEventListener('contextmenu', function (e) {
    if (e.target.closest && e.target.closest('input, textarea, [contenteditable], a[href]')) return;
    e.preventDefault();
  });
  // Часовой пояс этого компьютера: сервер показывает даты и время по нему, а не по своим часам.
  (function () {
    try {
      var tz = Intl.DateTimeFormat().resolvedOptions().timeZone || '';
      var tzo = String(-new Date().getTimezoneOffset());
      var set = function (k, v) { document.cookie = k + '=' + encodeURIComponent(v) + ';path=/;max-age=31536000;samesite=lax'; };
      if (tz) set('ct-tz', tz);
      set('ct-tzo', tzo);
    } catch (e) { /* старый браузер — останется время сервера */ }
  })();

  // Присутствие: пока открыта любая страница приложения, человек «в сети».
  var presenceNames = { online: 'В сети', dnd: 'Не беспокоить', invisible: 'Невидимка' };
  function presencePing() {
    if (!document.querySelector('.sb') || document.hidden) return;
    fetch('/Presence/Ping', { credentials: 'same-origin', cache: 'no-store' }).catch(function () {});
  }
  setInterval(presencePing, 60000);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) presencePing(); });

  function presenceApply(mode) {
    var box = document.querySelector('[data-presence]');
    if (!box) return;
    box.setAttribute('data-presence', mode);
    var label = box.querySelector('[data-presence-label]');
    if (label) label.textContent = presenceNames[mode] || presenceNames.online;
    box.querySelectorAll('[data-presence-set]').forEach(function (b) {
      b.classList.toggle('on', b.getAttribute('data-presence-set') === mode);
    });
    window.CT_PRESENCE = mode;
    try { document.dispatchEvent(new CustomEvent('ct-presence', { detail: mode })); } catch (e) { /* старый браузер */ }
  }
  document.addEventListener('click', function (e) {
    var toggle = e.target.closest && e.target.closest('[data-presence-toggle]');
    var box = document.querySelector('[data-presence]');
    if (toggle && box) { e.preventDefault(); box.classList.toggle('open'); return; }
    var pick = e.target.closest && e.target.closest('[data-presence-set]');
    if (pick && box) {
      e.preventDefault();
      var mode = pick.getAttribute('data-presence-set');
      var body = new URLSearchParams(); body.set('mode', mode);
      fetch('/Presence/Set', { method: 'POST', credentials: 'same-origin', body: body })
        .then(function (r) { if (!r.ok) throw new Error(); presenceApply(mode); box.classList.remove('open'); if (window.CT && CT.toast) CT.toast('Статус: ' + presenceNames[mode], 'ok'); })
        .catch(function () { if (window.CT && CT.toast) CT.toast('Не удалось сменить статус', 'err'); });
      return;
    }
    if (box && box.classList.contains('open') && !(e.target.closest && e.target.closest('[data-presence]'))) box.classList.remove('open');
  });

  // Если меню нажали несколько раз до отрисовки кадра, открываем только последний раздел.
  var menuFrame = 0;
  document.addEventListener('click', function (e) {
    if (e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    var a = e.target.closest && e.target.closest('a[href]');
    if (!a || a.target || a.hasAttribute('download')) return;
    cancelAnimationFrame(menuFrame);
    if (e.defaultPrevented || !a.matches('.sb a.sb-item') || !sameOrigin(a.href)) return;
    e.preventDefault();
    var href = a.href;
    menuFrame = requestAnimationFrame(function () { location.assign(href); });
    stopGoing();
    goingTimer = setTimeout(function () {
      going = document.createElement('div');
      going.className = 'ct-going';
      document.body.appendChild(going);
      goingTimer = setTimeout(function () { toast('Сервер отвечает дольше обычного. Раздел откроется, как только он ответит', 'info'); }, 5500);
    }, 500);
  });
  window.addEventListener('pagehide', function () { cancelAnimationFrame(menuFrame); });

  // Сервер занят или просыпается: полоска сверху показывает, что нажатие принято. Человек продолжил работать на этой странице — убираем.
  var going = null, goingTimer = 0;
  function stopGoing() { clearTimeout(goingTimer); if (going) going.remove(); going = null; }
  ['pointerdown', 'keydown'].forEach(function (type) { document.addEventListener(type, stopGoing, true); });
  window.addEventListener('pagehide', stopGoing);

  // ---------- Украшения отдыхают, когда на страницу не смотрят (что именно замирает — в app.css, html.ct-rest) ----------
  (function () {
    var root = document.documentElement, REST = 30000, timer = 0, last = 0;
    function rest() { clearTimeout(timer); last = 0; root.classList.add('ct-rest'); }
    function wake() {
      var now = Date.now();
      if (now - last < 1000) return; // движение мыши приходит сотни раз в секунду
      last = now;
      clearTimeout(timer);
      timer = setTimeout(rest, REST);
      root.classList.remove('ct-rest');
    }
    ['pointermove', 'pointerdown', 'keydown', 'wheel', 'touchstart'].forEach(function (type) { document.addEventListener(type, wake, { capture: true, passive: true }); });
    window.addEventListener('focus', wake);
    window.addEventListener('blur', rest);
    wake();
    if (!document.hasFocus()) { clearTimeout(timer); timer = setTimeout(rest, 2000); } // не сразу: страница ещё появляется
  })();

  // Переход начат (нажали ссылку, отправили форму), но сервер ещё отвечает: старая страница не должна перебить его своей перезагрузкой.
  // beforeunload приходит и при скачивании файла, когда страница остаётся, — поэтому запрет временный.
  var leftAt = 0;
  window.addEventListener('beforeunload', function () { leftAt = Date.now(); });
  window.addEventListener('pageshow', function () { leftAt = 0; });
  function leaving() { return Date.now() - leftAt < 20000; }

  // ---------- Телефон: меню выезжает слева по кнопке ☰ ----------
  function setupDrawer() {
    var sb = document.querySelector('.app>.sb, .layout>.sb');
    var tb = document.querySelector('.tb');
    if (!sb || !tb || tb.querySelector('.tb-burger')) return;
    var burger = document.createElement('button');
    burger.type = 'button';
    burger.className = 'tb-burger';
    burger.setAttribute('aria-label', 'Меню');
    burger.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M4 6h16"/><path d="M4 12h16"/><path d="M4 18h16"/></svg>';
    tb.insertBefore(burger, tb.firstChild);
    var backdrop = document.createElement('div');
    backdrop.className = 'sb-backdrop';
    document.body.appendChild(backdrop);
    function open() { document.body.classList.add('sb-open'); burger.setAttribute('aria-expanded', 'true'); }
    function close() { document.body.classList.remove('sb-open'); burger.setAttribute('aria-expanded', 'false'); }
    burger.addEventListener('click', function () { if (document.body.classList.contains('sb-open')) close(); else open(); });
    backdrop.addEventListener('click', close);
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape') close(); });
    sb.addEventListener('click', function (e) { if (e.target.closest && e.target.closest('a.sb-item, .ct-look, [data-calc]')) close(); });
    // Свайп влево по меню закрывает его, свайп вправо от левого края — открывает.
    var sx = null, sy = null, fromEdge = false;
    document.addEventListener('touchstart', function (e) {
      var t = e.touches[0]; sx = t.clientX; sy = t.clientY;
      fromEdge = sx < 22 && !document.body.classList.contains('sb-open');
    }, { passive: true });
    document.addEventListener('touchend', function (e) {
      if (sx === null) return;
      var t = e.changedTouches[0], dx = t.clientX - sx, dy = Math.abs(t.clientY - sy);
      if (dy < 60) {
        if (document.body.classList.contains('sb-open') && dx < -60) close();
        else if (fromEdge && dx > 60) open();
      }
      sx = null;
    }, { passive: true });
    window.addEventListener('resize', function () { if (window.innerWidth > 760) close(); });
  }

  // ---------- Объявления и «Обновления и поддержка» ----------
  function lsGet(k) { try { return localStorage.getItem(k) || ''; } catch (e) { return ''; } }
  function lsSet(k, v) { try { if (v) localStorage.setItem(k, v); else localStorage.removeItem(k); } catch (e) { /* приватный режим */ } }
  function setupNotices() {
    // Скрытые крестиком баннеры не показываем снова (до нового объявления).
    var hidden = lsGet('ct-hidden-notices').split(',').filter(Boolean);
    document.querySelectorAll('.ct-notice[data-notice-id]').forEach(function (el) {
      if (hidden.indexOf(el.getAttribute('data-notice-id')) >= 0) el.classList.add('gone');
    });
    document.addEventListener('click', function (e) {
      var x = e.target.closest && e.target.closest('[data-notice-close]');
      if (!x) return;
      var box = x.closest('.ct-notice');
      if (!box) return;
      var list = lsGet('ct-hidden-notices').split(',').filter(Boolean);
      list.push(box.getAttribute('data-notice-id'));
      lsSet('ct-hidden-notices', list.slice(-50).join(','));
      box.classList.add('gone');
    });

    // Точка у пункта меню, если вышло обновление, которое ещё не открывали.
    var feed = document.querySelector('.hp-feed[data-latest-update]');
    if (feed) lsSet('ct-seen-update', feed.getAttribute('data-latest-update'));
    var link = document.querySelector('.sb a.sb-item[data-latest-update]');
    if (link && !link.querySelector('.sb-badge')) {
      var latest = parseInt(link.getAttribute('data-latest-update') || '0', 10);
      var seen = parseInt(lsGet('ct-seen-update') || '0', 10);
      if (!lsGet('ct-seen-update')) lsSet('ct-seen-update', String(latest)); // новичкам старое не подсвечиваем
      else if (latest > seen) { var dot = document.createElement('span'); dot.className = 'sb-newdot'; dot.title = 'Есть новое обновление'; link.appendChild(dot); }
    }
  }

  // ---------- Черновики форм: недописанный текст не пропадает при переходе на другую страницу ----------
  // Сохраняются только поля, которые сервер отдал пустыми (новое объявление, обращение, транзакция…),
  // чтобы не подменять уже сохранённые данные. После успешной отправки черновик удаляется.
  var FD_SKIP = /^\/(Auth|Chats)(\/|$)/i;
  function fdFields(form) {
    return Array.prototype.filter.call(form.querySelectorAll('textarea, input'), function (f) {
      if (!f.name || f.disabled || f.readOnly || f.closest('[data-no-draft]')) return false;
      if (f.tagName === 'TEXTAREA') return true;
      var t = (f.getAttribute('type') || 'text').toLowerCase();
      return t === 'text' || t === 'number' || t === 'url' || t === 'email';
    });
  }
  function setupDrafts() {
    var nav = document.querySelector('.sb[data-me]');
    if (!nav || FD_SKIP.test(location.pathname)) return;
    var prefix = 'ct-fd:' + nav.getAttribute('data-me') + ':' + location.pathname.toLowerCase() + ':';

    // Отправили форму на прошлой странице: если сервер не вернул ошибку — черновик больше не нужен.
    var pending = [];
    try { pending = JSON.parse(sessionStorage.getItem('ct-fd-sent') || '[]'); sessionStorage.removeItem('ct-fd-sent'); } catch (e) { pending = []; }
    if (pending.length && !document.querySelector('.ct-flash[data-kind="err"]')) pending.forEach(function (k) { lsSet(k, ''); });

    var restored = 0, weekAgo = Date.now() - 7 * 864e5;
    document.querySelectorAll('form').forEach(function (form) {
      if ((form.getAttribute('method') || 'get').toLowerCase() !== 'post') return;
      var action = (form.getAttribute('action') || '').toLowerCase();
      if (/logout|delete|remove/.test(action)) return;
      var fields = fdFields(form).filter(function (f) { return f.defaultValue === '' && f.value === ''; });
      if (!fields.length) return;
      var timers = {};
      fields.forEach(function (f) {
        var key = prefix + action + ':' + f.name;
        var saved = null;
        try { saved = JSON.parse(lsGet(key) || 'null'); } catch (e) { saved = null; }
        if (saved && saved.v && saved.t > weekAgo) { f.value = saved.v; restored++; f.dispatchEvent(new Event('input', { bubbles: true })); }
        else if (saved) lsSet(key, '');
        f.addEventListener('input', function () {
          clearTimeout(timers[key]);
          timers[key] = setTimeout(function () {
            lsSet(key, f.value.trim() ? JSON.stringify({ v: f.value.slice(0, 20000), t: Date.now() }) : '');
          }, 300);
        });
      });
      form.addEventListener('submit', function (e) {
        if (e.defaultPrevented) return;
        var keys = fields.map(function (f) { return prefix + action + ':' + f.name; });
        try { sessionStorage.setItem('ct-fd-sent', JSON.stringify(keys)); } catch (err) { /* без sessionStorage черновик просто останется */ }
      });
    });
    if (restored) toast('Восстановлен черновик — текст, который ты не отправил', 'ok');
  }
  // Выход из аккаунта — черновики этого человека стираем (на общем компьютере их не увидит следующий).
  document.addEventListener('submit', function (e) {
    var f = e.target;
    if (!(f instanceof HTMLFormElement) || !/\/auth\/logout/i.test(f.getAttribute('action') || '')) return;
    wipeLocal();
  });
  function wipeLocal() {
    document.dispatchEvent(new Event('ct:chat-logout'));
    try {
      document.cookie = 'ct-chat-warm=; Path=/Chats; Max-Age=0; SameSite=Lax';
      for (var i = localStorage.length - 1; i >= 0; i--) {
        var k = localStorage.key(i);
        if (k && (k.indexOf('ct-fd:') === 0 || k.indexOf('ct-draft:') === 0 || k.indexOf('ct-chat-v1:') === 0)) localStorage.removeItem(k);
      }
      Object.keys(sessionStorage).forEach(function (key) { if (key.indexOf('ct-calc:') === 0) sessionStorage.removeItem(key); });
    } catch (err) { /* нет доступа к хранилищу */ }
  }

  // Ответ поддержки / новое обращение (событие "support" с сервера).
  function onSupport(n) {
    if (!n) return;
    var link = document.querySelector('.sb a.sb-item[href="/Help/Index"]');
    if (link && location.pathname.indexOf('/Help/Ticket/' + n.ticketId) !== 0) {
      var badge = link.querySelector('.sb-badge');
      var dot = link.querySelector('.sb-newdot'); if (dot) dot.remove();
      if (!badge) { badge = document.createElement('span'); badge.className = 'sb-badge'; badge.textContent = '0'; link.appendChild(badge); }
      badge.textContent = String((parseInt(badge.textContent, 10) || 0) + 1);
    }
    if (location.pathname.indexOf('/Help/Ticket/' + n.ticketId) === 0) {
      // Открыта эта переписка — просто подгружаем новое.
      setTimeout(function () { softReload('Новое сообщение в обращении'); }, 300);
      return;
    }
    ctNotify({ title: n.title, text: n.text, url: n.url, tag: 'ct-support-' + n.ticketId });
  }
  window.CT.onSupport = onSupport;

  // ---------- Уведомления о сообщениях (на любой странице приложения) ----------
  var notifyAudio = null;
  function notifySound() {
    try {
      var Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) return;
      notifyAudio = notifyAudio || new Ctx();
      var t = notifyAudio.currentTime, o = notifyAudio.createOscillator(), g = notifyAudio.createGain();
      o.type = 'sine';
      o.frequency.setValueAtTime(880, t); o.frequency.setValueAtTime(1320, t + 0.09);
      g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(0.12, t + 0.02); g.gain.exponentialRampToValueAtTime(0.0001, t + 0.3);
      o.connect(g); g.connect(notifyAudio.destination); o.start(t); o.stop(t + 0.32);
    } catch (e) { /* звук не обязателен */ }
  }
  function notifyCard(n) {
    var card = document.createElement('a');
    card.className = 'ct-ncard';
    card.href = n.url || '/Chats/Index';
    var b = document.createElement('b'); b.textContent = n.title || 'Новое сообщение';
    var s = document.createElement('span'); s.textContent = (n.text || '').slice(0, 160);
    if (n.from) { var o = document.createElement('small'); o.textContent = n.from; card.appendChild(o); }
    card.appendChild(b); card.appendChild(s);
    toastHost().appendChild(card);
    setTimeout(function () { card.classList.add('hide'); setTimeout(function () { card.remove(); }, 250); }, 6000);
  }
  function isDnd() {
    if (document.documentElement.hasAttribute('data-focusing')) return true;
    var box = document.querySelector('[data-presence]');
    return box && box.getAttribute('data-presence') === 'dnd';
  }
  /** Событие из другой своей организации, а не из той, для которой открыта страница. */
  function foreign(n) { return !!(n && n.orgId && String(n.orgId) !== pageOrg()); }
  window.CT.foreign = foreign;
  /**
   * n = {title, text, url, tag, orgId, org}. «Не беспокоить» — тишина. Окно не в фокусе — уведомление Windows, иначе карточка в углу.
   * Событие из другой организации подписано её названием, а ссылка сначала открывает её.
   */
  function ctNotify(n) {
    if (!n || isDnd()) return;
    if (foreign(n)) {
      n = { title: n.title, text: n.text, tag: n.tag, from: n.org || '',
        url: n.url ? '/Orgs/Open?id=' + n.orgId + '&to=' + encodeURIComponent(n.url) : '' };
    }
    var away = document.hidden || !document.hasFocus();
    notifySound();
    if (away && 'Notification' in window && Notification.permission === 'granted') {
      try {
        var sys = new Notification(n.title || 'CipherTrack', { body: (n.from ? n.from + '\n' : '') + (n.text || '').slice(0, 160), tag: n.tag || '', icon: '/favicon.ico' });
        sys.onclick = function () { window.focus(); if (n.url) location.href = n.url; sys.close(); };
        return;
      } catch (e) { /* ниже — карточка */ }
    }
    notifyCard(n);
  }
  window.CT.notify = ctNotify;

  // Разрешение на уведомления Windows/браузера спрашиваем после первого клика (иначе браузер его не покажет).
  if ('Notification' in window && Notification.permission === 'default') {
    document.addEventListener('click', function askNotify() {
      if (document.querySelector('.sb')) { try { Notification.requestPermission(); } catch (e) { /* старый браузер */ } }
    }, { once: true });
  }

  // Счётчик непрочитанного у пункта «Чаты» в меню — свой для каждой организации.
  function unreadGet() { try { return parseInt(sessionStorage.getItem('ct-unread:' + pageOrg()) || '0', 10) || 0; } catch (e) { return 0; } }
  function unreadSet(v) { try { sessionStorage.setItem('ct-unread:' + pageOrg(), String(v)); } catch (e) { /* приватный режим */ } unreadShow(); }
  function unreadShow() {
    var link = document.querySelector('.sb a.sb-item[href="/Chats/Index"]');
    if (!link) return;
    var badge = link.querySelector('.sb-badge'), v = unreadGet();
    if (!v) { if (badge) badge.remove(); return; }
    if (!badge) { badge = document.createElement('span'); badge.className = 'sb-badge'; link.appendChild(badge); }
    badge.textContent = v > 99 ? '99+' : String(v);
  }

  // Операция в кассе организации: уведомление и живое обновление открытой страницы финансов.
  function onFinance(n) {
    if (!n) return;
    ctNotify({ title: n.title, text: n.text, url: n.url, tag: 'ct-fin', orgId: n.orgId, org: n.org });
    if (foreign(n)) return;
    try { document.dispatchEvent(new CustomEvent('ct:finance', { detail: n })); } catch (e) { /* старый браузер */ }
  }
  window.CT.onFinance = onFinance;

  // Задачи: уведомление исполнителю или автору; «доска изменилась» — для открытой страницы задач.
  function onTask(n) {
    if (!n) return;
    ctNotify({ title: n.title, text: n.text, url: n.url, tag: 'ct-task', orgId: n.orgId, org: n.org });
    if (foreign(n)) return;
    try { document.dispatchEvent(new CustomEvent('ct:task', { detail: n })); } catch (e) { /* старый браузер */ }
  }
  function onTaskBoard(n) {
    try { document.dispatchEvent(new CustomEvent('ct:taskboard', { detail: n || {} })); } catch (e) { /* старый браузер */ }
  }
  window.CT.onTask = onTask;

  // ---------- Звонки: окно звонка и входящий вызов (на любой странице) ----------
  function openCall(url) {
    var small = window.matchMedia('(max-width: 860px), (pointer: coarse)').matches;
    if (small) { location.href = url; return; }
    if (window.chrome && window.chrome.webview) { window.open(url, '_blank'); return; } // приложение откроет отдельное окно
    var w = null;
    try { w = window.open('', 'ct-call', 'popup=yes,width=1180,height=760'); } catch (e) { w = null; }
    if (!w) { location.href = url; return; }
    var same = false;
    try { same = w.location.pathname === url.split('?')[0] && url.indexOf('?') < 0; } catch (e) { same = false; }
    if (!same) w.location.href = url;
    try { w.focus(); } catch (e) { /* окно уже в фокусе */ }
  }
  window.CT.openCall = openCall;

  var RING_ICONS = {
    yes: '<svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/></svg>',
    no: '<svg width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10.68 13.31a16 16 0 0 0 3.41 2.6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7 2 2 0 0 1 1.72 2v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.42 19.42 0 0 1-3.33-2.67m-2.67-3.34a19.79 19.79 0 0 1-3.07-8.63A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91"/><line x1="22" x2="2" y1="2" y2="22"/></svg>'
  };
  var ring = null; // { ch, el, hub, timer, tone, sys }
  function ringTone() {
    if (isDnd()) return null;
    var Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx) return null;
    try { notifyAudio = notifyAudio || new Ctx(); if (notifyAudio.state === 'suspended') notifyAudio.resume().catch(function () {}); } catch (e) { return null; }
    function play() {
      try {
        var c = notifyAudio, t = c.currentTime;
        [[659, 0], [784, 0.18], [659, 0.5], [784, 0.68]].forEach(function (n) {
          var o = c.createOscillator(), g = c.createGain();
          o.type = 'triangle';
          o.frequency.value = n[0];
          g.gain.setValueAtTime(0.0001, t + n[1]);
          g.gain.exponentialRampToValueAtTime(0.14, t + n[1] + 0.02);
          g.gain.exponentialRampToValueAtTime(0.0001, t + n[1] + 0.16);
          o.connect(g); g.connect(c.destination); o.start(t + n[1]); o.stop(t + n[1] + 0.18);
        });
      } catch (e) { /* без мелодии */ }
      // Вибрация — только после первого касания страницы, иначе браузер ругается.
      if (navigator.vibrate && (!navigator.userActivation || navigator.userActivation.hasBeenActive)) { try { navigator.vibrate([300, 150, 300]); } catch (e) { /* нет вибро */ } }
    }
    play();
    return setInterval(play, 2600);
  }
  function ringStop(ch) {
    if (!ring || (ch && ring.ch !== ch)) return;
    clearInterval(ring.tone); clearTimeout(ring.timer);
    if (ring.sys) { try { ring.sys.close(); } catch (e) { /* уже закрыто */ } }
    var el = ring.el;
    el.classList.add('gone');
    setTimeout(function () { el.remove(); }, 260);
    ring = null;
  }
  /** Входящий личный звонок: n = {channelId, from:{id,name,avatar}, video, url}. */
  function ringStart(n, hub) {
    if (!n || !n.from || document.documentElement.hasAttribute('data-focusing')) return;
    if (ring && ring.ch === n.channelId) return;
    if (ring) ringStop(ring.ch);
    var el = document.createElement('div');
    el.className = 'ct-ring';
    el.setAttribute('role', 'alertdialog');
    el.setAttribute('aria-label', 'Входящий звонок от ' + n.from.name);
    var av = document.createElement('div'); av.className = 'ct-ring-av';
    av.innerHTML = '<span class="ct-ring-wave"></span><span class="ct-ring-wave w2"></span>';
    var img = document.createElement('span'); img.className = 'ct-ring-img';
    var name = n.from.name || '?';
    if (typeof n.from.avatar === 'string' && (n.from.avatar.indexOf('/') === 0 && n.from.avatar.indexOf('//') !== 0 || /^https:\/\//i.test(n.from.avatar))) {
      var im = new Image(); im.alt = ''; im.src = n.from.avatar; img.appendChild(im);
    } else {
      var h = 0; for (var i = 0; i < name.length; i++) h = (h * 31 + name.charCodeAt(i)) % 360;
      img.textContent = name.charAt(0).toUpperCase(); img.style.background = 'hsl(' + h + ',55%,45%)';
    }
    av.appendChild(img);
    var txt = document.createElement('div'); txt.className = 'ct-ring-text';
    var b = document.createElement('b'); b.textContent = name;
    var s = document.createElement('span'); s.textContent = (n.video ? 'Видеозвонок' : 'Входящий звонок') + (foreign(n) && n.org ? ' · ' + n.org : '…');
    txt.appendChild(b); txt.appendChild(s);
    var btns = document.createElement('div'); btns.className = 'ct-ring-btns';
    var no = document.createElement('button'); no.type = 'button'; no.className = 'ct-ring-no'; no.title = 'Отклонить'; no.setAttribute('aria-label', 'Отклонить'); no.innerHTML = RING_ICONS.no;
    var yes = document.createElement('button'); yes.type = 'button'; yes.className = 'ct-ring-yes'; yes.title = 'Ответить'; yes.setAttribute('aria-label', 'Ответить'); yes.innerHTML = RING_ICONS.yes;
    btns.appendChild(no); btns.appendChild(yes);
    el.appendChild(av); el.appendChild(txt); el.appendChild(btns);
    document.body.appendChild(el);

    ring = { ch: n.channelId, el: el, hub: hub, tone: ringTone(), sys: null };
    ring.timer = setTimeout(function () { ringStop(n.channelId); }, 45000); // о пропущенном звонке напишет сервер в переписке
    yes.addEventListener('click', function () {
      var url = n.url || ('/Calls/Room/' + n.channelId + '?answer=1');
      ringStop(n.channelId);
      openCall(url);
    });
    no.addEventListener('click', function () {
      if (hub) hub.invoke('DeclineCall', n.channelId).catch(function () {});
      ringStop(n.channelId);
    });
    try { yes.focus({ preventScroll: true }); } catch (e) { /* старый браузер */ }
    // Окно свёрнуто — системное уведомление, клик по нему возвращает в CipherTrack.
    if ((document.hidden || !document.hasFocus()) && 'Notification' in window && Notification.permission === 'granted') {
      try {
        ring.sys = new Notification('Входящий звонок', { body: name, tag: 'ct-ring-' + n.channelId, requireInteraction: true, icon: '/favicon.ico' });
        ring.sys.onclick = function () { window.focus(); if (ring && ring.sys) ring.sys.close(); };
      } catch (e) { /* без системного уведомления */ }
    }
  }
  /** Сводка комнаты: собеседник положил трубку или я ответил в другой вкладке — перестать звонить. */
  function ringRoom(room, meId) {
    if (!ring || !room || room.channelId !== ring.ch) return;
    var mine = (room.users || []).some(function (u) { return u.id === meId; });
    if (mine) { ringStop(ring.ch); return; }
    if (!room.count) ringStop(ring.ch);
  }
  /** Подписать подключение к серверу на звонки (вызывают ui.js и страница чатов). */
  window.CT.attachCalls = function (hub, meId) {
    hub.on('signedOut', onSignedOut);
    hub.on('orgSwitched', onOrgSwitched);
    hub.on('bell', bellRefresh);
    hub.on('callRing', function (n) { ringStart(n, hub); });
    hub.on('callRingStop', function (n) { if (n) ringStop(n.channelId); });
    hub.on('callRoom', function (room) { ringRoom(room, meId); });
  };

  // Пароль сменили: на других устройствах сессия закончилась. В браузере, где его меняли, уже новая cookie — остаёмся.
  function onSignedOut() {
    setTimeout(function () {
      fetch('/Presence/Ping', { credentials: 'same-origin', cache: 'no-store', redirect: 'manual' }).then(function (r) {
        if (r.type !== 'opaqueredirect' && r.status !== 401) return;
        wipeLocal();
        location.replace('/Auth/Login?changed=1');
      }).catch(function () { /* нет связи — следующий переход сам приведёт на вход */ });
    }, 600);
  }

  // ---------- Несколько организаций: переключатель в меню ----------
  var ORG_ICON = '<path d="M3 21h18M5 21V3h10v18M15 9h5v12M8 7h4M8 11h4M8 15h4"/>';
  var orgList = null, orgPop = null, orgTimer = 0, orgStale = false, orgBar = null;
  function orgButton() { return document.querySelector('.sb-space[data-orgs]'); }
  function orgStore() {
    try { sessionStorage.setItem('ct-orgs', JSON.stringify({ me: document.querySelector('.sb').getAttribute('data-me'), at: Date.now(), list: orgList })); } catch (e) { /* приватный режим */ }
  }
  function orgLoad() {
    return fetch('/Orgs/Mine', { credentials: 'same-origin', cache: 'no-store' }).then(function (r) {
      if (!r.ok || r.redirected) throw new Error('orgs');
      return r.json();
    }).then(function (list) {
      orgList = list;
      orgStore(); orgPaint();
      return list;
    });
  }
  /** Человек состоит в нескольких организациях — показываем точку, если в остальных есть непрочитанное. */
  function setupOrgs() {
    var button = orgButton();
    if (!button || !(parseInt(button.getAttribute('data-orgs'), 10) > 1)) return;
    var saved = null;
    try { saved = JSON.parse(sessionStorage.getItem('ct-orgs') || 'null'); } catch (e) { saved = null; }
    if (saved && saved.list && saved.me === document.querySelector('.sb').getAttribute('data-me') && Date.now() - saved.at < 60000) {
      orgList = saved.list; orgPaint();
    } else setTimeout(function () { orgLoad().catch(function () {}); }, 1200);
  }
  function orgBump(id) {
    var row = orgList && orgList.items.filter(function (o) { return o.id === id; })[0];
    if (!row) return;
    row.unread = (row.unread || 0) + 1;
    orgStore(); orgPaint();
  }
  window.CT.orgNews = orgBump;
  function orgPaint() {
    var button = orgButton();
    if (!button || !orgList) return;
    var rest = orgList.items.reduce(function (n, o) { return n + (String(o.id) === pageOrg() ? 0 : o.unread || 0); }, 0);
    button.classList.toggle('has-news', rest > 0);
    button.title = rest ? 'Непрочитанные сообщения в других организациях: ' + rest : 'Организации';
    if (!orgPop) return;
    var list = orgPop.querySelector('.sb-orgs-list');
    list.textContent = '';
    if (orgList.inspecting) list.appendChild(orgNote('Вы просматриваете чужую организацию. Чтобы открыть свою, сначала нажмите «Вернуться» в меню.'));
    else if (!orgList.items.length) list.appendChild(orgNote('Вы пока не состоите ни в одной организации.'));
    orgList.items.forEach(function (o) {
      var here = String(o.id) === pageOrg();
      var b = document.createElement('button');
      b.type = 'button'; b.className = 'sb-orgs-row' + (here ? ' on' : '');
      if (here) b.setAttribute('aria-current', 'true');
      b.disabled = orgList.inspecting;
      var av = document.createElement('span'); av.className = 'sb-initials'; av.style.background = o.color; av.textContent = o.name.trim().charAt(0).toUpperCase();
      var info = document.createElement('span'); info.className = 'sb-space-info';
      var name = document.createElement('strong'); name.textContent = o.name;
      var role = document.createElement('small'); role.textContent = o.role;
      info.appendChild(name); info.appendChild(role);
      b.appendChild(av); b.appendChild(info);
      if (here) b.insertAdjacentHTML('beforeend', '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 6 9 17l-5-5"/></svg>');
      else if (o.unread) { var n = document.createElement('span'); n.className = 'sb-badge'; n.title = 'Непрочитанные сообщения'; n.textContent = o.unread > 99 ? '99+' : o.unread; b.appendChild(n); }
      b.addEventListener('click', function () { if (here) orgClose(); else orgSwitch(o.id); });
      list.appendChild(b);
    });
    orgPop.querySelector('[data-orgs-create]').hidden = orgList.inspecting || !orgList.canCreate;
  }
  function orgNote(text) { var d = document.createElement('div'); d.className = 'sb-orgs-note'; d.textContent = text; return d; }
  function orgClose() {
    if (!orgPop) return;
    orgPop.remove(); orgPop = null;
    var b = orgButton(); if (b) b.setAttribute('aria-expanded', 'false');
  }
  function orgOpen(button) {
    orgPop = document.createElement('div');
    orgPop.className = 'sb-orgs';
    orgPop.setAttribute('role', 'dialog');
    orgPop.setAttribute('aria-label', 'Мои организации');
    orgPop.innerHTML = '<div class="sb-orgs-list"><div class="sb-orgs-note">Загрузка…</div></div><div class="sb-orgs-foot">' +
      '<a href="/Orgs/Index">Вступить в другую или выйти</a><a href="/Auth/CreateOrg" data-orgs-create hidden>Создать организацию</a></div>';
    document.body.appendChild(orgPop);
    var r = button.getBoundingClientRect(), width = Math.min(Math.max(r.width, 290), window.innerWidth - 16);
    orgPop.style.width = width + 'px';
    orgPop.style.top = r.bottom + 6 + 'px';
    orgPop.style.left = Math.max(8, Math.min(r.left, window.innerWidth - width - 8)) + 'px';
    button.setAttribute('aria-expanded', 'true');
    orgPaint();
    orgLoad().catch(function () { if (orgPop && !orgList) orgPop.querySelector('.sb-orgs-list').replaceChildren(orgNote('Не удалось загрузить список')); });
  }
  document.addEventListener('click', function (e) {
    var button = e.target.closest && e.target.closest('.sb-space[data-orgs]');
    if (button) { if (orgPop) orgClose(); else orgOpen(button); return; }
    if (orgPop && !orgPop.contains(e.target)) orgClose();
  });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && orgPop) { orgClose(); orgButton().focus(); } });
  window.addEventListener('resize', orgClose);

  /** Та же страница в другой организации: личные разделы — как есть, остальные — с начала раздела. */
  function orgTarget() {
    var area = location.pathname.split('/')[1] || '';
    if (/^(notes|profile|settings|pro|help|platform)$/i.test(area)) return location.pathname + location.search;
    if (/^(chats|tasks|projects|documents|tables|calendar|teams|finance|departments|roles|forms|ai|logs|orgs)$/i.test(area)) return '/' + area + '/Index';
    return '/Dashboard/Index';
  }
  function orgSwitch(id) {
    var form = document.createElement('form');
    form.method = 'post'; form.action = '/Orgs/Switch'; form.hidden = true;
    addHidden(form, 'id', String(id));
    addHidden(form, 'to', orgTarget());
    document.body.appendChild(form);
    form.submit();
  }

  // Организацию сменили в другой вкладке (или человека исключили) — эта вкладка переходит следом.
  function onOrgSwitched(n) {
    if (n && String(n.orgId) === pageOrg()) { orgBarClose(); return; }
    clearTimeout(orgTimer);
    orgTimer = setTimeout(orgFollow, 900);
  }
  function orgFollow() {
    if (document.hidden) { orgStale = true; return; }
    if (leaving()) { orgTimer = setTimeout(orgFollow, 2000); return; }
    orgStale = false;
    // Спрашиваем сервер, а не верим событию: пока оно шло, человек мог вернуться обратно.
    orgLoad().then(function (list) {
      if (String(list.openId || '') === pageOrg()) orgBarClose();
      else if (window.CT.standalone) orgAside(list);
      else if (hasUnsaved()) orgBarShow(list);
      else location.replace(orgTarget());
    }).catch(function () { /* нет связи — неверную запись всё равно остановит сервер */ });
  }
  document.addEventListener('visibilitychange', function () { if (!document.hidden && orgStale) orgFollow(); });
  /** Введено, но не отправлено. Черновики чата хранятся отдельно, поиск не считается. */
  function hasUnsaved() {
    var scope = pageArea() === 'chats' ? '.modal-ov.open ' : '';
    return Array.prototype.some.call(document.querySelectorAll(scope + 'textarea,' + scope + 'input'), function (f) {
      return /^(textarea|text|number|email|url|tel|password|date)$/.test(f.type) && f.value !== f.defaultValue && f.offsetParent !== null && !f.closest('.ct-calc');
    });
  }
  /** Открытая таблица знает свою организацию и продолжает работать — достаточно предупредить. */
  function orgAside(list) {
    var here = null, open = null;
    list.items.forEach(function (o) { if (String(o.id) === pageOrg()) here = o; if (o.id === list.openId) open = o; });
    if (here && open) toast('В другой вкладке открыта «' + open.name + '». Эта таблица — из «' + here.name + '», её можно менять дальше');
  }
  function orgBarClose() { if (orgBar) { orgBar.remove(); orgBar = null; } }
  function orgBarShow(list) {
    orgBarClose();
    var page = pageOrg(), mine = list.items.filter(function (o) { return String(o.id) === page; })[0];
    orgBar = document.createElement('div');
    orgBar.className = 'ct-orgbar';
    orgBar.setAttribute('role', 'alert');
    var text = document.createElement('span');
    text.textContent = mine ? 'В другой вкладке вы открыли другую организацию. То, что введено здесь, можно сохранить только в «' + mine.name + '».'
      : 'Вы больше не состоите в этой организации, сохранить введённое здесь не получится.';
    orgBar.appendChild(text);
    function button(label, kind, run) {
      var b = document.createElement('button'); b.type = 'button'; b.className = 'btn sm ' + kind; b.textContent = label;
      b.addEventListener('click', function () { b.disabled = true; run(b); });
      orgBar.appendChild(b);
    }
    if (mine) button('Вернуться в «' + mine.name + '»', 'primary', function (b) {
      var body = new URLSearchParams({ id: page, to: '/Orgs/Mine' });
      fetch('/Orgs/Switch', { method: 'POST', credentials: 'same-origin', body: body }).then(function (r) { return r.json(); }).then(function (now) {
        if (String(now.openId) !== page) throw new Error('orgs');
        orgBarClose();
      }).catch(function () { b.disabled = false; toast('Не удалось вернуться. Проверьте связь и повторите', 'err'); });
    });
    button('Перейти без сохранения', '', function () { location.replace(orgTarget()); });
    document.body.appendChild(orgBar);
  }

  // ---------- Колокольчик: история задач, упоминаний и ответов ----------
  var BELL_ICONS = {
    org: ORG_ICON,
    task: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="m9 12 2 2 4-4"/>',
    due: '<circle cx="12" cy="12" r="10"/><path d="M12 6v6l4 2"/>',
    mention: '<circle cx="12" cy="12" r="4"/><path d="M16 8v5a3 3 0 0 0 6 0v-1a10 10 0 1 0-4 8"/>',
    reply: '<polyline points="9 17 4 12 9 7"/><path d="M20 18v-2a4 4 0 0 0-4-4H4"/>'
  };
  var bellPop = null, bellTimer = 0;
  function bellButton() { return document.querySelector('[data-bell]'); }
  function bellSet(n) {
    var b = document.querySelector('[data-bell-count]');
    if (!b) return;
    b.hidden = !n;
    b.textContent = n > 99 ? '99+' : String(n);
  }
  function bellGet(url, options) {
    return fetch(url, Object.assign({ credentials: 'same-origin', cache: 'no-store' }, options)).then(function (r) {
      if (!r.ok || r.redirected) throw new Error('bell');
      return r.json();
    });
  }
  function bellRefresh() {
    if (!bellButton()) return;
    clearTimeout(bellTimer);
    bellTimer = setTimeout(function () {
      if (bellPop) { bellLoad(); return; }
      bellGet('/Notifications/Count').then(function (r) { bellSet(r.unread); }).catch(function () {});
    }, 250);
  }
  function bellAgo(iso) {
    var d = new Date(iso), min = Math.floor((Date.now() - d) / 60000);
    if (min < 1) return 'только что';
    if (min < 60) return min + ' мин назад';
    var today = new Date(); today.setHours(0, 0, 0, 0);
    var time = d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' });
    if (d >= today) return 'сегодня, ' + time;
    if (d >= today - 864e5) return 'вчера, ' + time;
    return d.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long' }) + ', ' + time;
  }
  function bellRead(id) {
    var body = new URLSearchParams(); body.set('id', id);
    return bellGet('/Notifications/Read', { method: 'POST', body: body, keepalive: true }).then(function (r) { bellSet(r.unread); });
  }
  function bellLoad() {
    return bellGet('/Notifications/List').then(function (r) {
      bellSet(r.unread);
      if (!bellPop) return;
      bellPop.querySelector('[data-bell-all]').hidden = !r.unread;
      var list = bellPop.querySelector('.bell-list');
      list.textContent = '';
      if (!r.items.length) {
        var empty = document.createElement('div'); empty.className = 'bell-empty';
        empty.textContent = 'Здесь появятся задачи, упоминания и ответы в тредах';
        list.appendChild(empty);
      }
      r.items.forEach(function (n) {
        var a = document.createElement('a');
        a.className = 'bell-item' + (n.isRead ? '' : ' unread');
        a.href = n.url;
        var ico = document.createElement('span'); ico.className = 'bell-ico ' + n.kind;
        ico.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (BELL_ICONS[n.kind] || BELL_ICONS.task) + '</svg>';
        var box = document.createElement('span'); box.className = 'bell-txt';
        var t = document.createElement('b'); t.textContent = n.title;
        var s = document.createElement('span'); s.textContent = n.text;
        var at = document.createElement('small'); at.textContent = (n.org ? n.org + ' · ' : '') + bellAgo(n.at);
        box.appendChild(t); box.appendChild(s); box.appendChild(at);
        a.appendChild(ico); a.appendChild(box);
        a.addEventListener('click', function () { if (!n.isRead) bellRead(n.id).catch(function () {}); bellClose(); });
        list.appendChild(a);
      });
    }).catch(function () {
      if (bellPop) bellPop.querySelector('.bell-list').textContent = 'Не удалось загрузить уведомления';
    });
  }
  function bellClose() {
    if (!bellPop) return;
    bellPop.remove(); bellPop = null;
    var b = bellButton(); if (b) b.setAttribute('aria-expanded', 'false');
  }
  function bellOpen(button) {
    bellPop = document.createElement('div');
    bellPop.className = 'bell-pop';
    bellPop.setAttribute('role', 'dialog');
    bellPop.setAttribute('aria-label', 'Уведомления');
    bellPop.innerHTML = '<div class="bell-head"><b>Уведомления</b><button type="button" data-bell-all hidden>Прочитать все</button></div><div class="bell-list"><div class="bell-empty">Загрузка…</div></div>';
    document.body.appendChild(bellPop);
    var r = button.getBoundingClientRect();
    bellPop.style.top = r.bottom + 8 + 'px';
    bellPop.style.right = Math.max(8, Math.min(window.innerWidth - r.right, window.innerWidth - bellPop.offsetWidth - 8)) + 'px';
    button.setAttribute('aria-expanded', 'true');
    bellPop.querySelector('[data-bell-all]').addEventListener('click', function () {
      bellRead(0).then(bellLoad).catch(function () { toast('Не удалось отметить прочитанным', 'err'); });
    });
    bellLoad();
  }
  document.addEventListener('click', function (e) {
    var button = e.target.closest && e.target.closest('[data-bell]');
    if (button) { if (bellPop) bellClose(); else bellOpen(button); return; }
    if (bellPop && !bellPop.contains(e.target)) bellClose();
  });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape' && bellPop) { bellClose(); bellButton().focus(); } });
  window.addEventListener('resize', bellClose);
  // Вернулись на вкладку после сна или из истории браузера — сверяем счётчик.
  document.addEventListener('visibilitychange', function () { if (!document.hidden) bellRefresh(); });
  window.addEventListener('pageshow', function (e) { if (e.persisted) bellRefresh(); });

  // ---------- Живые страницы: коллега что-то изменил — страница обновляется сама ----------
  // Сервер присылает orgChanged {area, by} после изменений в разделах организации. Если открыт этот раздел
  // (или дашборд) и человек ничего не печатает, страница тихо перезагружается с плавным переходом и на том же месте.
  var KEEP = 'ct-keep-scroll';
  var liveTimer = null, liveStale = false;
  function pageArea() { return (location.pathname.split('/')[1] || 'dashboard').toLowerCase(); }
  function isBusy() {
    var a = document.activeElement;
    if (a && (a.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName))) return true;
    if (document.querySelector('.modal-ov.open, .cp-ov.open, dialog[open]')) return true;
    var sel = window.getSelection && window.getSelection();
    if (sel && String(sel).length > 0) return true;
    return false;
  }
  function softReload(msg) {
    liveStale = false;
    var main = document.querySelector('.main');
    try { sessionStorage.setItem(KEEP, JSON.stringify({ p: location.pathname + location.search, y: main ? main.scrollTop : 0, w: window.scrollY, m: typeof msg === 'string' ? msg : '' })); } catch (e) { /* без хранилища */ }
    location.replace(location.href);
  }
  function tryLiveReload() {
    clearTimeout(liveTimer);
    if (document.hidden) { liveStale = true; return; }
    if (isBusy() || leaving()) { liveTimer = setTimeout(tryLiveReload, 3000); return; }
    softReload();
  }
  function onOrgChanged(n, meId) {
    if (!n || n.by === meId || window.CT.standalone) return; // редактор таблицы получает правки сам
    var area = pageArea();
    if (area !== String(n.area || '').toLowerCase() && area !== 'dashboard') return;
    clearTimeout(liveTimer);
    liveTimer = setTimeout(tryLiveReload, area === 'dashboard' ? 4000 : 1200); // пачку изменений — одним обновлением
  }
  document.addEventListener('visibilitychange', function () { if (!document.hidden && liveStale) tryLiveReload(); });
  function restoreScroll() {
    var raw = null;
    try { raw = sessionStorage.getItem(KEEP); sessionStorage.removeItem(KEEP); } catch (e) { return; }
    if (!raw) return;
    var s; try { s = JSON.parse(raw); } catch (e) { return; }
    if (!s || s.p !== location.pathname + location.search) return;
    var main = document.querySelector('.main');
    var apply = function () { if (main) main.scrollTop = s.y || 0; if (s.w) window.scrollTo(0, s.w); };
    apply();
    requestAnimationFrame(apply);
    toast(s.m || 'Обновлено: коллеги внесли изменения', 'ok');
  }

  // Страница может пользоваться этим же подключением: setup(hub) вызывается один раз, online(hub) — после каждого соединения.
  var liveHub = null, liveSubs = [];
  window.CT.live = function (setup, online) {
    liveSubs.push({ setup: setup, online: online });
    if (!liveHub) return;
    setup(liveHub);
    if (liveHub.state === signalR.HubConnectionState.Connected) online(liveHub);
  };

  // Не на странице чатов: своё подключение к серверу только ради уведомлений.
  function startGlobalNotify() {
    var nav = document.querySelector('.sb');
    if (!nav) return;
    if (document.getElementById('chat-data')) { unreadSet(0); return; } // чаты сами показывают непрочитанное
    unreadShow();
    // Без организации чатов нет, но ответы поддержки всё равно приходят.
    var meId = parseInt(nav.getAttribute('data-me') || '0', 10);
    function connect() {
      var hub = new signalR.HubConnectionBuilder().withUrl('/hubs/chat').withAutomaticReconnect().build();
      hub.on('notify', function (n) {
        if (!n || n.userId === meId) return;
        if (foreign(n)) orgBump(n.orgId); else unreadSet(unreadGet() + 1);
        ctNotify({ title: n.title, text: n.text, url: n.url, tag: 'ct-' + n.channelId, orgId: n.orgId, org: n.org });
      });
      hub.on('callStart', function (n) {
        if (!n || n.userId === meId) return;
        ctNotify({ title: n.title, text: n.text, url: n.url, tag: 'ct-call-' + n.channelId, orgId: n.orgId, org: n.org });
      });
      hub.on('support', onSupport);
      hub.on('finance', onFinance);
      hub.on('task', onTask);
      hub.on('taskBoard', onTaskBoard);
      hub.on('orgChanged', function (n) { onOrgChanged(n, meId); });
      window.CT.attachCalls(hub, meId);
      liveHub = hub;
      liveSubs.forEach(function (s) { s.setup(hub); });
      function online() { liveSubs.forEach(function (s) { s.online(hub); }); }
      hub.onreconnected(online);
      var retryTimer = 0;
      function start() {
        clearTimeout(retryTimer);
        if (hub.state !== signalR.HubConnectionState.Disconnected) return;
        hub.start().then(online, function () { retryTimer = setTimeout(start, 15000); });
      }
      // Автоповтор сдаётся после нескольких попыток (например, после сна компьютера) — тогда подключаемся заново.
      hub.onclose(function () { clearTimeout(retryTimer); retryTimer = setTimeout(start, 15000); });
      // Приложение для Windows вызывает это, когда окно снова активно: восстанавливаем связь сразу.
      window.onAppResume = start;
      window.addEventListener('online', start);
      window.addEventListener('focus', start);
      document.addEventListener('visibilitychange', () => { if (!document.hidden) start(); });
      start();
    }
    if (window.signalR) { connect(); return; }
    var s = document.createElement('script');
    s.src = '/lib/signalr/signalr.min.js';
    s.onload = connect;
    document.head.appendChild(s);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
