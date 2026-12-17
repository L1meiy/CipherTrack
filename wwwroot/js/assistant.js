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

  history.forEach(function (h) { bubble(h.role, h.content, h.sources); });
  if (history.length) setTimeout(scrollDown, 50);

  function send(text) {
    text = (text || '').trim();
    if (!text || busy) return;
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
