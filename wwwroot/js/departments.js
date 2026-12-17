// Отделы: создание/правка/удаление, распределение сотрудников, сворачивание дерева, поиск.
(function () {
  'use strict';
  var aux = document.getElementById('dp-aux');
  var modal = document.getElementById('dp-modal');
  var form = modal ? modal.querySelector('form') : null;

  function token() {
    var i = aux && aux.querySelector('input[name="__RequestVerificationToken"]');
    return i ? i.value : '';
  }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); else alert(t); }

  function post(url, data) {
    var body = new URLSearchParams(data);
    body.set('__RequestVerificationToken', token());
    return fetch(url, {
      method: 'POST', credentials: 'same-origin', body: body,
      headers: { 'X-Requested-With': 'fetch', 'RequestVerificationToken': token() }
    }).then(function (r) {
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.json();
    });
  }

  function reloadWith(msg) {
    try { sessionStorage.setItem('dp-flash', msg || ''); } catch (e) { }
    location.reload();
  }
  try {
    var f = sessionStorage.getItem('dp-flash');
    if (f) { sessionStorage.removeItem('dp-flash'); setTimeout(function () { toast(f, 'ok'); }, 150); }
  } catch (e) { }

  // ── модальное окно ──
  function open(d) {
    if (!form) return;
    d = d || {};
    form.elements.id.value = d.id || 0;
    form.elements.name.value = d.name || '';
    form.elements.description.value = d.desc || '';
    form.elements.parentId.value = String(d.parent || 0);
    form.elements.headId.value = String(d.head || 0);
    var col = d.color || '';
    var radios = form.querySelectorAll('input[name="color"]');
    var hit = false;
    radios.forEach(function (r) { r.checked = r.value === col; if (r.checked) hit = true; });
    if (!hit && radios[0]) radios[0].checked = true;
    // Сам отдел нельзя выбрать вышестоящим.
    Array.prototype.forEach.call(form.elements.parentId.options, function (o) {
      o.disabled = d.id && o.value === String(d.id);
    });
    document.getElementById('dp-modal-title').textContent = d.id ? 'Отдел «' + d.name + '»' : (d.parent ? 'Новое подразделение' : 'Новый отдел');
    form.querySelector('[data-dp-delete]').hidden = !d.id;
    CT.openModal('dp-modal');
  }

  document.addEventListener('click', function (e) {
    var b;
    if ((b = e.target.closest('[data-dp-new]'))) { open({}); return; }
    if ((b = e.target.closest('[data-dp-sub]'))) { open({ parent: +b.getAttribute('data-dp-sub') }); return; }
    if ((b = e.target.closest('[data-dp-edit]'))) {
      try { open(JSON.parse(b.getAttribute('data-dp-edit'))); } catch (err) { }
      return;
    }
    if ((b = e.target.closest('[data-dp-toggle]'))) {
      var li = b.closest('.dp-node');
      var exp = li.getAttribute('aria-expanded') !== 'false';
      li.setAttribute('aria-expanded', exp ? 'false' : 'true');
      b.setAttribute('aria-label', exp ? 'Развернуть' : 'Свернуть');
      return;
    }
    if ((b = e.target.closest('[data-dp-delete]')) && form) {
      var name = form.elements.name.value;
      if (!confirm('Удалить отдел «' + name + '»? Подразделения и сотрудники перейдут на уровень выше.')) return;
      b.disabled = true;
      post('/Departments/Delete', { id: form.elements.id.value }).then(function (j) {
        b.disabled = false;
        if (!j.ok) { toast(j.error || 'Не получилось', 'err'); return; }
        reloadWith(j.message);
      }).catch(function () { b.disabled = false; toast('Нет связи с сервером', 'err'); });
    }
  });

  if (form) {
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      var btn = form.querySelector('button[type="submit"]');
      btn.disabled = true;
      post('/Departments/Save', new FormData(form)).then(function (j) {
        btn.disabled = false;
        if (!j.ok) { toast(j.error || 'Не получилось сохранить', 'err'); return; }
        CT.closeModal('dp-modal');
        reloadWith(j.message);
      }).catch(function () { btn.disabled = false; toast('Нет связи с сервером', 'err'); });
    });
  }

  // ── распределение сотрудников ──
  document.addEventListener('change', function (e) {
    var sel = e.target.closest('[data-dp-assign]');
    if (!sel) return;
    var prev = sel.getAttribute('data-prev') || sel.querySelector('option[selected]')?.value || '0';
    sel.classList.add('saving');
    post('/Departments/Assign', { userId: sel.getAttribute('data-dp-assign'), departmentId: sel.value }).then(function (j) {
      sel.classList.remove('saving');
      if (!j.ok) { sel.value = prev; toast(j.error || 'Не получилось', 'err'); return; }
      reloadWith(j.message);
    }).catch(function () { sel.classList.remove('saving'); sel.value = prev; toast('Нет связи с сервером', 'err'); });
  });

  // ── поиск по сотрудникам ──
  var search = document.querySelector('[data-dp-search]');
  if (search) {
    search.addEventListener('input', function () {
      var q = search.value.trim().toLowerCase();
      document.querySelectorAll('[data-dp-person]').forEach(function (row) {
        row.hidden = q.length > 0 && row.getAttribute('data-name').indexOf(q) < 0;
      });
    });
  }
})();
