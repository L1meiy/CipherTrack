// Помощник: переписка с ИИ. История хранится в этой вкладке (sessionStorage) и на сервер уходят последние реплики.
(function () {
  'use strict';
  var form = document.getElementById('as-form');
  if (!form) return;
  var feed = document.getElementById('as-feed');
  var input = document.getElementById('as-input');
  var hello = document.getElementById('as-hello');
  var KEY = 'ct-ai-chat';
  var history = [];
  var busy = false;

  try { history = JSON.parse(sessionStorage.getItem(KEY) || '[]') || []; } catch (e) { history = []; }
  function save() { try { sessionStorage.setItem(KEY, JSON.stringify(history.slice(-30))); } catch (e) { /* приватный режим */ } }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); }

  function scrollDown() { var main = document.querySelector('.main'); if (main) main.scrollTo({ top: main.scrollHeight, behavior: 'smooth' }); }

  function bubble(role, text, sources) {
    if (hello) hello.hidden = true;
    var row = document.createElement('div');
    row.className = 'as-msg ' + (role === 'user' ? 'me' : 'ai');
    var b = document.createElement('div');
    b.className = 'as-bubble';
    if (role === 'user') b.textContent = text;
    else b.innerHTML = '<div class="ai-md">' + CTAi.md(text) + '</div>';
    row.appendChild(b);
    if (role !== 'user' && sources && sources.length) {
      var src = document.createElement('div');
      src.className = 'as-sources';
      sources.forEach(function (s) {
        var a = document.createElement('a');
        a.href = s.url; a.className = 'as-src';
        a.innerHTML = '<b>' + s.n + '</b><span></span>';
        a.querySelector('span').textContent = s.kind + ': ' + s.title;
        src.appendChild(a);
      });
      row.appendChild(src);
    }
    if (role !== 'user') {
      var tools = document.createElement('div');
      tools.className = 'as-tools';
      var copy = document.createElement('button');
      copy.type = 'button'; copy.textContent = 'Копировать';
      copy.addEventListener('click', function () { if (window.CT && CT.copy) CT.copy(text).then(function () { toast('Скопировано', 'ok'); }); });
      tools.appendChild(copy);
      row.appendChild(tools);
    }
    feed.appendChild(row);
    return row;
  }

  function thinking() {
    var row = document.createElement('div');
    row.className = 'as-msg ai';
    row.innerHTML = '<div class="as-bubble as-think"><span class="ai-spark"></span><span>Думаю…</span></div>';
    feed.appendChild(row);
    return row;
  }

  // ===== Задача по описанию: ИИ составляет, человек выбирает исполнителя и создаёт =====
  var orgAi = form.getAttribute('data-org-ai') === '1';
  var TASK_RE = /^\s*(создай|создать|сделай|сделать|поставь|поставить|добавь|добавить|заведи|завести|назначь|назначить|оформи|оформить)(?:те)?(?![а-яёА-ЯЁ])[^.\n]{0,40}задач|^\s*задач[аиу]\s*(для|на|[:\-—])/i;
  var PRIOS = [['low', 'Низкий'], ['normal', 'Обычный'], ['high', 'Высокий'], ['urgent', 'Срочно']];
  var esc = function (s) { return CTAi.esc(s == null ? '' : s); };

  function planTask(text) {
    busy = true;
    form.classList.add('busy');
    history.push({ role: 'user', content: text });
    save();
    bubble('user', text);
    input.value = ''; grow();
    var wait = thinking();
    scrollDown();
    CTAi.post('/Ai/TaskPlan', { text: text })
      .then(function (res) {
        wait.remove();
        if (!res.ok) {
          history.pop(); save();
          var err = document.createElement('div');
          err.className = 'as-msg ai';
          err.innerHTML = '<div class="ai-error"></div>';
          err.firstChild.textContent = res.error || 'Не получилось';
          feed.appendChild(err);
          input.value = text; grow();
          return;
        }
        var entry = { role: 'assistant', content: 'Черновик задачи: ' + res.task.title, task: res.task, members: res.members || [], projects: res.projects || [], created: null };
        history.push(entry);
        save();
        taskCard(entry);
      })
      .catch(function (e) {
        wait.remove();
        history.pop(); save();
        input.value = text; grow();
        toast(e.message || 'Нет связи с сервером', 'err');
      })
      .finally(function () { busy = false; form.classList.remove('busy'); scrollDown(); });
  }

  function taskDone(row, entry) {
    var c = entry.created;
    row.innerHTML = '<div class="as-bubble as-task-done"><span class="as-task-ok">✓</span><div class="as-task-txt"><b></b><span></span></div>' +
      '<a class="btn sm" href="/Tasks/Index?open=' + encodeURIComponent(c.id) + '">Открыть</a></div>';
    row.querySelector('b').textContent = 'Задача создана: ' + c.title;
    row.querySelector('.as-task-txt span').textContent = c.self ? 'Исполнитель — вы. Задача в вашем списке.' : 'Исполнитель — ' + c.name + '. Ему пришло уведомление.';
  }

  function taskCard(entry) {
    if (hello) hello.hidden = true;
    var row = document.createElement('div');
    row.className = 'as-msg ai';
    feed.appendChild(row);
    if (entry.created) { taskDone(row, entry); return row; }

    var t = entry.task;
    var members = entry.members || [], projects = entry.projects || [];
    var steps = (t.checklist || []).slice();
    var mOpts = '<option value="">Выберите исполнителя…</option>' + members.map(function (m) {
      return '<option value="' + m.id + '"' + (m.id === t.assigneeId ? ' selected' : '') + '>' + esc(m.name) + (m.me ? ' (вы)' : '') + (m.role ? ' — ' + esc(m.role) : '') + '</option>';
    }).join('');
    var pOpts = PRIOS.map(function (p) { return '<option value="' + p[0] + '"' + (p[0] === t.priority ? ' selected' : '') + '>' + p[1] + '</option>'; }).join('');
    var prOpts = '<option value="0">Без проекта</option>' + projects.map(function (p) {
      return '<option value="' + p.id + '"' + (p.id === t.projectId ? ' selected' : '') + '>' + esc(p.name) + '</option>';
    }).join('');

    row.innerHTML =
      '<div class="as-bubble as-task">' +
        '<div class="as-task-head"><span class="as-task-tag">Черновик задачи</span><span class="as-task-hint">ИИ составил — проверьте и выберите исполнителя</span></div>' +
        '<input class="as-task-title" maxlength="200" value="' + esc(t.title) + '" aria-label="Название">' +
        '<textarea class="as-task-desc" rows="4" maxlength="3000" aria-label="Описание">' + esc(t.description) + '</textarea>' +
        '<div class="as-task-grid">' +
          '<label class="as-task-who"><span>Исполнитель *</span><select data-f="assignee">' + mOpts + '</select></label>' +
          '<label><span>Приоритет</span><select data-f="priority">' + pOpts + '</select></label>' +
          '<label><span>Срок</span><input type="date" data-f="due" value="' + esc(t.due) + '"></label>' +
          (projects.length ? '<label><span>Проект</span><select data-f="project">' + prOpts + '</select></label>' : '') +
        '</div>' +
        '<div class="as-task-steps"><span class="as-task-label">Шаги</span><ul></ul>' +
          '<input class="as-task-add" maxlength="200" placeholder="Добавить шаг и нажать Enter"></div>' +
        '<div class="as-task-foot"><span class="as-task-err" hidden></span>' +
          '<button type="button" class="btn sm ghost" data-act="cancel">Отмена</button>' +
          '<button type="button" class="btn primary sm" data-act="create">Создать задачу</button></div>' +
      '</div>';

    var ul = row.querySelector('ul');
    function drawSteps() {
      ul.innerHTML = steps.map(function (s, i) {
        return '<li><span></span><button type="button" data-rm="' + i + '" aria-label="Убрать шаг">×</button></li>';
      }).join('');
      ul.querySelectorAll('li > span').forEach(function (n, i) { n.textContent = steps[i]; });
    }
    drawSteps();
    ul.addEventListener('click', function (e) {
      var b = e.target.closest('[data-rm]');
      if (b) { steps.splice(+b.getAttribute('data-rm'), 1); drawSteps(); }
    });
    var add = row.querySelector('.as-task-add');
    add.addEventListener('keydown', function (e) {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      var v = add.value.trim();
      if (v && steps.length < 30) { steps.push(v); add.value = ''; drawSteps(); }
    });

    var who = row.querySelector('[data-f="assignee"]');
    var errBox = row.querySelector('.as-task-err');
    function showErr(m) { errBox.textContent = m; errBox.hidden = !m; }
    who.addEventListener('change', function () { who.classList.remove('bad'); showErr(''); });

    row.querySelector('[data-act="cancel"]').addEventListener('click', function () {
      var i = history.indexOf(entry);
      if (i >= 0) history.splice(i, 1);
      save();
      row.remove();
      toast('Черновик убран', 'ok');
    });

    var createBtn = row.querySelector('[data-act="create"]');
    createBtn.addEventListener('click', function () {
      var title = row.querySelector('.as-task-title').value.trim();
      if (!title) { showErr('Напишите название задачи'); return; }
      if (!who.value) { who.classList.add('bad'); who.focus(); showErr('Выберите, кому поставить задачу'); return; }
      var pending = add.value.trim();
      if (pending) { steps.push(pending); add.value = ''; drawSteps(); }
      var proj = row.querySelector('[data-f="project"]');
      createBtn.disabled = true; createBtn.textContent = 'Создаю…';
      CTAi.post('/Tasks/Save', {
        id: 0,
        title: title,
        description: row.querySelector('.as-task-desc').value.trim(),
        assigneeId: who.value,
        priority: row.querySelector('[data-f="priority"]').value,
        due: row.querySelector('[data-f="due"]').value,
        status: 'todo',
        projectId: proj ? proj.value : 0,
        checklist: JSON.stringify(steps.map(function (s) { return { t: s, d: false }; }))
      }).then(function (res) {
        if (!res.ok) { showErr(res.error || 'Не получилось создать'); createBtn.disabled = false; createBtn.textContent = 'Создать задачу'; return; }
        var name = who.options[who.selectedIndex].text.split(' — ')[0].replace(' (вы)', '');
        var mine = (members.filter(function (m) { return String(m.id) === who.value; })[0] || {}).me === true;
        entry.created = { id: res.id, title: title, name: name, self: mine };
        entry.content = 'Создал задачу «' + title + '» для ' + name;
        save();
        taskDone(row, entry);
        toast('Задача создана', 'ok');
      }).catch(function (e) {
        showErr(e.message || 'Нет связи с сервером');
        createBtn.disabled = false; createBtn.textContent = 'Создать задачу';
      });
    });
    return row;
  }

  history.forEach(function (h) { if (h.task) taskCard(h); else bubble(h.role, h.content, h.sources); });
  if (history.length) setTimeout(scrollDown, 50);

  function send(text) {
    text = (text || '').trim();
    if (!text || busy) return;
    if (orgAi && TASK_RE.test(text)) { planTask(text); return; }
    busy = true;
    form.classList.add('busy');
    history.push({ role: 'user', content: text });
    save();
    bubble('user', text);
    input.value = ''; grow();
    var wait = thinking();
    scrollDown();
    var payload = history.slice(-12).map(function (h) { return { role: h.role, content: h.content }; });
    CTAi.post('/Ai/Ask', { history: JSON.stringify(payload) })
      .then(function (res) {
        wait.remove();
        if (!res.ok) {
          history.pop(); save();
          var err = document.createElement('div');
          err.className = 'as-msg ai';
          err.innerHTML = '<div class="ai-error"></div>';
          err.firstChild.textContent = res.error || 'Не получилось';
          feed.appendChild(err);
          input.value = text; grow();
          return;
        }
        history.push({ role: 'assistant', content: res.text, sources: res.sources || [] });
        save();
        bubble('assistant', res.text, res.sources);
      })
      .catch(function (e) {
        wait.remove();
        history.pop(); save();
        input.value = text; grow();
        toast(e.message || 'Нет связи с сервером', 'err');
      })
      .finally(function () { busy = false; form.classList.remove('busy'); scrollDown(); input.focus(); });
  }

  function grow() { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 200) + 'px'; }
  input.addEventListener('input', grow);
  input.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(input.value); }
  });
  form.addEventListener('submit', function (e) { e.preventDefault(); send(input.value); });

  document.addEventListener('click', function (e) {
    var q = e.target.closest && e.target.closest('[data-as-q]');
    if (q) {
      var text = q.getAttribute('data-as-q');
      if (/:\s*$/.test(text)) { input.value = text; grow(); input.focus(); input.setSelectionRange(text.length, text.length); }
      else send(text);
      return;
    }
    if (e.target.closest && e.target.closest('[data-as-reset]')) {
      history = []; save();
      feed.querySelectorAll('.as-msg').forEach(function (n) { n.remove(); });
      if (hello) hello.hidden = false;
      input.focus();
    }
  });
  input.focus();
})();
