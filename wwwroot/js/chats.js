// CipherTrack — чаты в реальном времени (SignalR).
(function () {
  'use strict';

  // Одно соединение с сервером на всё время жизни страницы: при переключении канала
  // страница не перезагружается — меняется только содержимое чата (см. «мягкое переключение» внизу).
  var hub = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/chat')
    .withAutomaticReconnect([0, 1000, 3000, 5000, 10000, 20000])
    .build();
  var hooks = {};
  hub.onreconnecting(function () { if (hooks.reconnecting) hooks.reconnecting(); });
  hub.onreconnected(function () { if (hooks.reconnected) hooks.reconnected(); });
  hub.onclose(function () { if (hooks.closed) hooks.closed(); });

  function lsGet(k) { try { return localStorage.getItem(k) || ''; } catch (e) { return ''; } }
  function lsSet(k, v) { try { if (v) localStorage.setItem(k, v); else localStorage.removeItem(k); } catch (e) { /* приватный режим */ } }

  function boot() {
  var ctl = new AbortController(), hubHandlers = [], timers = [], cleanups = [];
  function onDoc(type, fn) { document.addEventListener(type, fn, { signal: ctl.signal }); }
  function hubOn(name, fn) { hub.on(name, fn); hubHandlers.push([name, fn]); }


  var data = JSON.parse(document.getElementById('chat-data').textContent);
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

  var $ = function (id) { return document.getElementById(id); };
  var msgsEl = $('msgs');
  var messages = data.messages.slice();
  var GROUP_GAP_MS = 5 * 60 * 1000;
  var EMOJIS = ['😀','😂','😊','😍','🤔','😎','😅','😭','😡','👍','👎','👏','🙏','💪','🔥','✨','🎉','❤️','💯','✅','❌','⚡','📌','💬','👀','🤝','🚀','☕','🎯','📢','🫡','👋'];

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
    x: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
    message: '<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>',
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
      if (m.index > last) container.appendChild(document.createTextNode(text.slice(last, m.index)));
      var a = el('a', null, m[0]);
      a.href = m[0]; a.target = '_blank'; a.rel = 'noopener noreferrer';
      container.appendChild(a);
      last = m.index + m[0].length;
    }
    if (last < text.length) container.appendChild(document.createTextNode(text.slice(last)));
  }

  function dayLabel(d) {
    var today = new Date(); today.setHours(0, 0, 0, 0);
    var that = new Date(d); that.setHours(0, 0, 0, 0);
    var diff = Math.round((today - that) / 86400000);
    if (diff === 0) return 'Сегодня';
    if (diff === 1) return 'Вчера';
    return that.toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: that.getFullYear() === today.getFullYear() ? undefined : 'numeric' });
  }

  function hhmm(d) { return d.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' }); }
  // Время сообщения по часам этого компьютера (сервер присылает время со смещением).
  function msgTime(m) {
    var d = new Date(m.createdAt);
    if (isNaN(d)) return m.time;
    return d.toLocaleDateString('ru-RU', { day: '2-digit', month: '2-digit' }) + ' ' + hhmm(d);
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

  function buildMessage(m, prev) {
    var date = new Date(m.createdAt);
    var prevDate = prev ? new Date(prev.createdAt) : null;
    var newDay = !prevDate || prevDate.toDateString() !== date.toDateString();
    var grouped = !newDay && prev.userId === m.userId && date - prevDate < GROUP_GAP_MS;

    var frag = document.createDocumentFragment();
    if (newDay) frag.appendChild(el('div', 'day', dayLabel(date)));

    var row = el('div', 'msg' + (grouped ? '' : ' first'));
    row.dataset.id = m.id;
    if (me.name && m.userId !== me.id && m.text.indexOf('@' + me.name) !== -1) row.classList.add('mention');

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
    if (m.text || m.pinned) {
    var text = el('div', 'msg-text');
    renderText(text, m.text);
    if (m.pinned) { var pin = el('span', 'msg-pin'); pin.appendChild(icon('pin', 12)); pin.title = 'Закреплено'; text.appendChild(pin); }
    body.appendChild(text);
    }
    row.appendChild(body);

    var tools = el('div', 'msg-tools');
    if (m.text) tools.appendChild(toolButton('copy', 'Копировать', function () { copyText(m.text); }));
    if (canPin(m)) tools.appendChild(toolButton('pin', m.pinned ? 'Открепить' : 'Закрепить', function () { togglePin(m.id); }, m.pinned ? 'on' : ''));
    if (canDelete(m)) tools.appendChild(toolButton('trash', 'Удалить', function () { deleteMessage(m.id); }, 'danger'));
    row.appendChild(tools);
    row.addEventListener('contextmenu', function (e) { e.preventDefault(); openMsgMenu(m, e); });
    // Телефон: долгое нажатие открывает то же меню (копировать, закрепить, удалить).
    var pressTimer = null;
    row.addEventListener('touchstart', function (e) {
      if (e.touches.length !== 1 || (e.target.closest && e.target.closest('a, button'))) return;
      var t = e.touches[0], at = { clientX: t.clientX, clientY: t.clientY };
      pressTimer = setTimeout(function () { pressTimer = null; if (navigator.vibrate) navigator.vibrate(12); openMsgMenu(m, at); }, 480);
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
      messages.forEach(function (m, i) { frag.appendChild(buildMessage(m, messages[i - 1])); });
      msgsEl.appendChild(frag);
    }
    renderPins();
  }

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
  }

  function renderPins() {
    var list = $('pinsList'), count = $('pinsCount');
    if (!list) return;
    var pins = messages.filter(function (m) { return m.pinned; });
    count.textContent = pins.length;
    list.textContent = '';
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
    addMessage(m);
  });
  hubOn('deleted', function (id) {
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

  // Люди «в сети» и на других страницах приложения — раз в минуту сверяем статусы с сервером.
  function refreshPresence() {
    if (document.hidden) return;
    fetch('/Presence/Org', { credentials: 'same-origin', cache: 'no-store' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (map) {
        if (!map) return;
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

  hubOn('dmNotify', function (channelId, m) {
    if (channel && channel.id === channelId) return;
    var li = document.querySelector('#dmList .cx-ch[data-id="' + channelId + '"]');
    if (!li) li = addDmItem(channelId, m.userId, m.name, m.avatar);
    var badge = li.querySelector('.cx-unread');
    badge.hidden = false;
    badge.textContent = (parseInt(badge.textContent || '0', 10) || 0) + 1;
  });

  function addDmItem(channelId, userId, name, avatar) {
    var hint = $('dmHint'); if (hint) hint.remove();
    var li = el('li', 'cx-ch cx-dm');
    li.dataset.id = channelId; li.dataset.user = userId;
    var a = el('a', 'cx-ch-link'); a.href = '/Chats/Index?channelId=' + channelId;
    var av = el('span', 'av av-xs'); fillAvatar(av, avatar, name);
    a.appendChild(av); a.appendChild(el('span', 'cx-ch-name', name));
    var badge = el('span', 'cx-unread'); badge.hidden = true; a.appendChild(badge);
    li.appendChild(a);
    $('dmList').appendChild(li);
    return li;
  }

  function notify(m) {
    if (!window.CT || !CT.notify) return;
    CT.notify({ title: m.name, text: preview(m), url: '/Chats/Index?channelId=' + m.channelId, tag: 'ct-' + m.channelId });
  }

  // Сообщение в другом канале или личке: отметка непрочитанного и уведомление.
  hubOn('notify', function (n) {
    if (!n || n.userId === me.id || (channel && channel.id === n.channelId)) return;
    if (!n.isDm) {
      var li = document.querySelector('.cx-ch[data-id="' + n.channelId + '"]');
      var badge = li && li.querySelector('.cx-unread');
      if (badge) { badge.hidden = false; badge.textContent = (parseInt(badge.textContent || '0', 10) || 0) + 1; }
    }
    if (window.CT && CT.notify) CT.notify({ title: n.title, text: n.text, url: n.url, tag: 'ct-' + n.channelId });
  });

  hubOn('support', function (n) { if (window.CT && CT.onSupport) CT.onSupport(n); });
  hubOn('finance', function (n) { if (window.CT && CT.onFinance) CT.onFinance(n); });
  hubOn('task', function (n) { if (window.CT && CT.onTask) CT.onTask(n); });
  hooks.reconnecting = function () { setConn('', 'переподключение…'); };
  hooks.reconnected = function () { setConn('ok', 'в сети'); joinChannel(); };
  hooks.closed = function () { setConn('bad', 'нет связи'); setTimeout(start, 5000); };

  function joinChannel() {
    if (!channel) return Promise.resolve();
    return hub.invoke('JoinChannel', channel.id);
  }

  function start() {
    if (hub.state === signalR.HubConnectionState.Connected) { setConn('ok', 'в сети'); return joinChannel(); }
    if (hub.state !== signalR.HubConnectionState.Disconnected) return Promise.resolve(); // подключается — onreconnected сам войдёт в канал
    return hub.start()
      .then(function () { setConn('ok', 'в сети'); return joinChannel(); })
      .catch(function () { setConn('bad', 'нет связи'); setTimeout(start, 5000); });
  }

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
      var link = li.querySelector('.cx-ch-link');
      if (!link) return;
      var has = !(channel && +li.dataset.id === channel.id) && !!lsGet(DRAFT + li.dataset.id);
      var tag = link.querySelector('.cx-draft');
      if (has && !tag) { tag = el('span', 'cx-draft', 'черновик'); tag.title = 'Здесь есть неотправленный текст'; link.insertBefore(tag, link.querySelector('.cx-unread')); }
      else if (!has && tag) tag.remove();
    });
  }

  // ---------- поле ввода ----------

  var form = $('composer'), input = $('input');
  if (form && input) {
    var autosize = function () { input.style.height = 'auto'; input.style.height = Math.min(input.scrollHeight, 160) + 'px'; };
    var draftKey = channel ? DRAFT + channel.id : '', draftTimer = null;
    saveDraft = function () {
      clearTimeout(draftTimer); draftTimer = null;
      if (draftKey) lsSet(draftKey, input.value.trim() ? input.value.slice(0, 4000) : '');
    };
    var fitInput = autosize;
    autosize = function () { fitInput(); clearTimeout(draftTimer); draftTimer = setTimeout(saveDraft, 300); };
    var savedDraft = lsGet(draftKey);
    if (savedDraft) { input.value = savedDraft; fitInput(); }
    if (window.innerWidth > 760) { input.focus(); input.selectionStart = input.selectionEnd = input.value.length; }
    var lastTyping = 0;

    input.addEventListener('input', function () {
      autosize(); updateSendMode();
      var now = Date.now();
      if (connected() && input.value.trim() && now - lastTyping > 2500) { lastTyping = now; hub.invoke('Typing', channel.id).catch(function () {}); }
    });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); send(); }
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
    var photoInput = $('photoInput'), preview = $('photoPreview');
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

    function clearPhoto() {
      if (pendingPhoto && pendingPhoto.url) URL.revokeObjectURL(pendingPhoto.url);
      pendingPhoto = null; preview.hidden = true; photoInput.value = '';
      updateSendMode();
    }
    function showAttachment(kind, blob, name) {
      clearPhoto();
      pendingPhoto = { kind: kind, blob: blob, name: name, url: kind === 'photo' ? URL.createObjectURL(blob) : '' };
      var img = $('photoPreviewImg'), ico = $('filePreviewIco');
      img.hidden = kind !== 'photo'; if (ico) ico.hidden = kind === 'photo';
      if (kind === 'photo') img.src = pendingPhoto.url; else img.removeAttribute('src');
      $('photoPreviewInfo').textContent = (kind === 'file' ? name + ' · ' : '') + fmtSize(blob.size) + ' · Enter — отправить';
      preview.hidden = false;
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
      sendBtn.disabled = true; preview.classList.add('sending');
      upload(isPhoto ? '/Chats/SendImage' : '/Chats/SendFile', fd, isPhoto ? 'фото' : 'файл')
        .then(function () {
          if (pendingPhoto === sending) clearPhoto();
          input.value = ''; autosize(); updateSendMode();
        })
        .catch(function (e) { toast(e && e.message && e.message !== 'Failed to fetch' ? e.message : 'Не удалось отправить — проверь соединение'); })
        .finally(function () { sendBtn.disabled = false; preview.classList.remove('sending'); input.focus(); });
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
    EMOJIS.forEach(function (e) {
      var b = el('button', null, e); b.type = 'button';
      b.addEventListener('click', function () {
        var s = input.selectionStart || input.value.length;
        input.value = input.value.slice(0, s) + e + input.value.slice(input.selectionEnd || s);
        input.focus(); input.selectionStart = input.selectionEnd = s + e.length;
        autosize();
      });
      pop.appendChild(b);
    });
    $('emojiBtn').addEventListener('click', function (e) { e.stopPropagation(); pop.hidden = !pop.hidden; });
    onDoc('click', function (e) { if (!pop.contains(e.target)) pop.hidden = true; });

    input.focus();
  }

  // ---------- шапка ----------

  var pinsToggle = $('pinsToggle');
  if (pinsToggle) {
    pinsToggle.addEventListener('click', function (e) { e.stopPropagation(); $('pinsPop').hidden = !$('pinsPop').hidden; });
    onDoc('click', function (e) { var p = $('pinsPop'); if (p && !p.contains(e.target)) p.hidden = true; });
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
    var membersBox = document.querySelector('.cx-members');
    if (membersBox) {
      var x = el('button', 'm-members-close', '×'); x.type = 'button'; x.setAttribute('aria-label', 'Закрыть');
      x.addEventListener('click', function () { cxBox.classList.remove('show-members'); });
      membersBox.insertBefore(x, membersBox.firstChild);
    }
  })();

  var membersToggle = $('membersToggle');
  var cx = document.querySelector('.cx');
  if (localStorage.getItem('ct-members-hidden') === '1') cx.classList.add('no-members');
  if (membersToggle) {
    membersToggle.addEventListener('click', function () {
      if (window.innerWidth <= 1180) { cx.classList.toggle('show-members'); return; }
      cx.classList.toggle('no-members');
      localStorage.setItem('ct-members-hidden', cx.classList.contains('no-members') ? '1' : '0');
    });
  }

  function updateDmPresence() {
    var p = $('dmPresence');
    if (!p || !channel || !channel.isDm) return;
    var li = document.querySelector('#dmList .cx-ch.active');
    var other = li && memberById[li.dataset.user];
    p.textContent = PRESENCE_TEXT[other ? other.presence : 'offline'];
    p.style.color = !other || !other.online ? '' : other.presence === 'dnd' ? 'var(--red)' : other.presence === 'idle' ? 'var(--yellow)' : 'var(--green)';
  }

  // ---------- участники ----------

  function renderMembers() {
    var list = $('membersList');
    list.textContent = '';
    var online = members.filter(function (m) { return m.online; });
    var offline = members.filter(function (m) { return !m.online; });
    [['В сети', online], ['Не в сети', offline]].forEach(function (group) {
      if (!group[1].length) return;
      list.appendChild(el('div', 'mg-title', group[0] + ' — ' + group[1].length));
      group[1].forEach(function (m) {
        var b = el('button', 'member' + (m.online ? '' : ' offline'));
        b.type = 'button';
        var wrap = el('span', 'member-av');
        var av = el('span', 'av av-sm'); fillAvatar(av, m.avatar, m.name);
        wrap.appendChild(av); wrap.appendChild(el('span', 'member-dot' + (m.online ? ' on ' + m.presence : '')));
        var text = el('span', 'member-text');
        var name = el('div', 'member-name', m.name + (m.id === me.id ? ' (ты)' : ''));
        if (m.nameStyle) name.classList.add('ns-' + m.nameStyle); else if (m.role) name.style.color = m.color;
        if (m.pro) { name.appendChild(document.createTextNode(' ')); name.appendChild(el('span', 'pro-badge', 'PRO')); }
        text.appendChild(name);
        text.appendChild(el('div', 'member-sub', m.status || m.role || (m.isAdmin ? 'Администратор' : 'Участник')));
        b.appendChild(wrap); b.appendChild(text);
        b.addEventListener('click', function (e) { openProfile(m.id, e); });
        list.appendChild(b);
      });
    });
  }

  var profile = $('profile'), profileUserId = null;

  function roleInfo(name) { return data.roles.find(function (r) { return r.name === name; }); }
  function canManageRole(name) { var r = roleInfo(name); return data.canManageRoles && (!r || !r.allRights || data.isAdmin); }

  function openProfile(userId, e) {
    var m = memberById[userId];
    if (!m) return;
    profileUserId = userId;
    $('pfBanner').style.background = 'linear-gradient(135deg,' + (m.role ? m.color : colorFromName(m.name)) + ',#111318)';
    fillAvatar($('pfAv'), m.avatar, m.name);
    $('pfName').textContent = m.name;
    $('pfName').className = 'pop-name' + (m.nameStyle ? ' ns-' + m.nameStyle : '');
    if (m.pro) { $('pfName').appendChild(document.createTextNode(' ')); $('pfName').appendChild(el('span', 'pro-badge', 'PRO')); }
    $('pfLogin').textContent = '@' + m.login + (m.isAdmin ? ' · админ' : '');
    $('pfStatus').textContent = PRESENCE_TEXT[m.presence] + (m.status ? ' · ' + m.status : '');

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

    var dm = $('pfDm');
    dm.hidden = m.id === me.id;
    dm.href = '/Chats/Dm/' + m.id;
    $('pfKick').hidden = !(data.canKick && m.id !== me.id && m.id !== data.ownerId && (!m.isAdmin || data.isAdmin));

    profile.hidden = false;
    var x0 = e ? e.clientX : window.innerWidth - 320, y0 = e ? e.clientY : 120;
    var w = profile.offsetWidth, h = profile.offsetHeight;
    profile.style.left = Math.max(8, Math.min(x0 - w - 12 > 8 && x0 > window.innerWidth / 2 ? x0 - w - 12 : x0 + 12, window.innerWidth - w - 8)) + 'px';
    profile.style.top = Math.max(8, Math.min(y0 - 40, window.innerHeight - h - 8)) + 'px';
  }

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
      delete memberById[m.id];
      $('membersCount').textContent = members.length;
      profile.hidden = true;
      renderMembers();
    }).catch(function (e) { toast(e.message || 'Не удалось исключить участника'); });
  });
  onDoc('mousedown', function (e) {
    if (!profile.hidden && !profile.contains(e.target) && !e.target.closest('.member,.msg-name,.av')) profile.hidden = true;
  });

  // ---------- контекстное меню сообщения ----------

  var menu = $('msgMenu'), menuMsg = null;
  function openMsgMenu(m, e) {
    menuMsg = m;
    menu.querySelector('[data-act="pin"]').hidden = !canPin(m);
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

  // ---------- старт ----------

  document.querySelectorAll('[data-av]').forEach(function (n) { fillAvatar(n, n.dataset.av, n.dataset.name); });
  renderAll();
  renderMembers();
  updateDmPresence();
  markDrafts();
  scrollBottom();
  start();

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

  var app = boot();
  var pageCache = {}, navSeq = 0;

  // ---------- звонки в каналах ----------
  // Звонок идёт в отдельном окне (/Calls/Room/id); здесь — значки «в звонке» у каналов и полоса над перепиской.
  var calls = {};
  var PHONE = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/></svg>';
  function chatData() { try { return JSON.parse(document.getElementById('chat-data').textContent); } catch (e) { return {}; } }
  function loadCalls() {
    calls = {};
    var c = chatData().calls || {};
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
    var meId = (chatData().me || {}).id;
    document.querySelectorAll('.cx-ch[data-id]:not(.cx-dm)').forEach(function (li) {
      var c = calls[li.dataset.id];
      var link = li.querySelector('.cx-ch-link');
      if (!link) return;
      var b = link.querySelector('.cx-call');
      if (!c) { if (b) b.remove(); li.classList.remove('has-call'); return; }
      if (!b) { b = document.createElement('span'); b.className = 'cx-call'; link.insertBefore(b, link.querySelector('.cx-unread')); }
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
      if (t) t.textContent = inCall ? 'В звонке' : c ? 'Войти в звонок' : 'Звонок';
    }
    if (!c) { bar.hidden = true; bar.textContent = ''; return; }
    bar.hidden = false;
    bar.textContent = '';
    var avs = document.createElement('span'); avs.className = 'cx-callbar-avs';
    c.users.slice(0, 5).forEach(function (u) { avs.appendChild(callAvatar(u)); });
    var txt = document.createElement('span'); txt.className = 'cx-callbar-txt';
    var strong = document.createElement('b'); strong.textContent = inCall ? 'Вы в звонке' : 'Идёт звонок';
    var sub = document.createElement('span'); sub.textContent = c.count + ' ' + callWord(c.count) + ' · ' + c.users.slice(0, 3).map(function (u) { return u.name; }).join(', ') + (c.users.length > 3 ? '…' : '');
    txt.appendChild(strong); txt.appendChild(sub);
    var go = document.createElement('button'); go.type = 'button'; go.className = 'btn sm ' + (inCall ? '' : 'primary'); go.setAttribute('data-call-open', bar.dataset.ch);
    go.textContent = inCall ? 'Открыть окно звонка' : 'Присоединиться';
    bar.appendChild(avs); bar.appendChild(txt); bar.appendChild(go);
  }
  function openCall(id) {
    var url = '/Calls/Room/' + id;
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
    pageCache = {};
    renderCalls();
  });
  hub.on('callStart', function (n) {
    var meId = (chatData().me || {}).id;
    if (!n || n.userId === meId) return;
    if (window.CT && window.CT.notify) window.CT.notify({ title: n.title, text: n.text, url: n.url, tag: 'ct-call-' + n.channelId });
  });
  loadCalls();
  renderCalls();
  var SWAP = ['.cx', '#profile', '#msgMenu', '#mCreate', '#mSettings'];

  function chatUrl(a) {
    if (!a || !a.href || a.target || a.hasAttribute('download')) return null;
    var u = new URL(a.href, location.href);
    if (u.origin !== location.origin || !/^\/Chats(\/(Index|Dm)(\/\d+)?)?\/?$/i.test(u.pathname)) return null;
    return u.pathname + u.search;
  }
  function fetchPage(url) {
    var c = pageCache[url];
    if (c && Date.now() - c.t < 8000) return c.p;
    var p = fetch(url, { credentials: 'same-origin', headers: { 'X-Requested-With': 'soft-nav' } })
      .then(function (r) { return r.text().then(function (html) { return { ok: r.ok, url: r.url, html: html }; }); });
    pageCache[url] = { t: Date.now(), p: p };
    p.catch(function () { delete pageCache[url]; });
    return p;
  }
  // Пришло новое сообщение — заготовленные страницы устарели.
  hub.on('notify', function () { pageCache = {}; });
  hub.on('message', function () { pageCache = {}; });

  function go(url, push) {
    var seq = ++navSeq;
    var cx = document.querySelector('.cx');
    if (cx) cx.classList.add('cx-switching');
    app.flushDraft();
    fetchPage(url).then(function (res) {
      if (seq !== navSeq) return; // уже кликнули в другой канал
      delete pageCache[url];
      var doc = new DOMParser().parseFromString(res.html, 'text/html');
      var dataEl = doc.getElementById('chat-data');
      if (!res.ok || !dataEl || !doc.querySelector('.cx')) { location.href = url; return; }
      app.teardown();
      SWAP.forEach(function (sel) {
        var oldNode = document.querySelector(sel), newNode = doc.querySelector(sel);
        if (oldNode && newNode) oldNode.replaceWith(document.adoptNode(newNode));
      });
      document.getElementById('chat-data').textContent = dataEl.textContent;
      document.title = doc.title;
      var finalUrl = new URL(res.url || url, location.href);
      if (push) history.pushState({ ctChat: 1 }, '', finalUrl.pathname + finalUrl.search);
      else if (location.pathname + location.search !== finalUrl.pathname + finalUrl.search) history.replaceState({ ctChat: 1 }, '', finalUrl.pathname + finalUrl.search);
      app = boot();
      loadCalls();
      renderCalls();
    }).catch(function () { if (seq === navSeq) location.href = url; });
  }

  document.addEventListener('click', function (e) {
    if (e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    var a = e.target.closest && e.target.closest('a[href]');
    var url = chatUrl(a);
    if (!url) return;
    e.preventDefault();
    if (location.pathname + location.search === url && !/\/Dm/i.test(url)) return;
    go(url, true);
  });
  // Наведение на канал — страница загружается заранее, клик открывает мгновенно.
  // Ссылки /Chats/Dm не трогаем: они создают личный чат.
  function warm(e) {
    var a = e.target.closest && e.target.closest('a.cx-ch-link');
    var url = chatUrl(a);
    if (url && !/\/Dm/i.test(url) && location.pathname + location.search !== url) fetchPage(url).catch(function () {});
  }
  document.addEventListener('mouseover', warm, { passive: true });
  document.addEventListener('touchstart', warm, { passive: true });
  window.addEventListener('popstate', function () { go(location.pathname + location.search, false); });
  window.addEventListener('pagehide', function () { app.flushDraft(); });

})();
