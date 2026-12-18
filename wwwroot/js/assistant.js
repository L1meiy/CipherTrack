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

  // ===== Действия: отделы, роли, задачи, проекты. ИИ составляет план — человек проверяет и выполняет =====
  var VERB_RE = /(созда|добав|удали|убер|переимен|назнач|постав|перевед|перемест|перенес|распредел|выда|сним|измени|поменя|отмет|закр|заверш|сделай|верни|раздай|включи|исключи|объедин|раскида|настрой|заведи|оформи|передай)/i;
  var OBJ_RE = /(отдел|подраздел|рол[ьиейяю]|прав[ао]?\b|прав\b|задач|проект|руководител|сотрудник|участник|новичк|исполнител|команд)/i;
  var MULTI_RE = /(отдел|рол[ьиейяю]|проект|задачи\b|задач\b|кажд|всем|нескольк)/i;
  var AREAS = [['/Departments/', 'Отделы', '/Departments/Index'], ['/Roles/', 'Роли', '/Roles/Index?tab=members'], ['/Tasks/', 'Задачи', '/Tasks/Index']];

  function errorRow(text) {
    var err = document.createElement('div');
    err.className = 'as-msg ai';
    err.innerHTML = '<div class="ai-error"></div>';
    err.firstChild.textContent = text || 'Не получилось';
    feed.appendChild(err);
  }

  function act(text) {
    var handedOff = false;
    busy = true;
    form.classList.add('busy');
    history.push({ role: 'user', content: text });
    save();
    bubble('user', text);
    input.value = ''; grow();
    var wait = thinking();
    scrollDown();
    var payload = history.slice(-10).map(function (h) { return { role: h.role, content: h.content }; });
    CTAi.post('/Ai/Act', { history: JSON.stringify(payload) })
      .then(function (res) {
        wait.remove();
        if (!res.ok) { history.pop(); save(); errorRow(res.error); input.value = text; grow(); return; }
        if (res.kind === 'chat') { history.pop(); save(); if (feed.lastChild) feed.lastChild.remove(); handedOff = true; busy = false; form.classList.remove('busy'); ask(text); return; }
        if (res.kind === 'question') {
          var q = { role: 'assistant', content: 'Вопрос: ' + res.text, act: 'question', options: res.options || [] };
          history.push(q); save(); questionRow(q);
          return;
        }
        var entry = {
          role: 'assistant',
          content: 'План: ' + (res.summary || '') + '\n' + res.steps.map(function (s) { return '- ' + s.label; }).join('\n'),
          act: 'plan', plan: { summary: res.summary || '', notes: res.notes || [], steps: res.steps }, results: null
        };
        history.push(entry); save(); planCard(entry);
      })
      .catch(function (e) {
        wait.remove(); history.pop(); save();
        input.value = text; grow();
        toast(e.message || 'Нет связи с сервером', 'err');
      })
      .finally(function () { if (!handedOff) { busy = false; form.classList.remove('busy'); } scrollDown(); });
  }

  function questionRow(q) {
    var row = bubble('assistant', q.content.replace(/^Вопрос:\s*/, ''));
    if (q.options && q.options.length) {
      var box = document.createElement('div');
      box.className = 'as-opts';
      q.options.forEach(function (o) {
        var b = document.createElement('button');
        b.type = 'button'; b.className = 'as-opt'; b.textContent = o;
        b.addEventListener('click', function () { if (!busy) { box.remove(); send(o); } });
        box.appendChild(b);
      });
      row.appendChild(box);
    }
    return row;
  }

  function planCard(entry) {
    if (hello) hello.hidden = true;
    var plan = entry.plan, steps = plan.steps;
    var row = document.createElement('div');
    row.className = 'as-msg ai';
    var card = document.createElement('div');
    card.className = 'as-bubble as-plan';
    card.innerHTML =
      '<div class="as-task-head"><span class="as-task-tag">План действий</span><span class="as-task-hint">Проверьте и нажмите «Выполнить»</span></div>' +
      (plan.summary ? '<p class="as-plan-sum"></p>' : '') +
      '<ol class="as-plan-steps"></ol>' +
      (plan.notes && plan.notes.length ? '<ul class="as-plan-notes"></ul>' : '') +
      '<div class="as-task-foot"><span class="as-plan-res" hidden></span>' +
        '<button type="button" class="btn sm ghost" data-act="cancel">Отмена</button>' +
        '<button type="button" class="btn primary sm" data-act="run">Выполнить</button></div>';
    if (plan.summary) card.querySelector('.as-plan-sum').textContent = plan.summary;
    if (plan.notes && plan.notes.length) {
      var nl = card.querySelector('.as-plan-notes');
      plan.notes.forEach(function (n) { var li = document.createElement('li'); li.textContent = n; nl.appendChild(li); });
    }
    var ol = card.querySelector('.as-plan-steps');
    var boxes = steps.map(function (s, i) {
      var li = document.createElement('li');
      li.className = 'as-step' + (s.danger ? ' danger' : '') + (s.blocked ? ' blocked' : '');
      var lab = document.createElement('label');
      var cb = document.createElement('input');
      cb.type = 'checkbox'; cb.checked = !s.blocked; cb.disabled = !!s.blocked;
      var txt = document.createElement('span'); txt.className = 'as-step-txt'; txt.textContent = s.label;
      var st = document.createElement('span'); st.className = 'as-step-st';
      if (s.blocked) st.textContent = 'нет прав: ' + s.blocked;
      lab.appendChild(cb); lab.appendChild(txt);
      li.appendChild(lab); li.appendChild(st);
      ol.appendChild(li);
      return { li: li, cb: cb, st: st };
    });
    row.appendChild(card);
    feed.appendChild(row);

    var runBtn = card.querySelector('[data-act="run"]'), cancelBtn = card.querySelector('[data-act="cancel"]');
    var resBox = card.querySelector('.as-plan-res');

    function finish(results) {
      boxes.forEach(function (b, i) {
        var r = results[i];
        b.cb.disabled = true;
        b.li.classList.remove('run');
        if (!r) return;
        b.li.classList.add(r.ok ? 'ok' : r.skip ? 'skip' : 'bad');
        b.st.textContent = r.ok ? '✓ ' + (r.msg || 'готово') : (r.skip ? (steps[i].blocked ? 'нет прав: ' + steps[i].blocked : 'пропущено') : '✗ ' + (r.msg || 'ошибка'));
        if (r.skip) b.cb.checked = false;
      });
      var done = results.filter(function (r) { return r && r.ok; }).length;
      var total = results.filter(function (r) { return r && !r.skip; }).length;
      resBox.hidden = false;
      resBox.textContent = 'Выполнено: ' + done + ' из ' + total;
      runBtn.remove(); cancelBtn.remove();
      var foot = card.querySelector('.as-task-foot');
      AREAS.forEach(function (a) {
        if (!steps.some(function (s, i) { return results[i] && results[i].ok && s.url.indexOf(a[0]) === 0; })) return;
        var link = document.createElement('a');
        link.className = 'btn sm'; link.href = a[2]; link.textContent = 'Открыть: ' + a[1];
        foot.appendChild(link);
      });
    }
    if (entry.results) { finish(entry.results); return row; }

    cancelBtn.addEventListener('click', function () {
      var i = history.indexOf(entry);
      if (i >= 0) history.splice(i, 1);
      save(); row.remove();
      toast('План отменён', 'ok');
    });

    runBtn.addEventListener('click', function () {
      if (busy) return;
      var chosen = boxes.filter(function (b) { return b.cb.checked; }).length;
      if (!chosen) { toast('Отметьте хотя бы один шаг', 'err'); return; }
      var danger = steps.some(function (s, i) { return s.danger && boxes[i].cb.checked; });
      if (danger && !window.confirm('В плане есть удаление. Выполнить?')) return;
      busy = true; form.classList.add('busy');
      runBtn.disabled = true; cancelBtn.disabled = true; runBtn.textContent = 'Выполняю…';
      boxes.forEach(function (b) { b.cb.disabled = true; });
      var results = new Array(steps.length), ids = {};
      var i = 0;
      function next() {
        if (i >= steps.length) {
          entry.results = results;
          var okCount = results.filter(function (r) { return r && r.ok; }).length;
          entry.content += '\nВыполнено шагов: ' + okCount;
          save(); finish(results);
          busy = false; form.classList.remove('busy');
          toast(okCount ? 'Готово' : 'Ничего не выполнено', okCount ? 'ok' : 'err');
          return;
        }
        var idx = i++, s = steps[idx], b = boxes[idx];
        if (!b.cb.checked) { results[idx] = { skip: true }; next(); return; }
        var params = {}, missing = false;
        Object.keys(s.params).forEach(function (k) {
          var v = s.params[k];
          if (/^@\d+$/.test(v)) { var ref = +v.slice(1); if (ids[ref] == null) missing = true; else v = String(ids[ref]); }
          params[k] = v;
        });
        if (missing) { results[idx] = { ok: false, msg: 'не выполнен шаг, от которого он зависит' }; next(); return; }
        b.li.classList.add('run'); b.st.textContent = 'выполняю…';
        CTAi.post(s.url, params)
          .then(function (res) {
            if (res && res.ok) { if (res.id != null) ids[idx] = res.id; results[idx] = { ok: true, msg: res.message || '' }; }
            else results[idx] = { ok: false, msg: (res && res.error) || 'ошибка' };
          })
          .catch(function (e) { results[idx] = { ok: false, msg: e.message || 'нет связи' }; })
          .finally(function () {
            var r = results[idx];
            b.li.classList.remove('run'); b.li.classList.add(r.ok ? 'ok' : 'bad');
            b.st.textContent = r.ok ? '✓' : '✗ ' + r.msg;
            next();
          });
      }
      next();
    });
    return row;
  }

  history.forEach(function (h) { if (h.task) taskCard(h); else if (h.act === 'plan') planCard(h); else if (h.act === 'question') questionRow(h); else bubble(h.role, h.content, h.sources); });
  if (history.length) setTimeout(scrollDown, 50);

  function send(text) {
    text = (text || '').trim();
    if (!text || busy) return;
    if (orgAi) {
      var last = history[history.length - 1];
      var followUp = last && last.act === 'question';
      var head = text.split(/задач/i)[0];
      if (!followUp && TASK_RE.test(text) && !MULTI_RE.test(head) && !MULTI_RE.test(text.replace(/^[^,.;]*?задач[уа]/i, ''))) { planTask(text); return; }
      if (followUp || (VERB_RE.test(text) && OBJ_RE.test(text))) { act(text); return; }
    }
    ask(text);
  }

  function ask(text) {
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
