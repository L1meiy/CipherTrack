// CipherTrack: страница финансов — фильтры, форма операции, подсказки на графиках.
(function () {
  'use strict';

  function init() {
    // ---------- Фильтры ----------
    var filters = document.getElementById('fin-filters');
    if (filters) {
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
        if (t.getAttribute && t.getAttribute('data-autosubmit') === '1') filters.requestSubmit ? filters.requestSubmit() : filters.submit();
      });
      // Пустые поля не попадают в адрес.
      filters.addEventListener('submit', function () {
        filters.querySelectorAll('input,select').forEach(function (el) {
          if (!el.name) return;
          if ((el.type === 'radio' && !el.checked) ||
              el.value === '' ||
              ((el.name === 'filter' || el.name === 'type') && el.value === 'all') ||
              ((el.name === 'from' || el.name === 'to') && dates && dates.hidden)) {
            el.disabled = true;
          }
        });
      });
      window.addEventListener('pageshow', function () {
        filters.querySelectorAll('[disabled]').forEach(function (el) { el.disabled = false; });
      });
    }

    // ---------- Форма новой операции ----------
    var form = document.getElementById('fin-add-form');
    if (form) {
      var cat = form.querySelector('#fin-category');
      var custom = form.querySelector('#fin-category-custom');
      var comment = form.querySelector('#fin-comment');
      var counter = form.querySelector('#fin-comment-count');
      var amount = form.querySelector('#fin-amount');
      var err = form.querySelector('#fin-add-err');
      var max = comment ? parseInt(comment.getAttribute('maxlength'), 10) || 300 : 300;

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

      function showErr(text) {
        if (!err) return;
        err.textContent = text;
        err.hidden = !text;
      }

      form.addEventListener('submit', function (e) {
        var raw = (amount ? amount.value : '').replace(/\s/g, '').replace(',', '.');
        var n = Number(raw);
        if (!raw || !isFinite(n) || n <= 0) { e.preventDefault(); showErr('Введите сумму больше нуля.'); amount && amount.focus(); return; }
        if (n > 1e12) { e.preventDefault(); showErr('Сумма не может быть больше 1 000 000 000 000.'); amount && amount.focus(); return; }
        if (cat && cat.value === '__custom' && custom && !custom.value.trim()) { e.preventDefault(); showErr('Введите название категории.'); custom.focus(); return; }
        if (comment && comment.value.length > max) { e.preventDefault(); showErr('Комментарий слишком длинный.'); return; }
        var btn = form.querySelector('button[type=submit]');
        if (btn) btn.disabled = true;
      });
    }

    // ---------- Подсказки на графиках ----------
    var tip = document.getElementById('fin-tip');
    if (tip) {
      var current = null;
      var place = function (x, y) {
        var r = tip.getBoundingClientRect();
        var left = Math.min(window.innerWidth - r.width - 8, x + 14);
        var top = y + 16 + r.height > window.innerHeight ? y - r.height - 12 : y + 16;
        tip.style.left = Math.max(8, left) + 'px';
        tip.style.top = Math.max(8, top) + 'px';
      };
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
      document.addEventListener('scroll', function () { tip.hidden = true; if (current) current.classList.remove('hover'); current = null; }, true);
    }
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
