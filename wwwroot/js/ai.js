// ИИ на любой странице: окно с ответом («Кратко», «Вывод ИИ»), безопасная разметка, черновик задачи из сообщения.
(function () {
  'use strict';
  if (window.CTAi) return;

  function token() {
    var i = document.querySelector('input[name="__RequestVerificationToken"]');
    return i ? i.value : '';
  }
  function post(url, data) {
    var body = new URLSearchParams();
    body.append('__RequestVerificationToken', token());
    Object.keys(data || {}).forEach(function (k) { body.append(k, data[k]); });
    return fetch(url, { method: 'POST', body: body, headers: { 'X-Requested-With': 'fetch' }, credentials: 'same-origin' })
      .then(function (r) {
        if (r.status === 400) throw new Error('Страница устарела — обновите её и попробуйте снова');
        if (!r.ok) throw new Error('Сервер не ответил — попробуйте ещё раз');
        return r.json();
      });
  }
  function toast(t, k) { if (window.CT && CT.toast) CT.toast(t, k); }

  function esc(s) {
    return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  }
  // Небольшой Markdown: заголовки ###, списки «- » и «1. », **жирный**, `код`, ссылки на источники [1].
  function inline(s) {
    return esc(s)
      .replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>')
      .replace(/`([^`]+)`/g, '<code>$1</code>')
      .replace(/\[(\d{1,2})\]/g, '<sup class="ai-ref" data-ref="$1">$1</sup>');
  }
  function md(text) {
    var lines = String(text || '').replace(/\r/g, '').split('\n');
    var html = [], list = null, para = [];
    function flushPara() { if (para.length) { html.push('<p>' + para.map(inline).join('<br>') + '</p>'); para = []; } }
    function flushList() { if (list) { html.push('</' + list + '>'); list = null; } }
    lines.forEach(function (raw) {
      var line = raw.trim();
      var h = /^#{1,4}\s+(.*)$/.exec(line);
      var ul = /^[-*•]\s+(.*)$/.exec(line);
      var ol = /^\d+[.)]\s+(.*)$/.exec(line);
      if (!line) { flushPara(); flushList(); return; }
      if (h) { flushPara(); flushList(); html.push('<h4>' + inline(h[1].replace(/\*\*/g, '')) + '</h4>'); return; }
      if (ul || ol) {
        flushPara();
        var kind = ul ? 'ul' : 'ol';
        if (list !== kind) { flushList(); html.push('<' + kind + '>'); list = kind; }
        html.push('<li>' + inline((ul || ol)[1]) + '</li>');
        return;
      }
      flushList();
      para.push(line);
    });
    flushPara(); flushList();
    return html.join('');
  }

  // ---------- окно с ответом ----------
  var ov = null;
  function ensurePanel() {
    if (ov) return ov;
    ov = document.createElement('div');
    ov.className = 'modal-ov';
    ov.id = 'ai-panel';
    ov.innerHTML =
      '<div class="modal ai-modal" role="dialog" aria-modal="true" aria-labelledby="ai-panel-title">' +
      '<div class="modal-head"><div class="modal-title" id="ai-panel-title"></div>' +
      '<button class="modal-x" type="button" data-modal-close aria-label="Закрыть"><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18 6 6 18"/><path d="m6 6 12 12"/></svg></button></div>' +
      '<div class="ai-body" aria-live="polite"></div>' +
      '<div class="modal-foot"><span class="ai-note">Ответ составлен ИИ — проверяйте важное.</span>' +
      '<button class="btn" type="button" data-ai-copy>Копировать</button><button class="btn primary" type="button" data-modal-close>Готово</button></div>' +
      '</div>';
    document.body.appendChild(ov);
    ov.addEventListener('mousedown', function (e) { if (e.target === ov && window.CT) CT.closeModal(ov); });
    ov.querySelector('[data-ai-copy]').addEventListener('click', function () {
      var t = ov._text || '';
      if (!t) return;
      if (window.CT && CT.copy) CT.copy(t).then(function () { toast('Скопировано', 'ok'); });
    });
    return ov;
  }
  function loading() {
    return '<div class="ai-loading"><span class="ai-spark"></span><div><b>ИИ читает и думает…</b><small>Обычно 5–20 секунд</small></div></div>' +
      '<div class="ai-skel"><i></i><i></i><i style="width:70%"></i><i style="width:85%"></i></div>';
  }
  /** Показать окно: title — заголовок, run — функция, возвращающая промис {ok, text, error}. */
  function panel(title, run) {
    var p = ensurePanel();
    var body = p.querySelector('.ai-body');
    p.querySelector('#ai-panel-title').textContent = title;
    p._text = '';
    body.innerHTML = loading();
    if (window.CT && CT.openModal) CT.openModal('ai-panel');
    var my = p._req = {};
    run().then(function (res) {
      if (p._req !== my) return;
      if (!res || !res.ok) { body.innerHTML = '<div class="ai-error">' + esc((res && res.error) || 'Не получилось') + '</div>'; return; }
      p._text = res.text;
      body.innerHTML = '<div class="ai-md">' + md(res.text) + '</div>';
    }).catch(function (e) {
      if (p._req !== my) return;
      body.innerHTML = '<div class="ai-error">' + esc(e.message || 'Нет связи с сервером') + '</div>';
    });
  }

  // ---------- кнопки на страницах ----------
  document.addEventListener('click', function (e) {
    if (e.target.closest('[data-ai-missed]')) {
      const period = document.getElementById('missed-hours');
      const range = period.value === 'visit' ? {sinceMs:period.selectedOptions[0].dataset.visit} : {hours:period.value};
      panel('Что я пропустил?', () => post('/Ai/CatchUp', range));
      return;
    }
    if (e.target.closest('[data-ai-day]')) {
      panel('План на сегодня', () => post('/Ai/DayPlan'));
      return;
    }
    const doc = e.target.closest('[data-ai-document]');
    if (doc) {
      const dialog = document.createElement('dialog');
      dialog.className = 'ct-prefs';
      dialog.innerHTML = '<form method="dialog" data-no-draft><header><strong></strong></header>' +
        '<textarea class="fi" maxlength="1200" required aria-label="Вопрос по документу" placeholder="Какие сроки указаны в документе?"></textarea>' +
        '<div class="ct-tools"><button type="button" class="btn">Отмена</button><button class="btn primary">Спросить ИИ</button></div>' +
        '<small>Вопрос и выбранные фрагменты текста будут отправлены провайдеру ИИ. Анализируются первые 500 000 символов, у PDF до 120 страниц.</small></form>';
      dialog.querySelector('strong').textContent = doc.dataset.name;
      dialog.querySelector('button').onclick = () => dialog.close();
      dialog.onclose = () => dialog.remove();
      dialog.querySelector('form').onsubmit = ev => {
        ev.preventDefault();
        const question = dialog.querySelector('textarea').value;
        if (!question.trim()) return;
        dialog.close();
        panel(doc.dataset.name, () => post('/Ai/Document', {id:doc.dataset.aiDocument, question}));
      };
      document.body.append(dialog);
      dialog.showModal();
      return;
    }
    var sum = e.target.closest && e.target.closest('[data-ai-summary]');
    if (sum) {
      e.preventDefault();
      var id = sum.getAttribute('data-ai-summary');
      panel('Кратко: #' + (sum.getAttribute('data-ai-name') || ''), function () { return post('/Ai/Summarize', { channelId: id, threadId: sum.dataset.thread || 0 }); });
      return;
    }
    var rep = e.target.closest && e.target.closest('[data-ai-report]');
    if (rep) {
      e.preventDefault();
      var period = rep.getAttribute('data-ai-report') || 'week';
      panel('Вывод ИИ по аналитике', function () { return post('/Ai/Report', { period: period }); });
    }
  });

  /** Черновик задачи из сообщения: ИИ формулирует название, описание, срок и шаги; окно откроется на доске задач. */
  function taskDraft(messageId) {
    toast('ИИ готовит задачу…');
    return post('/Ai/TaskDraft', { messageId: messageId }).then(function (res) {
      if (!res.ok) { toast(res.error || 'Не получилось', 'err'); return; }
      try {
        sessionStorage.setItem('ct-task-draft', JSON.stringify({
          title: res.title, desc: res.desc, priority: res.priority, due: res.due,
          checklist: (res.checklist || []).map(function (t) { return { t: t, d: false }; })
        }));
      } catch (err) { /* приватный режим */ }
      location.href = '/Tasks/Index#new';
    }).catch(function (e) { toast(e.message || 'Нет связи с сервером', 'err'); });
  }

  window.CTAi = { post: post, md: md, esc: esc, panel: panel, taskDraft: taskDraft };
})();
