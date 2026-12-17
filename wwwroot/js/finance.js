// CipherTrack: страница финансов — быстрая запись, мгновенное обновление без перезагрузки, фильтры, бюджеты, копилки, подсказки.
(function () {
  'use strict';

  var ROOT_SEL = '.main.fin';
  var MODALS_SEL = '#fin-modals';
  var cache = {};          // url -> {t, p: Promise<{url, html}>}
  var CACHE_MS = 8000;
  var busy = false;

  function $(sel, root) { return (root || document).querySelector(sel); }
  function $all(sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); }
  function toast(text, kind) { if (window.CT && CT.toast) CT.toast(text, kind); }

  // ===================== Отрисовка одной «страницы» =====================

  function init() {
    setupFilters();
    setupAddForm();
    setupQuick();
    setupSettings();
  }

  // ---------- Фильтры ----------
  function setupFilters() {
    var filters = document.getElementById('fin-filters');
    if (!filters) return;
    var dates = document.getElementById('fin-dates');
    filters.addEventListener('change', function (e) {
      var t = e.target;
      if (t.name === 'filter') {
        filters.querySelectorAll('.fin-seg-item').forEach(function (l) {
          l.classList.toggle('active', l.contains(t) && t.checked);
        });
        if (dates) dates.hidden = t.value !== 'custom';
        if (t.value === 'custom') {
          var from = dates && dates.querySelector('input[name=from]');
          if (from) from.focus();
          return;
        }
      }
      if (t.getAttribute && t.getAttribute('data-autosubmit') === '1') {
        if (filters.requestSubmit) filters.requestSubmit(); else filters.submit();
      }
    });
    // Поиск — сам, через полсекунды после ввода.
    var search = filters.querySelector('input[name=search]');
    if (search) {
      var timer = null;
      search.addEventListener('input', function () {
        clearTimeout(timer);
        timer = setTimeout(function () { if (filters.requestSubmit) filters.requestSubmit(); }, 500);
      });
    }
  }

  function filterUrl(form) {
    var params = new URLSearchParams();
    var dates = document.getElementById('fin-dates');
    new FormData(form).forEach(function (v, k) {
      v = String(v);
      if (v === '') return;
      if ((k === 'filter' || k === 'type') && v === 'all') return;
      if ((k === 'from' || k === 'to') && dates && dates.hidden) return;
      params.append(k, v);
    });
    var s = params.toString();
    return (form.getAttribute('action') || '/Finance/Index') + (s ? '?' + s : '');
  }

  // ---------- Форма новой операции ----------
  function setupAddForm() {
    var form = document.getElementById('fin-add-form');
    if (!form) return;
    var cat = form.querySelector('#fin-category');
    var custom = form.querySelector('#fin-category-custom');
    var comment = form.querySelector('#fin-comment');
    var counter = form.querySelector('#fin-comment-count');
    var amount = form.querySelector('#fin-amount');
    var err = form.querySelector('#fin-add-err');
    var max = comment ? parseInt(comment.getAttribute('maxlength'), 10) || 300 : 300;

    function showErr(text) {
      if (!err) return;
      err.textContent = text;
      err.hidden = !text;
    }
    if (cat && custom) {
      cat.addEventListener('change', function () {
        custom.hidden = cat.value !== '__custom';
        if (!custom.hidden) custom.focus();
      });
    }
    if (comment && counter) {
      var upd = function () {
        counter.textContent = comment.value.length + ' / ' + max;
        counter.classList.toggle('warn', comment.value.length > max * 0.9);
      };
      comment.addEventListener('input', upd);
      upd();
    }
    if (amount) {
      amount.addEventListener('input', function () {
        var v = amount.value.replace(/[^\d.,\s]/g, '');
        if (v !== amount.value) amount.value = v;
        showErr('');
      });
    }
    form.addEventListener('submit', function (e) {
      var raw = (amount ? amount.value : '').replace(/\s/g, '').replace(',', '.');
      var n = Number(raw);
      if (!raw || !isFinite(n) || n <= 0) { e.preventDefault(); showErr('Введите сумму больше нуля.'); if (amount) amount.focus(); return; }
      if (n > 1e12) { e.preventDefault(); showErr('Сумма не может быть больше 1 000 000 000 000.'); if (amount) amount.focus(); return; }
      if (cat && cat.value === '__custom' && custom && !custom.value.trim()) { e.preventDefault(); showErr('Введите название категории.'); custom.focus(); return; }
      if (comment && comment.value.length > max) { e.preventDefault(); showErr('Комментарий слишком длинный.'); }
    });
  }

  // ---------- Быстрая запись ----------
  function setupQuick() {
    var form = document.getElementById('fin-quick');
    if (!form) return;
    var input = form.querySelector('#fin-quick-text');
    var go = form.querySelector('.fin-quick-go');
    var box = form.querySelector('#fin-quick-preview');
    var sel = form.querySelector('#fin-quick-catsel');
    var hiddenCat = form.querySelector('#fin-quick-cat');
    var tab = form.getAttribute('data-tab') || 'personal';
    var seq = 0, timer = null, ok = false, userCat = false;

    function field(name) { return box.querySelector('[data-f="' + name + '"]'); }
    function render(r) {
      box.hidden = false;
      box.classList.toggle('bad', !r.ok);
      ok = !!r.ok;
      go.disabled = !ok;
      field('error').textContent = r.ok ? '' : (r.error || '');
      if (!r.ok) return;
      var type = field('type');
      type.textContent = r.income ? 'Доход' : 'Расход';
      type.className = 'fq-type ' + (r.income ? 'inc' : 'exp');
      field('amount').textContent = (r.income ? '+' : '−') + r.amount + ' ' + r.currency;
      field('comment').textContent = r.comment || '';
      field('learned').hidden = !r.learned || userCat;
      if (!userCat) {
        if (!$all('option', sel).some(function (o) { return o.value === r.category; })) {
          var o = document.createElement('option');
          o.value = r.category; o.textContent = r.category;
          sel.appendChild(o);
        }
        sel.value = r.category;
      }
    }
    function preview() {
      var text = input.value.trim();
      if (!text) { box.hidden = true; go.disabled = true; ok = false; userCat = false; hiddenCat.value = ''; return; }
      var my = ++seq;
      fetch('/Finance/QuickPreview?tab=' + encodeURIComponent(tab) + '&text=' + encodeURIComponent(text), { credentials: 'same-origin' })
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (r) { if (r && my === seq) render(r); })
        .catch(function () { /* без предпросмотра сервер всё равно проверит */ go.disabled = false; ok = true; });
    }
    input.addEventListener('input', function () {
      clearTimeout(timer);
      timer = setTimeout(preview, 160);
    });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') { input.value = ''; preview(); input.blur(); }
    });
    sel.addEventListener('change', function () {
      userCat = true;
      hiddenCat.value = sel.value;
      field('learned').hidden = true;
    });
    form.addEventListener('submit', function (e) {
      if (!ok || !input.value.trim()) {
        e.preventDefault();
        form.classList.remove('shake'); void form.offsetWidth; form.classList.add('shake');
        input.focus();
      }
    });
  }

  // ---------- Настройки: строки бюджетов ----------
  function setupSettings() {
    var rows = document.getElementById('fin-bud-rows');
    var add = document.getElementById('fin-bud-add');
    var tpl = document.getElementById('fin-bud-tpl');
    if (!rows || !add || !tpl) return;
    add.addEventListener('click', function () { addBudgetRow(); });
    rows.addEventListener('click', function (e) {
      var rm = e.target.closest && e.target.closest('[data-bud-remove]');
      if (rm) rm.closest('.fin-bud-row').remove();
      add.disabled = rows.children.length >= 20;
    });
    add.disabled = rows.children.length >= 20;
  }

  function addBudgetRow() {
    var rows = document.getElementById('fin-bud-rows');
    var tpl = document.getElementById('fin-bud-tpl');
    if (!rows || !tpl || rows.children.length >= 20) return;
    rows.appendChild(tpl.content.cloneNode(true));
    var last = rows.lastElementChild;
    var inp = last && last.querySelector('input');
    if (inp) inp.focus();
    var add = document.getElementById('fin-bud-add');
    if (add) add.disabled = rows.children.length >= 20;
  }

  // ===================== Мгновенная навигация =====================

  function inScope(el) { return !!(el && el.closest && (el.closest(ROOT_SEL) || el.closest(MODALS_SEL))); }

  function load(url, opts) {
    var now = Date.now();
    if (opts && opts.method === 'POST') {
      cache = {};
      return fetch(url, { method: 'POST', body: opts.body, credentials: 'same-origin' }).then(read);
    }
    var hit = cache[url];
    if (hit && now - hit.t < CACHE_MS) return hit.p;
    var p = fetch(url, { credentials: 'same-origin' }).then(read);
    cache[url] = { t: now, p: p };
    p.catch(function () { delete cache[url]; });
    return p;
  }
  function read(res) {
    if (!res.ok) throw new Error('HTTP ' + res.status);
    return res.text().then(function (html) { return { url: res.url, html: html }; });
  }

  function go(url, opts) {
    opts = opts || {};
    if (busy && !opts.force) return;
    var main = $(ROOT_SEL);
    busy = true;
    if (main && !opts.silent) main.classList.add('fin-loading');
    load(url, opts.post).then(function (r) {
      busy = false;
      if (!swap(r.html, opts)) { location.href = r.url; return; }
      var target = r.url || url;
      if (opts.push !== false && target !== location.href) history.pushState({ fin: true }, '', target);
      else history.replaceState({ fin: true }, '', target);
    }).catch(function () {
      busy = false;
      if (main) main.classList.remove('fin-loading');
      if (opts.fallback) opts.fallback(); else location.href = url;
    });
  }

  function swap(html, opts) {
    var doc = new DOMParser().parseFromString(html, 'text/html');
    var newMain = doc.querySelector(ROOT_SEL);
    var oldMain = $(ROOT_SEL);
    if (!newMain || !oldMain) return false;
    var scroll = oldMain.scrollTop;
    var oldModals = $(MODALS_SEL), newModals = doc.querySelector(MODALS_SEL);
    // Открытые окна закрываем — их содержимое сейчас заменится.
    $all('.modal-ov.open').forEach(function (ov) { ov.classList.remove('open', 'closing'); });


    var flashes = $all('.ct-flash[data-kind]', newMain).map(function (el) {
      var item = { text: el.textContent.trim(), kind: el.getAttribute('data-kind') };
      el.remove();
      return item;
    });

    var imported = document.importNode(newMain, true);
    // Объявления платформы оставляем прежними: у них свои обработчики, а закрытые не должны вернуться.
    $all('[data-notice-id]', imported).forEach(function (n) {
      var old = oldMain.querySelector('[data-notice-id="' + n.getAttribute('data-notice-id') + '"]');
      if (old) n.replaceWith(old); else n.remove();
    });
    oldMain.replaceWith(imported);
    if (oldModals && newModals) oldModals.replaceWith(document.importNode(newModals, true));
    if (doc.title) document.title = doc.title;
    hideTip();
    init();

    imported.scrollTop = opts.scrollTop === 0 ? 0 : scroll;
    if (opts.scrollTo) {
      var el = imported.querySelector(opts.scrollTo);
      if (el) el.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }
    flashes.forEach(function (f) { if (f.text) toast(f.text, f.kind); });
    if (opts.focusQuick) {
      var q = document.getElementById('fin-quick-text');
      if (q) q.focus({ preventScroll: true });
    }
    return true;
  }

  // Ссылки внутри страницы финансов.
  document.addEventListener('click', function (e) {
    // «Настроить» в бюджетах — сразу к разделу бюджетов (окно уже открыл ui.js).
    var focusBud = e.target.closest && e.target.closest('[data-modal-open="fin-settings"][data-focus="budgets"]');
    if (focusBud) {
      setTimeout(function () {
        var rows = document.getElementById('fin-bud-rows');
        if (rows && !rows.children.length) addBudgetRow();
        var sec = document.getElementById('fin-set-budgets');
        if (sec) sec.scrollIntoView({ block: 'start' });
      }, 40);
      return;
    }
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;

    // Клик по дню на тепловой карте — операции этого дня.
    var day = e.target.closest && e.target.closest('.fin-heat [data-href]:not([data-href=""])');
    if (day) {
      e.preventDefault();
      go(day.getAttribute('data-href'), { scrollTo: '#fin-ledger' });
      return;
    }

    // Копилка: «Пополнить» / «Снять».
    var gb = e.target.closest && e.target.closest('[data-goal]');
    if (gb) {
      openGoalMove(gb);
      return;
    }

    var a = e.target.closest && e.target.closest('a[href]');
    if (!a || !inScope(a) || a.hasAttribute('data-no-soft') || a.target) return;
    var href = a.getAttribute('href');
    if (!/^\/Finance\/Index(\?|$)/i.test(href)) return;
    e.preventDefault();
    var tabSwitch = a.classList.contains('ct-tab');
    go(href, { scrollTop: tabSwitch ? 0 : undefined });
  });

  // Заранее подгружаем страницу при наведении на ссылку (вкладки, валюты).
  document.addEventListener('mouseover', function (e) {
    var a = e.target.closest && e.target.closest('a[href^="/Finance/Index"]');
    if (!a || !inScope(a) || a.hasAttribute('data-no-soft')) return;
    load(a.getAttribute('href')).catch(function () { /* при клике загрузим заново */ });
  });

  // Формы: фильтры — GET, действия — POST, всё без перезагрузки.
  document.addEventListener('submit', function (e) {
    var form = e.target;
    if (e.defaultPrevented || !(form instanceof HTMLFormElement) || !inScope(form)) return;
    var action = form.getAttribute('action') || '';
    if (!/^\/Finance\//i.test(action) || /Export/i.test(action)) return;
    var method = (form.getAttribute('method') || 'get').toLowerCase();
    e.preventDefault();
    if (method === 'get') { go(filterUrl(form), {}); return; }

    var body = new FormData(form);
    if (e.submitter && e.submitter.name) body.append(e.submitter.name, e.submitter.value);
    var buttons = $all('button[type=submit]', form);
    buttons.forEach(function (b) { b.disabled = true; });
    var isQuick = form.id === 'fin-quick';
    go(action, {
      post: { method: 'POST', body: body },
      force: true,
      push: false,
      focusQuick: isQuick,
      fallback: function () { buttons.forEach(function (b) { b.disabled = false; }); HTMLFormElement.prototype.submit.call(form); },
    });
  });

  window.addEventListener('popstate', function () {
    if (/^\/Finance\/Index/i.test(location.pathname)) go(location.href, { push: false });
  });

  // Клавиша «/» — сразу к быстрой записи.
  document.addEventListener('keydown', function (e) {
    if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
    var t = e.target;
    if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
    if (document.querySelector('.modal-ov.open')) return;
    var q = document.getElementById('fin-quick-text');
    if (!q) return;
    e.preventDefault();
    q.focus();
    q.scrollIntoView({ block: 'nearest' });
  });

  // Новая операция в кассе от коллеги — обновляем вкладку организации на месте.
  document.addEventListener('ct:finance', function () {
    var main = $(ROOT_SEL);
    if (!main || main.getAttribute('data-tab') !== 'org') return;
    if (document.querySelector('.modal-ov.open')) return;
    var q = document.getElementById('fin-quick-text');
    if (q && (q.value || document.activeElement === q)) return;
    cache = {};
    go(location.href, { push: false, silent: true });
  });

  // ---------- Копилки ----------
  function openGoalMove(btn) {
    var ov = document.getElementById('fin-goal-move');
    if (!ov) return;
    var form = ov.querySelector('form');
    var withdraw = btn.getAttribute('data-goal-mode') === 'withdraw';
    var name = btn.getAttribute('data-goal-name') || '';
    form.querySelector('[name=id]').value = btn.getAttribute('data-goal');
    form.querySelector('[name=mode]').value = withdraw ? 'withdraw' : 'deposit';
    form.querySelector('[name=amount]').value = '';
    form.querySelector('[name=amount]').placeholder = withdraw ? 'до ' + (btn.getAttribute('data-goal-max') || '') : '0';
    ov.querySelector('.modal-title').textContent = (withdraw ? 'Снять из «' : 'Пополнить «') + name + '»';
    ov.querySelector('[data-goal-cur-label]').textContent = btn.getAttribute('data-goal-cur') || '';
    ov.querySelector('[data-goal-record-label]').textContent = withdraw
      ? 'Записать как доход «накопления» — деньги вернутся в баланс'
      : 'Записать как расход «накопления» — чтобы баланс был честным';
    ov.querySelector('[data-goal-submit]').textContent = withdraw ? 'Снять' : 'Пополнить';
    if (window.CT && CT.openModal) CT.openModal('fin-goal-move');
    else ov.classList.add('open');
  }

  // ===================== Подсказки на графиках (подключаются один раз) =====================

  var tip = null, current = null;
  function hideTip() {
    if (tip) tip.hidden = true;
    if (current) current.classList.remove('hover');
    current = null;
  }
  function place(x, y) {
    var r = tip.getBoundingClientRect();
    var left = Math.min(window.innerWidth - r.width - 8, x + 14);
    var top = y + 16 + r.height > window.innerHeight ? y - r.height - 12 : y + 16;
    tip.style.left = Math.max(8, left) + 'px';
    tip.style.top = Math.max(8, top) + 'px';
  }
  function setupTips() {
    tip = document.getElementById('fin-tip');
    if (!tip) return;
    document.addEventListener('mousemove', function (e) {
      var el = e.target.closest ? e.target.closest('[data-tip]') : null;
      if (el !== current) {
        if (current) current.classList.remove('hover');
        current = el;
        if (!el) { tip.hidden = true; return; }
        el.classList.add('hover');
        tip.textContent = el.getAttribute('data-tip'); // только текст
        tip.hidden = false;
      }
      if (el) place(e.clientX, e.clientY);
    });
    document.addEventListener('scroll', hideTip, true);
  }

  function start() {
    setupTips();
    init();
    history.replaceState({ fin: true }, '', location.href);
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start);
  else start();
})();
