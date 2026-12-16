// Каталог и управление организациями: окна заявки и токена, счётчики символов, копирование токенов.
(function () {
  'use strict';

  function fillModal(modalId, id, name) {
    var ov = document.getElementById(modalId);
    if (!ov) return;
    ov.querySelectorAll('[data-og-field="id"]').forEach(function (el) { el.value = id; });
    ov.querySelectorAll('[data-og-field="name"]').forEach(function (el) { el.textContent = name; }); // только текст
    var form = ov.querySelector('form');
    if (form) {
      form.querySelectorAll('textarea, input[name="code"]').forEach(function (el) { el.value = ''; });
      updateCounters(form);
    }
    if (window.CT) window.CT.openModal(modalId);
  }

  function updateCounter(area) {
    var max = parseInt(area.getAttribute('data-og-counter'), 10) || 0;
    var out = document.querySelector('[data-og-counter-for="' + area.id + '"]');
    if (!out) return;
    var len = area.value.length;
    out.textContent = len + ' / ' + max;
    out.classList.toggle('over', max > 0 && len > max);
  }

  function updateCounters(root) {
    (root || document).querySelectorAll('[data-og-counter]').forEach(updateCounter);
  }

  document.addEventListener('click', function (e) {
    var t = e.target.closest ? e.target.closest('[data-og-request],[data-og-token],[data-og-copy],[data-og-copy-all]') : null;
    if (!t) return;
    if (t.hasAttribute('data-og-request')) {
      fillModal('ogRequestModal', t.getAttribute('data-og-request'), t.getAttribute('data-og-name') || '');
    } else if (t.hasAttribute('data-og-token')) {
      fillModal('ogTokenModal', t.getAttribute('data-og-token'), t.getAttribute('data-og-name') || '');
    } else if (t.hasAttribute('data-og-copy')) {
      if (window.CT) window.CT.copy(t.getAttribute('data-og-copy')).catch(function () {});
    } else if (t.hasAttribute('data-og-copy-all')) {
      var codes = Array.prototype.map.call(document.querySelectorAll('[data-og-new-code]'), function (el) { return el.textContent.trim(); });
      if (codes.length && window.CT) window.CT.copy(codes.join('\n')).catch(function () {});
    }
  });

  document.addEventListener('input', function (e) {
    if (e.target.hasAttribute && e.target.hasAttribute('data-og-counter')) updateCounter(e.target);
  });

  // Поиск в каталоге: отправка через паузу после ввода, чтобы не жать Enter.
  var search = document.querySelector('[data-og-search]');
  if (search) {
    var timer = null, initial = search.value;
    search.addEventListener('input', function () {
      clearTimeout(timer);
      timer = setTimeout(function () {
        if (search.value.trim() !== initial.trim()) search.form.submit();
      }, 550);
    });
    if (initial) {
      search.focus();
      var len = search.value.length;
      try { search.setSelectionRange(len, len); } catch (err) { /* type=search в некоторых браузерах */ }
    }
  }

  // Выбор режима «по токену» недоступен неофициальным: подсказка вместо молчаливого игнора.
  document.querySelectorAll('.mg-mode.disabled').forEach(function (el) {
    el.addEventListener('click', function () {
      if (window.CT) window.CT.toast('Вступление по токенам доступно только официальным организациям', 'info');
    });
  });

  updateCounters();
})();
