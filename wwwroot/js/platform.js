// Панель платформы: заполнение модальных окон, автоотправка селектов, подтверждение по названию, копирование.
(function () {
  'use strict';

  function ready(fn) {
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fn);
    else fn();
  }

  function open(id) {
    if (window.CT && CT.openModal) CT.openModal(id);
    else { var el = document.getElementById(id); if (el) el.classList.add('open'); }
  }

  ready(function () {
    // Кнопки data-pf-open="modalId" data-id data-name: переносят данные строки в окно (только как текст/значения).
    document.addEventListener('click', function (e) {
      var btn = e.target.closest && e.target.closest('[data-pf-open]');
      if (!btn) return;
      e.preventDefault();
      var modal = document.getElementById(btn.getAttribute('data-pf-open'));
      if (!modal) return;
      var data = { id: btn.getAttribute('data-id') || '', name: btn.getAttribute('data-name') || '' };
      modal.querySelectorAll('[data-field]').forEach(function (el) {
        var v = data[el.getAttribute('data-field')] || '';
        if (el.tagName === 'INPUT') el.value = v; else el.textContent = v;
      });
      var official = btn.getAttribute('data-official') === '1';
      modal.querySelectorAll('[data-show-if-not-official]').forEach(function (el) { el.style.display = official ? 'none' : ''; });
      modal.querySelectorAll('[data-match-field]').forEach(function (input) {
        input.value = '';
        input.setAttribute('data-match-value', data[input.getAttribute('data-match-field')] || '');
        input.dispatchEvent(new Event('input', { bubbles: true }));
      });
      modal.querySelectorAll('input[type=text]:not([data-match-field])').forEach(function (el) { el.value = ''; });
      open(modal.id);
    });

    // Удаление: кнопка активна, только когда название введено точно.
    document.addEventListener('input', function (e) {
      var input = e.target;
      if (input.matches && input.matches('[data-match-field]')) {
        var form = input.closest('form');
        var submit = form && form.querySelector('[data-match-submit]');
        if (submit) submit.disabled = input.value.trim() !== (input.getAttribute('data-match-value') || '').trim() || input.value.trim() === '';
      }
      if (input.matches && input.matches('[data-charcount]')) {
        var counter = document.getElementById(input.getAttribute('data-charcount'));
        if (counter) {
          var len = input.value.length, max = parseInt(input.getAttribute('maxlength') || '300', 10);
          counter.textContent = len + ' / ' + max;
          counter.classList.toggle('over', len > max);
        }
      }
    });

    // Селекты data-autosubmit отправляют свою форму сразу.
    document.addEventListener('change', function (e) {
      var sel = e.target;
      if (!(sel.matches && sel.matches('select[data-autosubmit]'))) return;
      var form = sel.closest('form');
      if (!form) return;
      sel.disabled = false;
      if (form.requestSubmit) form.requestSubmit(); else form.submit();
    });

    // Формы с data-pf-confirm спрашивают подтверждение перед отправкой.
    document.addEventListener('submit', function (e) {
      var form = e.target;
      var text = form && form.getAttribute && form.getAttribute('data-pf-confirm');
      if (text && !window.confirm(text)) e.preventDefault();
    });

    // Кнопка отправки блокируется, чтобы долгое действие не запустилось дважды.
    document.addEventListener('submit', function (e) {
      if (e.defaultPrevented) return;
      var btn = e.target.querySelector && e.target.querySelector('.pf-demo button[type=submit]');
      if (btn) setTimeout(function () { btn.disabled = true; btn.textContent = 'Подождите…'; }, 0);
    });

    // Копирование кодов и паролей.
    document.addEventListener('click', function (e) {
      var btn = e.target.closest && e.target.closest('[data-copy]');
      if (!btn) return;
      e.preventDefault();
      var text = btn.getAttribute('data-copy') || '';
      if (window.CT && CT.copy) CT.copy(text).catch(function () {});
    });

    // Результаты (токены, временный пароль) открываются сами.
    document.querySelectorAll('[data-pf-autoopen]').forEach(function (el) { open(el.id); });
  });
})();
