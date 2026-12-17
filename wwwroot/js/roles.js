// Роли и права: редактор роли, старшинство, участники, матрица прав, готовые роли, личные права и «Собрать роль с ИИ».
(function () {
  'use strict';
  var dataEl = document.getElementById('rl-data');
  if (!dataEl) return;
  var D = {};
  try { D = JSON.parse(dataEl.textContent || '{}'); } catch (e) { D = {}; }
  var ROLES = D.roles || [], MEMBERS = D.members || [], GROUPS = D.groups || [], PERMS = D.perms || [];
  var CAN = !!D.canManage, ADMIN = !!D.isAdmin;
  var ALL = 'Все права';

  function $(id) { return document.getElementById(id); }
  function esc(s) { return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); else alert(t); }
  function token() { var t = document.querySelector('#rl-aux input[name="__RequestVerificationToken"]'); return t ? t.value : ''; }
  function plural(n, one, few, many) {
    var a = Math.abs(n) % 100, b = a % 10;
    return a > 10 && a < 20 ? many : b === 1 ? one : b >= 2 && b <= 4 ? few : many;
  }
  function solid(c) { if (!/^gradient:/.test(c)) return c; var m = c.match(/#[0-9a-fA-F]{6}/); return m ? m[0] : '#8a8a9a'; }
  function css(c) { return /^gradient:/.test(c) ? c.slice(9) : c; }
  function roleById(id) { for (var i = 0; i < ROLES.length; i++) if (ROLES[i].id === id) return ROLES[i]; return null; }

  function handle(r) {
    if (r.status === 403) throw new Error('Недостаточно прав');
    if (r.status === 400) throw new Error('Страница устарела — обновите её');
    if (!r.ok) throw new Error('Сервер не ответил — попробуйте ещё раз');
    return r.json();
  }
  function post(url, body) {
    var p = new URLSearchParams();
    p.append('__RequestVerificationToken', token());
    Object.keys(body || {}).forEach(function (k) { p.append(k, body[k]); });
    return fetch(url, { method: 'POST', body: p, headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' }).then(handle);
  }
  /** Ответ { ok:false, error } превращаем в исключение — дальше одна ветка обработки ошибок. */
  function act(url, body) {
    return post(url, body).then(function (j) { if (!j.ok) throw new Error(j.error || 'Не получилось'); return j; });
  }

  // Перезагрузка с сообщением и нужной вкладкой/ролью.
  function reload(msg, params) {
    try { if (msg) sessionStorage.setItem('rl-flash', msg); } catch (e) { }
    var u = new URL(location.href);
    params = params || {};
    Object.keys(params).forEach(function (k) { if (params[k] == null) u.searchParams.delete(k); else u.searchParams.set(k, params[k]); });
    location.href = u.pathname + u.search;
  }
  try {
    var fl = sessionStorage.getItem('rl-flash');
    if (fl) { sessionStorage.removeItem('rl-flash'); setTimeout(function () { toast(fl, 'ok'); }, 150); }
  } catch (e) { }

  function openM(id) { if (window.CT && CT.openModal) CT.openModal(id); else $(id).classList.add('open'); }
  function closeM(id) { if (window.CT && CT.closeModal) CT.closeModal(id); else $(id).classList.remove('open'); }

  // ═════════ вкладки ═════════
  var tab = (new URL(location.href)).searchParams.get('tab') || 'roles';
  function showTab(name) {
    if (name !== tab && dirty() && !confirm('Изменения роли не сохранены. Уйти без сохранения?')) return;
    if (name !== tab && dirty()) discard();
    tab = name;
    document.querySelectorAll('[data-rl-tab]').forEach(function (b) {
      var on = b.getAttribute('data-rl-tab') === name;
      b.classList.toggle('active', on); b.setAttribute('aria-selected', on ? 'true' : 'false');
    });
    document.querySelectorAll('[data-rl-pane]').forEach(function (p) { p.hidden = p.getAttribute('data-rl-pane') !== name; });
    var u = new URL(location.href);
    if (name === 'roles') u.searchParams.delete('tab'); else u.searchParams.set('tab', name);
    history.replaceState(null, '', u.pathname + u.search);
  }
  document.addEventListener('click', function (e) {
    var t = e.target.closest('[data-rl-tab]');
    if (t) showTab(t.getAttribute('data-rl-tab'));
  });

  // ═════════ редактор роли ═════════
  var editor = $('rl-editor'), list = $('rl-list');
  var cur = null;      // редактируемая копия
  var orig = '';       // снимок для «есть ли изменения»

  function snapshot(s) { return JSON.stringify([s.name, s.badge, s.desc, s.color, s.perms.slice().sort()]); }
  function dirty() { return !!cur && CAN && !cur.locked && snapshot(cur) !== orig; }
  function discard() { cur = null; orig = ''; }

  function select(id) {
    if (cur && cur.id === id && id !== 0) return;
    if (dirty() && !confirm('Изменения роли не сохранены. Перейти без сохранения?')) return;
    var r = id === 0 ? null : roleById(id);
    cur = r
      ? { id: r.id, name: r.name, badge: r.badge || '', desc: r.desc || '', color: r.color, perms: r.perms.slice(), count: r.count, isDefault: r.isDefault, locked: r.locked }
      : { id: 0, name: '', badge: '', desc: '', color: D.colors[0], perms: (D.defaultPerms || []).slice(), count: 0, isDefault: false, locked: false };
    orig = snapshot(cur);
    if (list) list.querySelectorAll('.rl-item').forEach(function (li) { li.classList.toggle('on', +li.getAttribute('data-id') === id); });
    var wrap = $('rl-wrap'); if (wrap) wrap.hidden = false;
    document.querySelectorAll('.rl-empty').forEach(function (x) { x.hidden = true; });
    render();
    if (id === 0) setTimeout(function () { var n = editor.querySelector('[data-f="name"]'); if (n) n.focus(); }, 30);
    if (id > 0) {
      var u = new URL(location.href); u.searchParams.set('role', id); history.replaceState(null, '', u.pathname + u.search);
    }
  }

  function permRow(p, ro) {
    var all = cur.perms.indexOf(ALL) >= 0;
    var on = cur.perms.indexOf(p.name) >= 0;
    var via = !on && all && p.name !== ALL;
    var lock = ro || via || (p.name === ALL && !ADMIN);
    return '<label class="rl-perm' + (on || via ? ' on' : '') + (via ? ' via' : '') + (lock ? ' locked' : '') + (p.name === ALL ? ' danger' : '') + '">' +
      '<input type="checkbox" value="' + esc(p.name) + '"' + (on || via ? ' checked' : '') + (lock ? ' disabled' : '') + '>' +
      '<span class="rl-perm-txt"><b>' + esc(p.name) + '</b><small>' + esc(via ? 'входит во «Все права»' : p.hint) + '</small></span>' +
      '<span class="rl-sw" aria-hidden="true"></span></label>';
  }

  function render() {
    if (!editor || !cur) return;
    var ro = !CAN || cur.locked;
    var isNew = cur.id === 0;
    var total = PERMS.length, has = cur.perms.indexOf(ALL) >= 0 ? total : cur.perms.length;
    var rname = isNew ? null : (roleById(cur.id) || {}).name;
    var holders = MEMBERS.filter(function (m) { return rname && m.roles.indexOf(rname) >= 0; });
    var others = MEMBERS.filter(function (m) { return m.editable && holders.indexOf(m) < 0; });

    var h = '';
    h += '<div class="rl-ed-head" style="--rc:' + esc(solid(cur.color)) + '">';
    h += '<div class="rl-prev"><span class="rl-dot lg" style="background:' + esc(css(cur.color)) + '"></span><b data-prev-name>' + esc(cur.name || 'Новая роль') + '</b>' +
         '<span class="rl-badge" data-prev-badge' + (cur.badge ? '' : ' hidden') + '>' + esc(cur.badge) + '</span></div>';
    h += '<div class="rl-ed-meta">' + (isNew ? 'новая роль' : cur.count + ' ' + plural(cur.count, 'участник', 'участника', 'участников')) +
         ' · <span data-sum>' + has + ' из ' + total + '</span> прав' + (cur.isDefault ? ' · <span class="rl-def">получают новички</span>' : '') + '</div>';
    h += '</div>';

    if (cur.locked) h += '<div class="rl-note">Роль со «Всеми правами» может менять только администратор или владелец.</div>';
    else if (!CAN) h += '<div class="rl-note">Только просмотр — менять роли может администратор или роль с правом «Управлять ролями».</div>';

    h += '<div class="rl-ed-body">';
    h += '<div class="rl-ed-grid">' +
      '<label class="rl-field"><span>Название</span><input class="fi" data-f="name" maxlength="' + D.maxName + '" placeholder="Например: Менеджер продаж" value="' + esc(cur.name) + '"' + (ro ? ' disabled' : '') + '></label>' +
      '<label class="rl-field"><span>Значок</span><input class="fi" data-f="badge" maxlength="8" placeholder="SALES" value="' + esc(cur.badge) + '"' + (ro ? ' disabled' : '') + '></label>' +
      '<label class="rl-field wide"><span>Описание — кому подходит роль</span><input class="fi" data-f="desc" maxlength="' + D.maxDesc + '" placeholder="Например: ведёт клиентов, ставит задачи, видит аналитику" value="' + esc(cur.desc) + '"' + (ro ? ' disabled' : '') + '></label>' +
      '</div>';

    h += '<div class="rl-field"><span>Цвет</span><div class="rl-colors" role="radiogroup" aria-label="Цвет роли">';
    D.colors.forEach(function (c) {
      h += '<button type="button" class="rl-sw-c' + (cur.color === c ? ' on' : '') + '" data-color="' + c + '" style="background:' + c + '" aria-label="Цвет ' + c + '"' + (ro ? ' disabled' : '') + '></button>';
    });
    D.gradients.forEach(function (g) {
      var v = 'gradient:' + g;
      h += '<button type="button" class="rl-sw-c grad' + (cur.color === v ? ' on' : '') + '" data-color="' + esc(v) + '" style="background:' + esc(g) + '" aria-label="Переливающийся цвет"' + (ro ? ' disabled' : '') + '></button>';
    });
    var custom = /^#[0-9a-f]{6}$/i.test(cur.color) && D.colors.indexOf(cur.color) < 0;
    h += '<label class="rl-sw-c custom' + (custom ? ' on' : '') + '" title="Свой цвет" style="' + (custom ? 'background:' + cur.color : '') + '"><input type="color" data-f="color" value="' + esc(solid(cur.color)) + '"' + (ro ? ' disabled' : '') + '>' +
         (custom ? '' : '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M5 12h14"/><path d="M12 5v14"/></svg>') + '</label>';
    h += '</div></div>';

    h += '<div class="rl-perms-title"><span>Права</span>' + (ro ? '' : '<span class="rl-perms-tools"><button type="button" class="btn sm ghost" data-preset="min">Только чтение</button><button type="button" class="btn sm ghost" data-preset="std">Обычный участник</button><button type="button" class="btn sm ghost" data-preset="none">Снять все</button></span>') + '</div>';
    h += '<div class="rl-groups">';
    GROUPS.forEach(function (g, gi) {
      var inG = g.perms.filter(function (p) { return cur.perms.indexOf(p.name) >= 0 || (cur.perms.indexOf(ALL) >= 0); }).length;
      var canAll = !ro && g.perms.some(function (p) { return p.name !== ALL || ADMIN; });
      h += '<div class="rl-group" data-g="' + gi + '"><div class="rl-group-head"><b>' + esc(g.title) + '</b><span class="rl-group-n">' + inG + ' / ' + g.perms.length + '</span>' +
        (canAll && g.title !== 'Администрирование' ? '<button type="button" class="rl-group-all" data-gall="' + gi + '">' + (inG === g.perms.length ? 'Снять' : 'Все') + '</button>' : '') + '</div>';
      h += '<div class="rl-group-list">' + g.perms.map(function (p) { return permRow(p, ro); }).join('') + '</div></div>';
    });
    h += '</div>';

    if (!isNew) {
      h += '<div class="rl-holders"><div class="rl-perms-title"><span>У кого эта роль</span></div><div class="rl-holder-list">';
      if (!holders.length) h += '<span class="rl-muted">Пока ни у кого</span>';
      holders.forEach(function (m) {
        h += '<span class="rl-holder"><span class="rl-av xs" style="--h:' + m.hue + '">' + (m.avatar ? '<img src="' + esc(m.avatar) + '" alt="">' : esc(m.initials)) + '</span>' + esc(m.name) +
          (!ro && m.editable ? '<button type="button" class="rl-chip-x" data-rl-unrole="' + m.id + '" data-role="' + esc(rname) + '" aria-label="Снять роль у ' + esc(m.name) + '">×</button>' : '') + '</span>';
      });
      if (!ro && others.length) {
        h += '<select class="rl-add" data-rl-giverole aria-label="Выдать роль участнику"><option value="">+ выдать</option>' +
          others.map(function (m) { return '<option value="' + m.id + '">' + esc(m.name) + '</option>'; }).join('') + '</select>';
      }
      h += '</div></div>';
    }
    h += '</div>';

    if (!ro) {
      h += '<div class="rl-ed-foot">';
      if (!isNew) {
        h += '<button type="button" class="btn sm danger" data-ed="delete">Удалить</button>';
        h += '<button type="button" class="btn sm" data-ed="copy">Копия</button>';
        h += '<label class="rl-defbox" title="Новые участники сразу получают эту роль"><input type="checkbox" data-ed="default"' + (cur.isDefault ? ' checked' : '') + (cur.perms.indexOf(ALL) >= 0 ? ' disabled' : '') + '><span>Для новичков</span></label>';
      }
      h += '<span class="rl-gap"></span><span class="rl-err" data-err></span>';
      h += '<button type="button" class="btn sm ghost" data-ed="cancel"' + (isNew ? '' : ' hidden') + '>Отмена</button>';
      h += '<button type="button" class="btn primary" data-ed="save"' + (isNew ? '' : ' disabled') + '>' + (isNew ? 'Создать роль' : 'Сохранить') + '</button>';
      h += '</div>';
    }
    editor.innerHTML = h;
    refreshDirty();
  }

  function refreshDirty() {
    if (!editor || !cur) return;
    var save = editor.querySelector('[data-ed="save"]'), cancel = editor.querySelector('[data-ed="cancel"]');
    var d = dirty();
    if (save && cur.id) { save.disabled = !d; }
    if (cancel && cur.id) cancel.hidden = !d;
    editor.classList.toggle('dirty', d);
    var total = PERMS.length, has = cur.perms.indexOf(ALL) >= 0 ? total : cur.perms.length;
    var sum = editor.querySelector('[data-sum]'); if (sum) sum.textContent = has + ' из ' + total;
  }

  if (editor) {
    editor.addEventListener('input', function (e) {
      var f = e.target.getAttribute('data-f');
      if (!f || !cur) return;
      if (f === 'color') {
        cur.color = e.target.value.toLowerCase();
        var lab = e.target.closest('.custom');
        editor.querySelectorAll('.rl-sw-c').forEach(function (s) { s.classList.remove('on'); });
        if (lab) { lab.classList.add('on'); lab.style.background = cur.color; var sv = lab.querySelector('svg'); if (sv) sv.remove(); }
        paintPreview();
      } else {
        cur[f] = e.target.value;
        if (f === 'name') editor.querySelector('[data-prev-name]').textContent = cur.name.trim() || 'Новая роль';
        if (f === 'badge') { var b = editor.querySelector('[data-prev-badge]'); b.textContent = cur.badge.trim(); b.hidden = !cur.badge.trim(); }
      }
      refreshDirty();
    });

    editor.addEventListener('change', function (e) {
      if (!cur) return;
      var t = e.target;
      if (t.matches('.rl-perm input')) {
        var p = t.value, i = cur.perms.indexOf(p);
        if (t.checked && i < 0) cur.perms.push(p);
        if (!t.checked && i >= 0) cur.perms.splice(i, 1);
        if (p === ALL && t.checked && !confirm('«Все права» — полный доступ, как у администратора: роли, финансы, исключение людей. Выдать?')) {
          cur.perms.splice(cur.perms.indexOf(ALL), 1);
        }
        rerenderKeepScroll();
        return;
      }
      if (t.matches('[data-ed="default"]')) {
        var want = t.checked;
        t.disabled = true;
        act('/Roles/SetDefault', { id: want ? cur.id : 0 })
          .then(function (j) { reload(j.message, { role: cur.id, tab: null }); })
          .catch(function (err) { t.checked = !want; t.disabled = false; toast(err.message, 'err'); });
        return;
      }
      if (t.matches('[data-rl-giverole]') && t.value) {
        var uid = t.value, rn = roleById(cur.id).name;
        if (dirty() && !confirm('Сначала нужно сохранить или отменить изменения роли. Отменить их и выдать роль?')) { t.value = ''; return; }
        t.disabled = true;
        act('/Roles/AddRole', { userId2: uid, role: rn })
          .then(function (j) { discard(); reload(j.message, {}); })
          .catch(function (err) { t.disabled = false; t.value = ''; toast(err.message, 'err'); });
      }
    });

    editor.addEventListener('click', function (e) {
      if (!cur) return;
      var b;
      if ((b = e.target.closest('.rl-sw-c[data-color]'))) {
        cur.color = b.getAttribute('data-color');
        editor.querySelectorAll('.rl-sw-c').forEach(function (s) { s.classList.toggle('on', s === b); });
        var lab = editor.querySelector('.rl-sw-c.custom'); if (lab) lab.style.background = '';
        paintPreview(); refreshDirty();
        return;
      }
      if ((b = e.target.closest('[data-gall]'))) {
        var g = GROUPS[+b.getAttribute('data-gall')];
        var names = g.perms.map(function (p) { return p.name; }).filter(function (n) { return n !== ALL; });
        var allOn = names.every(function (n) { return cur.perms.indexOf(n) >= 0; });
        names.forEach(function (n) {
          var i = cur.perms.indexOf(n);
          if (allOn && i >= 0) cur.perms.splice(i, 1);
          if (!allOn && i < 0) cur.perms.push(n);
        });
        rerenderKeepScroll();
        return;
      }
      if ((b = e.target.closest('[data-preset]'))) {
        var k = b.getAttribute('data-preset');
        cur.perms = k === 'min' ? ['Читать каналы'] : k === 'std' ? ['Читать каналы', 'Писать в каналах', 'Загружать файлы'] : [];
        rerenderKeepScroll();
        return;
      }
      if (!(b = e.target.closest('[data-ed]'))) return;
      var what = b.getAttribute('data-ed');
      var err = editor.querySelector('[data-err]');
      if (what === 'cancel') {
        if (cur.id === 0) { discard(); var first = ROLES[0]; if (first) select(first.id); else { editor.innerHTML = ''; $('rl-wrap').hidden = true; document.querySelectorAll('.rl-empty').forEach(function (x) { x.hidden = false; }); } }
        else { var id = cur.id; discard(); select(id); }
        return;
      }
      if (what === 'save') {
        var name = (cur.name || '').trim();
        if (!name) { err.textContent = 'Введите название роли'; editor.querySelector('[data-f="name"]').focus(); return; }
        b.disabled = true; err.textContent = '';
        var body = { name: name, badge: (cur.badge || '').trim(), description: (cur.desc || '').trim(), color: cur.color, permissionsJson: JSON.stringify(cur.perms) };
        if (cur.id) body.id = cur.id;
        act(cur.id ? '/Roles/Edit' : '/Roles/Create', body)
          .then(function (j) { discard(); reload(j.message, { role: j.id, tab: null }); })
          .catch(function (x) { err.textContent = x.message; b.disabled = false; });
        return;
      }
      if (what === 'copy') {
        if (dirty() && !confirm('Несохранённые изменения не попадут в копию. Продолжить?')) return;
        b.disabled = true;
        act('/Roles/Duplicate', { id: cur.id })
          .then(function (j) { discard(); reload(j.message, { role: j.id, tab: null }); })
          .catch(function (x) { b.disabled = false; toast(x.message, 'err'); });
        return;
      }
      if (what === 'delete') {
        var r = roleById(cur.id);
        var msg = 'Удалить роль «' + r.name + '»?' + (r.count ? ' Её потеряют ' + r.count + ' ' + plural(r.count, 'участник', 'участника', 'участников') + '.' : '');
        if (!confirm(msg)) return;
        b.disabled = true;
        act('/Roles/Delete', { id: cur.id })
          .then(function (j) { discard(); reload(j.message, { role: null, tab: null }); })
          .catch(function (x) { b.disabled = false; toast(x.message, 'err'); });
      }
    });
  }

  function paintPreview() {
    var head = editor.querySelector('.rl-ed-head');
    if (!head) return;
    head.style.setProperty('--rc', solid(cur.color));
    head.querySelector('.rl-dot').style.background = css(cur.color);
  }

  function rerenderKeepScroll() {
    var main = document.querySelector('.main');
    var y = main ? main.scrollTop : 0;
    var focus = document.activeElement && document.activeElement.value;
    render();
    if (main) main.scrollTop = y;
    if (focus) { var el = editor.querySelector('.rl-perm input[value="' + (window.CSS && CSS.escape ? CSS.escape(focus) : focus) + '"]'); if (el) el.focus(); }
  }

  // Список ролей: выбор, клавиатура, перетаскивание.
  if (list) {
    list.addEventListener('click', function (e) {
      var li = e.target.closest('.rl-item');
      if (li) select(+li.getAttribute('data-id'));
    });
    list.addEventListener('keydown', function (e) {
      var li = e.target.closest('.rl-item');
      if (!li) return;
      if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); select(+li.getAttribute('data-id')); }
      if (CAN && e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
        e.preventDefault();
        var sib = e.key === 'ArrowUp' ? li.previousElementSibling : li.nextElementSibling;
        if (!sib) return;
        if (e.key === 'ArrowUp') list.insertBefore(li, sib); else list.insertBefore(sib, li);
        li.focus(); saveOrder();
      }
    });
    if (CAN) {
      var drag = null;
      list.addEventListener('dragstart', function (e) {
        drag = e.target.closest('.rl-item'); if (!drag) return;
        drag.classList.add('dragging');
        e.dataTransfer.effectAllowed = 'move';
        try { e.dataTransfer.setData('text/plain', drag.getAttribute('data-id')); } catch (x) { }
      });
      list.addEventListener('dragover', function (e) {
        if (!drag) return;
        e.preventDefault();
        var over = e.target.closest('.rl-item');
        if (!over || over === drag) return;
        var r = over.getBoundingClientRect();
        list.insertBefore(drag, e.clientY > r.top + r.height / 2 ? over.nextSibling : over);
      });
      list.addEventListener('dragend', function () {
        if (!drag) return;
        drag.classList.remove('dragging'); drag = null;
        saveOrder();
      });
    }
  }
  var lastOrder = list ? [].map.call(list.children, function (li) { return li.getAttribute('data-id'); }).join(',') : '';
  function saveOrder() {
    var ids = [].map.call(list.children, function (li) { return +li.getAttribute('data-id'); });
    if (ids.join(',') === lastOrder) return;
    lastOrder = ids.join(',');
    fetch('/Roles/Reorder', {
      method: 'POST', credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'fetch', 'RequestVerificationToken': token() },
      body: JSON.stringify(ids)
    }).then(handle).then(function (j) {
      if (!j.ok) throw new Error(j.error || 'Не получилось');
      ROLES.sort(function (a, b) { return ids.indexOf(a.id) - ids.indexOf(b.id); });
      toast('Порядок ролей сохранён', 'ok');
    }).catch(function (err) { toast(err.message, 'err'); });
  }

  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-rl-new]')) { showTab('roles'); select(0); }
  });

  window.addEventListener('beforeunload', function (e) { if (dirty()) { e.preventDefault(); e.returnValue = ''; } });

  // ═════════ участники ═════════
  var q = document.querySelector('[data-rl-q]'), filter = document.querySelector('[data-rl-filter]');
  function applyFilter() {
    var s = (q && q.value || '').trim().toLowerCase(), f = filter ? filter.value : '';
    var shown = 0;
    document.querySelectorAll('[data-rl-mem]').forEach(function (row) {
      var roles = []; try { roles = JSON.parse(row.getAttribute('data-roles') || '[]'); } catch (x) { }
      var ok = (!s || row.getAttribute('data-q').indexOf(s) >= 0) &&
        (!f || (f === '__none' ? roles.length === 0 && !row.querySelector('.rl-tag.own') : f === '__extra' ? row.getAttribute('data-extra') === '1' : roles.indexOf(f) >= 0));
      row.hidden = !ok; if (ok) shown++;
    });
    var nr = document.querySelector('[data-rl-nores]'); if (nr) nr.hidden = shown > 0;
  }
  if (q) q.addEventListener('input', applyFilter);
  if (filter) filter.addEventListener('change', applyFilter);

  document.addEventListener('change', function (e) {
    var s = e.target.closest('[data-rl-addrole]');
    if (!s || !s.value) return;
    s.disabled = true;
    act('/Roles/AddRole', { userId2: s.getAttribute('data-rl-addrole'), role: s.value })
      .then(function (j) { reload(j.message, { tab: 'members' }); })
      .catch(function (err) { s.disabled = false; s.value = ''; toast(err.message, 'err'); });
  });

  document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-rl-unrole]');
    if (b) {
      var role = b.getAttribute('data-role');
      if (b.closest('#rl-editor') && dirty() && !confirm('Изменения роли не сохранены. Отменить их и снять роль?')) return;
      b.disabled = true;
      act('/Roles/RemoveRole', { userId2: b.getAttribute('data-rl-unrole'), role: role })
        .then(function (j) { discard(); reload(j.message, b.closest('#rl-editor') ? {} : { tab: 'members' }); })
        .catch(function (err) { b.disabled = false; toast(err.message, 'err'); });
      return;
    }
    if ((b = e.target.closest('[data-rl-kick]'))) {
      var name = b.getAttribute('data-name');
      if (!confirm('Исключить «' + name + '» из организации? Роли и личные права пропадут.')) return;
      b.disabled = true;
      act('/Roles/KickMember', { userId2: b.getAttribute('data-rl-kick') })
        .then(function (j) { reload(j.message, { tab: 'members' }); })
        .catch(function (err) { b.disabled = false; toast(err.message, 'err'); });
      return;
    }
    if ((b = e.target.closest('[data-rl-eff]'))) {
      var d = {}; try { d = JSON.parse(b.getAttribute('data-rl-eff')); } catch (x) { }
      $('rl-eff-name').textContent = d.name || '';
      var items = d.items || [];
      var all = items.some(function (i) { return /^Все права/.test(i.p); });
      var hd = '';
      if (all) hd = '<div class="rl-eff-all">Полный доступ — ' + esc(items[0].f) + '. Может всё, включая роли, финансы и исключение участников.</div>';
      else {
        var by = {}; items.forEach(function (i) { by[i.p] = i.f; });
        GROUPS.forEach(function (g) {
          var rows = g.perms.filter(function (p) { return p.name !== ALL; });
          hd += '<div class="rl-eff-g"><b>' + esc(g.title) + '</b>' + rows.map(function (p) {
            var on = by[p.name] != null;
            return '<div class="rl-eff-row' + (on ? ' on' : '') + '"><span class="rl-eff-mark" aria-hidden="true">' + (on ? '✓' : '—') + '</span><span>' + esc(p.name) + '</span>' +
              (on ? '<em>' + esc(by[p.name] === 'лично' ? 'лично' : by[p.name] === 'по умолчанию' ? 'по умолчанию' : 'роль «' + by[p.name] + '»') + '</em>' : '<em class="no">нет</em>') + '</div>';
          }).join('') + '</div>';
        });
      }
      $('rl-eff-list').innerHTML = hd;
      openM('rl-eff');
    }
  });

  // ═════════ матрица ═════════
  document.addEventListener('click', function (e) {
    var c = e.target.closest('[data-rl-cell]');
    if (!c || c.disabled) return;
    var on = !c.classList.contains('on');
    var perm = c.getAttribute('data-perm');
    if (perm === ALL && on && !confirm('«Все права» — полный доступ, как у администратора. Выдать роли?')) return;
    c.disabled = true;
    act('/Roles/TogglePerm', { id: c.getAttribute('data-rl-cell'), perm: perm, on: on })
      .then(function (j) {
        var r = roleById(+c.getAttribute('data-rl-cell'));
        if (r) r.perms = j.perms;
        if (perm === ALL) { reload(on ? '«Все права» выданы' : '«Все права» сняты', { tab: 'matrix' }); return; }
        c.classList.toggle('on', on); c.setAttribute('aria-pressed', on ? 'true' : 'false');
        c.title = on ? 'Есть' : 'Нет';
        c.disabled = false;
      })
      .catch(function (err) { c.disabled = false; toast(err.message, 'err'); });
  });

  // ═════════ готовые роли ═════════
  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-rx-templates]')) { openM('rx-templates'); return; }
    var b = e.target.closest('[data-rx-tpl]');
    if (!b || b.disabled) return;
    b.disabled = true; b.textContent = 'Создаю…';
    act('/Roles/Template', { key: b.getAttribute('data-rx-tpl') })
      .then(function (j) { reload(j.message, { role: j.id, tab: null }); })
      .catch(function (err) { toast(err.message, 'err'); b.disabled = false; b.textContent = 'Добавить'; });
  });

  // ═════════ личные права ═════════
  function toggles(box, selected, compact) {
    box.className = 'rl-plist' + (compact ? ' compact' : '');
    box.innerHTML = PERMS.map(function (p) {
      var on = selected.indexOf(p.name) >= 0;
      var lock = p.name === ALL && !ADMIN;
      return '<label class="rl-perm' + (on ? ' on' : '') + (lock ? ' locked' : '') + '"><input type="checkbox" value="' + esc(p.name) + '"' + (on ? ' checked' : '') + (lock ? ' disabled' : '') + '>' +
        '<span class="rl-perm-txt"><b>' + esc(p.name) + '</b><small>' + esc(p.hint) + '</small></span><span class="rl-sw" aria-hidden="true"></span></label>';
    }).join('');
    box.addEventListener('change', function (e) { var l = e.target.closest('.rl-perm'); if (l) l.classList.toggle('on', e.target.checked); });
  }
  function checkedIn(box) { return [].map.call(box.querySelectorAll('input:checked'), function (i) { return i.value; }); }

  var extraUser = 0;
  document.addEventListener('click', function (e) {
    var b = e.target.closest('[data-rx-extra]');
    if (!b) return;
    extraUser = +b.getAttribute('data-rx-extra');
    $('rx-extra-name').textContent = b.getAttribute('data-rx-name') || '';
    var curP = []; try { curP = JSON.parse(b.getAttribute('data-rx-perms') || '[]'); } catch (x) { }
    toggles($('rx-extra-list'), curP, false);
    $('rx-extra-err').textContent = '';
    openM('rx-extra');
  });
  var saveExtra = $('rx-extra-save');
  if (saveExtra) saveExtra.addEventListener('click', function () {
    saveExtra.disabled = true;
    post('/Roles/SetExtraPerms', { userId2: extraUser, permissionsJson: JSON.stringify(checkedIn($('rx-extra-list'))) })
      .then(function (res) {
        if (!res.ok) { $('rx-extra-err').textContent = res.error || 'Не получилось'; return; }
        closeM('rx-extra');
        reload(res.perms.length ? 'Личные права сохранены' : 'Личные права сняты', { tab: 'members' });
      })
      .catch(function (err) { $('rx-extra-err').textContent = err.message; })
      .finally(function () { saveExtra.disabled = false; });
  });

  // ═════════ собрать роль с ИИ ═════════
  var feed = $('rx-ai-feed'), aiForm = $('rx-ai-form'), aiInput = $('rx-ai-input');
  var history_ = [], busy = false;

  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-rx-ai]')) { openM('rx-ai'); setTimeout(function () { if (aiInput) aiInput.focus(); }, 60); }
  });
  function scroll() { feed.scrollTop = feed.scrollHeight; }
  function msg(role, html) {
    var row = document.createElement('div');
    row.className = 'rl-ai-msg ' + (role === 'user' ? 'me' : 'ai');
    row.innerHTML = '<div class="rl-ai-bubble"></div>';
    if (role === 'user') row.firstChild.textContent = html; else row.firstChild.innerHTML = html;
    feed.appendChild(row); scroll();
    return row;
  }
  function ask(text) {
    text = (text || '').trim();
    if (!text || busy) return;
    busy = true; aiForm.classList.add('busy');
    feed.querySelectorAll('.rl-ai-opts button').forEach(function (b) { b.disabled = true; });
    history_.push({ role: 'user', content: text });
    msg('user', text);
    aiInput.value = '';
    var wait = msg('ai', '<span class="rl-ai-think"><span class="ai-spark"></span>Думаю…</span>');
    post('/Ai/RoleChat', { history: JSON.stringify(history_) })
      .then(function (res) {
        wait.remove();
        if (!res.ok) { history_.pop(); msg('ai', '<span class="rl-err">' + esc(res.error || 'Не получилось') + '</span>'); aiInput.value = text; return; }
        if (res.kind === 'question') {
          history_.push({ role: 'assistant', content: 'Вопрос: ' + res.text });
          var row = msg('ai', esc(res.text));
          if (res.options && res.options.length) {
            var opts = document.createElement('div');
            opts.className = 'rl-ai-opts';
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
        history_.push({ role: 'assistant', content: 'Предложил роль «' + res.role.name + '»: ' + res.role.permissions.join(', ') });
        proposal(res.role);
      })
      .catch(function (err) { wait.remove(); history_.pop(); aiInput.value = text; toast(err.message, 'err'); })
      .finally(function () { busy = false; aiForm.classList.remove('busy'); aiInput.focus(); });
  }
  function proposal(r) {
    var edit = r.id > 0;
    var row = msg('ai', '');
    var b = row.firstChild;
    b.classList.add('rl-ai-card');
    b.innerHTML =
      '<span class="rl-ai-tag">' + (edit ? 'Изменение роли «' + esc(r.oldName) + '»' : 'Новая роль') + '</span>' +
      (r.summary ? '<p class="rl-ai-sum"></p>' : '') +
      '<div class="rl-ai-fields">' +
      '<label><span>Название</span><input class="fi" data-f="name" maxlength="40"></label>' +
      '<label><span>Значок</span><input class="fi" data-f="badge" maxlength="8"></label>' +
      '<label><span>Цвет</span><input type="color" data-f="color"></label>' +
      '</div><div data-list></div>' +
      '<div class="rl-ai-foot"><span class="rl-err"></span><button type="button" class="btn primary" data-act="apply">' + (edit ? 'Сохранить изменения' : 'Создать роль') + '</button></div>';
    if (r.summary) b.querySelector('.rl-ai-sum').textContent = r.summary;
    b.querySelector('[data-f="name"]').value = r.name;
    b.querySelector('[data-f="badge"]').value = r.badge;
    var colorInput = b.querySelector('[data-f="color"]'), colorChanged = false;
    colorInput.value = /^#[0-9a-f]{6}$/i.test(r.color) ? r.color : '#338ced';
    colorInput.addEventListener('input', function () { colorChanged = true; });
    var box = b.querySelector('[data-list]');
    toggles(box, r.permissions || [], true);
    var err = b.querySelector('.rl-err'), btn = b.querySelector('[data-act="apply"]');
    btn.addEventListener('click', function () {
      var name = b.querySelector('[data-f="name"]').value.trim();
      if (!name) { err.textContent = 'Напишите название роли'; return; }
      var perms = checkedIn(box);
      if (!perms.length) { err.textContent = 'Выберите хотя бы одно право'; return; }
      btn.disabled = true; err.textContent = '';
      var old = edit ? roleById(r.id) : null;
      var body = {
        name: name,
        badge: b.querySelector('[data-f="badge"]').value.trim(),
        description: old ? old.desc : (r.summary || '').slice(0, D.maxDesc),
        color: colorChanged || !r.color ? colorInput.value : r.color,
        permissionsJson: JSON.stringify(perms)
      };
      if (edit) body.id = r.id;
      act(edit ? '/Roles/Edit' : '/Roles/Create', body)
        .then(function (j) { btn.textContent = 'Готово ✓'; reload(j.message, { role: j.id, tab: null }); })
        .catch(function (x) { err.textContent = x.message; btn.disabled = false; });
    });
    scroll();
  }
  if (aiForm) aiForm.addEventListener('submit', function (e) { e.preventDefault(); ask(aiInput.value); });

  // ═════════ старт ═════════
  if (D.selected && editor) select(D.selected);
  if (tab !== 'roles') showTab(tab);
})();
