// Страница ролей: готовые роли, индивидуальные права участника и «Собрать роль с ИИ».
(function () {
  'use strict';
  var dataEl = document.getElementById('rx-data');
  if (!dataEl) return;
  var data = {};
  try { data = JSON.parse(dataEl.textContent || '{}'); } catch (e) { data = {}; }
  var PERMS = data.perms || [];

  function $(id) { return document.getElementById(id); }
  function token() { var t = document.querySelector('input[name="__RequestVerificationToken"]'); return t ? t.value : ''; }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); }
  function esc(s) { return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }

  function post(url, body) {
    var p = new URLSearchParams();
    p.append('__RequestVerificationToken', token());
    Object.keys(body || {}).forEach(function (k) { p.append(k, body[k]); });
    return fetch(url, { method: 'POST', body: p, headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
      .then(function (r) {
        if (r.status === 403) throw new Error('Недостаточно прав');
        if (r.status === 400) throw new Error('Страница устарела — обновите её');
        if (!r.ok) throw new Error('Сервер не ответил — попробуйте ещё раз');
        return r.json();
      });
  }

  function open(id) { var m = $(id); if (m) m.classList.add('open'); }
  function close(el) { var m = el.closest ? el.closest('.modal-ov') : el; if (m) m.classList.remove('open'); }
  document.addEventListener('click', function (e) {
    var c = e.target.closest('[data-rx-close]');
    if (c) { close(c); return; }
    if (e.target.classList && e.target.classList.contains('modal-ov') && /^rx-/.test(e.target.id)) e.target.classList.remove('open');
  });
  document.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') document.querySelectorAll('.modal-ov.open[id^="rx-"]').forEach(function (m) { m.classList.remove('open'); });
  });

  // Список переключателей прав (с подсказками). selected — массив названий.
  function permToggles(container, selected, lockAll) {
    container.innerHTML = PERMS.map(function (p) {
      var on = selected.indexOf(p.name) >= 0;
      var locked = lockAll && /^Все права/.test(p.name);
      return '<label class="rx-perm' + (locked ? ' locked' : '') + '"><input type="checkbox" value="' + esc(p.name) + '"' + (on ? ' checked' : '') + (locked ? ' disabled' : '') + '>' +
        '<span class="rx-perm-txt"><b>' + esc(p.name) + '</b><small>' + esc(p.hint) + '</small></span><span class="rx-sw"></span></label>';
    }).join('');
  }
  function checked(container) {
    return [].map.call(container.querySelectorAll('input:checked'), function (i) { return i.value; });
  }

  // ===== Готовые роли =====
  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-rx-templates]')) { open('rx-templates'); return; }
    var b = e.target.closest('[data-rx-tpl]');
    if (!b || b.disabled) return;
    b.disabled = true; b.textContent = 'Создаю…';
    post('/Roles/Template', { key: b.getAttribute('data-rx-tpl') })
      .then(function (res) {
        if (!res.ok) { toast(res.error || 'Не получилось', 'err'); b.disabled = false; b.textContent = 'Добавить'; return; }
        toast('Роль «' + res.name + '» создана', 'ok');
        setTimeout(function () { location.reload(); }, 500);
      })
      .catch(function (err) { toast(err.message, 'err'); b.disabled = false; b.textContent = 'Добавить'; });
  });

  // ===== Индивидуальные права =====
  var extraUser = 0;
  document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-rx-extra]');
    if (!b) return;
    extraUser = +b.getAttribute('data-rx-extra');
    $('rx-extra-name').textContent = b.getAttribute('data-rx-name') || '';
    var cur = [];
    try { cur = JSON.parse(b.getAttribute('data-rx-perms') || '[]'); } catch (x) { cur = []; }
    permToggles($('rx-extra-list'), cur, !data.isAdmin);
    $('rx-extra-err').textContent = '';
    open('rx-extra');
  });
  var saveExtra = $('rx-extra-save');
  if (saveExtra) saveExtra.addEventListener('click', function () {
    saveExtra.disabled = true;
    post('/Roles/SetExtraPerms', { userId2: extraUser, permissionsJson: JSON.stringify(checked($('rx-extra-list'))) })
      .then(function (res) {
        if (!res.ok) { $('rx-extra-err').textContent = res.error || 'Не получилось'; return; }
        toast(res.perms.length ? 'Индивидуальные права сохранены' : 'Индивидуальные права сняты', 'ok');
        setTimeout(function () { location.reload(); }, 400);
      })
      .catch(function (err) { $('rx-extra-err').textContent = err.message; })
      .finally(function () { saveExtra.disabled = false; });
  });

  // ===== Собрать роль с ИИ =====
  var feed = $('rx-ai-feed'), form = $('rx-ai-form'), input = $('rx-ai-input');
  var history = [], busy = false;

  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-rx-ai]')) { open('rx-ai'); setTimeout(function () { input && input.focus(); }, 50); }
  });

  function scroll() { feed.scrollTop = feed.scrollHeight; }
  function msg(role, html) {
    var row = document.createElement('div');
    row.className = 'rx-ai-msg ' + (role === 'user' ? 'me' : 'ai');
    row.innerHTML = '<div class="rx-ai-bubble"></div>';
    if (role === 'user') row.firstChild.textContent = html; else row.firstChild.innerHTML = html;
    feed.appendChild(row);
    scroll();
    return row;
  }

  function ask(text) {
    text = (text || '').trim();
    if (!text || busy) return;
    busy = true;
    form.classList.add('busy');
    feed.querySelectorAll('.rx-ai-opts button').forEach(function (b) { b.disabled = true; });
    history.push({ role: 'user', content: text });
    msg('user', text);
    input.value = '';
    var wait = msg('ai', '<span class="rx-ai-think"><span class="ai-spark"></span>Думаю…</span>');
    post('/Ai/RoleChat', { history: JSON.stringify(history) })
      .then(function (res) {
        wait.remove();
        if (!res.ok) { history.pop(); msg('ai', '<span class="rx-err">' + esc(res.error || 'Не получилось') + '</span>'); input.value = text; return; }
        if (res.kind === 'question') {
          history.push({ role: 'assistant', content: 'Вопрос: ' + res.text });
          var row = msg('ai', esc(res.text));
          if (res.options && res.options.length) {
            var opts = document.createElement('div');
            opts.className = 'rx-ai-opts';
            res.options.forEach(function (o) {
              var b = document.createElement('button');
              b.type = 'button'; b.textContent = o;
              b.addEventListener('click', function () { ask(o); });
              opts.appendChild(b);
            });
            row.appendChild(opts);
          }
          scroll();
          return;
        }
        history.push({ role: 'assistant', content: 'Предложил роль «' + res.role.name + '»: ' + res.role.permissions.join(', ') });
        proposal(res.role);
      })
      .catch(function (err) { wait.remove(); history.pop(); input.value = text; toast(err.message, 'err'); })
      .finally(function () { busy = false; form.classList.remove('busy'); input.focus(); });
  }

  function proposal(r) {
    var edit = r.id > 0;
    var row = msg('ai', '');
    var b = row.firstChild;
    b.classList.add('rx-ai-card');
    b.innerHTML =
      '<div class="rx-ai-card-head"><span class="rx-ai-tag">' + (edit ? 'Изменение роли «' + esc(r.oldName) + '»' : 'Новая роль') + '</span></div>' +
      (r.summary ? '<p class="rx-ai-sum"></p>' : '') +
      '<div class="rx-ai-fields">' +
        '<label><span>Название</span><input data-f="name" maxlength="40"></label>' +
        '<label><span>Значок</span><input data-f="badge" maxlength="8"></label>' +
        '<label><span>Цвет</span><input type="color" data-f="color"></label>' +
      '</div>' +
      '<div class="rx-perm-list compact"></div>' +
      '<div class="rx-ai-foot"><span class="rx-err"></span><button type="button" class="btn primary" data-act="apply">' + (edit ? 'Сохранить изменения' : 'Создать роль') + '</button></div>';
    if (r.summary) b.querySelector('.rx-ai-sum').textContent = r.summary;
    b.querySelector('[data-f="name"]').value = r.name;
    b.querySelector('[data-f="badge"]').value = r.badge;
    b.querySelector('[data-f="color"]').value = /^#[0-9a-f]{6}$/i.test(r.color) ? r.color : '#338ced';
    var colorInput = b.querySelector('[data-f="color"]'), colorChanged = false;
    colorInput.addEventListener('input', function () { colorChanged = true; });
    var list = b.querySelector('.rx-perm-list');
    permToggles(list, r.permissions || [], !data.isAdmin);
    var err = b.querySelector('.rx-err');
    var btn = b.querySelector('[data-act="apply"]');
    btn.addEventListener('click', function () {
      var name = b.querySelector('[data-f="name"]').value.trim();
      if (!name) { err.textContent = 'Напишите название роли'; return; }
      var perms = checked(list);
      if (!perms.length) { err.textContent = 'Выберите хотя бы одно право'; return; }
      btn.disabled = true; err.textContent = '';
      var body = {
        name: name,
        badge: b.querySelector('[data-f="badge"]').value.trim() || 'USER',
        color: colorChanged || !r.color ? colorInput.value : r.color,
        font: '',
        permissionsJson: JSON.stringify(perms)
      };
      if (edit) body.id = r.id;
      post(edit ? '/Roles/Edit' : '/Roles/Create', body)
        .then(function (res) {
          if (!res.ok) { err.textContent = res.error || 'Не получилось'; btn.disabled = false; return; }
          toast(edit ? 'Роль «' + res.name + '» обновлена' : 'Роль «' + res.name + '» создана', 'ok');
          btn.textContent = 'Готово ✓';
          setTimeout(function () { location.reload(); }, 700);
        })
        .catch(function (e) { err.textContent = e.message; btn.disabled = false; });
    });
    scroll();
  }

  if (form) form.addEventListener('submit', function (e) { e.preventDefault(); ask(input.value); });
})();
