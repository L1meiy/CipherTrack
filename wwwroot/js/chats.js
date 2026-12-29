// CipherTrack — чаты в реальном времени (SignalR).
(function () {
  'use strict';

  // Одно соединение с сервером на всё время жизни страницы: при переключении канала
  // страница не перезагружается — меняется только содержимое чата (см. «мягкое переключение» внизу).
  var hub = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/chat')
    .withAutomaticReconnect([0, 1000, 3000, 5000, 10000, 20000])
    .build();
  var hooks = {}, retryTimer;
  // Соединение общее. Пока идёт start(), пользователь уже мог выбрать другой канал.
  function connect() {
    clearTimeout(retryTimer);
    if (hub.state === signalR.HubConnectionState.Connected) hooks.reconnected();
    else if (hub.state === signalR.HubConnectionState.Disconnected) {
      hub.start().then(function () { hooks.reconnected(); }).catch(retry);
    }
  }
  function retry() {
    hooks.closed();
    clearTimeout(retryTimer);
    retryTimer = setTimeout(connect, 5000);
  }
  hub.onreconnecting(function () { if (hooks.reconnecting) hooks.reconnecting(); });
  hub.onreconnected(function () { if (hooks.reconnected) hooks.reconnected(); });
  hub.onclose(retry);
  // Приложение для Windows вызывает это, когда окно снова активно: если связь пропала, подключаемся сразу.
  window.onAppResume = () => hooks.resume?.();
  window.addEventListener('focus',window.onAppResume);
  window.addEventListener('online',window.onAppResume);
  const logoutStamp = lsGet('ct-logout');
  function checkLogout() {
    if (lsGet('ct-logout') === logoutStamp) return false;
    document.dispatchEvent(new Event('ct:chat-logout'));
    document.body.hidden = true;
    location.replace('/Auth/Login');
    return true;
  }
  window.addEventListener('storage',e => { if (e.key === 'ct-logout') checkLogout(); });
  window.addEventListener('pageshow',e => { if (e.persisted && !checkLogout()) window.onAppResume(); });
  document.addEventListener('visibilitychange',window.onAppResume);

  function lsGet(k) { try { return localStorage.getItem(k) || ''; } catch (e) { return ''; } }
  function lsSet(k, v) { try { if (v) localStorage.setItem(k, v); else localStorage.removeItem(k); } catch (e) { /* приватный режим */ } }

  // Форматирование времени выполняется для каждой строки переписки.
  var timeFormat = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });
  var dateFormat = new Intl.DateTimeFormat('ru-RU', { day: '2-digit', month: '2-digit' });
  var dayFormat = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long' });
  var yearFormat = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' });

  function boot() {
  var ctl = new AbortController(), hubHandlers = [], timers = [], cleanups = [];
  function onDoc(type, fn) { document.addEventListener(type, fn, { signal: ctl.signal }); }
  function hubOn(name, fn) { hub.on(name, fn); hubHandlers.push([name, fn]); }


  var data = currentData;
  var me = data.me;
  var channel = data.channel;
  var members = data.members;
  var memberById = {};
  // Статус присутствия: online / dnd / offline (свой — ещё и invisible).
  var PRESENCE_TEXT = { online: 'в сети', idle: 'отошёл', dnd: 'не беспокоить', invisible: 'невидимка', offline: 'не в сети' };
  function setPresence(m, status) {
    if (m.id === me.id) status = me.presence || 'online';
    m.presence = PRESENCE_TEXT[status] ? status : 'offline';
    m.online = m.presence !== 'offline';
  }
  members.forEach(function (m) { memberById[m.id] = m; setPresence(m, m.presence); });

  members.filter(m => m.status && m.expires).forEach(m => {
    timers.push(setTimeout(() => {
      m.status = '';
      if (profileUserId === m.id) $('pfStatus').hidden = true;
      if (channel && channel.otherId === m.id) renderPerson();
      renderMembers();
    }, Math.max(0, m.expires - Date.now())));
  });

  // @Имя в тексте — подсветка упоминаний участников организации.
  function escRe(s) { return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'); }
  var mentionRe = null;
  (function () {
    var names = members.map(function (m) { return m.name; }).filter(Boolean).sort(function (x, y) { return y.length - x.length; });
    if (names.length) mentionRe = new RegExp('@(' + names.map(escRe).join('|') + ')(?![0-9A-Za-zА-Яа-яЁё_])', 'g');
  })();
  var memberByName = {};
  members.forEach(function (m) { if (!memberByName[m.name]) memberByName[m.name] = m; });
  function mentionsMe(text) { return !!(me.name && text && text.indexOf('@' + me.name) !== -1); }

  var $ = function (id) { return document.getElementById(id); };
  var msgsEl = $('msgs');
  var messages = data.messages.slice();
  var GROUP_GAP_MS = 5 * 60 * 1000;
  var EMOJIS = data.emojis; // список задаёт сервер: он же проверяет реакции

  var reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  // Иконки в стиле Lucide (постоянные строки, без пользовательских данных).
  var ICONS = {
    file: '<path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/>',
    download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><path d="m7 10 5 5 5-5"/><path d="M12 15V3"/>',
    play: '<path d="M7 4.5v15a1 1 0 0 0 1.5.86l12-7.5a1 1 0 0 0 0-1.72l-12-7.5A1 1 0 0 0 7 4.5Z" fill="currentColor"/>',
    pause: '<rect x="6" y="4" width="4" height="16" rx="1" fill="currentColor"/><rect x="14" y="4" width="4" height="16" rx="1" fill="currentColor"/>',
    back: '<path d="m15 18-6-6 6-6"/>',
    copy: '<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>',
    pin: '<path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>',
    trash: '<path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/>',
    smile: '<circle cx="12" cy="12" r="10"/><path d="M8 14s1.5 2 4 2 4-2 4-2"/><path d="M9 9h.01"/><path d="M15 9h.01"/>',
    edit: '<path d="M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497z"/><path d="m15 5 4 4"/>',
    x: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
    message: '<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>',
    reply: '<polyline points="9 17 4 12 9 7"/><path d="M20 18v-2a4 4 0 0 0-4-4H4"/>',
    chevron: '<path d="m9 18 6-6-6-6"/>',
    image: '<rect width="18" height="18" x="3" y="3" rx="2" ry="2"/><circle cx="9" cy="9" r="2"/><path d="m21 15-3.09-3.09a2 2 0 0 0-2.82 0L6 21"/>',
    wave: '<path d="M18 11V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2"/><path d="M14 10V4a2 2 0 0 0-2-2a2 2 0 0 0-2 2v2"/><path d="M10 10.5V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2v8"/><path d="M18 8a2 2 0 1 1 4 0v6a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15"/>'
  };
  function icon(name, size) {
    var s = size || 16;
    var span = document.createElement('span');
    span.className = 'ico-wrap';
    span.innerHTML = '<svg class="ico" width="' + s + '" height="' + s + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (ICONS[name] || '') + '</svg>';
    return span.firstChild;
  }

  // ---------- утилиты ----------

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  function colorFromName(name) {
    var h = 0;
    for (var i = 0; i < name.length; i++) h = (h * 31 + name.charCodeAt(i)) % 360;
    return 'hsl(' + h + ',55%,45%)';
  }

  function isSafeImage(url) {
    return typeof url === 'string' && (url.indexOf('/') === 0 && url.indexOf('//') !== 0 || /^https:\/\//i.test(url));
  }

  // Заполняет .av: картинка, если есть безопасная ссылка, иначе первая буква имени.
  function fillAvatar(node, url, name) {
    node.textContent = '';
    name = name || '?';
    if (isSafeImage(url)) {
      var img = new Image();
      img.alt = '';
      img.loading = 'lazy';
      img.src = url;
      img.onerror = function () { node.textContent = name.charAt(0).toUpperCase(); node.style.background = colorFromName(name); };
      node.appendChild(img);
    } else {
      node.textContent = name.charAt(0).toUpperCase();
      node.style.background = colorFromName(name);
    }
  }

  // Текст сообщения: ссылки становятся кликабельными, всё остальное — только как текст.
  function renderText(container, text) {
    var re = /(https?:\/\/[^\s<]+)/g, last = 0, m;
    while ((m = re.exec(text))) {
      if (m.index > last) withMentions(container, text.slice(last, m.index));
      var a = el('a', null, m[0]);
      a.href = m[0]; a.target = '_blank'; a.rel = 'noopener noreferrer';
      container.appendChild(a);
      last = m.index + m[0].length;
    }
    if (last < text.length) withMentions(container, text.slice(last));
  }
  function orgEmoji(code) {
    const img = el('img', 'ct-emoji');
    img.src = '/Orgs/Image/' + data.emoji[code.slice(1,-1)];
    img.alt = img.title = code;
    return img;
  }
  function withMentions(container, s) {
    for (const part of s.split(/(:[a-z0-9_]{2,24}:)/g)) {
      if (part.startsWith(':') && part.endsWith(':') && Object.hasOwn(data.emoji, part.slice(1,-1)))
        container.appendChild(orgEmoji(part));
      else if (part) renderMentions(container, part);
    }
  }
  function renderMentions(container, s) {
    if (!mentionRe || s.indexOf('@') === -1) { container.appendChild(document.createTextNode(s)); return; }
    mentionRe.lastIndex = 0;
    var last = 0, mm;
    while ((mm = mentionRe.exec(s))) {
      if (mm.index > last) container.appendChild(document.createTextNode(s.slice(last, mm.index)));
      var who = memberByName[mm[1]];
      var tag = el('span', 'mention-tag' + (who && who.id === me.id ? ' me' : ''), mm[0]);
      if (who) tag.dataset.user = who.id;
      container.appendChild(tag);
      last = mm.index + mm[0].length;
    }
    if (last < s.length) container.appendChild(document.createTextNode(s.slice(last)));
  }

  function dayLabel(d) {
    var today = new Date(); today.setHours(0, 0, 0, 0);
    var that = new Date(d); that.setHours(0, 0, 0, 0);
    var diff = Math.round((today - that) / 86400000);
    if (diff === 0) return 'Сегодня';
    if (diff === 1) return 'Вчера';
    return (that.getFullYear() === today.getFullYear() ? dayFormat : yearFormat).format(that);
  }

  // Разделитель дня: «Сегодня, 17 декабря», «Вчера, 16 декабря», «3 марта 2025».
  function dayTitle(d) {
    var label = dayLabel(d);
    var full = dayFormat.format(d);
    return label === 'Сегодня' || label === 'Вчера' ? label + ', ' + full : label;
  }
  function plural(n, one, few, many) { var a = n % 10, b = n % 100; return a === 1 && b !== 11 ? one : a >= 2 && a <= 4 && (b < 10 || b >= 20) ? few : many; }

  function hhmm(d) { return timeFormat.format(d); }
  // Время сообщения по часам этого компьютера (сервер присылает время со смещением).
  function msgTime(m) {
    var d = new Date(m.createdAt);
    if (isNaN(d)) return m.time;
    return dateFormat.format(d) + ' ' + hhmm(d);
  }

  function fmtSize(b) {
    if (b >= 1024 * 1024) return (b / 1024 / 1024).toFixed(1).replace('.', ',') + ' МБ';
    return Math.max(1, Math.round(b / 1024)) + ' КБ';
  }
  function fmtDur(s) { s = Math.max(0, Math.round(s || 0)); return Math.floor(s / 60) + ':' + ('0' + (s % 60)).slice(-2); }
  // Короткое описание сообщения без текста — для закрепов и уведомлений.
  function preview(m) {
    if (m.text) return m.text;
    if (m.image) return 'Фото';
    if (m.fileKind === 'voice') return '🎤 Голосовое сообщение';
    if (m.fileKind === 'file') return '📎 ' + m.fileName;
    return '';
  }

  // Файл в сообщении: карточка с именем и размером, нажатие скачивает.
  function buildFile(m) {
    var a = el('a', 'msg-file');
    a.href = m.file + '?n=' + encodeURIComponent(m.fileName);
    a.setAttribute('download', m.fileName);
    var ext = (m.fileName.match(/\.([a-z0-9]{1,5})$/i) || [])[1] || '';
    var ico = el('span', 'msg-file-ico'); ico.appendChild(icon('file', 20));
    if (ext) ico.appendChild(el('b', null, ext.toUpperCase()));
    a.appendChild(ico);
    var info = el('span', 'msg-file-info');
    info.appendChild(el('span', 'msg-file-name', m.fileName));
    info.appendChild(el('span', 'msg-file-size', fmtSize(m.fileSize)));
    a.appendChild(info);
    var dl = el('span', 'msg-file-dl'); dl.appendChild(icon('download', 18)); a.appendChild(dl);
    return a;
  }

  // Голосовое: кнопка, «волна» (рисунок постоянный для сообщения), время и скорость. Звук грузится только по нажатию.
  var playing = null;
  function stopPlaying() { if (playing) { playing.audio.pause(); playing = null; } }
  cleanups.push(stopPlaying);
  function buildVoice(m) {
    var box = el('div', 'msg-voice' + (m.userId === me.id ? ' mine' : ''));
    var btn = el('button', 'voice-play'); btn.type = 'button'; btn.setAttribute('aria-label', 'Слушать голосовое');
    btn.appendChild(icon('play', 16));
    var bars = el('div', 'voice-bars'), N = 36, seed = m.id * 9301 + 49297;
    for (var i = 0; i < N; i++) {
      seed = (seed * 9301 + 49297) % 233280;
      var h = 0.25 + 0.75 * Math.abs(Math.sin(i / 3.1 + m.id)) * (0.55 + 0.45 * seed / 233280);
      var bar = el('i'); bar.style.height = Math.round(h * 100) + '%'; bars.appendChild(bar);
    }
    var time = el('span', 'voice-time', fmtDur(m.duration));
    var speed = el('button', 'voice-speed', '1×'); speed.type = 'button'; speed.title = 'Скорость';
    box.appendChild(btn); box.appendChild(bars); box.appendChild(time); box.appendChild(speed);

    var audio = null, rate = 1;
    function paint() {
      var d = audio && isFinite(audio.duration) && audio.duration > 0 ? audio.duration : m.duration || 1;
      var p = audio ? audio.currentTime / d : 0;
      var lit = Math.round(p * N);
      for (var k = 0; k < N; k++) bars.children[k].classList.toggle('on', k < lit);
      time.textContent = audio && audio.currentTime > 0 ? fmtDur(audio.currentTime) : fmtDur(m.duration);
    }
    function setIcon(on) { btn.replaceChildren(icon(on ? 'pause' : 'play', 16)); btn.setAttribute('aria-label', on ? 'Пауза' : 'Слушать голосовое'); box.classList.toggle('playing', on); }
    function ensure() {
      if (audio) return audio;
      audio = new Audio(m.file); audio.preload = 'auto'; audio.playbackRate = rate;
      audio.addEventListener('timeupdate', paint);
      audio.addEventListener('ended', function () { setIcon(false); audio.currentTime = 0; paint(); if (playing && playing.audio === audio) playing = null; });
      audio.addEventListener('pause', function () { setIcon(false); });
      audio.addEventListener('play', function () { setIcon(true); });
      audio.addEventListener('error', function () { setIcon(false); toast('Не удалось воспроизвести голосовое'); });
      return audio;
    }
    btn.addEventListener('click', function () {
      var a = ensure();
      if (!a.paused) { a.pause(); return; }
      if (playing && playing.audio !== a) playing.audio.pause();
      playing = { audio: a };
      a.play().catch(function () { setIcon(false); });
    });
    bars.addEventListener('click', function (e) {
      var a = ensure(), r = bars.getBoundingClientRect();
      var frac = Math.min(1, Math.max(0, (e.clientX - r.left) / r.width));
      var seek = function () { var d = isFinite(a.duration) && a.duration > 0 ? a.duration : m.duration; a.currentTime = frac * d; paint(); };
      if (a.readyState >= 1) seek(); else a.addEventListener('loadedmetadata', seek, { once: true });
    });
    speed.addEventListener('click', function () {
      rate = rate === 1 ? 1.5 : rate === 1.5 ? 2 : 1;
      speed.textContent = (rate === 1.5 ? '1,5' : rate) + '×';
      if (audio) audio.playbackRate = rate;
    });
    return box;
  }

  function canDelete(m) { return m.userId === me.id || data.canDeleteAny; }
  function canPin(m) { return m.userId === me.id || data.canPinAny; }

  function canEdit(m) { return m.userId === me.id && data.canWrite && m.fileKind !== 'voice' && !/^📞 /.test(m.text || ''); }

  // ---------- реакции ----------
  function emojiNode(code) {
    return code.charAt(0) === ':' && Object.hasOwn(data.emoji, code.slice(1, -1)) ? orgEmoji(code) : document.createTextNode(code);
  }
  function react(id, code) {
    if (!connected()) return toast('Нет связи с сервером');
    hub.invoke('React', id, code).then(function (ok) { if (!ok) toast('Не удалось поставить реакцию'); })
      .catch(function () { toast('Не удалось поставить реакцию'); });
  }
  function reactionBar(m) {
    if (!m.reactions || !m.reactions.length) return null;
    var box = el('div', 'msg-reacts');
    m.reactions.forEach(function (r) {
      var mine = r.users.indexOf(me.id) !== -1;
      var b = el('button', 'msg-react' + (mine ? ' mine' : ''));
      b.type = 'button';
      b.appendChild(emojiNode(r.emoji));
      b.appendChild(el('b', null, String(r.users.length)));
      var names = r.users.map(function (id) { return id === me.id ? 'Вы' : memberById[id] ? memberById[id].name : 'Бывший участник'; });
      b.title = names.slice(0, 12).join(', ') + (names.length > 12 ? ' и ещё ' + (names.length - 12) : '');
      b.setAttribute('aria-pressed', String(mine));
      b.setAttribute('aria-label', r.emoji + ' — ' + b.title);
      b.addEventListener('click', function () { react(m.id, r.emoji); });
      box.appendChild(b);
    });
    var more = el('button', 'msg-react add'); more.type = 'button'; more.title = 'Добавить реакцию'; more.setAttribute('aria-label', more.title);
    more.appendChild(icon('smile', 14));
    more.addEventListener('click', function (e) { e.stopPropagation(); openReactPicker(m.id, more.getBoundingClientRect()); });
    box.appendChild(more);
    return box;
  }
  var reactPop = null;
  function closeReactPicker() { if (reactPop) { reactPop.remove(); reactPop = null; } }
  function openReactPicker(id, at) {
    closeReactPicker();
    reactPop = el('div', 'emoji-pop react-pop');
    Object.keys(data.emoji).map(function (k) { return ':' + k + ':'; }).concat(EMOJIS).forEach(function (code) {
      var b = el('button'); b.type = 'button'; b.title = code;
      b.appendChild(emojiNode(code));
      b.addEventListener('click', function () { closeReactPicker(); react(id, code); });
      reactPop.appendChild(b);
    });
    document.body.appendChild(reactPop);
    var w = reactPop.offsetWidth, h = reactPop.offsetHeight;
    reactPop.style.left = Math.max(8, Math.min(at.left, window.innerWidth - w - 8)) + 'px';
    reactPop.style.top = Math.max(8, at.top - h - 6 >= 8 ? at.top - h - 6 : Math.min(at.bottom + 6, window.innerHeight - h - 8)) + 'px';
  }
  cleanups.push(closeReactPicker);
  onDoc('mousedown', function (e) { if (reactPop && !reactPop.contains(e.target)) closeReactPicker(); });
  onDoc('keydown', function (e) { if (e.key === 'Escape') closeReactPicker(); });

  // ---------- правка своего сообщения ----------
  var editing = null; // { id, inThread, text }
  function editBox(m) {
    var box = el('div', 'msg-edit');
    var ta = el('textarea'); ta.maxLength = 2000; ta.value = editing.text; ta.setAttribute('aria-label', 'Текст сообщения');
    var fit = function () { ta.style.height = 'auto'; ta.style.height = Math.min(ta.scrollHeight + 2, 240) + 'px'; };
    ta.addEventListener('input', function () { editing.text = ta.value; fit(); });
    ta.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); stopEdit(); }
      else if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); save(); }
    });
    var row = el('div', 'msg-edit-row');
    var ok = el('button', 'btn primary sm', 'Сохранить'), no = el('button', 'btn sm', 'Отмена');
    ok.type = no.type = 'button';
    no.addEventListener('click', stopEdit);
    ok.addEventListener('click', save);
    function save() {
      var text = ta.value.trim();
      if (text === (m.text || '')) { stopEdit(); return; }
      if (!connected()) return toast('Нет связи с сервером');
      ok.disabled = true;
      hub.invoke('EditMessage', m.id, text)
        .then(function (error) { if (error) { toast(error); ok.disabled = false; } else stopEdit(); })
        .catch(function () { toast('Не удалось сохранить — проверь соединение'); ok.disabled = false; });
    }
    row.appendChild(no); row.appendChild(ok);
    box.appendChild(ta); box.appendChild(row);
    requestAnimationFrame(function () { fit(); if (document.activeElement !== ta) { ta.focus(); ta.selectionStart = ta.selectionEnd = ta.value.length; } });
    return box;
  }
  function startEdit(m, inThread) {
    if (editing) stopEdit();
    editing = { id: m.id, inThread: !!inThread, text: m.text || '' };
    redraw(m.id);
  }
  function stopEdit() {
    if (!editing) return;
    var id = editing.id;
    editing = null;
    redraw(id);
    var back = input && window.innerWidth > 760 ? input : null;
    if (back) back.focus();
  }
  // Все копии сообщения на экране: в канале и в открытом треде.
  function copies(id) {
    var list = [messages.find(function (x) { return x.id === id; })];
    if (thread && thread.root) list.push(thread.root.id === id ? thread.root : null, thread.replies.find(function (x) { return x.id === id; }));
    return list.filter(Boolean);
  }
  function redraw(id) {
    var i = messages.findIndex(function (x) { return x.id === id; });
    var row = i >= 0 && msgsEl.querySelector('.msg[data-id="' + id + '"]');
    if (row) {
      var stick = nearBottom();
      row.replaceWith(buildMessage(messages[i], messages[i - 1]).lastChild);
      if (stick) scrollBottom(false);
    }
    if (thread && thread.root && (thread.id === id || thread.replies.some(function (x) { return x.id === id; }))) {
      var top = threadBody.scrollTop;
      renderThread();
      threadBody.scrollTop = Math.max(top, 0);
    }
  }

  function nearBottom() { return msgsEl && msgsEl.scrollHeight - msgsEl.scrollTop - msgsEl.clientHeight < 120; }
  function scrollBottom(smooth) {
    if (!msgsEl) return;
    if (smooth && !reduceMotion && msgsEl.scrollTo) msgsEl.scrollTo({ top: msgsEl.scrollHeight, behavior: 'smooth' });
    else msgsEl.scrollTop = msgsEl.scrollHeight;
  }

  // Уведомления через общий CT.toast (ui.js); запасной вариант — простой блок.
  function toast(text, kind) {
    if (window.CT && window.CT.toast) { window.CT.toast(text, kind || 'err'); return; }
    var t = el('div', 'ct-toast', text);
    t.style.cssText = 'position:fixed;left:50%;bottom:24px;transform:translateX(-50%);z-index:1000';
    document.body.appendChild(t);
    setTimeout(function () { t.remove(); }, 3200);
  }

  // ---------- сообщения ----------

  // Под сообщением с ответами: «3 ответа · 21:41» — открывает тред.
  function threadChip(m) {
    var b = el('button', 'msg-thread');
    b.type = 'button';
    b.appendChild(icon('message', 14));
    b.appendChild(el('b', null, m.replies + ' ' + plural(m.replies, 'ответ', 'ответа', 'ответов')));
    var last = m.lastReply ? new Date(m.lastReply) : null;
    if (last && !isNaN(last)) b.appendChild(el('span', null, dayLabel(last) === 'Сегодня' ? hhmm(last) : last.toLocaleDateString('ru-RU', { day: 'numeric', month: 'short' }) + ', ' + hhmm(last)));
    b.appendChild(el('i', null, 'Открыть тред'));
    b.addEventListener('click', function () { openThread(m.id); });
    return b;
  }
  function updateThreadChip(m) {
    var row = msgsEl && msgsEl.querySelector('.msg[data-id="' + m.id + '"]');
    if (!row) return;
    var body = row.querySelector('.msg-body'), old = row.querySelector('.msg-thread');
    if (m.replies > 0) { var chip = threadChip(m); if (old) old.replaceWith(chip); else body.appendChild(chip); }
    else if (old) old.remove();
  }

  // inThread — сообщение в панели треда: без закрепа, треда и группировки по дням.
  function buildMessage(m, prev, inThread) {
    var date = new Date(m.createdAt);
    var prevDate = prev ? new Date(prev.createdAt) : null;
    var newDay = !prevDate || prevDate.toDateString() !== date.toDateString();
    var grouped = !newDay && prev.userId === m.userId && date - prevDate < GROUP_GAP_MS;

    var frag = document.createDocumentFragment();
    if (newDay && !inThread) frag.appendChild(el('div', 'day', dayTitle(date)));

    var row = el('div', 'msg' + (grouped ? '' : ' first'));
    row.dataset.id = m.id;
    if (m.userId !== me.id && mentionsMe(m.text)) row.classList.add('mention');

    if (grouped) {
      row.appendChild(el('div', 'msg-gutter', hhmm(date)));
    } else {
      var av = el('span', 'av av-md');
      fillAvatar(av, m.avatar, m.name);
      av.style.cursor = 'pointer';
      av.addEventListener('click', function (e) { openProfile(m.userId, e); });
      row.appendChild(av);
    }

    var body = el('div', 'msg-body');
    if (!grouped) {
      var meta = el('div', 'msg-meta');
      var name = el('span', 'msg-name', m.name);
      if (m.nameStyle) name.classList.add('ns-' + m.nameStyle); else name.style.color = m.role ? m.roleColor : '';
      name.addEventListener('click', function (e) { openProfile(m.userId, e); });
      meta.appendChild(name);
      if (m.pro) meta.appendChild(el('span', 'pro-badge', 'PRO'));
      if (m.role) { var r = el('span', 'msg-role', m.role); r.style.color = m.roleColor; meta.appendChild(r); }
      meta.appendChild(el('span', 'msg-time', dayLabel(date) === 'Сегодня' ? hhmm(date) : msgTime(m)));
      body.appendChild(meta);
    }
    if (m.image) {
      var ph = el('a', 'msg-photo');
      ph.href = m.image;
      var img = el('img');
      img.src = m.image; img.alt = 'Фото'; img.loading = 'lazy'; img.decoding = 'async';
      img.addEventListener('load', function () { if (nearBottom()) scrollBottom(false); });
      ph.appendChild(img);
      ph.addEventListener('click', function (e) { e.preventDefault(); openPhoto(m.image); });
      body.appendChild(ph);
    }
    if (m.file && m.fileKind === 'voice') body.appendChild(buildVoice(m));
    else if (m.file) body.appendChild(buildFile(m));
    if (editing && editing.id === m.id && editing.inThread === !!inThread) body.appendChild(editBox(m));
    else if (m.text || (m.pinned && !inThread)) {
    var text = el('div', 'msg-text');
    if (/^📞 /.test(m.text || '')) {
      // Отметка о личном звонке: пропущенный, отклонённый или длительность.
      text.classList.add('msg-callog');
      if (/Пропущенный|отклонён/.test(m.text)) text.classList.add('missed');
      var ci = el('span', 'msg-callog-ico');
      ci.innerHTML = '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/></svg>';
      text.appendChild(ci);
      text.appendChild(el('span', null, m.text.slice(3)));
      if (!inThread && channel && channel.isDm) {
        var again = el('button', 'msg-callog-btn', 'Перезвонить');
        again.type = 'button';
        again.setAttribute('data-call-open', channel.id);
        text.appendChild(again);
      }
    } else renderText(text, m.text);
    if (m.edited) { var ed = el('span', 'msg-edited', 'изменено'); text.appendChild(ed); }
    if (m.pinned && !inThread) { var pin = el('span', 'msg-pin'); pin.appendChild(icon('pin', 12)); pin.title = 'Закреплено'; text.appendChild(pin); }
    body.appendChild(text);
    }
    var reacts = reactionBar(m);
    if (reacts) body.appendChild(reacts);
    if (!inThread && m.replies > 0) body.appendChild(threadChip(m));
    row.appendChild(body);

    // Панель действий скрыта до наведения, на телефоне вместо неё есть долгое нажатие.
    row.addEventListener('mouseenter', function () {
      var tools = el('div', 'msg-tools');
      tools.appendChild(toolButton('smile', 'Реакция', function (e) { openReactPicker(m.id, e.currentTarget.getBoundingClientRect()); }));
      if (!inThread) tools.appendChild(toolButton('reply', 'Ответить в треде', function () { openThread(m.id); }));
      if (canEdit(m)) tools.appendChild(toolButton('edit', 'Изменить', function () { startEdit(m, inThread); }));
      if (m.text) tools.appendChild(toolButton('copy', 'Копировать', function () { copyText(m.text); }));
      if (!inThread && canPin(m)) tools.appendChild(toolButton('pin', m.pinned ? 'Открепить' : 'Закрепить', function () { togglePin(m.id); }, m.pinned ? 'on' : ''));
      if (canDelete(m)) tools.appendChild(toolButton('trash', 'Удалить', function () { deleteMessage(m.id); }, 'danger'));
      row.appendChild(tools);
    }, { once: true });
    row.addEventListener('contextmenu', function (e) { e.preventDefault(); openMsgMenu(m, e, inThread); });
    // Телефон: долгое нажатие открывает то же меню (копировать, закрепить, удалить).
    var pressTimer = null;
    row.addEventListener('touchstart', function (e) {
      if (e.touches.length !== 1 || (e.target.closest && e.target.closest('a, button'))) return;
      var t = e.touches[0], at = { clientX: t.clientX, clientY: t.clientY };
      pressTimer = setTimeout(function () { pressTimer = null; if (navigator.vibrate) navigator.vibrate(12); openMsgMenu(m, at, inThread); }, 480);
    }, { passive: true });
    ['touchend', 'touchmove', 'touchcancel'].forEach(function (ev) { row.addEventListener(ev, function () { if (pressTimer) { clearTimeout(pressTimer); pressTimer = null; } }, { passive: true }); });

    frag.appendChild(row);
    return frag;
  }


  // Просмотр фото на весь экран (клик или Esc — закрыть).
  function openPhoto(src) {
    var ov = el('div', 'photo-view');
    var img = el('img'); img.src = src; img.alt = 'Фото';
    var close = el('button', 'photo-view-x', '×'); close.type = 'button'; close.setAttribute('aria-label', 'Закрыть');
    var open = el('a', 'photo-view-open', 'Открыть оригинал'); open.href = src; open.target = '_blank'; open.rel = 'noopener';
    ov.appendChild(img); ov.appendChild(close); ov.appendChild(open);
    function hide() { ov.classList.remove('on'); setTimeout(function () { ov.remove(); }, 180); document.removeEventListener('keydown', onKey); }
    function onKey(e) { if (e.key === 'Escape') hide(); }
    ov.addEventListener('click', function (e) { if (e.target !== open) hide(); });
    document.addEventListener('keydown', onKey);
    document.body.appendChild(ov);
    requestAnimationFrame(function () { ov.classList.add('on'); });
  }

  function toolButton(iconName, title, onClick, cls) {
    var b = el('button', cls || '');
    b.appendChild(icon(iconName, 15));
    b.type = 'button'; b.title = title; b.setAttribute('aria-label', title);
    b.addEventListener('click', onClick);
    return b;
  }

  function renderAll() {
    if (!msgsEl) return;
    msgsEl.textContent = '';
    if (!messages.length) {
      var empty = el('div', 'msgs-empty');
      var emptyIco = el('div', 'msgs-empty-ico'); emptyIco.appendChild(icon(channel.isDm ? 'wave' : 'message', 26));
      empty.appendChild(emptyIco);
      empty.appendChild(el('b', null, channel.isDm ? 'Это начало переписки с ' + channel.name : 'Здесь пока тихо'));
      empty.appendChild(el('span', null, data.canWrite ? 'Напиши первое сообщение' : 'Сообщений пока нет'));
      msgsEl.appendChild(empty);
    } else {
      var frag = document.createDocumentFragment();
      messages.forEach(function (m, i) {
        // «Новые сообщения» — перед первым непрочитанным чужим сообщением (только то, что было до открытия).
        if (newSince && !newMarked && m.id > newSince && m.userId !== me.id) { newMarked = true; frag.appendChild(el('div', 'day new-msgs', 'Новые сообщения')); }
        frag.appendChild(buildMessage(m, messages[i - 1]));
      });
      newMarked = false;
      msgsEl.appendChild(frag);
    }
    renderPins();
  }
  var newSince = data.lastReadId || 0, newMarked = false;
  // До открытия последние сообщения уже загружены — раздел «новые» имеет смысл, только если они есть и чужие.
  if (!messages.some(function (m) { return m.id > newSince && m.userId !== me.id; })) newSince = 0;

  function addMessage(m) {
    if (messages.some(function (x) { return x.id === m.id; })) return;
    var stick = nearBottom() || m.userId === me.id;
    if (!messages.length) msgsEl.textContent = '';
    var prev = messages[messages.length - 1];
    messages.push(m);
    var frag = buildMessage(m, prev);
    var row = frag.lastChild;
    if (row && row.classList) row.classList.add('msg-new');
    msgsEl.appendChild(frag);
    if (stick) scrollBottom(true);
    if (m.userId !== me.id && (document.hidden || !document.hasFocus())) notify(m);
    bumpRow(m.channelId, m.name, preview(m), m.createdAt, { mine: m.userId === me.id });
    if (m.userId !== me.id) markReadSoon();
  }

  // Канал открыт и вкладка видна — сообщения прочитаны.
  var readTimer = null;
  function markReadSoon() {
    if (!channel || document.hidden) return;
    clearTimeout(readTimer);
    readTimer = setTimeout(function () { if (connected()) hub.invoke('MarkRead', channel.id).catch(function () {}); }, 1200);
  }
  cleanups.push(function () { clearTimeout(readTimer); });

  function renderPins() {
    var list = $('pinsList'), count = $('pinsCount');
    if (!list) return;
    var pins = messages.filter(function (m) { return m.pinned; });
    count.textContent = pins.length;
    list.textContent = '';
    var bar = $('pinBar');
    if (bar) {
      bar.hidden = !pins.length;
      if (pins.length) {
        var lastPin = pins[pins.length - 1];
        $('pinBarText').textContent = (pins.length > 1 ? '(' + pins.length + ') ' : '') + preview(lastPin).replace(/\s+/g, ' ');
        bar.onclick = function (e) {
          if (pins.length > 1) { e.stopPropagation(); $('pinsPop').hidden = !$('pinsPop').hidden; }
          else jumpTo(lastPin.id);
        };
      }
    }
    if (!pins.length) { list.appendChild(el('div', 'pins-empty', 'Закреплённых сообщений нет. Наведи на сообщение и нажми на значок булавки.')); return; }
    pins.slice().reverse().forEach(function (m) {
      var item = el('div', 'pin-item');
      item.appendChild(el('b', null, m.name + ' · ' + msgTime(m)));
      var p = el('p'); renderText(p, preview(m)); item.appendChild(p);
      item.addEventListener('click', function () { jumpTo(m.id); $('pinsPop').hidden = true; });
      list.appendChild(item);
    });
  }

  function jumpTo(id) {
    var row = msgsEl.querySelector('.msg[data-id="' + id + '"]');
    if (!row) return;
    row.scrollIntoView({ block: 'center', behavior: 'smooth' });
    row.classList.remove('flash'); void row.offsetWidth; row.classList.add('flash');
  }

  function copyText(text) {
    if (window.CT && window.CT.copy) { window.CT.copy(text).catch(function () {}); return; }
    if (navigator.clipboard) navigator.clipboard.writeText(text).then(function () { toast('Скопировано', 'ok'); });
  }

  // ---------- SignalR ----------

  function setConn(state, text) {
    var c = $('conn');
    c.className = 'conn ' + state;
    $('connText').textContent = text;
  }

  hubOn('message', function (m) {
    if (!channel || m.channelId !== channel.id) return;
    if (typingTimers[m.userId]) { clearTimeout(typingTimers[m.userId].timer); delete typingTimers[m.userId]; showTyping(); }
    if (m.parentId) { onReply(m); return; }
    addMessage(m);
  });
  // Ответ в треде: счётчик под корневым сообщением и сама панель, если она открыта.
  function onReply(m) {
    var root = messages.find(function (x) { return x.id === m.parentId; });
    if (thread && thread.root && thread.id === m.parentId) {
      if (!thread.replies.some(function (x) { return x.id === m.id; })) {
        thread.replies.push(m);
        thread.root.replies = thread.replies.length;
        thread.root.lastReply = m.createdAt;
        renderThread(true);
      }
      if (root) { root.replies = thread.replies.length; root.lastReply = m.createdAt; updateThreadChip(root); }
      return;
    }
    if (root) { root.replies = (root.replies || 0) + 1; root.lastReply = m.createdAt; updateThreadChip(root); }
  }
  hubOn('deleted', function (id, parentId) {
    if (thread && (thread.id === id)) { closeThread(); toast('Сообщение с тредом удалено', 'info'); }
    if (thread && thread.root && parentId && thread.id === parentId) {
      thread.replies = thread.replies.filter(function (x) { return x.id !== id; });
      thread.root.replies = thread.replies.length;
      renderThread();
    }
    if (parentId) {
      var root = messages.find(function (x) { return x.id === parentId; });
      if (root) { root.replies = Math.max(0, (root.replies || 1) - 1); updateThreadChip(root); }
      return;
    }
    var i = messages.findIndex(function (m) { return m.id === id; });
    if (i === -1) return;
    messages.splice(i, 1);
    var top = msgsEl.scrollTop;
    renderAll();
    msgsEl.scrollTop = top;
  });
  hubOn('pinned', function (id, pinned) {
    var m = messages.find(function (x) { return x.id === id; });
    if (!m) return;
    m.pinned = pinned;
    var top = msgsEl.scrollTop;
    renderAll();
    msgsEl.scrollTop = top;
  });

  hubOn('reactions', function (id, parentId, reactions) {
    copies(id).forEach(function (m) { m.reactions = reactions; });
    var stick = nearBottom();
    document.querySelectorAll('.cx .msg[data-id="' + id + '"]').forEach(function (row) {
      var m = copies(id)[0], old = row.querySelector('.msg-reacts'), bar = m && reactionBar(m);
      if (old) old.remove();
      if (bar) row.querySelector('.msg-body').insertBefore(bar, row.querySelector('.msg-thread'));
    });
    if (stick) scrollBottom(false);
  });
  hubOn('edited', function (id, parentId, text) {
    var list = copies(id);
    if (!list.length) return;
    list.forEach(function (m) { m.text = text; m.edited = true; });
    // Сам автор дописывает правку в другом окне — его черновик не трогаем.
    redraw(id);
    renderPins();
    var last = messages[messages.length - 1];
    var prev = last && last.id === id && document.querySelector('.cx-ch[data-id="' + channel.id + '"] .cx-ch-prev');
    if (prev) prev.textContent = (last.userId === me.id ? 'Вы: ' : channel.isDm ? '' : last.name + ': ') + preview(last).replace(/\s+/g, ' ');
  });

  var typingTimers = {};
  hubOn('typing', function (userId, name) {
    if (typingTimers[userId]) clearTimeout(typingTimers[userId].timer);
    typingTimers[userId] = {
      who: name,
      timer: setTimeout(function () { delete typingTimers[userId]; showTyping(); }, 3500)
    };
    showTyping();
  });
  function showTyping() {
    var t = $('typing'); if (!t) return;
    var names = Object.keys(typingTimers).map(function (k) { return typingTimers[k].who; });
    t.textContent = '';
    t.classList.toggle('on', names.length > 0);
    if (!names.length) return;
    var dots = el('span', 'typing-dots');
    dots.appendChild(el('i')); dots.appendChild(el('i')); dots.appendChild(el('i'));
    t.appendChild(dots);
    t.appendChild(el('span', null, names.length === 1 ? names[0] + ' печатает…' : names.slice(0, 3).join(', ') + ' печатают…'));
  }

  hubOn('presence', function (userId, status) {
    var m = memberById[userId];
    if (m) { setPresence(m, typeof status === 'string' ? status : (status ? 'online' : 'offline')); renderMembers(); updateDmPresence(); }
  });

  // Точки «в сети» у аватаров в списке личных сообщений и в шапке.
  function paintDots() {
    document.querySelectorAll('.member-dot[data-presence]').forEach(function (dot) {
      var m = memberById[dot.getAttribute('data-presence')];
      dot.className = 'member-dot' + (m && m.online ? ' on ' + m.presence : '');
    });
  }

  // Люди «в сети» и на других страницах приложения — раз в минуту сверяем статусы с сервером.
  function refreshPresence() {
    if (document.hidden) return;
    fetch('/Presence/Org', { signal: ctl.signal, credentials: 'same-origin', cache: 'no-store' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (map) {
        if (!map || ctl.signal.aborted) return;
        members.forEach(function (m) { if (map[m.id]) setPresence(m, map[m.id]); });
        renderMembers(); updateDmPresence();
      }).catch(function () {});
  }
  timers.push(setInterval(refreshPresence, 30000));
  onDoc('visibilitychange', function () { if (!document.hidden) refreshPresence(); });
  onDoc('ct-presence', function (e) {
    me.presence = e.detail === 'online' ? '' : e.detail;
    var self = memberById[me.id];
    if (self) { setPresence(self, 'online'); renderMembers(); }
  });

  // Новое сообщение в личке, которой ещё нет в списке, — добавляем строку.
  hubOn('dmNotify', function (channelId, m, orgId) {
    if (orgId && orgId !== data.organizationId) return; // личка из другой организации — в её списке
    if (channel && channel.id === channelId) return;
    if (!document.querySelector('#dmList .cx-ch[data-id="' + channelId + '"]')) addDmItem(channelId, m.userId, m.name, m.avatar);
  });

  function addDmItem(channelId, userId, name, avatar) {
    var hint = $('dmHint'); if (hint) hint.remove();
    var li = el('li', 'cx-ch cx-dm');
    li.dataset.id = channelId; li.dataset.user = userId;
    var a = el('a', 'cx-ch-link'); a.href = '/Chats/Index?channelId=' + channelId;
    var avw = el('span', 'cx-dm-av');
    var av = el('span', 'av av-sm'); fillAvatar(av, avatar, name);
    var dot = el('span', 'member-dot'); dot.setAttribute('data-presence', userId);
    avw.appendChild(av); avw.appendChild(dot);
    var main = el('span', 'cx-ch-main');
    var top = el('span', 'cx-ch-top'); top.appendChild(el('span', 'cx-ch-name', name)); var t = el('time', 'cx-ch-time'); t.dataset.at = ''; top.appendChild(t);
    var bottom = el('span', 'cx-ch-bottom'); bottom.appendChild(el('span', 'cx-ch-prev', ''));
    var mark = el('span', 'cx-mention-mark', '@'); mark.title = 'Вас упомянули'; bottom.appendChild(mark);
    var badge = el('span', 'cx-unread'); badge.hidden = true; bottom.appendChild(badge);
    main.appendChild(top); main.appendChild(bottom);
    a.appendChild(avw); a.appendChild(main);
    li.appendChild(a);
    $('dmList').insertBefore(li, $('dmList').firstChild);
    paintDots();
    return li;
  }

  // Строка списка: последнее сообщение, время, непрочитанные. Личные переписки поднимаются наверх.
  function bumpRow(channelId, name, text, iso, opts) {
    var li = document.querySelector('.cx-ch[data-id="' + channelId + '"]');
    if (!li) return;
    var dm = li.classList.contains('cx-dm');
    var prev = li.querySelector('.cx-ch-prev');
    if (prev) prev.textContent = (opts.mine ? 'Вы: ' : dm ? '' : name + ': ') + String(text || '').replace(/\s+/g, ' ');
    var t = li.querySelector('.cx-ch-time');
    if (t) { t.dataset.at = iso || ''; t.textContent = shortTime(iso); }
    if (opts.unread) {
      var badge = li.querySelector('.cx-unread');
      if (badge) { var n = (parseInt(badge.textContent || '0', 10) || 0) + 1; badge.hidden = false; badge.textContent = n > 99 ? '99+' : n; }
      li.classList.add('has-unread');
    }
    if (opts.mention) li.classList.add('has-mention');
    if (dm && li.parentNode && li.parentNode.firstChild !== li) li.parentNode.insertBefore(li, li.parentNode.firstChild);
    updateTabs();
  }

  function notify(m) {
    if (!window.CT || !CT.notify || data.muted) return;
    CT.notify({ title: m.name, text: preview(m), url: '/Chats/Index?channelId=' + m.channelId, tag: 'ct-' + m.channelId });
  }

  // Сообщение в другом канале или личке: строка в списке, счётчик и (если не выключено) уведомление.
  function onActivity(n, loud) {
    if (!n || n.userId === me.id) return;
    var here = channel && channel.id === n.channelId;
    var other = n.orgId && n.orgId !== data.organizationId;
    if (other && window.CT && CT.orgNews) CT.orgNews(n.orgId);
    if (!other && !n.isThread && !here) bumpRow(n.channelId, n.name, n.text, n.time, { unread: true, mention: mentionsMe(n.text) });
    if (loud && !here && window.CT && CT.notify) CT.notify({ title: n.title, text: n.text, url: n.url, tag: 'ct-' + n.channelId, orgId: n.orgId, org: n.org });
  }
  hubOn('notify', function (n) { onActivity(n, true); });
  hubOn('chatActivity', function (n) { onActivity(n, false); });

  hubOn('support', function (n) { if (window.CT && CT.onSupport) CT.onSupport(n); });
  hubOn('finance', function (n) { if (window.CT && CT.onFinance) CT.onFinance(n); });
  hubOn('task', function (n) { if (window.CT && CT.onTask) CT.onTask(n); });
  hooks.reconnecting = function () { setConn('', 'переподключение…'); };
  hooks.closed = function () { setConn('bad', 'нет связи'); };
  // На тёплом старте HTML содержит только разрешённые строки, без истории и превью.
  const cache = window.createChatCache?.(data);
  let waiting = data.deferredHistory, revision = 0, joined = false, syncing = false;
  let cacheTimer, syncTimer, fallbackTimer, lastResume = 0, syncAgain = false;
  const rowNodes = () => [...document.querySelectorAll('#chatList .cx-ch[data-id]')];
  const channelId = channel?.id || 0;
  const stopped = () => ctl.signal.aborted || loggingOut;
  let loggingOut = false;

  function saveCache() {
    if (!cache || waiting || stopped()) return;
    const rows = rowNodes().map(li => ({
      id: Number(li.dataset.id), name: li.querySelector('.cx-ch-name').textContent,
      isDm: li.classList.contains('cx-dm'),
      preview: li.querySelector('.cx-ch-prev').textContent.slice(0,240),
      at: li.querySelector('.cx-ch-time').dataset.at,
      unread: parseInt(li.querySelector('.cx-unread').textContent,10) || 0,
      mention: li.classList.contains('has-mention'), muted: li.classList.contains('is-muted')
    }));
    cache.write(rows, messages);
  }
  function scheduleCache() {
    clearTimeout(cacheTimer);
    cacheTimer = setTimeout(saveCache,180);
  }
  function touched() {
    revision++;
    scheduleCache();
  }
  for (const event of ['message','deleted','pinned','edited','reactions','dmNotify','notify','chatActivity']) hubOn(event,touched);

  function paintList(rows) {
    const byId = new Map(rows.map(r => [r.id,r]));
    const dms = [];
    for (const li of rowNodes()) {
      const row = byId.get(Number(li.dataset.id));
      if (!row) continue;
      const active = row.id === channelId;
      const unread = active ? 0 : row.unread;
      const badge = li.querySelector('.cx-unread');
      badge.hidden = !unread;
      badge.textContent = unread ? (unread > 99 ? '99+' : String(unread)) : '';
      li.classList.toggle('has-unread',!!unread);
      li.classList.toggle('has-mention',!active && row.mention);
      li.classList.toggle('is-muted',row.muted);
      if (active) data.muted = row.muted;
      li.querySelector('.cx-ch-prev').textContent = row.preview;
      li.querySelector('.cx-ch-time').dataset.at = row.at;
      if (row.isDm) dms.push([li,Date.parse(row.at) || 0]);
    }
    dms.sort((a,b) => b[1]-a[1]).forEach(([li], i) => {
      if ($('dmList').children[i] !== li) $('dmList').insertBefore(li,$('dmList').children[i] || null);
    });
    paintTimes();
    paintMuted();
    updateTabs();
  }

  function showHistory(items, first, readId) {
    if (!msgsEl) return;
    const follow = nearBottom();
    const anchor = !follow && [...msgsEl.querySelectorAll('.msg')].find(n => n.offsetTop >= msgsEl.scrollTop);
    const offset = anchor ? anchor.offsetTop - msgsEl.scrollTop : 0;
    if (first) newSince = readId && items.some(m => m.id > readId && m.userId !== me.id) ? readId : 0;
    if (!first && JSON.stringify(messages) === JSON.stringify(items)) return;
    messages = items;
    renderAll();
    const unread = first && msgsEl.querySelector('.new-msgs');
    const same = anchor && msgsEl.querySelector('.msg[data-id="' + anchor.dataset.id + '"]');
    if (unread) msgsEl.scrollTop = Math.max(0,unread.offsetTop - 80);
    else if (same) msgsEl.scrollTop = same.offsetTop - offset;
    else if (follow || first) scrollBottom();
  }

  function discard() {
    cache?.clear();
    loggingOut = true;
    if (msgsEl) msgsEl.replaceChildren();
    $('chatList')?.replaceChildren();
    if (thread) closeThread();
  }
  onDoc('ct:chat-logout', discard);
  cleanups.push(() => {
    clearTimeout(cacheTimer); clearTimeout(fallbackTimer); clearTimeout(syncTimer);
    cache?.stop();
  });

  async function viaHttp() {
    const params = new URLSearchParams({organizationId:data.organizationId, channelId, around:data.jumpTo || 0});
    const res = await fetch('/Chats/Sync?' + params, {signal:ctl.signal, cache:'no-store', credentials:'same-origin'});
    if (res.redirected || res.status === 403 || res.status === 401) return null;
    if (!res.ok) throw new Error('sync failed');
    return res.json();
  }

  function scheduleSync(delay) {
    clearTimeout(syncTimer);
    syncTimer = setTimeout(() => syncHistory(), delay);
  }
  async function syncHistory() {
    if (stopped()) return;
    if (syncing) { syncAgain = true; return; }
    clearTimeout(syncTimer);
    clearTimeout(fallbackTimer);
    syncing = true;
    const atStart = revision;
    let timeout;
    try {
      let snapshot;
      if (connected()) {
        try {
          snapshot = await Promise.race([
            hub.invoke('SyncChats',data.organizationId,channelId,data.jumpTo || 0),
            new Promise((_,reject) => { timeout = setTimeout(reject,5000); })
          ]);
        } catch {
          if (stopped()) return;
          snapshot = await viaHttp();
        }
      } else snapshot = await viaHttp();
      if (stopped()) return;
      if (!snapshot || snapshot.userId !== me.id || snapshot.organizationId !== data.organizationId) {
        discard();
        if (!pending) go('/Chats/Index',false);
        return;
      }
      if (snapshot.channelId !== channelId) return;
      // Если за время чтения пришло событие, старый ответ не должен его затереть.
      if (atStart !== revision) { syncAgain = true; return; }
      const ids = new Set(rowNodes().map(li => Number(li.dataset.id)));
      if (snapshot.rows.length !== ids.size || snapshot.rows.some(r => !ids.has(r.id)) ||
          (!!channel && snapshot.canWrite !== data.canWrite)) {
        // Изменился состав чатов или права. Получаем актуальную разметку, сохраняя WebView и черновик.
        cache?.clear();
        if (!pending) go(location.pathname + location.search,false);
        return;
      }
      const active = snapshot.rows.find(r => r.id === channelId);
      paintList(snapshot.rows);
      showHistory(snapshot.messages,waiting,active?.lastReadId);
      waiting = false;
      msgsEl?.removeAttribute('aria-busy');
      if (thread && !thread.loading) openThread(thread.id,true);
      if (active && active.unread && !data.jumpTo) markReadSoon();
      if (connected()) setConn('ok','в сети');
      scheduleCache();
    } catch {
      if (!stopped()) {
        setConn('bad','ожидание связи…');
        scheduleSync(5000);
      }
    } finally {
      clearTimeout(timeout);
      syncing = false;
      if (!stopped() && syncAgain) { syncAgain = false; scheduleSync(120); }
    }
  }
  hooks.reconnected = function () {
    if (stopped()) return;
    const initial = !joined;
    joined = true;
    if (initial && !waiting && !data.deferredHistory) {
      if (!channel) { setConn('ok','в сети'); return; }
      hub.invoke('JoinAndCheck',channel.id,messages.at(-1)?.id || 0).then(ok => {
        if (stopped()) return;
        if (ok) setConn('ok','в сети');
        else syncHistory();
      }).catch(() => { if (!stopped()) scheduleSync(500); });
      return;
    }
    syncHistory();
  };
  hooks.resume = () => {
    if (stopped() || document.hidden || Date.now()-lastResume < 600) return;
    lastResume = Date.now();
    if (!connected()) connect();
    syncHistory();
  };

  function connected() { return hub.state === signalR.HubConnectionState.Connected; }

  function togglePin(id) {
    if (!connected()) return toast('Нет связи с сервером');
    hub.invoke('TogglePin', id).then(function (ok) { if (!ok) toast('Нельзя закрепить это сообщение'); });
  }

  function deleteMessage(id) {
    if (!confirm('Удалить сообщение?')) return;
    if (!connected()) return toast('Нет связи с сервером');
    hub.invoke('DeleteMessage', id).then(function (ok) { if (!ok) toast('Нельзя удалить это сообщение'); });
  }

  // ---------- черновики: недописанное сообщение остаётся в своём канале ----------

  var DRAFT = 'ct-draft:' + me.id + ':';
  var saveDraft = function () {};
  function markDrafts() {
    document.querySelectorAll('.cx-ch[data-id]').forEach(function (li) {
      var link = li.querySelector('.cx-ch-bottom');
      if (!link) return;
      var has = !(channel && +li.dataset.id === channel.id) && !!lsGet(DRAFT + li.dataset.id);
      var tag = link.querySelector('.cx-draft');
      if (has && !tag) { tag = el('span', 'cx-draft', 'черновик'); tag.title = 'Здесь есть неотправленный текст'; link.insertBefore(tag, link.querySelector('.cx-mention-mark')); }
      else if (!has && tag) tag.remove();
    });
  }

  // ---------- @упоминания: подсказка участников при наборе «@» ----------

  function attachMentions(ta, pop, btn, onChange) {
    if (!ta || !pop) return null;
    var items = [], active = 0, start = -1;
    function close() { pop.hidden = true; start = -1; items = []; }
    function candidates(q) {
      q = q.toLowerCase();
      var pool = (data.channelMembers && data.channelMembers.length ? data.channelMembers.map(function (id) { return memberById[id]; }) : members)
        .filter(function (m) { return m && m.id !== me.id; });
      return pool.filter(function (m) { return !q || m.name.toLowerCase().indexOf(q) !== -1 || (m.login || '').toLowerCase().indexOf(q) === 0; })
        .sort(function (x, y) { return (y.online - x.online) || x.name.localeCompare(y.name, 'ru'); })
        .slice(0, 8);
    }
    function paint() {
      pop.textContent = '';
      if (!items.length) { pop.appendChild(el('div', 'mention-empty', 'Никого не нашли')); return; }
      items.forEach(function (m, i) {
        var b = el('button', 'mention-item' + (i === active ? ' on' : ''));
        b.type = 'button'; b.setAttribute('role', 'option');
        var av = el('span', 'av av-xs'); fillAvatar(av, m.avatar, m.name);
        b.appendChild(av);
        b.appendChild(el('b', null, m.name));
        b.appendChild(el('span', null, '@' + m.login));
        b.addEventListener('mousedown', function (e) { e.preventDefault(); pick(m); });
        pop.appendChild(b);
      });
    }
    function pick(m) {
      var caret = ta.selectionStart, from = start >= 0 ? start : caret;
      var ins = '@' + m.name + ' ';
      ta.value = ta.value.slice(0, from) + ins + ta.value.slice(caret);
      ta.focus();
      ta.selectionStart = ta.selectionEnd = from + ins.length;
      close();
      if (onChange) onChange();
    }
    function check() {
      var caret = ta.selectionStart, before = ta.value.slice(0, caret);
      var at = before.lastIndexOf('@');
      if (at === -1 || (at > 0 && !/\s/.test(before.charAt(at - 1)))) { close(); return; }
      var q = before.slice(at + 1);
      if (q.length > 30 || /\n/.test(q) || /\s\s/.test(q)) { close(); return; }
      start = at;
      items = candidates(q);
      if (!items.length && q.indexOf(' ') !== -1) { close(); return; }
      active = 0;
      pop.hidden = false;
      paint();
    }
    ta.addEventListener('input', check);
    ta.addEventListener('click', check);
    ta.addEventListener('blur', function () { setTimeout(close, 120); });
    ta.addEventListener('keydown', function (e) {
      if (pop.hidden || !items.length) { if (!pop.hidden && e.key === 'Escape') { close(); e.preventDefault(); } return; }
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); active = (active + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length; paint(); }
      else if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); pick(items[active]); }
      else if (e.key === 'Escape') { e.preventDefault(); close(); }
    });
    if (btn) btn.addEventListener('click', function () {
      var s = ta.selectionStart, v = ta.value;
      var lead = s > 0 && !/\s/.test(v.charAt(s - 1)) ? ' @' : '@';
      ta.value = v.slice(0, s) + lead + v.slice(ta.selectionEnd);
      ta.focus();
      ta.selectionStart = ta.selectionEnd = s + lead.length;
      check();
    });
    return { insert: function (m) { start = -1; var s = ta.selectionStart; var v = ta.value; var lead = s > 0 && !/\s/.test(v.charAt(s - 1)) ? ' ' : ''; ta.value = v.slice(0, s) + lead + '@' + m.name + ' ' + v.slice(s); ta.focus(); ta.selectionStart = ta.selectionEnd = s + lead.length + m.name.length + 2; if (onChange) onChange(); } };
  }
  var mainMentions = null;

  // ---------- поле ввода ----------

  var form = $('composer'), input = $('input');
  if (form && input) {
    var autosize = function () { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 160) + 'px'; };
    var draftKey = channel ? DRAFT + channel.id : '', draftTimer = null;
    saveDraft = function () {
      clearTimeout(draftTimer); draftTimer = null;
      if (!loggingOut && draftKey) lsSet(draftKey, input.value.trim() ? input.value.slice(0, 4000) : '');
    };
    var fitInput = autosize;
    autosize = function () { fitInput(); clearTimeout(draftTimer); draftTimer = setTimeout(saveDraft, 300); };
    var savedDraft = lsGet(draftKey);
    if (savedDraft) { input.value = savedDraft; fitInput(); }
    if (window.innerWidth > 760) { input.focus(); input.selectionStart = input.selectionEnd = input.value.length; }
    var lastTyping = 0;

    mainMentions = attachMentions(input, $('mentionPop'), $('mentionBtn'), function () { autosize(); updateSendMode(); });
    input.addEventListener('input', function () {
      autosize(); updateSendMode();
      var now = Date.now();
      if (connected() && input.value.trim() && now - lastTyping > 2500) { lastTyping = now; hub.invoke('Typing', channel.id).catch(function () {}); }
    });
    input.addEventListener('keydown', function (e) {
      if (e.defaultPrevented) return; // Enter выбрал человека в подсказке @
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); }
      // Стрелка вверх в пустом поле — исправить своё последнее сообщение.
      if (e.key === 'ArrowUp' && !input.value && !pendingPhoto) {
        var mine = messages.filter(canEdit).pop();
        if (mine) { e.preventDefault(); startEdit(mine, false); var r = msgsEl.querySelector('.msg[data-id="' + mine.id + '"]'); if (r) r.scrollIntoView({ block: 'nearest' }); }
      }
    });
    form.addEventListener('submit', function (e) {
      if (pendingPhoto || rec) { e.preventDefault(); send(); return; } // вложения и голосовые уходят через fetch
      if (!connected()) return; // без соединения форма уйдёт обычным POST
      e.preventDefault();
      send();
    });

    // ---------- вложения: фото, файлы, голосовые ----------
    var MAX_PHOTO = 5 * 1024 * 1024, MAX_FILE = 10 * 1024 * 1024, MAX_SIDE = 1920, MAX_VOICE_SEC = 300;
    var BLOCKED = /\.(exe|msi|bat|cmd|com|scr|pif|ps1|vbs|vbe|js|jse|wsf|wsh|hta|lnk|reg|dll|cpl|jar|msc|gadget|inf)$/i;
    var pendingPhoto = null; // { kind: 'photo' | 'file', blob, name, url }
    var photoInput = $('photoInput'), attachBox = $('photoPreview');
    var tokenEl = form.querySelector('input[name="__RequestVerificationToken"]');
    var micBtn = $('micBtn'), sendBtn = $('sendBtn');
    var canRecord = !!(micBtn && navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder);

    // Пустое поле и нет вложения — вместо «Отправить» показываем микрофон (как в мессенджерах).
    function updateSendMode() {
      if (!canRecord) return;
      var empty = !input.value.trim() && !pendingPhoto && !rec;
      micBtn.hidden = !empty;
      sendBtn.hidden = empty;
    }

    cleanups.push(function () {
      if (pendingPhoto && pendingPhoto.url) URL.revokeObjectURL(pendingPhoto.url);
    });
    function clearPhoto() {
      if (pendingPhoto && pendingPhoto.url) URL.revokeObjectURL(pendingPhoto.url);
      pendingPhoto = null; attachBox.hidden = true; photoInput.value = '';
      updateSendMode();
    }
    function showAttachment(kind, blob, name) {
      clearPhoto();
      pendingPhoto = { kind: kind, blob: blob, name: name, url: kind === 'photo' ? URL.createObjectURL(blob) : '' };
      var img = $('photoPreviewImg'), ico = $('filePreviewIco');
      img.hidden = kind !== 'photo'; if (ico) ico.hidden = kind === 'photo';
      if (kind === 'photo') img.src = pendingPhoto.url; else img.removeAttribute('src');
      $('photoPreviewInfo').textContent = (kind === 'file' ? name + ' · ' : '') + fmtSize(blob.size) + ' · Enter — отправить';
      attachBox.hidden = false;
      updateSendMode();
      input.focus();
    }
    function showPhoto(blob, name) { showAttachment('photo', blob, name); }
    function takeFile(file) {
      if (!file) return;
      if (/^image\/(jpeg|png|webp|gif)$/.test(file.type)) { takePhoto(file); return; }
      if (BLOCKED.test(file.name || '')) { toast('Программы и скрипты (.exe, .bat, .js и т.п.) отправлять нельзя'); return; }
      if (file.size === 0) { toast('Файл пустой'); return; }
      if (file.size > MAX_FILE) { toast('Файл больше 10 МБ'); return; }
      showAttachment('file', file, file.name || 'файл');
    }
    // Большие фото ужимаем в браузере (до 1920px, JPEG): быстрее отправка и меньше места в базе. GIF не трогаем.
    function takePhoto(file) {
      if (!file) return;
      if (file.type === 'image/gif') {
        if (file.size > MAX_PHOTO) { toast('GIF больше 5 МБ'); return; }
        showPhoto(file, file.name); return;
      }
      var url = URL.createObjectURL(file), img = new Image();
      img.onload = function () {
        URL.revokeObjectURL(url);
        var w = img.naturalWidth, h = img.naturalHeight, k = Math.min(1, MAX_SIDE / Math.max(w, h));
        if (k === 1 && file.size <= 600 * 1024) { showPhoto(file, file.name); return; }
        var c = document.createElement('canvas');
        c.width = Math.round(w * k); c.height = Math.round(h * k);
        var ctx = c.getContext('2d');
        ctx.fillStyle = '#ffffff'; ctx.fillRect(0, 0, c.width, c.height); // прозрачный фон PNG → белый
        ctx.drawImage(img, 0, 0, c.width, c.height);
        c.toBlob(function (blob) {
          if (!blob) { toast('Не удалось обработать фото'); return; }
          if (blob.size > MAX_PHOTO) { toast('Фото больше 5 МБ даже после сжатия'); return; }
          showPhoto(blob, 'photo.jpg');
        }, 'image/jpeg', 0.85);
      };
      img.onerror = function () { URL.revokeObjectURL(url); toast('Это не похоже на фото'); };
      img.src = url;
    }
    $('photoBtn').addEventListener('click', function () { photoInput.click(); });
    photoInput.addEventListener('change', function () { takeFile(photoInput.files[0]); });
    $('photoRemove').addEventListener('click', function () { clearPhoto(); input.focus(); });
    input.addEventListener('paste', function (e) {
      var items = (e.clipboardData && e.clipboardData.items) || [];
      for (var i = 0; i < items.length; i++) {
        if (items[i].kind === 'file') { e.preventDefault(); takeFile(items[i].getAsFile()); return; }
      }
    });
    var dropZone = document.querySelector('.cx-chat') || document.body;
    dropZone.addEventListener('dragover', function (e) {
      if (e.dataTransfer && Array.prototype.indexOf.call(e.dataTransfer.types, 'Files') !== -1) { e.preventDefault(); dropZone.classList.add('drop-on'); }
    });
    dropZone.addEventListener('dragleave', function (e) { if (e.target === dropZone || !dropZone.contains(e.relatedTarget)) dropZone.classList.remove('drop-on'); });
    dropZone.addEventListener('drop', function (e) {
      if (!e.dataTransfer || !e.dataTransfer.files.length) return;
      e.preventDefault(); dropZone.classList.remove('drop-on');
      takeFile(e.dataTransfer.files[0]);
    });

    // Отправка вложения через fetch: токен защиты от подделки обязателен, без него сервер отвечает 400.
    function upload(url, fd, what) {
      if (tokenEl) fd.append('__RequestVerificationToken', tokenEl.value);
      return fetch(url, { method: 'POST', body: fd, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
        .then(function (r) {
          if (r.status === 413) throw new Error('Файл слишком большой');
          return r.json().catch(function () { throw new Error('Не удалось отправить ' + what); });
        })
        .then(function (res) { if (!res.ok) throw new Error(res.error || 'Не удалось отправить ' + what); return res; });
    }

    function sendPhoto(text) {
      var fd = new FormData();
      var sending = pendingPhoto, isPhoto = sending.kind === 'photo';
      fd.append('channelId', channel.id);
      fd.append('text', text);
      if (isPhoto) fd.append('photo', sending.blob, sending.name);
      else { fd.append('file', sending.blob, sending.name); fd.append('kind', 'file'); }
      sendBtn.disabled = true; attachBox.classList.add('sending');
      upload(isPhoto ? '/Chats/SendImage' : '/Chats/SendFile', fd, isPhoto ? 'фото' : 'файл')
        .then(function () {
          if (ctl.signal.aborted) return;
          if (pendingPhoto === sending) clearPhoto();
          input.value = ''; autosize(); updateSendMode();
        })
        .catch(function (e) { toast(e && e.message && e.message !== 'Failed to fetch' ? e.message : 'Не удалось отправить — проверь соединение'); })
        .finally(function () { sendBtn.disabled = false; attachBox.classList.remove('sending'); input.focus(); });
    }

    // ---------- голосовые ----------
    var rec = null; // { recorder, stream, chunks, started, timer, ctx, raf, send }
    function pickMime() {
      var types = ['audio/webm;codecs=opus', 'audio/ogg;codecs=opus', 'audio/mp4', 'audio/webm'];
      for (var i = 0; i < types.length; i++) if (MediaRecorder.isTypeSupported && MediaRecorder.isTypeSupported(types[i])) return types[i];
      return '';
    }
    function recSeconds() { return rec ? Math.floor((Date.now() - rec.started) / 1000) : 0; }
    function startRec() {
      if (rec || !canRecord) return;
      if (!connected() && !navigator.onLine) { toast('Нет связи — голосовое не отправится'); return; }
      micBtn.disabled = true;
      navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } })
        .then(function (stream) {
          if (ctl.signal.aborted) { stream.getTracks().forEach(function (track) { track.stop(); }); return; }
          micBtn.disabled = false;
          var mime = pickMime(), opts = { audioBitsPerSecond: 32000 };
          if (mime) opts.mimeType = mime;
          var recorder;
          try { recorder = new MediaRecorder(stream, opts); } catch (e) { recorder = new MediaRecorder(stream); }
          rec = { recorder: recorder, stream: stream, chunks: [], started: Date.now(), send: false };
          recorder.addEventListener('dataavailable', function (e) { if (e.data && e.data.size) rec && rec.chunks.push(e.data); });
          recorder.addEventListener('stop', onRecStop);
          recorder.start(250);
          form.classList.add('recording');
          $('recBar').hidden = false;
          $('recTime').textContent = '0:00';
          rec.timer = setInterval(function () {
            var s = recSeconds();
            $('recTime').textContent = fmtDur(s);
            if (s >= MAX_VOICE_SEC) stopRec(true);
          }, 250);
          startMeter(stream);
          updateSendMode();
          if (navigator.vibrate) navigator.vibrate(15);
        })
        .catch(function (e) {
          micBtn.disabled = false;
          toast(e && (e.name === 'NotAllowedError' || e.name === 'SecurityError')
            ? 'Нет доступа к микрофону — разреши его в настройках браузера'
            : 'Микрофон не найден или занят другой программой');
        });
    }
    // Живая «волна» уровня звука во время записи.
    function startMeter(stream) {
      var wave = $('recWave');
      wave.textContent = '';
      var bars = [];
      for (var i = 0; i < 24; i++) { var b = el('i'); wave.appendChild(b); bars.push(b); }
      var AC = window.AudioContext || window.webkitAudioContext;
      if (!AC) return;
      try {
        var ctx = new AC(), src = ctx.createMediaStreamSource(stream), an = ctx.createAnalyser();
        an.fftSize = 256; src.connect(an);
        var buf = new Uint8Array(an.frequencyBinCount), hist = [];
        rec.ctx = ctx;
        var tick = function () {
          if (!rec) return;
          an.getByteTimeDomainData(buf);
          var peak = 0;
          for (var j = 0; j < buf.length; j++) peak = Math.max(peak, Math.abs(buf[j] - 128));
          hist.push(Math.min(1, peak / 64)); if (hist.length > bars.length) hist.shift();
          for (var k = 0; k < bars.length; k++) bars[k].style.transform = 'scaleY(' + (0.15 + (hist[k - bars.length + hist.length] || 0) * 0.85) + ')';
          rec.raf = requestAnimationFrame(tick);
        };
        tick();
      } catch (e) { /* без индикатора уровня */ }
    }
    function stopRec(send) {
      if (!rec) return;
      rec.send = send;
      clearInterval(rec.timer);
      if (rec.raf) cancelAnimationFrame(rec.raf);
      rec.duration = Math.max(1, Math.round((Date.now() - rec.started) / 1000));
      if (rec.recorder.state !== 'inactive') rec.recorder.stop(); else onRecStop();
    }
    function onRecStop() {
      if (!rec) return;
      var r = rec; rec = null;
      r.stream.getTracks().forEach(function (t) { t.stop(); });
      if (r.ctx) r.ctx.close().catch(function () {});
      if (ctl.signal.aborted) return;
      form.classList.remove('recording');
      $('recBar').hidden = true;
      updateSendMode();
      if (!r.send) return;
      if (r.duration < 1 || !r.chunks.length) { toast('Слишком короткое голосовое'); return; }
      var type = (r.recorder.mimeType || r.chunks[0].type || 'audio/webm').split(';')[0];
      var blob = new Blob(r.chunks, { type: type });
      var ext = /ogg/.test(type) ? 'ogg' : /mp4|aac/.test(type) ? 'm4a' : 'webm';
      var fd = new FormData();
      fd.append('channelId', channel.id);
      fd.append('kind', 'voice');
      fd.append('duration', r.duration);
      fd.append('file', blob, 'voice.' + ext);
      sendBtn.disabled = true; micBtn.disabled = true;
      upload('/Chats/SendFile', fd, 'голосовое')
        .catch(function (e) { toast(e && e.message && e.message !== 'Failed to fetch' ? e.message : 'Не удалось отправить голосовое — проверь соединение'); })
        .finally(function () { sendBtn.disabled = false; micBtn.disabled = false; });
    }
    if (canRecord) {
      micBtn.addEventListener('click', startRec);
      $('recCancel').addEventListener('click', function () { stopRec(false); });
      cleanups.push(function () { stopRec(false); });
      updateSendMode();
    }

    function send() {
      if (rec) { stopRec(true); return; }
      var text = input.value.trim();
      if (pendingPhoto) { sendPhoto(text); return; }
      if (!text) return;
      if (!connected()) { form.submit(); return; }
      input.value = ''; autosize(); updateSendMode();
      sendBtn.disabled = true;
      hub.invoke('SendMessage', channel.id, text)
        .then(function (error) { if (error) { toast(error); input.value = text; autosize(); updateSendMode(); } })
        .catch(function () { toast('Не удалось отправить — проверь соединение'); input.value = text; autosize(); updateSendMode(); })
        .finally(function () { sendBtn.disabled = false; input.focus(); });
    }

    // Эмодзи
    var pop = $('emojiPop');
    Object.keys(data.emoji).map(k => ':' + k + ':').concat(EMOJIS).forEach(function (e) {
      var b = el('button', null, e); b.type = 'button';
      if (e.startsWith(':')) b.replaceChildren(orgEmoji(e));
      b.addEventListener('click', function () {
        var s = input.selectionStart ?? input.value.length;
        input.value = input.value.slice(0, s) + e + input.value.slice(input.selectionEnd ?? s);
        input.focus(); input.selectionStart = input.selectionEnd = s + e.length;
        input.dispatchEvent(new Event('input'));
        autosize();
      });
      pop.appendChild(b);
    });
    $('emojiBtn').addEventListener('click', function (e) { e.stopPropagation(); pop.hidden = !pop.hidden; });
    onDoc('click', function (e) { if (!pop.contains(e.target)) pop.hidden = true; });
  }

  // ---------- шапка ----------

  var pinsToggle = $('pinsToggle');
  if (pinsToggle) {
    pinsToggle.addEventListener('click', function (e) { e.stopPropagation(); $('pinsPop').hidden = !$('pinsPop').hidden; });
    onDoc('click', function (e) { var p = $('pinsPop'); if (p && !p.contains(e.target) && !(e.target.closest && e.target.closest('#pinBar'))) p.hidden = true; });
  }
  // ---------- телефон: сначала список каналов, потом чат на весь экран ----------
  (function () {
    var cxBox = document.querySelector('.cx');
    if (!cxBox) return;
    if (!/[?&]channelId=/.test(location.search) || !channel) cxBox.classList.add('m-list');
    var head = document.querySelector('.cx-head');
    if (head) {
      var back = el('button', 'cx-back'); back.type = 'button'; back.title = 'К списку чатов'; back.setAttribute('aria-label', 'К списку чатов');
      back.appendChild(icon('back', 20));
      back.addEventListener('click', function () { cxBox.classList.add('m-list'); cxBox.classList.remove('show-members'); });
      head.insertBefore(back, head.firstChild);
    }
  })();

  // ---------- правая панель: «О канале» / профиль собеседника и тред ----------

  var cx = document.querySelector('.cx');
  var narrow = function () { return window.innerWidth <= 1180; };
  if (lsGet('ct-members-hidden') === '1') cx.classList.add('no-members');
  function sideOpen() { return narrow() ? cx.classList.contains('show-members') : !cx.classList.contains('no-members'); }
  function setSide(open, remember) {
    if (narrow()) { cx.classList.toggle('show-members', open); return; }
    cx.classList.toggle('no-members', !open);
    if (remember) lsSet('ct-members-hidden', open ? '' : '1');
  }
  var sideBeforeThread = null;
  function showView(view) {
    var info = $('sideInfo'), th = $('sideThread');
    if (info) info.hidden = view !== 'info';
    if (th) th.hidden = view !== 'thread';
  }
  var membersToggle = $('membersToggle');
  if (membersToggle) membersToggle.addEventListener('click', function () {
    var infoShown = sideOpen() && $('sideInfo') && !$('sideInfo').hidden;
    if (infoShown) { setSide(false, true); return; }
    if (thread) closeThread(true);
    showView('info');
    setSide(true, true);
  });
  document.querySelectorAll('[data-side-open]').forEach(function (b) {
    b.addEventListener('click', function () { if (thread) closeThread(true); showView('info'); setSide(true, true); });
  });
  document.querySelectorAll('[data-side-close]').forEach(function (b) {
    b.addEventListener('click', function () { if (thread) closeThread(true); showView('info'); setSide(false, true); });
  });

  // ---------- тред ----------

  var thread = null; // { id, root, replies, canWrite }
  var threadBody = $('threadBody');
  function openThread(id, background) {
    if (!threadBody) return;
    if (!background) {
      if ($('threadSummary')) $('threadSummary').dataset.thread = id;
      if (sideBeforeThread === null) sideBeforeThread = sideOpen();
      showView('thread');
      setSide(true, false);
    }
    var keep = thread && thread.id === id;
    if (!keep) { thread = { id: id, root: null, replies: [], loading: true }; threadBody.textContent = ''; threadBody.appendChild(el('div', 'thread-loading', 'Загрузка…')); }
    fetch('/Chats/Thread?id=' + encodeURIComponent(id), { signal: ctl.signal, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
      .then(function (r) { return r.json(); })
      .then(function (res) {
        if (ctl.signal.aborted || !thread || thread.id !== id) return;
        if (!res.ok) { toast(res.error || 'Тред недоступен'); closeThread(); return; }
        thread = { id: id, root: res.root, replies: res.replies, canWrite: res.canWrite };
        renderThread(!background);
        if (background) return;
        var ti = $('threadInput');
        if (ti && window.innerWidth > 760) ti.focus();
      })
      .catch(function () { if (!ctl.signal.aborted) toast('Не удалось загрузить тред'); });
  }
  function renderThread(toBottom) {
    if (!threadBody || !thread || !thread.root) return;
    var stick = toBottom || threadBody.scrollHeight - threadBody.scrollTop - threadBody.clientHeight < 80;
    threadBody.textContent = '';
    var rootBox = el('div', 'thread-root');
    rootBox.appendChild(buildMessage(thread.root, null, true));
    threadBody.appendChild(rootBox);
    var n = thread.replies.length;
    threadBody.appendChild(el('div', 'day thread-count', n ? n + ' ' + plural(n, 'ответ', 'ответа', 'ответов') : 'Ответов пока нет — начните обсуждение'));
    var frag = document.createDocumentFragment();
    thread.replies.forEach(function (r, i) { frag.appendChild(buildMessage(r, thread.replies[i - 1], true)); });
    threadBody.appendChild(frag);
    if (stick) threadBody.scrollTop = threadBody.scrollHeight;
  }
  function closeThread(silent) {
    thread = null;
    if (threadBody) threadBody.textContent = '';
    showView('info');
    if (!silent && sideBeforeThread === false) setSide(false, false);
    sideBeforeThread = null;
  }
  var threadBack = $('threadBack');
  if (threadBack) threadBack.addEventListener('click', function () { closeThread(); });

  var threadForm = $('threadForm'), threadInput = $('threadInput');
  if (threadForm && threadInput) {
    var fitThread = function () { threadInput.style.height = 'auto'; threadInput.style.height = Math.min(threadInput.scrollHeight, 140) + 'px'; };
    attachMentions(threadInput, $('threadMentionPop'), $('threadMention'), fitThread);
    threadInput.addEventListener('input', fitThread);
    var sendReply = function () {
      var text = threadInput.value.trim();
      if (!text || !thread) return;
      if (!connected()) { toast('Нет связи с сервером'); return; }
      var id = thread.id, btn = $('threadSend');
      threadInput.value = ''; fitThread();
      btn.disabled = true;
      hub.invoke('SendReply', id, text)
        .then(function (err) { if (err) { toast(err); threadInput.value = text; fitThread(); } })
        .catch(function () { toast('Не удалось отправить — проверь соединение'); threadInput.value = text; fitThread(); })
        .finally(function () { btn.disabled = false; threadInput.focus(); });
    };
    threadInput.addEventListener('keydown', function (e) {
      if (e.defaultPrevented) return;
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); sendReply(); }
    });
    threadForm.addEventListener('submit', function (e) { e.preventDefault(); sendReply(); });
  }

  // ---------- уведомления канала и меню «Ещё» ----------

  function setMuted(muted) {
    var t = document.querySelector('input[name="__RequestVerificationToken"]');
    var p = new URLSearchParams({ channelId: channel.id, muted: muted ? 'true' : 'false' });
    if (t) p.append('__RequestVerificationToken', t.value);
    fetch('/Chats/Mute', { method: 'POST', body: p, credentials: 'same-origin', headers: { 'X-Requested-With': 'fetch' } })
      .then(function (r) { return r.json(); })
      .then(function (res) {
        if (!res.ok) throw new Error(res.error);
        data.muted = res.muted;
        paintMuted();
        toast(res.muted ? 'Уведомления этого чата выключены' : 'Уведомления включены', 'ok');
      })
      .catch(function (e) { toast((e && e.message) || 'Не удалось изменить уведомления'); });
  }
  function paintMuted() {
    var b = $('muteBtn'); if (b) b.classList.toggle('off', !!data.muted);
    var li = channel && document.querySelector('.cx-ch[data-id="' + channel.id + '"]');
    if (li) li.classList.toggle('is-muted', !!data.muted);
    var item = document.querySelector('#moreMenu [data-more="mute"] span');
    if (item) item.textContent = data.muted ? 'Включить уведомления' : 'Выключить уведомления';
  }
  var muteBtn = $('muteBtn');
  if (muteBtn && channel) muteBtn.addEventListener('click', function () { setMuted(!data.muted); });

  var moreBtn = $('moreBtn'), moreMenu = $('moreMenu');
  if (moreBtn && moreMenu) {
    moreBtn.addEventListener('click', function (e) {
      e.stopPropagation();
      moreMenu.hidden = !moreMenu.hidden;
      if (!moreMenu.hidden) {
        var r = moreBtn.getBoundingClientRect();
        moreMenu.style.top = (r.bottom + 6) + 'px';
        moreMenu.style.left = Math.max(8, Math.min(r.right - moreMenu.offsetWidth, window.innerWidth - moreMenu.offsetWidth - 8)) + 'px';
      }
    });
    onDoc('click', function (e) { if (!moreMenu.contains(e.target)) moreMenu.hidden = true; });
    moreMenu.addEventListener('click', function (e) {
      var b = e.target.closest('button'); if (!b) return;
      moreMenu.hidden = true;
      var act = b.dataset.more;
      if (act === 'mute') setMuted(!data.muted);
      if (act === 'read') { if (connected()) hub.invoke('MarkRead', channel.id).catch(function () {}); clearRow(channel.id); toast('Отмечено прочитанным', 'ok'); }
      if (act === 'link') copyText(location.origin + '/Chats/Index?channelId=' + channel.id);
      if (act === 'settings') { var g = document.querySelector('.cx-ch[data-id="' + channel.id + '"] .cx-ch-gear'); if (g) g.click(); }
    });
  }

  function updateDmPresence() {
    paintDots();
    var p = $('dmPresence');
    if (!p || !channel || !channel.isDm) return;
    var other = memberById[channel.otherId];
    p.textContent = other ? (other.online ? (other.presence === 'online' ? 'В сети' : PRESENCE_TEXT[other.presence].replace(/^./, function (c) { return c.toUpperCase(); })) : 'Не в сети') : 'Бывший участник';
    p.style.color = !other || !other.online ? '' : other.presence === 'dnd' ? 'var(--red)' : other.presence === 'idle' ? 'var(--yellow)' : 'var(--green)';
    renderPerson();
  }

  // Личная переписка: в правой панели — карточка собеседника.
  function renderPerson() {
    var box = $('sidePerson');
    if (!box || !channel) return;
    var m = memberById[channel.otherId];
    box.textContent = '';
    if (!m) { box.appendChild(el('div', 'side-empty', 'Этого человека больше нет в организации')); return; }
    var banner = el('div', 'side-person-banner'); banner.style.background = bannerOf(m);
    var avw = el('span', 'side-person-av'); var av = el('span', 'av av-lg'); fillAvatar(av, m.avatar, m.name);
    avw.appendChild(av); avw.appendChild(el('span', 'member-dot' + (m.online ? ' on ' + m.presence : '')));
    var name = el('div', 'side-person-name' + (m.nameStyle ? ' ns-' + m.nameStyle : ''), m.name);
    if (m.pro) { name.appendChild(document.createTextNode(' ')); name.appendChild(el('span', 'pro-badge', 'PRO')); }
    box.appendChild(banner); box.appendChild(avw); box.appendChild(name);
    box.appendChild(el('div', 'side-person-login', '@' + m.login));
    if (m.status) box.appendChild(el('div', 'pf-status', m.status));
    var dl = el('dl', 'pf-info');
    [['Статус', m.online ? PRESENCE_TEXT[m.presence] : 'не в сети'], ['Роль', m.role || (m.isOwner ? 'Владелец' : m.isAdmin ? 'Администратор' : 'Участник')], ['Отдел', m.dept], ['В CipherTrack', 'с ' + m.since]].forEach(function (r) {
      if (!r[1]) return;
      var d = el('div'); d.appendChild(el('dt', null, r[0])); d.appendChild(el('dd', null, r[1])); dl.appendChild(d);
    });
    box.appendChild(dl);
  }

  function bannerOf(m) {
    if (m.banner) return m.banner;
    return 'linear-gradient(135deg,' + (m.role ? m.color : colorFromName(m.name)) + ',#111318)';
  }

  // ---------- участники канала ----------

  var membersExpanded = false, MEMBERS_SHOWN = 6;
  function memberRow(m) {
    var b = el('button', 'member' + (m.online ? '' : ' offline'));
    b.type = 'button';
    var wrap = el('span', 'member-av');
    var av = el('span', 'av av-sm'); fillAvatar(av, m.avatar, m.name);
    wrap.appendChild(av); wrap.appendChild(el('span', 'member-dot' + (m.online ? ' on ' + m.presence : '')));
    var text = el('span', 'member-text');
    var name = el('div', 'member-name', m.name + (m.id === me.id ? ' (вы)' : ''));
    if (m.nameStyle) name.classList.add('ns-' + m.nameStyle); else if (m.role) name.style.color = m.color;
    if (m.pro) { name.appendChild(document.createTextNode(' ')); name.appendChild(el('span', 'pro-badge', 'PRO')); }
    text.appendChild(name);
    var sub = [m.role || (m.isOwner ? 'Владелец' : m.isAdmin ? 'Администратор' : ''), m.dept].filter(Boolean).join(' · ');
    text.appendChild(el('div', 'member-sub', sub || m.status || 'Участник'));
    b.appendChild(wrap); b.appendChild(text);
    b.addEventListener('click', function (e) { openProfile(m.id, e); });
    return b;
  }
  function renderMembers() {
    var list = $('membersList');
    if (!list) { paintDots(); return; }
    var arr = (data.channelMembers || []).map(function (id) { return memberById[id]; }).filter(Boolean);
    arr.sort(function (x, y) { return (y.online - x.online) || x.name.localeCompare(y.name, 'ru'); });
    var online = arr.filter(function (m) { return m.online; }).length;
    var count = $('membersCount'); if (count) { count.textContent = arr.length; count.title = online + ' в сети'; }
    var hc = $('headCount'); if (hc) hc.textContent = arr.length;
    list.textContent = '';
    (membersExpanded ? arr : arr.slice(0, MEMBERS_SHOWN)).forEach(function (m) { list.appendChild(memberRow(m)); });
    var more = $('membersMore');
    if (more) {
      more.hidden = arr.length <= MEMBERS_SHOWN;
      more.textContent = membersExpanded ? 'Свернуть' : 'Все участники (' + arr.length + ') →';
    }
    paintDots();
  }
  var membersMore = $('membersMore');
  if (membersMore) membersMore.addEventListener('click', function () { membersExpanded = !membersExpanded; renderMembers(); });

  // ---------- карточка участника ----------

  var profile = $('profile'), profileUserId = null;

  function roleInfo(name) { return data.roles.find(function (r) { return r.name === name; }); }
  function canManageRole(name) { var r = roleInfo(name); return data.canManageRoles && (!r || !r.allRights || data.isAdmin); }

  function openProfile(userId, e) {
    var m = memberById[userId];
    if (!m) return;
    profileUserId = userId;
    $('pfBanner').style.background = bannerOf(m);
    fillAvatar($('pfAv'), m.avatar, m.name);
    $('pfDot').className = 'member-dot' + (m.online ? ' on ' + m.presence : '');
    $('pfName').textContent = m.name;
    $('pfName').className = 'pop-name' + (m.nameStyle ? ' ns-' + m.nameStyle : '');
    if (m.pro) { $('pfName').appendChild(document.createTextNode(' ')); $('pfName').appendChild(el('span', 'pro-badge', 'PRO')); }
    $('pfLogin').textContent = '@' + m.login + (m.isOwner ? ' · владелец' : m.isAdmin ? ' · админ' : '');
    var st = $('pfStatus'); st.hidden = !m.status; st.textContent = m.status || '';
    $('pfPresence').textContent = m.online ? PRESENCE_TEXT[m.presence] : 'не в сети';
    $('pfPresence').className = 'pf-presence ' + (m.online ? m.presence : 'offline');
    $('pfDeptRow').hidden = !m.dept;
    $('pfDept').textContent = m.dept || '';
    $('pfSince').textContent = 'с ' + m.since;

    var roles = $('pfRoles');
    roles.textContent = '';
    var userRoles = (m.roles && m.roles.length ? m.roles : (m.role ? [m.role] : []));
    if (!userRoles.length) roles.appendChild(el('span', 'hint', 'Без роли — может читать и писать'));
    userRoles.forEach(function (name) {
      var info = roleInfo(name), color = info ? info.color : '#8b8b9a';
      var chip = el('span', 'chip'); chip.style.color = color; chip.style.borderColor = color + '55';
      var dot = el('i'); dot.style.background = color; chip.appendChild(dot);
      chip.appendChild(document.createTextNode(name));
      if (canManageRole(name) && (!m.isAdmin || data.isAdmin)) {
        var x = el('button'); x.appendChild(icon('x', 11)); x.type = 'button'; x.title = 'Снять роль'; x.setAttribute('aria-label', 'Снять роль');
        x.addEventListener('click', function () { changeRole('/Roles/RemoveRole', m, name); });
        chip.appendChild(x);
      }
      roles.appendChild(chip);
    });

    var select = $('pfAddRole');
    var available = data.roles.filter(function (r) { return userRoles.indexOf(r.name) === -1 && canManageRole(r.name); });
    select.hidden = !data.canManageRoles || !available.length || (m.isAdmin && !data.isAdmin);
    select.length = 1;
    available.forEach(function (r) { select.add(new Option(r.name, r.name)); });

    var self = m.id === me.id;
    var dm = $('pfDm');
    dm.hidden = self;
    dm.href = '/Chats/Dm/' + m.id;
    $('pfMention').hidden = self || !mainMentions;
    $('pfCall').hidden = self;
    $('pfSelf').hidden = !self;
    $('pfKick').hidden = !(data.canKick && !self && m.id !== data.ownerId && (!m.isAdmin || data.isAdmin));

    profile.hidden = false;
    var x0 = e ? e.clientX : window.innerWidth - 320, y0 = e ? e.clientY : 120;
    var w = profile.offsetWidth, h = profile.offsetHeight;
    profile.style.left = Math.max(8, Math.min(x0 - w - 12 > 8 && x0 > window.innerWidth / 2 ? x0 - w - 12 : x0 + 12, window.innerWidth - w - 8)) + 'px';
    profile.style.top = Math.max(8, Math.min(y0 - 40, window.innerHeight - h - 8)) + 'px';
  }
  $('pfCall').addEventListener('click', function () {
    profile.hidden = true;
    var url = '/Calls/Dm/' + profileUserId;
    if (window.CT && CT.openCall) CT.openCall(url); else location.href = url;
  });
  $('pfMention').addEventListener('click', function () {
    var m = memberById[profileUserId];
    profile.hidden = true;
    if (m && mainMentions) mainMentions.insert(m);
  });

  // Роли и кик: с антиподделочным токеном; сервер отвечает JSON { ok, error }.
  function post(url, body) {
    var t = document.querySelector('input[name="__RequestVerificationToken"]');
    var p = new URLSearchParams(body);
    if (t) p.append('__RequestVerificationToken', t.value);
    return fetch(url, { method: 'POST', headers: { 'X-Requested-With': 'fetch' }, body: p, credentials: 'same-origin' })
      .then(function (r) { if (!r.ok) throw new Error('Сервер не ответил — попробуйте ещё раз'); return r.json(); })
      .then(function (j) { if (j && j.ok === false) throw new Error(j.error || 'Не получилось'); return j; });
  }

  function changeRole(url, m, role) {
    post(url, { userId2: m.id, role: role }).then(function () {
      var roles = (m.roles || []).filter(function (r) { return r !== role; });
      if (url.indexOf('Add') !== -1) { roles.unshift(role); m.role = role; }
      else if (m.role === role) m.role = roles[0] || '';
      m.roles = roles;
      var info = roleInfo(m.role); m.color = info ? info.color : '#8b8b9a';
      renderMembers();
      openProfile(m.id);
    }).catch(function (e) { toast(e.message || 'Не хватает прав для изменения ролей'); });
  }

  $('pfAddRole').addEventListener('change', function () {
    var m = memberById[profileUserId];
    if (m && this.value) changeRole('/Roles/AddRole', m, this.value);
  });
  $('pfKick').addEventListener('click', function () {
    var m = memberById[profileUserId];
    if (!m || !confirm('Исключить «' + m.name + '» из организации?')) return;
    post('/Roles/KickMember', { userId2: m.id }).then(function () {
      members = members.filter(function (x) { return x.id !== m.id; });
      data.channelMembers = (data.channelMembers || []).filter(function (id) { return id !== m.id; });
      delete memberById[m.id];
      profile.hidden = true;
      renderMembers();
    }).catch(function (e) { toast(e.message || 'Не удалось исключить участника'); });
  });
  onDoc('mousedown', function (e) {
    if (!profile.hidden && !profile.contains(e.target) && !e.target.closest('.member,.msg-name,.av,.mention-tag,[data-profile]')) profile.hidden = true;
  });

  // ---------- контекстное меню сообщения ----------

  var menu = $('msgMenu'), menuMsg = null, menuInThread = false;
  function openMsgMenu(m, e, inThread) {
    menuMsg = m;
    menuInThread = !!inThread;
    var quick = $('menuReacts');
    quick.textContent = '';
    EMOJIS.slice(0, 6).forEach(function (code) {
      var b = el('button'); b.type = 'button'; b.setAttribute('aria-label', 'Реакция ' + code); b.appendChild(emojiNode(code));
      b.addEventListener('click', function () { menu.hidden = true; react(m.id, code); });
      quick.appendChild(b);
    });
    var other = el('button'); other.type = 'button'; other.title = 'Другая реакция'; other.setAttribute('aria-label', other.title); other.appendChild(icon('smile', 18));
    other.addEventListener('click', function (ev) { ev.stopPropagation(); var at = menu.getBoundingClientRect(); menu.hidden = true; openReactPicker(m.id, at); });
    quick.appendChild(other);
    menu.querySelector('[data-act="edit"]').hidden = !canEdit(m);
    menu.querySelector('[data-act="reply"]').hidden = !!inThread;
    menu.querySelector('[data-act="pin"]').hidden = !!inThread || !canPin(m);
    var pinLabel = menu.querySelector('[data-act="pin"] span');
    if (pinLabel) pinLabel.textContent = m.pinned ? 'Открепить' : 'Закрепить';
    menu.querySelector('[data-act="delete"]').hidden = !canDelete(m);
    var copyItem = menu.querySelector('[data-act="copy"]');
    if (copyItem) copyItem.hidden = !m.text;
    var aiTask = menu.querySelector('[data-act="aitask"]');
    if (aiTask) aiTask.hidden = !!(channel && channel.isDm) || !(m.text || '').trim();
    menu.hidden = false;
    menu.style.left = Math.min(e.clientX, window.innerWidth - menu.offsetWidth - 8) + 'px';
    menu.style.top = Math.min(e.clientY, window.innerHeight - menu.offsetHeight - 8) + 'px';
  }
  menu.addEventListener('click', function (e) {
    var act = e.target.closest('button') && e.target.closest('button').dataset.act;
    if (!act || !menuMsg) return;
    menu.hidden = true;
    if (act === 'reply') openThread(menuMsg.id);
    if (act === 'link') copyText(location.origin + '/Chats/Index?channelId=' + menuMsg.channelId + '&m=' + menuMsg.id);
    if (act === 'edit') startEdit(menuMsg, menuInThread);
    if (act === 'copy') copyText(menuMsg.text);
    if (act === 'pin') togglePin(menuMsg.id);
    if (act === 'delete') deleteMessage(menuMsg.id);
    if (act === 'task') messageToTask(menuMsg);
    if (act === 'aitask' && window.CTAi) CTAi.taskDraft(menuMsg.id);
  });
  onDoc('click', function (e) { if (!menu.contains(e.target)) menu.hidden = true; });

  // «Сделать задачей»: черновик задачи из текста сообщения, окно откроется на доске задач.
  function messageToTask(m) {
    var text = (m.text || '').trim();
    var first = text.split('\n')[0].trim();
    if (first.length > 120) first = first.slice(0, 117).trim() + '…';
    var from = channel && !channel.isDm ? 'Из канала #' + channel.name : 'Из личной переписки';
    var desc = from + (m.name ? ', автор: ' + m.name : '') + (text && text !== first ? '\n\n' + text : '');
    try { sessionStorage.setItem('ct-task-draft', JSON.stringify({ title: first || 'Задача из чата', desc: desc.slice(0, 4000) })); } catch (e) { /* приватный режим */ }
    location.href = '/Tasks/Index#new';
  }

  // ---------- окна каналов ----------

  function openModal(id) { $(id).classList.add('open'); var f = $(id).querySelector('input:not([type=hidden]):not([type=radio])'); if (f) setTimeout(function () { f.focus(); }, 30); }
  function closeModals() { document.querySelectorAll('.modal-ov.open').forEach(function (m) { m.classList.remove('open'); }); }

  document.querySelectorAll('[data-close]').forEach(function (b) { b.addEventListener('click', closeModals); });
  document.querySelectorAll('.modal-ov').forEach(function (ov) { ov.addEventListener('mousedown', function (e) { if (e.target === ov) closeModals(); }); });
  onDoc('keydown', function (e) {
    if (e.key === 'Escape') { closeModals(); profile.hidden = true; menu.hidden = true; var p = $('pinsPop'); if (p) p.hidden = true; }
  });

  document.querySelectorAll('[data-create-cat]').forEach(function (b) {
    b.addEventListener('click', function () { $('newCat').value = b.dataset.createCat; $('newName').value = ''; openModal('mCreate'); });
  });

  var privateBox = $('setPrivate');
  function syncPrivate() { $('setRolesBox').hidden = !privateBox.checked; $('setPrivateValue').value = privateBox.checked ? 'true' : 'false'; }
  if (privateBox) privateBox.addEventListener('change', syncPrivate);

  document.querySelectorAll('.cx-ch-gear').forEach(function (b) {
    b.addEventListener('click', function (e) {
      e.preventDefault(); e.stopPropagation();
      var s = JSON.parse(b.dataset.settings);
      $('setId').value = s.id; $('delId').value = s.id;
      $('setName').value = s.name; $('setDesc').value = s.description || '';
      var type = s.type === 'announce' ? 'announce' : 'text';
      document.querySelectorAll('#settingsForm input[name="type"]').forEach(function (r) { r.checked = r.value === type; });
      privateBox.checked = !!s.isPrivate || s.type === 'locked';
      var checks = $('setRoleChecks'); checks.textContent = '';
      data.roles.forEach(function (r) {
        var label = el('label'); var cb = el('input'); cb.type = 'checkbox'; cb.value = r.name;
        cb.checked = s.allowedRoles.indexOf(r.name) !== -1;
        var dot = el('i'); dot.style.cssText = 'width:8px;height:8px;border-radius:50%;background:' + r.color;
        label.appendChild(cb); label.appendChild(dot); label.appendChild(document.createTextNode(r.name));
        checks.appendChild(label);
      });
      $('setRolesEmpty').hidden = data.roles.length > 0;
      syncPrivate();
      openModal('mSettings');
    });
  });
  var settingsForm = $('settingsForm');
  if (settingsForm) settingsForm.addEventListener('submit', function () {
    var roles = Array.prototype.map.call(settingsForm.querySelectorAll('#setRoleChecks input:checked'), function (c) { return c.value; });
    $('setRoles').value = JSON.stringify(roles);
  });

  // ---------- перетаскивание каналов (внутри своей категории) ----------

  if (data.canManageChannels) {
    var dragged = null;
    document.querySelectorAll('.cx-list[data-category] .cx-ch').forEach(function (li) {
      li.addEventListener('dragstart', function (e) {
        dragged = li; li.classList.add('dragging'); document.body.classList.add('is-dragging');
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', li.dataset.id);
      });
      li.addEventListener('dragend', function () {
        li.classList.remove('dragging'); document.body.classList.remove('is-dragging');
        document.querySelectorAll('.drop-before,.drop-after').forEach(function (x) { x.classList.remove('drop-before', 'drop-after'); });
        dragged = null;
      });
      li.addEventListener('dragover', function (e) {
        if (!dragged || dragged === li || dragged.parentNode !== li.parentNode) return;
        e.preventDefault();
        var after = e.clientY > li.getBoundingClientRect().top + li.offsetHeight / 2;
        li.classList.toggle('drop-after', after); li.classList.toggle('drop-before', !after);
      });
      li.addEventListener('dragleave', function () { li.classList.remove('drop-before', 'drop-after'); });
      li.addEventListener('drop', function (e) {
        if (!dragged || dragged.parentNode !== li.parentNode) return;
        e.preventDefault();
        var after = li.classList.contains('drop-after');
        li.classList.remove('drop-before', 'drop-after');
        li.parentNode.insertBefore(dragged, after ? li.nextSibling : li);
        var ids = Array.prototype.map.call(document.querySelectorAll('.cx-list[data-category] .cx-ch'), function (x) { return +x.dataset.id; });
        fetch('/Chats/Reorder', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(ids) })
          .then(function (r) { if (!r.ok) throw new Error(); })
          .catch(function () { toast('Не удалось сохранить порядок'); });
      });
    });
  }

  // ---------- список чатов: вкладки, время, непрочитанные ----------

  function shortTime(iso) {
    if (!iso) return '';
    var d = new Date(iso);
    if (isNaN(d)) return '';
    var label = dayLabel(d);
    if (label === 'Сегодня') return hhmm(d);
    if (label === 'Вчера') return 'вчера';
    var now = new Date();
    return d.toLocaleDateString('ru-RU', d.getFullYear() === now.getFullYear() ? { day: 'numeric', month: 'short' } : { day: '2-digit', month: '2-digit', year: '2-digit' }).replace('.', '');
  }
  function paintTimes() { document.querySelectorAll('.cx-ch-time').forEach(function (t) { t.textContent = shortTime(t.dataset.at); }); }
  function clearRow(id) {
    var li = document.querySelector('.cx-ch[data-id="' + id + '"]');
    if (!li) return;
    li.classList.remove('has-unread', 'has-mention');
    var b = li.querySelector('.cx-unread'); if (b) { b.hidden = true; b.textContent = ''; }
    updateTabs();
  }
  var TABS_KEY = 'ct-chat-tab';
  function currentTab() { try { return sessionStorage.getItem(TABS_KEY) || 'all'; } catch (e) { return 'all'; } }
  function updateTabs() {
    var list = $('chatList'); if (!list) return;
    var unread = list.querySelectorAll('.cx-ch.has-unread').length, mention = list.querySelectorAll('.cx-ch.has-mention').length;
    var tu = $('tabUnread'), tm = $('tabMention');
    if (tu) { tu.hidden = !unread; tu.textContent = unread; }
    if (tm) { tm.hidden = !mention; tm.textContent = mention; }
    var tab = list.dataset.filter;
    var visible = 0;
    list.querySelectorAll('.cx-list').forEach(function (ul) {
      var any = false;
      ul.querySelectorAll('.cx-ch').forEach(function (li) {
        var show = tab === 'all' || (tab === 'unread' && li.classList.contains('has-unread')) || (tab === 'mention' && li.classList.contains('has-mention')) || li.classList.contains('active');
        li.hidden = !show;
        if (show) { any = true; visible++; }
      });
      var cat = ul.previousElementSibling;
      if (cat && cat.classList.contains('cx-cat')) cat.hidden = tab !== 'all' && !any;
    });
    var empty = $('tabEmpty');
    if (empty) {
      var nothing = tab !== 'all' && !list.querySelector('.cx-ch:not([hidden]):not(.active)');
      empty.hidden = !nothing;
      empty.textContent = tab === 'unread' ? 'Всё прочитано 🎉' : 'Вас пока никто не упоминал';
    }
  }
  document.querySelectorAll('.cx-tabs [data-tab]').forEach(function (b) {
    b.addEventListener('click', function () {
      try { sessionStorage.setItem(TABS_KEY, b.dataset.tab); } catch (e) { /* приватный режим */ }
      applyTab(b.dataset.tab);
    });
  });
  function applyTab(tab) {
    var list = $('chatList'); if (!list) return;
    list.dataset.filter = tab;
    document.querySelectorAll('.cx-tabs [data-tab]').forEach(function (x) { var on = x.dataset.tab === tab; x.classList.toggle('on', on); x.setAttribute('aria-selected', on ? 'true' : 'false'); });
    updateTabs();
  }
  timers.push(setInterval(paintTimes, 60000));

  // «/» — к поиску сообщений (если не печатаешь в поле).
  onDoc('keydown', function (e) {
    if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
    var t = e.target;
    if (t && (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.tagName === 'SELECT' || t.isContentEditable)) return;
    var s = $('chatSearch'); if (!s) return;
    e.preventDefault(); s.focus();
  });
  onDoc('visibilitychange', function () { if (document.hidden) clearTimeout(readTimer); });

  // Клик по @упоминанию или имени в шапке — карточка человека; файл-фото в панели — просмотр.
  onDoc('click', function (e) {
    var tag = e.target.closest && e.target.closest('.mention-tag[data-user],[data-profile]');
    if (tag) { e.preventDefault(); openProfile(+(tag.dataset.user || tag.dataset.profile), e); return; }
    var ph = e.target.closest && e.target.closest('.side-file[data-photo]');
    if (ph) { e.preventDefault(); openPhoto(ph.getAttribute('data-photo')); }
  });

  // ---------- старт ----------

  document.querySelectorAll('[data-av]').forEach(function (n) { fillAvatar(n, n.dataset.av, n.dataset.name); });
  renderAll();
  renderMembers();
  updateDmPresence();
  markDrafts();
  paintTimes();
  paintMuted();
  applyTab(currentTab());
  if (data.jumpTo && msgsEl && msgsEl.querySelector('.msg[data-id="' + data.jumpTo + '"]')) {
    var target = msgsEl.querySelector('.msg[data-id="' + data.jumpTo + '"]');
    msgsEl.style.scrollBehavior = 'auto';
    target.scrollIntoView({ block: 'center' });
    msgsEl.style.scrollBehavior = '';
    target.classList.add('flash');
  } else if (newSince && msgsEl && msgsEl.querySelector('.new-msgs')) {
    var mark = msgsEl.querySelector('.new-msgs');
    msgsEl.style.scrollBehavior = 'auto';
    msgsEl.scrollTop = Math.max(0, mark.offsetTop - 80);
    msgsEl.style.scrollBehavior = '';
  } else scrollBottom();
  if (data.openThread) openThread(data.openThread);
  if (waiting) {
    msgsEl.setAttribute('aria-busy','true');
    msgsEl.textContent = '';
    msgsEl.appendChild(el('div','msgs-empty','Синхронизация…'));
    cache?.load().then(([rows, recent]) => {
      if (stopped() || !waiting || revision) return;
      if (Array.isArray(rows)) paintList(rows);
      if (Array.isArray(recent) && recent.every(m => m.channelId === channelId)) {
        showHistory(recent,true,0);
        setConn('','обновление…');
      }
    });
    fallbackTimer = setTimeout(() => { if (waiting && !syncing) syncHistory(); },2200);
  } else scheduleCache();
  connect();

  return {
    flushDraft: function () { if (typeof saveDraft === 'function') saveDraft(); },
    teardown: function () {
      if (typeof saveDraft === 'function') saveDraft();
      ctl.abort();
      hubHandlers.forEach(function (h) { hub.off(h[0], h[1]); });
      timers.forEach(clearInterval);
      cleanups.forEach(function (fn) { try { fn(); } catch (e) { /* уже остановлено */ } });
      Object.keys(typingTimers).forEach(function (k) { clearTimeout(typingTimers[k].timer); });
      hooks = {};
    }
  };
  }

  // ---------- мягкое переключение каналов (без перезагрузки страницы) ----------

  var currentData = JSON.parse(document.getElementById('chat-data').textContent);
  var app = boot();
  var pending = null;

  // ---------- звонки в каналах ----------
  // Звонок идёт в отдельном окне (/Calls/Room/id); здесь — значки «в звонке» у каналов и полоса над перепиской.
  var calls = {};
  var PHONE = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/></svg>';
  function loadCalls() {
    calls = {};
    var c = currentData.calls || {};
    Object.keys(c).forEach(function (k) { if (c[k] && c[k].count > 0) calls[k] = c[k]; });
  }
  function callWord(n) { var m10 = n % 10, m100 = n % 100; return m10 === 1 && m100 !== 11 ? 'участник' : m10 >= 2 && m10 <= 4 && (m100 < 10 || m100 >= 20) ? 'участника' : 'участников'; }
  function callAvatar(u) {
    var s = document.createElement('span');
    s.className = 'av av-xs';
    s.title = u.name;
    var name = u.name || '?';
    if (typeof u.avatar === 'string' && (u.avatar.indexOf('/') === 0 && u.avatar.indexOf('//') !== 0 || /^https:\/\//i.test(u.avatar))) {
      var img = new Image(); img.alt = ''; img.src = u.avatar; s.appendChild(img);
    } else {
      var h = 0; for (var i = 0; i < name.length; i++) h = (h * 31 + name.charCodeAt(i)) % 360;
      s.textContent = name.charAt(0).toUpperCase(); s.style.background = 'hsl(' + h + ',55%,45%)';
    }
    return s;
  }
  function renderCalls() {
    var meId = currentData.me.id;
    document.querySelectorAll('.cx-ch[data-id]').forEach(function (li) {
      var c = calls[li.dataset.id];
      var link = li.querySelector('.cx-ch-top');
      if (!link) return;
      var b = link.querySelector('.cx-call');
      if (!c) { if (b) b.remove(); li.classList.remove('has-call'); return; }
      if (!b) { b = document.createElement('span'); b.className = 'cx-call'; link.insertBefore(b, link.querySelector('.cx-ch-time')); }
      b.innerHTML = PHONE + '<span>' + c.count + '</span>';
      b.title = 'Идёт звонок: ' + c.users.map(function (u) { return u.name; }).join(', ');
      li.classList.add('has-call');
    });
    var bar = document.getElementById('callBar');
    var btn = document.querySelector('[data-call-open]');
    if (!bar) return;
    var c = calls[bar.dataset.ch];
    var inCall = !!(c && c.users.some(function (u) { return u.id === meId; }));
    if (btn) {
      btn.classList.toggle('live', !!c);
      var t = btn.querySelector('.call-btn-txt');
      var dmHead = bar.dataset.dm === '1';
      if (t) t.textContent = inCall ? 'В звонке' : c ? (dmHead ? 'Ответить' : 'Войти в звонок') : (dmHead ? 'Позвонить' : 'Звонок');
    }
    if (!c) { bar.hidden = true; bar.textContent = ''; return; }
    bar.hidden = false;
    bar.textContent = '';
    var avs = document.createElement('span'); avs.className = 'cx-callbar-avs';
    c.users.slice(0, 5).forEach(function (u) { avs.appendChild(callAvatar(u)); });
    var txt = document.createElement('span'); txt.className = 'cx-callbar-txt';
    var dmBar = bar.dataset.dm === '1';
    var strong = document.createElement('b'); strong.textContent = inCall ? 'Вы в звонке' : dmBar ? 'Вам звонят' : 'Идёт звонок';
    var sub = document.createElement('span'); sub.textContent = c.count + ' ' + callWord(c.count) + ' · ' + c.users.slice(0, 3).map(function (u) { return u.name; }).join(', ') + (c.users.length > 3 ? '…' : '');
    txt.appendChild(strong); txt.appendChild(sub);
    var go = document.createElement('button'); go.type = 'button'; go.className = 'btn sm ' + (inCall ? '' : 'primary'); go.setAttribute('data-call-open', bar.dataset.ch);
    go.textContent = inCall ? 'Открыть окно звонка' : dmBar ? 'Ответить' : 'Присоединиться';
    bar.appendChild(avs); bar.appendChild(txt); bar.appendChild(go);
  }
  function openCall(id) {
    var url = '/Calls/Room/' + id;
    if (window.CT && CT.openCall) { CT.openCall(url); return; }
    var small = window.matchMedia('(max-width: 860px), (pointer: coarse)').matches;
    if (small) { location.href = url; return; }
    if (window.chrome && window.chrome.webview) { window.open(url, '_blank'); return; } // приложение откроет отдельное окно
    var w = null;
    try { w = window.open('', 'ct-call', 'popup=yes,width=1180,height=760'); } catch (e) { w = null; }
    if (!w) { location.href = url; return; }
    var same = false;
    try { same = w.location.pathname === url; } catch (e) { same = false; }
    if (!same) w.location.href = url;
    try { w.focus(); } catch (e) { /* окно уже в фокусе */ }
  }
  document.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('[data-call-open]');
    if (!b) return;
    e.preventDefault();
    openCall(b.getAttribute('data-call-open'));
  });
  hub.on('callRoom', function (room) {
    if (!room) return;
    if (room.count > 0) calls[room.channelId] = room; else delete calls[room.channelId];
    renderCalls();
  });
  hub.on('callStart', function (n) {
    var meId = currentData.me.id;
    if (!n || n.userId === meId) return;
    if (window.CT && window.CT.notify) window.CT.notify({ title: n.title, text: n.text, url: n.url, tag: 'ct-call-' + n.channelId, orgId: n.orgId, org: n.org });
  });
  loadCalls();
  renderCalls();
  // Входящие личные звонки — общий обработчик из ui.js (он подключается чуть позже).
  (function attachRing() {
    if (window.CT && window.CT.attachCalls) window.CT.attachCalls(hub, currentData.me.id);
    else setTimeout(attachRing, 60);
  })();
  var SWAP = ['.cx', '#profile', '#msgMenu', '#mCreate', '#mSettings'];

  function chatUrl(a) {
    if (!a || !a.href || a.target || a.hasAttribute('download')) return null;
    var u = new URL(a.href, location.href);
    if (u.origin !== location.origin || !/^\/Chats(\/(Index|Dm)(\/\d+)?)?\/?$/i.test(u.pathname)) return null;
    return u.pathname + u.search;
  }
  function cancelNavigation() {
    if (!pending) return;
    cancelAnimationFrame(pending.frame);
    pending.controller.abort();
    pending = null;
    document.querySelector('.cx').classList.remove('cx-switching');
  }

  // Загружаем только выбранный канал: открытие отмечает его прочитанным.
  function go(url, push) {
    if (pending && pending.url === url && pending.push === push) return;
    cancelNavigation();
    if (push && location.pathname + location.search === url && !/\/Dm/i.test(url)) {
      // На телефоне после кнопки «Назад» этот чат уже загружен, но скрыт списком.
      if (currentData.channel && /[?&]channelId=/.test(url)) document.querySelector('.cx').classList.remove('m-list');
      return;
    }
    var request = pending = { url: url, push: push, controller: new AbortController() };
    document.querySelector('.cx').classList.add('cx-switching');
    // Несколько нажатий до следующего кадра дают один запрос.
    request.frame = requestAnimationFrame(function () { if (pending === request) loadChannel(request); });
  }

  async function loadChannel(request) {
    var url = request.url, push = request.push;
    try {
      var res = await fetch(url, {
        credentials: 'same-origin', cache: 'no-store', signal: request.controller.signal,
        headers: { 'X-Requested-With': 'soft-nav' }
      });
      var html = await res.text();
      if (pending !== request) return;
      var doc = new DOMParser().parseFromString(html, 'text/html');
      var dataEl = doc.getElementById('chat-data');
      if (!res.ok || !dataEl || !doc.querySelector('.cx')) { location.href = url; return; }
      var nextData = JSON.parse(dataEl.textContent);
      if (nextData.me.id !== currentData.me.id || nextData.organizationId !== currentData.organizationId || nextData.canManageChannels !== currentData.canManageChannels) {
        location.href = res.url || url;
        return;
      }
      app.teardown();
      SWAP.forEach(function (sel) {
        var oldNode = document.querySelector(sel), newNode = doc.querySelector(sel);
        if (oldNode && newNode) oldNode.replaceWith(document.adoptNode(newNode));
      });
      document.getElementById('chat-data').replaceWith(document.adoptNode(dataEl));
      currentData = nextData;
      document.title = doc.title;
      var finalUrl = new URL(res.url || url, location.href);
      if (push) history.pushState({ ctChat: 1 }, '', finalUrl.pathname + finalUrl.search);
      else if (location.pathname + location.search !== finalUrl.pathname + finalUrl.search) history.replaceState({ ctChat: 1 }, '', finalUrl.pathname + finalUrl.search);
      app = boot();
      loadCalls();
      renderCalls();
    } catch (err) {
      if (pending === request) location.href = url;
    } finally {
      if (pending === request) {
        pending = null;
        document.querySelector('.cx').classList.remove('cx-switching');
      }
    }
  }

  document.addEventListener('click', function (e) {
    if (e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    var a = e.target.closest && e.target.closest('a[href]');
    var url = chatUrl(a);
    if (!url) {
      if (a && !a.target && !a.hasAttribute('download') && a.closest('.sb')) cancelNavigation();
      return;
    }
    e.preventDefault();
    go(url, true);
  });
  window.addEventListener('popstate', function () { go(location.pathname + location.search, false); });
  window.addEventListener('pagehide', function () { cancelNavigation(); app.flushDraft(); });

})();
