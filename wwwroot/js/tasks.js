// Задачи: доска с перетаскиванием, окно задачи с подзадачами, обновление без перезагрузки.
(function () {
  'use strict';
  var modalOv = document.getElementById('tk-modal');
  if (!modalOv) return;
  var form = modalOv.querySelector('form');
  var aux = document.getElementById('tk-aux');
  var head = document.getElementById('tk-modal-title');
  var f = form.elements;
  var clList = form.querySelector('[data-cl-list]');
  var clNew = form.querySelector('[data-cl-new]');
  var clProg = form.querySelector('[data-cl-progress]');
  var clBar = form.querySelector('[data-cl-bar]');
  var metaEl = form.querySelector('[data-tk-meta]');
  var roEl = form.querySelector('[data-tk-ro]');
  var delBtn = form.querySelector('[data-tk-delete]');
  var saveBtn = form.querySelector('[data-tk-save]');

  var checklist = [];   // [{t, d}]
  var current = null;   // данные открытой задачи или null для новой
  var dirtyRefresh = false;

  function root() { return document.getElementById('tk-root'); }
  function meId() { var r = root(); return r ? parseInt(r.getAttribute('data-me') || '0', 10) : 0; }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); }
  function token() { var i = aux.querySelector('input[name="__RequestVerificationToken"]'); return i ? i.value : ''; }

  function post(url, data) {
    var body = new URLSearchParams();
    body.append('__RequestVerificationToken', token());
    Object.keys(data).forEach(function (k) { body.append(k, data[k]); });
    return fetch(url, { method: 'POST', body: body, headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw new Error('http'); return r.json(); });
  }

  // ---------- обновление доски без перезагрузки ----------

  var refreshing = null;
  function refresh(url, push) {
    var target = url || location.pathname + location.search;
    if (refreshing) refreshing.abort();
    var ctl = refreshing = new AbortController();
    var board = document.querySelector('.tk-board');
    var scroll = board ? board.scrollLeft : 0;
    return fetch(target, { credentials: 'same-origin', signal: ctl.signal, headers: { 'X-Requested-With': 'fetch-page' } })
      .then(function (r) { if (!r.ok || r.redirected && !/\/Tasks\//i.test(r.url)) { location.href = r.url || target; throw new Error('nav'); } return r.text(); })
      .then(function (html) {
        var doc = new DOMParser().parseFromString(html, 'text/html');
        var fresh = doc.getElementById('tk-root');
        var cur = root();
        if (!fresh || !cur) { location.href = target; return; }
        cur.replaceWith(fresh);
        if (push) history.pushState(null, '', target);
        var nb = document.querySelector('.tk-board');
        if (nb) nb.scrollLeft = scroll;
        fresh.querySelectorAll('.tk-card').forEach(function (c) { c.style.animation = 'none'; });
        updateBadge(doc);
      })
      .catch(function () { /* отменено или ушли со страницы */ })
      .finally(function () { if (refreshing === ctl) refreshing = null; });
  }

  // Счётчик «мои открытые» в меню — из свежей страницы.
  function updateBadge(doc) {
    var fresh = doc.querySelector('.sb a.sb-item[href="/Tasks/Index"]');
    var link = document.querySelector('.sb a.sb-item[href="/Tasks/Index"]');
    if (fresh && link) link.innerHTML = fresh.innerHTML;
  }

  function idle() { return !modalOv.classList.contains('open') && !document.querySelector('.tk-card.dragging'); }
  function liveRefresh() { if (idle()) refresh(); else dirtyRefresh = true; }

  document.addEventListener('ct:taskboard', function (e) {
    var by = e.detail && e.detail.by;
    if (by && by === meId()) return;
    clearTimeout(liveRefresh._t);
    liveRefresh._t = setTimeout(liveRefresh, 350);
  });
  document.addEventListener('ct:task', function () { liveRefresh(); });
  window.addEventListener('popstate', function () { refresh(); });

  // Фильтры, плитки и поиск — без перезагрузки.
  document.addEventListener('click', function (e) {
    var a = e.target.closest && e.target.closest('.tk-chip, a.tk-stat, .tk-reset, a.tk-proj');
    if (!a || e.ctrlKey || e.metaKey || e.shiftKey || e.button !== 0) return;
    e.preventDefault();
    refresh(a.getAttribute('href'), true);
  });
  document.addEventListener('change', function (e) {
    if (e.target.matches && e.target.matches('[data-tk-who]')) refresh(e.target.value, true);
  });
  document.addEventListener('submit', function (e) {
    var s = e.target.closest && e.target.closest('.tk-search');
    if (!s) return;
    e.preventDefault();
    var qs = new URLSearchParams(new FormData(s));
    if (!qs.get('q')) qs.delete('q');
    var str = qs.toString();
    refresh('/Tasks/Index' + (str ? '?' + str : ''), true);
  });

  // ---------- окно задачи ----------

  function pad(n) { return (n < 10 ? '0' : '') + n; }
  function isoDay(offset) {
    var d = new Date(); d.setDate(d.getDate() + offset);
    return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate());
  }

  function renderChecklist() {
    clList.textContent = '';
    var canEdit = !current || current.canEdit;
    var canMove = !current || current.canMove;
    checklist.forEach(function (item, i) {
      var li = document.createElement('li');
      if (item.d) li.className = 'done';
      var cb = document.createElement('input');
      cb.type = 'checkbox'; cb.checked = !!item.d; cb.disabled = !canMove;
      cb.setAttribute('aria-label', 'Готово');
      cb.addEventListener('change', function () { item.d = cb.checked; li.classList.toggle('done', cb.checked); progress(); });
      var tx = document.createElement('input');
      tx.type = 'text'; tx.value = item.t; tx.maxLength = 200; tx.readOnly = !canEdit;
      tx.addEventListener('input', function () { item.t = tx.value; });
      tx.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); clNew.focus(); } });
      li.appendChild(cb); li.appendChild(tx);
      if (canEdit) {
        var rm = document.createElement('button');
        rm.type = 'button'; rm.title = 'Убрать'; rm.setAttribute('aria-label', 'Убрать подзадачу');
        rm.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18 6 6 18"/><path d="m6 6 12 12"/></svg>';
        rm.addEventListener('click', function () { checklist.splice(i, 1); renderChecklist(); });
        li.appendChild(rm);
      }
      clList.appendChild(li);
    });
    clNew.parentElement.hidden = !canEdit;
    progress();
  }
  function progress() {
    var total = checklist.length, done = checklist.filter(function (c) { return c.d; }).length;
    clProg.textContent = total ? done + ' из ' + total : '';
    clBar.style.width = total ? Math.round(done / total * 100) + '%' : '0';
    clBar.parentElement.hidden = !total;
  }
  // ИИ: разбить задачу на шаги по названию и описанию.
  form.addEventListener('click', function (e) {
    var btn = e.target.closest && e.target.closest('[data-tk-ai-steps]');
    if (!btn || !window.CTAi) return;
    var title = f.title.value.trim();
    if (!title) { toast('Сначала напишите, что нужно сделать', 'err'); f.title.focus(); return; }
    btn.disabled = true; btn.classList.add('busy');
    CTAi.post('/Ai/Subtasks', { title: title, description: f.description.value })
      .then(function (res) {
        if (!res.ok) { toast(res.error || 'Не получилось', 'err'); return; }
        var have = {};
        checklist.forEach(function (c) { have[c.t.toLowerCase()] = 1; });
        res.items.forEach(function (t) { if (checklist.length < 30 && !have[t.toLowerCase()]) checklist.push({ t: t, d: false }); });
        renderChecklist();
        toast('Добавлено шагов: ' + res.items.length, 'ok');
      })
      .catch(function (err) { toast(err.message || 'Нет связи с сервером', 'err'); })
      .finally(function () { btn.disabled = false; btn.classList.remove('busy'); });
  });

  clNew.addEventListener('keydown', function (e) {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    var v = clNew.value.trim();
    if (!v) return;
    if (checklist.length >= 30) { toast('Подзадач — не больше 30', 'err'); return; }
    checklist.push({ t: v, d: false });
    clNew.value = '';
    renderChecklist();
  });

  function setPriority(p) {
    var r = form.querySelector('input[name="priority"][value="' + (p || 'normal') + '"]');
    if (r) r.checked = true;
  }

  function openTask(data, status, prefill) {
    current = data || null;
    var canEdit = !data || data.canEdit, canMove = !data || data.canMove;
    f.id.value = data ? data.id : 0;
    f.title.value = data ? data.title : (prefill && prefill.title) || '';
    f.description.value = data ? data.desc : (prefill && prefill.desc) || '';
    f.status.value = data ? data.status : (status || 'todo');
    f.assigneeId.value = String(data ? data.assignee : 0);
    if (f.assigneeId.selectedIndex < 0) f.assigneeId.value = '0';
    f.due.value = data ? data.due : (prefill && prefill.due) || '';
    var defProject = root() ? root().getAttribute('data-project') || '0' : '0';
    f.projectId.value = String(data ? data.project : defProject);
    if (f.projectId.selectedIndex < 0) f.projectId.value = '0';
    setPriority(data ? data.priority : (prefill && prefill.priority) || 'normal');
    checklist = (data ? data.checklist : (prefill && prefill.checklist) || []).map(function (c) { return { t: c.t, d: !!c.d }; });
    head.textContent = data ? (canEdit ? 'Задача' : 'Задача (просмотр)') : 'Новая задача';
    metaEl.textContent = data ? data.meta : '';
    metaEl.hidden = !data;

    [f.title, f.description, f.assigneeId, f.due, f.projectId].forEach(function (el) { el.disabled = !canEdit; });
    form.querySelectorAll('input[name="priority"], .tk-due-quick button').forEach(function (el) { el.disabled = !canEdit; });
    f.status.disabled = !canMove;
    form.classList.toggle('readonly', !canEdit);
    roEl.hidden = !(data && !canEdit && canMove);
    delBtn.hidden = !(data && canEdit);
    var aiSteps = form.querySelector('[data-tk-ai-steps]');
    if (aiSteps) aiSteps.hidden = !canEdit;
    saveBtn.hidden = !canMove;
    renderChecklist();

    if (window.CT && CT.openModal) CT.openModal('tk-modal');
    setTimeout(function () { (canEdit ? f.title : f.status).focus(); if (!data && f.title.value) f.title.select(); }, 40);
  }

  function closeTask() {
    if (window.CT && CT.closeModal) CT.closeModal('tk-modal');
    if (dirtyRefresh) { dirtyRefresh = false; setTimeout(refresh, 200); }
  }

  form.addEventListener('click', function (e) {
    var q = e.target.closest('[data-due]');
    if (q) { f.due.value = q.getAttribute('data-due') === '' ? '' : isoDay(parseInt(q.getAttribute('data-due'), 10)); }
  });
  modalOv.addEventListener('transitionend', function () { if (!modalOv.classList.contains('open') && dirtyRefresh) { dirtyRefresh = false; refresh(); } });
  // Окно закрыли крестиком, «Отменой», Esc или кликом мимо — подтянуть пропущенные изменения.
  new MutationObserver(function () {
    if (!modalOv.classList.contains('open') && dirtyRefresh) { dirtyRefresh = false; refresh(); }
  }).observe(modalOv, { attributes: true, attributeFilter: ['class'] });

  form.addEventListener('submit', function (e) {
    e.preventDefault();
    if (!f.title.disabled && !f.title.value.trim()) { toast('Напишите, что нужно сделать', 'err'); f.title.focus(); return; }
    var pending = clNew.value.trim();
    if (pending && !clNew.parentElement.hidden) { checklist.push({ t: pending, d: false }); clNew.value = ''; }
    f.checklist.value = JSON.stringify(checklist.filter(function (c) { return c.t.trim(); }));
    // Выключенные поля в форму не попадают — для исполнителя сервер сам оставит прежние значения.
    var fd = new FormData(form);
    saveBtn.disabled = true;
    fetch(form.action, { method: 'POST', body: new URLSearchParams(fd), headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw new Error('http'); return r.json(); })
      .then(function (res) {
        if (!res.ok) { toast(res.error || 'Не удалось сохранить', 'err'); return; }
        toast(res.message || 'Сохранено', 'ok');
        dirtyRefresh = false;
        if (window.CT && CT.closeModal) CT.closeModal('tk-modal');
        refresh().then(function () { flash(res.id); });
      })
      .catch(function () { toast('Нет связи с сервером — попробуйте ещё раз', 'err'); })
      .finally(function () { saveBtn.disabled = false; });
  });
  form.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); if (!saveBtn.hidden) form.requestSubmit(); }
  });

  delBtn.addEventListener('click', function () {
    if (!current || !confirm('Удалить задачу «' + current.title + '»?')) return;
    post('/Tasks/Delete', { id: current.id }).then(function (res) {
      if (!res.ok) { toast(res.error || 'Не удалось удалить', 'err'); return; }
      toast(res.message || 'Удалено', 'ok');
      dirtyRefresh = false;
      closeTask();
      refresh();
    }).catch(function () { toast('Нет связи с сервером', 'err'); });
  });

  function flash(id) {
    var c = id && document.querySelector('.tk-card[data-id="' + id + '"]');
    if (!c) return;
    c.classList.add('flash');
    c.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
  }

  function cardData(card) { try { return JSON.parse(card.getAttribute('data-task')); } catch (e) { return null; } }

  document.addEventListener('click', function (e) {
    var add = e.target.closest && e.target.closest('[data-tk-new]');
    if (add) { openTask(null, add.getAttribute('data-tk-new')); return; }
    var card = e.target.closest && e.target.closest('.tk-card');
    if (card && !e.target.closest('a,button')) { var d = cardData(card); if (d) openTask(d); }
  });
  document.addEventListener('keydown', function (e) {
    var card = e.target.closest && e.target.closest('.tk-card');
    if (card && e.key === 'Enter') { var d = cardData(card); if (d) openTask(d); return; }
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.target.closest && e.target.closest('input, textarea, select, [contenteditable]')) return;
    if (modalOv.classList.contains('open') || document.querySelector('.modal-ov.open, .cp-ov.open')) return;
    if (e.key === 'n' || e.key === 'N' || e.key === 'т' || e.key === 'Т') { e.preventDefault(); openTask(null, 'todo'); }
    if (e.key === '/') { var s = document.querySelector('.tk-search input'); if (s) { e.preventDefault(); s.focus(); } }
  });

  // ---------- проекты ----------

  var pOv = document.getElementById('tk-pmodal');
  if (pOv) {
    var pForm = pOv.querySelector('form'), pf = pForm.elements;
    var pDel = pForm.querySelector('[data-tk-project-delete]');
    var pHead = document.getElementById('tk-pmodal-title');
    var openProject = function (p) {
      pf.id.value = p ? p.id : 0;
      pf.name.value = p ? p.name : '';
      pf.description.value = p ? p.desc : '';
      var r = pForm.querySelector('input[name="color"][value="' + (p ? p.color : '') + '"]') || pForm.querySelector('input[name="color"]');
      if (r) r.checked = true;
      pHead.textContent = p ? 'Проект' : 'Новый проект';
      pDel.hidden = !p;
      if (window.CT && CT.openModal) CT.openModal('tk-pmodal');
      setTimeout(function () { pf.name.focus(); }, 40);
    };
    document.addEventListener('click', function (e) {
      if (e.target.closest && e.target.closest('[data-tk-project-new]')) { openProject(null); return; }
      var ed = e.target.closest && e.target.closest('[data-tk-project-edit]');
      if (ed) { try { openProject(JSON.parse(ed.getAttribute('data-tk-project-edit'))); } catch (err) { /* битые данные */ } }
    });
    pForm.addEventListener('submit', function (e) {
      e.preventDefault();
      fetch(pForm.action, { method: 'POST', body: new URLSearchParams(new FormData(pForm)), headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
        .then(function (r) { if (!r.ok) throw new Error('http'); return r.json(); })
        .then(function (res) {
          if (!res.ok) { toast(res.error || 'Не удалось сохранить проект', 'err'); return; }
          // Новый проект должен появиться и в списке окна задачи — проще открыть страницу заново.
          location.href = '/Tasks/Index?p=' + res.id;
        })
        .catch(function () { toast('Нет связи с сервером', 'err'); });
    });
    pDel.addEventListener('click', function () {
      if (!confirm('Удалить проект «' + pf.name.value + '»? Его задачи останутся на доске без проекта.')) return;
      post('/Tasks/ProjectDelete', { id: pf.id.value }).then(function (res) {
        if (!res.ok) { toast(res.error || 'Не удалось удалить', 'err'); return; }
        location.href = '/Tasks/Index';
      }).catch(function () { toast('Нет связи с сервером', 'err'); });
    });
  }

  // ---------- перетаскивание ----------

  var dragged = null, fromList = null, fromNext = null;

  function afterCard(list, y) {
    var cards = list.querySelectorAll('.tk-card:not(.dragging)');
    for (var i = 0; i < cards.length; i++) {
      var r = cards[i].getBoundingClientRect();
      if (y < r.top + r.height / 2) return cards[i];
    }
    return null;
  }
  function syncCounts() {
    document.querySelectorAll('.tk-col').forEach(function (col) {
      var n = col.querySelectorAll('.tk-card').length;
      var cnt = col.querySelector('.tk-count'); if (cnt) cnt.textContent = n;
      var empty = col.querySelector('.tk-empty'); if (empty) empty.hidden = n > 0;
    });
  }

  document.addEventListener('dragstart', function (e) {
    var card = e.target.closest && e.target.closest('.tk-card[draggable="true"]');
    if (!card) return;
    dragged = card; fromList = card.parentElement; fromNext = card.nextElementSibling;
    e.dataTransfer.effectAllowed = 'move';
    try { e.dataTransfer.setData('text/plain', card.getAttribute('data-id')); } catch (err) { /* IE */ }
    setTimeout(function () { card.classList.add('dragging'); }, 0);
  });
  document.addEventListener('dragover', function (e) {
    if (!dragged) return;
    var list = e.target.closest && e.target.closest('.tk-list');
    if (!list) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = 'move';
    document.querySelectorAll('.tk-list.drop').forEach(function (l) { if (l !== list) l.classList.remove('drop'); });
    list.classList.add('drop');
    var before = afterCard(list, e.clientY);
    if (before) { if (before !== dragged.nextElementSibling) list.insertBefore(dragged, before); }
    else if (list.lastElementChild !== dragged) {
      var empty = list.querySelector('.tk-empty');
      list.insertBefore(dragged, empty);
    }
  });
  document.addEventListener('drop', function (e) {
    if (!dragged) return;
    var list = e.target.closest && e.target.closest('.tk-list');
    if (list) e.preventDefault();
  });
  document.addEventListener('dragend', function () {
    if (!dragged) return;
    var card = dragged, list = card.parentElement;
    dragged = null;
    card.classList.remove('dragging');
    document.querySelectorAll('.tk-list.drop').forEach(function (l) { l.classList.remove('drop'); });
    var moved = list !== fromList || card.nextElementSibling !== fromNext;
    if (!moved || !list.classList.contains('tk-list')) { syncCounts(); return; }
    var status = list.getAttribute('data-status');
    var next = card.nextElementSibling;
    while (next && !next.classList.contains('tk-card')) next = next.nextElementSibling;
    card.classList.toggle('is-done', status === 'done');
    syncCounts();
    post('/Tasks/Move', { id: card.getAttribute('data-id'), status: status, beforeId: next ? next.getAttribute('data-id') : 0 })
      .then(function (res) {
        if (!res.ok) { toast(res.error || 'Не удалось переместить', 'err'); }
        refresh();
      })
      .catch(function () { toast('Нет связи с сервером', 'err'); refresh(); });
  });

  // ---------- старт ----------

  // Открыть задачу по ссылке из уведомления: /Tasks/Index?open=ID
  function openFromUrl() {
    var r = root(); var id = r && r.getAttribute('data-open');
    if (!id) return;
    var card = document.querySelector('.tk-card[data-id="' + id + '"]');
    var u = new URL(location.href); u.searchParams.delete('open');
    history.replaceState(null, '', u.pathname + u.search);
    if (card) { flash(id); var d = cardData(card); if (d) openTask(d); }
    else toast('Задача не найдена — возможно, её удалили или она скрыта фильтром', 'err');
  }

  // «Сделать задачей» из чата или Ctrl+K: /Tasks/Index#new
  function openFromHash() {
    if (location.hash !== '#new') return false;
    history.replaceState(null, '', location.pathname + location.search);
    var draft = null;
    try { draft = JSON.parse(sessionStorage.getItem('ct-task-draft') || 'null'); sessionStorage.removeItem('ct-task-draft'); } catch (e) { draft = null; }
    openTask(null, 'todo', draft);
    return true;
  }

  if (!openFromHash()) openFromUrl();
})();
