// CipherTrack — звонок в канале организации.
// Каждый участник соединён с каждым напрямую (WebRTC, до 8 человек). Сервер (SignalR) только знакомит участников
// и передаёт служебные сообщения соединения; голос и видео через него не идут (кроме TURN-ретранслятора, если сеть закрыта).
(function () {
  'use strict';

  var root = document.getElementById('call');
  var CH = parseInt(root.dataset.ch, 10);
  var ME = { id: parseInt(root.dataset.me, 10), name: root.dataset.name || 'Вы', avatar: root.dataset.avatar || '' };
  var BACK = root.dataset.back;
  // Личный звонок: собеседник, автодозвон, «ответить» по ссылке из входящего вызова.
  var DM = root.dataset.dm === '1';
  var PEER = { name: root.dataset.peerName || '', avatar: root.dataset.peerAvatar || '' };
  var ANSWER = root.dataset.answer === '1';
  var peerWaiting = false, answered = false;
  if (ANSWER && history.replaceState) { try { history.replaceState(null, '', location.pathname); } catch (e) { /* не важно */ } }
  function joinLabel() { return DM ? (peerWaiting ? 'Ответить' : 'Позвонить') : 'Присоединиться'; }
  var $ = function (id) { return document.getElementById(id); };

  // ---------- иконки (Lucide, постоянные строки) ----------
  var ICONS = {
    mic: '<path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3Z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" x2="12" y1="19" y2="22"/>',
    'mic-off': '<line x1="2" x2="22" y1="2" y2="22"/><path d="M18.89 13.23A7.12 7.12 0 0 0 19 12v-2"/><path d="M5 10v2a7 7 0 0 0 12 5"/><path d="M15 9.34V5a3 3 0 0 0-5.68-1.33"/><path d="M9 9v3a3 3 0 0 0 5.12 2.12"/><line x1="12" x2="12" y1="19" y2="22"/>',
    cam: '<path d="m16 13 5.22 3.48a.5.5 0 0 0 .78-.42V7.87a.5.5 0 0 0-.75-.43L16 10.5"/><rect x="2" y="6" width="14" height="12" rx="2"/>',
    'cam-off': '<path d="M10.66 6H14a2 2 0 0 1 2 2v2.5l5.25-3.06a.5.5 0 0 1 .75.43v8.25"/><path d="M16 16a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h2"/><path d="m2 2 20 20"/>',
    screen: '<rect width="20" height="14" x="2" y="3" rx="2"/><line x1="8" x2="16" y1="21" y2="21"/><line x1="12" x2="12" y1="17" y2="21"/>',
    settings: '<path d="M20 7h-9"/><path d="M14 17H5"/><circle cx="17" cy="17" r="3"/><circle cx="7" cy="7" r="3"/>',
    leave: '<path d="M10.68 13.31a16 16 0 0 0 3.41 2.6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7 2 2 0 0 1 1.72 2v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.42 19.42 0 0 1-3.33-2.67m-2.67-3.34a19.79 19.79 0 0 1-3.07-8.63A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91"/><line x1="22" x2="2" y1="2" y2="22"/>',
    pin: '<path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>',
    full: '<path d="M8 3H5a2 2 0 0 0-2 2v3"/><path d="M21 8V5a2 2 0 0 0-2-2h-3"/><path d="M3 16v3a2 2 0 0 0 2 2h3"/><path d="M16 21h3a2 2 0 0 0 2-2v-3"/>'
  };
  function svg(name, size) {
    var s = size || 20;
    return '<svg width="' + s + '" height="' + s + '" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' + (ICONS[name] || '') + '</svg>';
  }
  function setIco(node, name) { if (node) node.innerHTML = svg(name); }
  document.querySelectorAll('[data-ico]').forEach(function (n) { setIco(n, n.getAttribute('data-ico')); });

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
  function isSafeImage(url) { return typeof url === 'string' && (url.indexOf('/') === 0 && url.indexOf('//') !== 0 || /^https:\/\//i.test(url)); }
  function avatar(node, url, name) {
    node.textContent = '';
    name = name || '?';
    if (isSafeImage(url)) {
      var img = new Image();
      img.alt = '';
      img.src = url;
      img.onerror = function () { node.textContent = name.charAt(0).toUpperCase(); node.style.background = colorFromName(name); };
      node.appendChild(img);
    } else {
      node.textContent = name.charAt(0).toUpperCase();
      node.style.background = colorFromName(name);
    }
  }
  function plural(n, one, few, many) {
    var m10 = n % 10, m100 = n % 100;
    return m10 === 1 && m100 !== 11 ? one : m10 >= 2 && m10 <= 4 && (m100 < 10 || m100 >= 20) ? few : many;
  }

  var toastTimer;
  function toast(text) {
    var t = $('toast');
    t.textContent = text;
    t.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { t.hidden = true; }, 3500);
  }

  // ---------- состояние ----------
  var hub = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/chat')
    .withAutomaticReconnect([0, 1000, 2000, 4000, 8000, 15000, 30000])
    .build();

  var ICE = { iceServers: [{ urls: ['stun:stun.cloudflare.com:3478', 'stun:stun.l.google.com:19302'] }] };
  var state = { mic: true, cam: false, screen: false, joined: false, leaving: false };
  var local = { mic: null, cam: null, screen: null };
  var devices = { mic: '', cam: '' };
  var peers = {};      // conn → участник
  var selfConn = null;
  var startedAt = null;
  var pinned = null;   // ключ плитки, закреплённой на большом экране
  var canScreen = !!(navigator.mediaDevices && navigator.mediaDevices.getDisplayMedia) && !window.matchMedia('(pointer: coarse)').matches;
  if (!canScreen) $('screenBtn').hidden = true;

  // ---------- звук: громкость для индикатора «говорит» ----------
  var audioCtx = null;
  var meters = [];     // { analyser, data, onLevel }
  function ctx() {
    if (!audioCtx) {
      var AC = window.AudioContext || window.webkitAudioContext;
      if (!AC) return null;
      audioCtx = new AC();
    }
    if (audioCtx.state === 'suspended') audioCtx.resume().catch(function () {});
    return audioCtx;
  }
  function meter(track, onLevel) {
    var c = ctx();
    if (!c || !track) return null;
    try {
      var src = c.createMediaStreamSource(new MediaStream([track]));
      var an = c.createAnalyser();
      an.fftSize = 512;
      an.smoothingTimeConstant = 0.6;
      src.connect(an);
      var m = { analyser: an, src: src, data: new Uint8Array(an.fftSize), onLevel: onLevel };
      meters.push(m);
      return m;
    } catch (e) { return null; }
  }
  function unmeter(m) {
    if (!m) return;
    try { m.src.disconnect(); } catch (e) { /* уже отключён */ }
    var i = meters.indexOf(m);
    if (i >= 0) meters.splice(i, 1);
  }
  setInterval(function () {
    meters.forEach(function (m) {
      m.analyser.getByteTimeDomainData(m.data);
      var sum = 0;
      for (var i = 0; i < m.data.length; i++) { var v = (m.data[i] - 128) / 128; sum += v * v; }
      m.onLevel(Math.sqrt(sum / m.data.length));
    });
  }, 120);

  // ---------- устройства ----------
  async function getMic() {
    var c = { echoCancellation: true, noiseSuppression: true, autoGainControl: true };
    if (devices.mic) c.deviceId = { exact: devices.mic };
    var s = await navigator.mediaDevices.getUserMedia({ audio: c });
    return s.getAudioTracks()[0];
  }
  async function getCam() {
    var c = { width: { ideal: 640 }, height: { ideal: 360 }, frameRate: { ideal: 24, max: 30 } };
    if (devices.cam) c.deviceId = { exact: devices.cam };
    var s = await navigator.mediaDevices.getUserMedia({ video: c });
    return s.getVideoTracks()[0];
  }

  async function fillDevices() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.enumerateDevices) return;
    var list = await navigator.mediaDevices.enumerateDevices();
    var mics = list.filter(function (d) { return d.kind === 'audioinput'; });
    var cams = list.filter(function (d) { return d.kind === 'videoinput'; });
    [['micSelect', mics, 'mic'], ['micSelect2', mics, 'mic'], ['camSelect', cams, 'cam'], ['camSelect2', cams, 'cam']].forEach(function (x) {
      var sel = $(x[0]);
      if (!sel) return;
      sel.textContent = '';
      sel.appendChild(new Option('По умолчанию', ''));
      x[1].forEach(function (d, i) {
        if (d.deviceId === 'default' || d.deviceId === 'communications') return;
        sel.appendChild(new Option(d.label || ((x[2] === 'mic' ? 'Микрофон ' : 'Камера ') + (i + 1)), d.deviceId));
      });
      sel.value = devices[x[2]] || '';
    });
    $('camSelectWrap').hidden = cams.length === 0;
    if (cams.length === 0) { $('lobbyCam').disabled = true; $('camBtn').disabled = true; $('camBtn').title = 'Камера не найдена'; }
  }
  if (navigator.mediaDevices && navigator.mediaDevices.addEventListener)
    navigator.mediaDevices.addEventListener('devicechange', function () { fillDevices().catch(function () {}); });

  function micError(e) {
    var denied = e && (e.name === 'NotAllowedError' || e.name === 'SecurityError');
    return denied ? 'Нет доступа к микрофону — разрешите его в настройках браузера. Можно войти и только слушать.'
      : 'Микрофон не найден. Можно войти и только слушать.';
  }

  // ---------- экран перед входом ----------
  var previewMeter = null;
  avatar($('previewAv'), ME.avatar, ME.name);

  function renderLobbyToggles() {
    var m = $('lobbyMic'), c = $('lobbyCam');
    m.classList.toggle('on', state.mic); m.setAttribute('aria-pressed', state.mic);
    setIco(m.querySelector('.cl-tgl-ico'), state.mic ? 'mic' : 'mic-off');
    c.classList.toggle('on', state.cam); c.setAttribute('aria-pressed', state.cam);
    setIco(c.querySelector('.cl-tgl-ico'), state.cam ? 'cam' : 'cam-off');
    var v = $('previewVideo');
    v.srcObject = state.cam && local.cam ? new MediaStream([local.cam]) : null;
    $('preview').classList.toggle('has-video', !!(state.cam && local.cam));
  }
  function lobbyError(text) {
    var e = $('lobbyErr');
    e.textContent = text || '';
    e.hidden = !text;
  }

  async function setupMic() {
    if (local.mic) { local.mic.stop(); unmeter(previewMeter); local.mic = null; }
    try {
      local.mic = await getMic();
      local.mic.enabled = state.mic;
      previewMeter = meter(local.mic, function (lvl) {
        $('previewMeter').style.transform = 'scaleX(' + Math.min(1, lvl * 6).toFixed(3) + ')';
        if (selfTile) selfTile.classList.toggle('speaking', state.mic && lvl > 0.04);
      });
      lobbyError('');
      return true;
    } catch (e) {
      state.mic = false;
      lobbyError(micError(e));
      $('lobbyMic').disabled = true;
      $('micBtn').disabled = true;
      $('micBtn').title = 'Нет доступа к микрофону';
      return false;
    }
  }

  $('lobbyMic').addEventListener('click', function () {
    state.mic = !state.mic;
    if (local.mic) local.mic.enabled = state.mic;
    renderLobbyToggles();
  });
  $('lobbyCam').addEventListener('click', async function () {
    if (state.cam) {
      state.cam = false;
      if (local.cam) { local.cam.stop(); local.cam = null; }
    } else {
      try { local.cam = await getCam(); state.cam = true; }
      catch (e) { toast(e && e.name === 'NotAllowedError' ? 'Нет доступа к камере — разрешите её в настройках браузера' : 'Камера недоступна'); }
    }
    renderLobbyToggles();
  });

  function onDeviceChange(kind, value) {
    devices[kind] = value;
    ['micSelect', 'micSelect2'].forEach(function (id) { if (kind === 'mic') $(id).value = value; });
    ['camSelect', 'camSelect2'].forEach(function (id) { if (kind === 'cam') $(id).value = value; });
    if (kind === 'mic') {
      setupMic().then(function () { if (state.joined) { forEachPeer(attachLocal); renderSelf(); } });
    } else if (state.cam) {
      getCam().then(function (t) {
        if (local.cam) local.cam.stop();
        local.cam = t;
        renderLobbyToggles();
        if (state.joined) { forEachPeer(attachLocal); renderSelf(); }
      }).catch(function () { toast('Не удалось включить эту камеру'); });
    }
  }
  ['micSelect', 'micSelect2'].forEach(function (id) { $(id).addEventListener('change', function () { onDeviceChange('mic', this.value); }); });
  ['camSelect', 'camSelect2'].forEach(function (id) { $(id).addEventListener('change', function () { onDeviceChange('cam', this.value); }); });

  function renderLobbyWho(list) {
    var who = $('lobbyWho');
    if (DM) {
      peerWaiting = (list || []).some(function (p) { return (p.userId || p.id) !== ME.id; });
      who.textContent = peerWaiting ? PEER.name + ' звонит вам' : PEER.name + ' получит входящий звонок';
      var jb = $('joinBtn');
      if (!jb.disabled) jb.textContent = joinLabel();
      return;
    }
    var names = [];
    (list || []).forEach(function (p) { if (names.indexOf(p.name) < 0) names.push(p.name); });
    if (!names.length) { who.textContent = 'Пока никого нет — вы начнёте звонок, и участники канала получат уведомление.'; return; }
    who.textContent = 'Сейчас в звонке: ' + names.slice(0, 5).join(', ') + (names.length > 5 ? ' и ещё ' + (names.length - 5) : '');
  }

  // ---------- соединение с участником ----------
  function forEachPeer(fn) { Object.keys(peers).forEach(function (k) { fn(peers[k]); }); }

  function signal(to, obj) {
    hub.invoke('CallSignal', to, JSON.stringify(obj)).catch(function () {});
  }

  function camBitrate() {
    var n = Object.keys(peers).length;
    return n <= 2 ? 700000 : n <= 4 ? 450000 : 280000;
  }
  function tune(p) {
    if (!p.tx) return;
    [[1, camBitrate()], [2, 1800000]].forEach(function (x) {
      var s = p.tx[x[0]] && p.tx[x[0]].sender;
      if (!s || !s.getParameters) return;
      var prm = s.getParameters();
      if (!prm.encodings || !prm.encodings.length) return;
      prm.encodings[0].maxBitrate = x[1];
      s.setParameters(prm).catch(function () {});
    });
  }

  function attachLocal(p) {
    if (!p.tx) return;
    var tracks = [local.mic, state.cam ? local.cam : null, state.screen ? local.screen : null];
    p.tx.forEach(function (t, i) { t.sender.replaceTrack(tracks[i] || null).catch(function () {}); });
  }

  function createPeer(info, offerer) {
    var pc = new RTCPeerConnection({ iceServers: ICE.iceServers });
    var p = { info: info, pc: pc, offerer: offerer, cand: [], tx: null, audio: null, meter: null, remote: [null, null, null], tile: null, screenTile: null, weakTimer: 0 };
    peers[info.conn] = p;
    if (offerer) {
      p.tx = [
        pc.addTransceiver('audio', { direction: 'sendrecv' }),
        pc.addTransceiver('video', { direction: 'sendrecv' }),
        pc.addTransceiver('video', { direction: 'sendrecv' })
      ];
      attachLocal(p);
    }
    pc.onicecandidate = function (e) { if (e.candidate) signal(info.conn, { t: 'ice', c: e.candidate }); };
    pc.ontrack = function (e) { onTrack(p, e); };
    pc.onconnectionstatechange = function () { onConnState(p); };
    renderPeer(p);
    return p;
  }

  function closePeer(conn) {
    var p = peers[conn];
    if (!p) return;
    delete peers[conn];
    clearTimeout(p.weakTimer);
    try { p.pc.close(); } catch (e) { /* уже закрыто */ }
    unmeter(p.meter);
    if (p.audio) { p.audio.srcObject = null; p.audio.remove(); }
    if (p.tile) p.tile.remove();
    if (p.screenTile) p.screenTile.remove();
    if (pinned && pinned.indexOf(conn) === 0) pinned = null;
    layout();
  }

  async function offerTo(p, restart) {
    try {
      var off = await p.pc.createOffer(restart ? { iceRestart: true } : undefined);
      await p.pc.setLocalDescription(off);
      signal(p.info.conn, { t: 'offer', sdp: p.pc.localDescription });
    } catch (e) { /* соединение закрыто */ }
  }

  async function flushCandidates(p) {
    var list = p.cand;
    p.cand = [];
    for (var i = 0; i < list.length; i++) { try { await p.pc.addIceCandidate(list[i]); } catch (e) { /* устаревший кандидат */ } }
  }

  async function onSignal(from, raw) {
    if (!state.joined) return;
    var msg;
    try { msg = JSON.parse(raw); } catch (e) { return; }
    var p = peers[from];
    try {
      if (msg.t === 'offer') {
        if (!p) p = createPeer({ conn: from, name: 'Участник', avatar: '', mic: true, cam: false, screen: false }, false);
        await p.pc.setRemoteDescription(msg.sdp);
        if (!p.tx) {
          var ts = p.pc.getTransceivers();
          p.tx = [ts[0], ts[1], ts[2]];
          p.tx.forEach(function (t) { if (t) t.direction = 'sendrecv'; });
          attachLocal(p);
        }
        var ans = await p.pc.createAnswer();
        await p.pc.setLocalDescription(ans);
        signal(from, { t: 'answer', sdp: p.pc.localDescription });
        await flushCandidates(p);
      } else if (msg.t === 'answer' && p) {
        await p.pc.setRemoteDescription(msg.sdp);
        await flushCandidates(p);
      } else if (msg.t === 'ice' && p) {
        if (p.pc.remoteDescription) { try { await p.pc.addIceCandidate(msg.c); } catch (e) { /* устаревший кандидат */ } }
        else p.cand.push(msg.c);
      }
    } catch (e) { /* соединение закрыто или устарело */ }
  }

  function onTrack(p, e) {
    var idx = p.pc.getTransceivers().indexOf(e.transceiver);
    if (idx < 0 || idx > 2) return;
    p.remote[idx] = e.track;
    if (idx === 0) {
      if (!p.audio) {
        p.audio = el('audio');
        p.audio.autoplay = true;
        $('audios').appendChild(p.audio);
      }
      p.audio.srcObject = new MediaStream([e.track]);
      p.audio.play().catch(function () { needSoundTap(); });
      unmeter(p.meter);
      p.meter = meter(e.track, function (lvl) { if (p.tile) p.tile.classList.toggle('speaking', p.info.mic && lvl > 0.035); });
    }
    renderPeer(p);
  }

  function onConnState(p) {
    var s = p.pc.connectionState;
    clearTimeout(p.weakTimer);
    if (s === 'connected') {
      if (p.tile) p.tile.classList.remove('weak');
      tune(p);
    } else if (s === 'disconnected') {
      p.weakTimer = setTimeout(function () { if (p.tile) p.tile.classList.add('weak'); }, 2500);
    } else if (s === 'failed') {
      if (p.tile) p.tile.classList.add('weak');
      if (p.offerer) { try { p.pc.restartIce(); } catch (e) { /* старый браузер */ } offerTo(p, true); }
    }
  }

  var soundTapShown = false;
  function needSoundTap() {
    if (soundTapShown) return;
    soundTapShown = true;
    toast('Нажмите в любом месте окна, чтобы включить звук');
    document.addEventListener('click', function () {
      ctx();
      forEachPeer(function (p) { if (p.audio) p.audio.play().catch(function () {}); });
      soundTapShown = false;
    }, { once: true });
  }

  // ---------- плитки участников ----------
  var selfTile = null, selfScreenTile = null;

  function makeTile(key, name, isScreen) {
    var t = el('div', 'cl-tile' + (isScreen ? ' screen' : ''));
    t.dataset.key = key;
    var v = el('video');
    v.playsInline = true; v.autoplay = true; v.muted = true;
    t.appendChild(v);
    var av = el('div', 'cl-tile-av');
    av.appendChild(el('span', 'cl-av'));
    t.appendChild(av);
    var lab = el('div', 'cl-tile-name');
    lab.appendChild(el('span', 'cl-tile-mic'));
    lab.appendChild(el('span', 'cl-tile-label', name));
    t.appendChild(lab);
    var tools = el('div', 'cl-tile-tools');
    var pinB = el('button', 'cl-tile-tool'); pinB.type = 'button'; pinB.title = 'На большой экран'; pinB.innerHTML = svg('pin', 16);
    pinB.addEventListener('click', function (e) { e.stopPropagation(); pinned = pinned === key ? null : key; layout(); });
    var fullB = el('button', 'cl-tile-tool'); fullB.type = 'button'; fullB.title = 'Во весь экран'; fullB.innerHTML = svg('full', 16);
    fullB.addEventListener('click', function (e) {
      e.stopPropagation();
      if (document.fullscreenElement) document.exitFullscreen().catch(function () {});
      else if (t.requestFullscreen) t.requestFullscreen().catch(function () {});
    });
    tools.appendChild(pinB); tools.appendChild(fullB);
    t.appendChild(tools);
    t.addEventListener('dblclick', function () {
      // На телефоне двойное касание — это два касания по видео, а не «закрепить».
      if (document.body.classList.contains('cl-immersive')) return;
      pinned = pinned === key ? null : key; layout();
    });
    return t;
  }
  function setVideo(tile, track, show) {
    var v = tile.querySelector('video');
    var want = show && track ? track : null;
    var cur = v.srcObject && v.srcObject.getVideoTracks()[0];
    if (cur !== want) v.srcObject = want ? new MediaStream([want]) : null;
    if (want) v.play().catch(function () {});
    tile.classList.toggle('has-video', !!want);
  }

  function renderPeer(p) {
    var i = p.info;
    if (!p.tile) {
      p.tile = makeTile(i.conn, i.name, false);
      avatar(p.tile.querySelector('.cl-av'), i.avatar, i.name);
    }
    p.tile.querySelector('.cl-tile-label').textContent = i.name;
    p.tile.classList.toggle('muted', !i.mic);
    p.tile.querySelector('.cl-tile-mic').innerHTML = i.mic ? '' : svg('mic-off', 14);
    setVideo(p.tile, p.remote[1], i.cam);

    if (i.screen) {
      if (!p.screenTile) p.screenTile = makeTile(i.conn + ':screen', i.name + ' — экран', true);
      setVideo(p.screenTile, p.remote[2], true);
    } else if (p.screenTile) {
      p.screenTile.remove();
      p.screenTile = null;
      if (pinned === i.conn + ':screen') pinned = null;
    }
    layout();
  }

  function renderSelf() {
    if (!selfTile) {
      selfTile = makeTile('self', ME.name + ' (вы)', false);
      selfTile.classList.add('self');
      avatar(selfTile.querySelector('.cl-av'), ME.avatar, ME.name);
    }
    selfTile.classList.toggle('muted', !state.mic);
    selfTile.querySelector('.cl-tile-mic').innerHTML = state.mic ? '' : svg('mic-off', 14);
    setVideo(selfTile, local.cam, state.cam);
    if (state.screen && local.screen) {
      if (!selfScreenTile) { selfScreenTile = makeTile('self:screen', 'Ваш экран', true); selfScreenTile.classList.add('self-screen'); }
      setVideo(selfScreenTile, local.screen, true);
    } else if (selfScreenTile) {
      selfScreenTile.remove(); selfScreenTile = null;
      if (pinned === 'self:screen') pinned = null;
    }
    renderBar();
    layout();
  }

  // Раскладка: если кто-то показывает экран (или плитка закреплена) — большой экран + лента, иначе сетка.
  function layout() {
    if (!state.joined) return;
    var tiles = [];
    if (selfTile) tiles.push(selfTile);
    forEachPeer(function (p) { if (p.tile) tiles.push(p.tile); });
    var screens = [];
    forEachPeer(function (p) { if (p.screenTile) screens.push(p.screenTile); });
    if (selfScreenTile) screens.push(selfScreenTile);
    var all = screens.concat(tiles);

    var main = null;
    if (pinned) main = all.filter(function (t) { return t.dataset.key === pinned; })[0] || null;
    if (!main) { pinned = null; main = screens.filter(function (t) { return t !== selfScreenTile; })[0] || null; }

    var stage = $('stage'), grid = $('grid');
    stage.hidden = !main;
    $('room').classList.toggle('with-stage', !!main);
    if (main && main.parentNode !== stage) { stage.textContent = ''; stage.appendChild(main); }
    if (!main) stage.textContent = '';
    all.forEach(function (t) {
      t.classList.toggle('pinned', t === main);
      if (t !== main && t.parentNode !== grid) grid.appendChild(t);
    });
    // Порядок в ленте: экраны, вы, остальные — без лишних перестановок (видео не моргает).
    var order = all.filter(function (t) { return t !== main; });
    order.forEach(function (t, i) { if (grid.children[i] !== t) grid.insertBefore(t, grid.children[i] || null); });
    var n = order.length;
    grid.dataset.n = String(Math.min(n, 9));
    $('room').dataset.n = String(Math.min(n, 9));
    markPip();
    updateImmersive();
    // Перенос видео в другое место страницы ставит его на паузу — запускаем снова.
    all.forEach(function (t) { var v = t.querySelector('video'); if (v && v.srcObject && v.paused) v.play().catch(function () {}); });
    updateCount();
  }

  // ---------- телефон: звонок во весь экран ----------
  // Видео занимает весь экран, шапка и кнопки лежат поверх него; касание по видео прячет и показывает их.
  // Вдвоём собеседник на весь экран, своё видео — маленьким окном в углу (касание по нему меняет их местами).
  var phoneMq = window.matchMedia('(max-width: 860px)');
  function updateImmersive() {
    var on = state.joined && phoneMq.matches;
    document.body.classList.toggle('cl-immersive', on);
    if (!on) { document.body.classList.remove('cl-hide-ui'); $('room').classList.remove('pip-swap'); }
  }
  if (phoneMq.addEventListener) phoneMq.addEventListener('change', updateImmersive);
  else if (phoneMq.addListener) phoneMq.addListener(updateImmersive);
  $('room').addEventListener('click', function (e) {
    var b = document.body;
    if (!b.classList.contains('cl-immersive') || b.classList.contains('cl-dialing')) return;
    if (e.target.closest('button,a,select,input')) return;
    var tile = e.target.closest('.cl-tile');
    var room = $('room');
    if (tile && room.dataset.n === '2' && !room.classList.contains('with-stage') && tile.classList.contains('pip')) {
      room.classList.toggle('pip-swap');
      markPip();
      return;
    }
    b.classList.toggle('cl-hide-ui');
    if (b.classList.contains('cl-hide-ui')) $('setPop').hidden = true;
  });
  // Маленькое окно — своё видео, а после касания — собеседника.
  function markPip() {
    var room = $('room'), grid = $('grid');
    var two = room.dataset.n === '2' && !room.classList.contains('with-stage');
    var swap = two && room.classList.contains('pip-swap');
    Array.prototype.forEach.call(grid.children, function (t) {
      var mine = t.classList.contains('self');
      t.classList.toggle('pip', two && (swap ? !mine : mine));
    });
    if (!two) room.classList.remove('pip-swap');
  }
  function enterPhoneFullscreen() {
    // Только по нажатию кнопки: браузер разрешает полный экран лишь в ответ на действие человека.
    if (!phoneMq.matches || !window.matchMedia('(pointer: coarse)').matches) return;
    var d = document.documentElement;
    if (document.fullscreenElement || !d.requestFullscreen) return;
    try { d.requestFullscreen({ navigationUI: 'hide' }).catch(function () {}); } catch (e) { /* нет полного экрана */ }
  }
  function exitPhoneFullscreen() {
    if (document.fullscreenElement === document.documentElement && document.exitFullscreen) document.exitFullscreen().catch(function () {});
  }

  function uniquePeople() {
    var ids = {};
    ids[ME.id] = 1;
    forEachPeer(function (p) { ids[p.info.userId || p.info.conn] = 1; });
    return Object.keys(ids).length;
  }
  function updateCount() {
    if (!state.joined || DM) return; // в личном звонке в шапке остаётся «Личный звонок»
    var n = uniquePeople();
    $('clCount').textContent = n + ' ' + plural(n, 'участник', 'участника', 'участников');
  }
  setInterval(function () {
    if (!state.joined || !startedAt) { $('clTimer').textContent = ''; return; }
    var s = Math.max(0, Math.floor((Date.now() - startedAt) / 1000));
    var h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, sec = s % 60;
    $('clTimer').textContent = (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(sec).padStart(2, '0');
  }, 1000);

  // ---------- панель управления ----------
  function renderBar() {
    var mb = $('micBtn'), cb = $('camBtn'), sb = $('screenBtn');
    mb.classList.toggle('off', !state.mic);
    setIco(mb.querySelector('[data-ico]'), state.mic ? 'mic' : 'mic-off');
    mb.title = state.mic ? 'Выключить микрофон' : 'Включить микрофон';
    cb.classList.toggle('off', !state.cam);
    setIco(cb.querySelector('[data-ico]'), state.cam ? 'cam' : 'cam-off');
    cb.title = state.cam ? 'Выключить камеру' : 'Включить камеру';
    sb.classList.toggle('active', state.screen);
    sb.title = state.screen ? 'Перестать показывать экран' : 'Показать экран';
  }
  function sendState() {
    if (state.joined) hub.invoke('CallState', state.mic, state.cam, state.screen).catch(function () {});
  }

  $('micBtn').addEventListener('click', function () {
    if (!local.mic) { toast('Микрофон недоступен'); return; }
    state.mic = !state.mic;
    local.mic.enabled = state.mic;
    renderSelf(); sendState();
  });
  $('camBtn').addEventListener('click', async function () {
    if (state.cam) {
      state.cam = false;
      forEachPeer(attachLocal);
      if (local.cam) { local.cam.stop(); local.cam = null; }
    } else {
      try { local.cam = await getCam(); state.cam = true; forEachPeer(attachLocal); forEachPeer(tune); }
      catch (e) { toast(e && e.name === 'NotAllowedError' ? 'Нет доступа к камере — разрешите её в настройках браузера' : 'Камера недоступна'); return; }
    }
    renderSelf(); sendState();
  });
  async function stopScreen() {
    if (!state.screen) return;
    state.screen = false;
    forEachPeer(attachLocal);
    if (local.screen) { local.screen.onended = null; local.screen.stop(); local.screen = null; }
    renderSelf(); sendState();
  }
  $('screenBtn').addEventListener('click', async function () {
    if (state.screen) { stopScreen(); return; }
    try {
      var s = await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: { ideal: 15, max: 30 } }, audio: false });
      local.screen = s.getVideoTracks()[0];
      if ('contentHint' in local.screen) local.screen.contentHint = 'detail';
      local.screen.onended = stopScreen;
      state.screen = true;
      forEachPeer(attachLocal);
      forEachPeer(tune);
      renderSelf(); sendState();
    } catch (e) {
      if (e && e.name !== 'NotAllowedError' && e.name !== 'AbortError') toast('Не удалось показать экран');
    }
  });
  $('setBtn').addEventListener('click', function (e) {
    e.stopPropagation();
    var pop = $('setPop');
    pop.hidden = !pop.hidden;
    if (!pop.hidden) fillDevices().catch(function () {});
  });
  document.addEventListener('click', function (e) {
    var pop = $('setPop');
    if (!pop.hidden && !pop.contains(e.target)) pop.hidden = true;
  });
  $('leaveBtn').addEventListener('click', function () { leave(true); });

  // Общий текст и разрешения меняются на сервере. Состав комнаты определяет срок жизни черновика.
  const minutesBtn = $('minutesOpen'), minutesDialog = $('minutesDialog');
  if (minutesBtn) {
    const field = $('minutesText');
    let draft, sending = false;
    async function send(action) {
      if (action !== 'read') {
        if (sending || !draft) return;
        sending = true;
        paint();
      }
      let error;
      const version = draft?.version || '00000000-0000-0000-0000-000000000000';
      try {
        error = await hub.invoke('CallMinutes', CH, action, version, action === 'edit' ? field.value : null);
      } catch { error = 'Нет связи с сервером. Откройте протокол заново.'; }
      if (action !== 'read') {
        sending = false;
        if (draft) paint();
      }
      if (error) $('minutesState').textContent = error;
    }
    function paint() {
      const dirty = field.value !== draft.notes;
      const busy = sending || draft.pending;
      const agreed = draft.votes.includes(selfConn);
      const all = draft.total >= 2 && draft.votes.length === draft.total;
      $('minutesEdit').disabled = busy || !dirty;
      $('minutesVote').textContent = agreed ? 'Отозвать согласие' : 'Разрешить отправку';
      $('minutesVote').disabled = busy || dirty || !draft.notes || !!draft.result;
      $('minutesRun').disabled = busy || dirty || !all || !!draft.result;
      $('minutesState').textContent = dirty ? 'Есть неопубликованные изменения' : draft.pending ? 'ИИ составляет протокол…' :
        draft.total < 2 ? 'Нужны хотя бы два участника' : 'Согласились ' + draft.votes.length + ' из ' + draft.total;
      $('minutesResult').textContent = draft.result;
      $('minutesCopy').hidden = !draft.result;
      field.disabled = busy;
    }
    hub.on('minutes', next => {
      if (!draft || draft.version !== next.version) field.value = next.notes;
      draft = next;
      paint();
      minutesBtn.textContent = next.result ? 'Протокол готов' : next.notes ? 'Протокол · ' + next.votes.length + '/' + next.total : 'Протокол';
    });
    field.oninput = () => { if (draft) paint(); };
    minutesBtn.onclick = () => { minutesDialog.showModal(); send('read'); };
    $('minutesClose').onclick = () => minutesDialog.close();
    $('minutesEdit').onclick = () => send('edit');
    $('minutesVote').onclick = () => send(draft.votes.includes(selfConn) ? 'withdraw' : 'agree');
    $('minutesRun').onclick = () => send('generate');
    $('minutesCopy').onclick = async () => {
      try { await navigator.clipboard.writeText(draft.result); $('minutesState').textContent = 'Скопировано'; }
      catch { $('minutesState').textContent = 'Выделите и скопируйте текст вручную'; }
    };
    function resetMinutes() {
      draft = null;
      field.value = $('minutesResult').textContent = '';
      field.disabled = $('minutesEdit').disabled = $('minutesVote').disabled = $('minutesRun').disabled = true;
      $('minutesCopy').hidden = true;
      minutesBtn.textContent = 'Протокол';
      $('minutesState').textContent = '';
      if (state.joined) send('read');
    }
    hub.on('callJoin', resetMinutes);
    hub.on('callLeave', resetMinutes);
    minutesBtn.reset = resetMinutes;
  }

  // ---------- вход и выход ----------
  async function join() {
    $('joinBtn').disabled = true;
    $('joinBtn').textContent = 'Вхожу…';
    ctx();
    var res;
    try { res = await hub.invoke('JoinCall', CH, state.mic, state.cam); }
    catch (e) { res = { ok: false, error: 'Нет связи с сервером' }; }
    if (!res || !res.ok) {
      if (DM && res && res.busy) { showEnded('Занято', PEER.name + ' сейчас в другом звонке. Попробуйте позже.'); return false; }
      lobbyError((res && res.error) || 'Не удалось войти в звонок');
      $('joinBtn').disabled = false;
      $('joinBtn').textContent = joinLabel();
      return false;
    }
    selfConn = res.self;
    startedAt = res.startedAt ? Date.parse(res.startedAt) : Date.now();
    state.joined = true;
    if (minutesBtn) { minutesBtn.hidden = false; minutesBtn.reset(); }
    state.leaving = false;
    $('lobby').hidden = true;
    $('ended').hidden = true;
    $('room').hidden = false;
    $('bar').hidden = false;
    document.body.classList.add('in-call');
    renderSelf();
    (res.peers || []).forEach(function (info) { var p = createPeer(info, true); offerTo(p, false); });
    if (state.screen) sendState();
    if (DM) {
      if ((res.peers || []).length) { answered = true; startedAt = Date.now(); }
      else { startedAt = null; startDial(); }
    }
    return true;
  }

  // ---------- личный звонок: «Вызов…» с гудками, пока собеседник не ответит ----------
  var DIAL_TIMEOUT = 45000;
  var dialing = { timer: null, tone: null };
  function startDial() {
    var box = $('dial');
    if (!box) return;
    avatar($('dialImg'), PEER.avatar, PEER.name);
    $('dialState').textContent = 'Вызов…';
    box.hidden = false;
    document.body.classList.add('cl-dialing');
    var c = ctx();
    // Гудки: 425 Гц, секунда звука и три тишины.
    function beep() {
      if (!c) return;
      try {
        var t = c.currentTime, o = c.createOscillator(), g = c.createGain();
        o.frequency.value = 425;
        g.gain.setValueAtTime(0.0001, t);
        g.gain.exponentialRampToValueAtTime(0.06, t + 0.05);
        g.gain.setValueAtTime(0.06, t + 0.95);
        g.gain.exponentialRampToValueAtTime(0.0001, t + 1.05);
        o.connect(g); g.connect(c.destination); o.start(t); o.stop(t + 1.1);
      } catch (e) { /* без гудков */ }
    }
    beep();
    dialing.tone = setInterval(beep, 4000);
    dialing.timer = setTimeout(function () {
      stopDial();
      hangUp('Не отвечает', PEER.name + ' не ответил(а) на звонок');
    }, DIAL_TIMEOUT);
  }
  function stopDial() {
    clearInterval(dialing.tone); clearTimeout(dialing.timer);
    dialing.tone = dialing.timer = null;
    var box = $('dial');
    if (box) box.hidden = true;
    document.body.classList.remove('cl-dialing');
  }
  function hangUp(title, text) {
    stopDial();
    if (!state.joined) return;
    state.leaving = true;
    hub.invoke('LeaveCall').catch(function () {});
    showEnded(title, text);
  }
  function durationText() {
    if (!startedAt) return '';
    var s = Math.max(0, Math.floor((Date.now() - startedAt) / 1000));
    return 'Длительность ' + Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
  }

  function dropPeers() { Object.keys(peers).forEach(closePeer); }

  function stopLocal() {
    unmeter(previewMeter); previewMeter = null;
    ['mic', 'cam', 'screen'].forEach(function (k) { if (local[k]) { local[k].onended = null; local[k].stop(); local[k] = null; } });
    state.cam = false; state.screen = false;
  }

  function showEnded(title, text) {
    stopDial();
    state.joined = false;
    if (minutesBtn) { minutesBtn.hidden = true; minutesDialog.close(); minutesBtn.reset(); }
    if (DM) { $('rejoinBtn').textContent = 'Позвонить ещё раз'; answered = false; peerWaiting = false; }
    dropPeers();
    if (selfTile) { selfTile.remove(); selfTile = null; }
    if (selfScreenTile) { selfScreenTile.remove(); selfScreenTile = null; }
    stopLocal();
    document.body.classList.remove('in-call');
    updateImmersive();
    exitPhoneFullscreen();
    $('room').hidden = true;
    $('bar').hidden = true;
    $('lobby').hidden = true;
    $('ended').hidden = false;
    $('endedTitle').textContent = title;
    $('endedText').textContent = text || '';
    $('clTimer').textContent = '';
  }

  function leave(byUser) {
    if (!state.joined) return;
    state.leaving = true;
    hub.invoke('LeaveCall').catch(function () {});
    if (DM) showEnded(answered ? 'Звонок завершён' : 'Звонок отменён', answered ? durationText() : '');
    else showEnded('Вы вышли из звонка', 'Звонок продолжается, пока в нём есть участники.');
    if (byUser) {
      // Окно звонка, открытое из чата, закрывается само; на телефоне возвращаемся в чат.
      setTimeout(function () {
        try { window.close(); } catch (e) { /* окно открыто не скриптом */ }
        setTimeout(function () { location.href = BACK; }, 300);
      }, 150);
    }
  }

  $('rejoinBtn').addEventListener('click', async function () {
    $('ended').hidden = true;
    $('lobby').hidden = false;
    state.mic = true;
    $('lobbyMic').disabled = false; $('micBtn').disabled = false;
    await setupMic();
    renderLobbyToggles();
    $('joinBtn').disabled = false;
    $('joinBtn').textContent = joinLabel();
    refreshLobby();
  });
  $('joinBtn').addEventListener('click', function () { enterPhoneFullscreen(); join(); });
  $('endedBack').addEventListener('click', function (e) {
    try { if (window.opener && !window.opener.closed) { e.preventDefault(); window.opener.focus(); window.close(); } } catch (x) { /* другое окно */ }
  });

  window.addEventListener('pagehide', function () { if (state.joined) hub.invoke('LeaveCall').catch(function () {}); });

  // ---------- события сервера ----------
  hub.on('callJoin', function (info) {
    if (!state.joined || info.conn === selfConn) return;
    if (peers[info.conn]) closePeer(info.conn);
    createPeer(info, false); // новый участник сам пришлёт предложение соединения
    forEachPeer(tune);
    if (DM && !answered) { answered = true; stopDial(); startedAt = Date.now(); }
  });
  hub.on('callLeave', function (conn) {
    if (conn === selfConn) return;
    closePeer(conn);
    forEachPeer(tune);
    // Личный звонок: собеседник положил трубку. Пара секунд — вдруг он просто переподключается.
    if (DM && answered && state.joined && !Object.keys(peers).length) {
      setTimeout(function () {
        if (state.joined && !Object.keys(peers).length) hangUp('Звонок завершён', durationText());
      }, 4000);
    }
  });
  hub.on('callDeclined', function (n) {
    if (!DM || !state.joined || answered || !n || n.channelId !== CH) return;
    hangUp('Звонок отклонён', PEER.name + ' сейчас не может говорить');
  });
  hub.on('callState', function (info) {
    var p = peers[info.conn];
    if (!p) return;
    var startedScreen = info.screen && !p.info.screen;
    p.info = Object.assign(p.info, info);
    renderPeer(p);
    if (startedScreen) toast(info.name + ' показывает экран');
  });
  hub.on('callSignal', onSignal);
  // Экран перед входом: список «кто в звонке» обновляется сам.
  hub.on('callRoom', function (room) {
    if (!room || room.channelId !== CH || state.joined) return;
    renderLobbyWho(room.users || []);
  });
  hub.on('callKicked', function (text) {
    state.joined = false;
    showEnded('Звонок открыт в другом окне', text || '');
  });

  function netBanner(text) {
    var n = $('clNet');
    n.textContent = text || '';
    n.hidden = !text;
  }
  hub.onreconnecting(function () { if (state.joined) netBanner('Связь с сервером прервалась — переподключаюсь…'); });
  hub.onreconnected(async function () {
    netBanner('');
    if (!state.joined || state.leaving) { refreshLobby(); return; }
    // После переподключения сервер считает нас новым окном — входим заново, соединения строятся заново.
    dropPeers();
    state.joined = false;
    var ok = await join();
    if (!ok) showEnded('Связь потеряна', 'Не удалось вернуться в звонок.');
  });
  hub.onclose(function () {
    if (state.joined) showEnded('Связь потеряна', 'Проверьте интернет и вернитесь в звонок.');
    else { $('joinBtn').disabled = true; $('joinBtn').textContent = 'Нет связи с сервером'; }
  });

  function refreshLobby() {
    hub.invoke('CallPeek', CH).then(function (r) {
      if (r && r.ok) renderLobbyWho(r.peers);
      else { $('lobbyWho').textContent = (r && r.error) || ''; $('joinBtn').disabled = true; }
    }).catch(function () {});
  }

  // ---------- запуск ----------
  async function start() {
    if (!window.RTCPeerConnection || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
      lobbyError('Этот браузер не поддерживает звонки. Откройте CipherTrack в свежем Chrome, Edge, Firefox или Safari.');
      $('joinBtn').textContent = 'Звонки недоступны';
      return;
    }
    var iceReady = fetch('/Calls/Ice', { credentials: 'same-origin', cache: 'no-store' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (j) { if (j && j.iceServers && j.iceServers.length) ICE = { iceServers: j.iceServers }; })
      .catch(function () {});
    var micReady = setupMic().then(function () { return fillDevices(); }).catch(function () {});
    renderLobbyToggles();
    try { await hub.start(); }
    catch (e) {
      $('joinBtn').textContent = 'Нет связи с сервером';
      lobbyError('Не удалось подключиться к серверу. Обновите страницу.');
      return;
    }
    refreshLobby();
    await Promise.all([iceReady, micReady]);
    renderLobbyToggles();
    $('joinBtn').disabled = false;
    $('joinBtn').textContent = joinLabel();
    if (DM) autoDial();
  }

  // Личный звонок начинается сразу: кнопка «Позвонить» уже нажата в чате, «Ответить» — во входящем вызове.
  async function autoDial() {
    var r = null;
    try { r = await hub.invoke('CallPeek', CH); } catch (e) { r = null; }
    var waiting = !!(r && r.ok && (r.peers || []).some(function (p) { return p.userId !== ME.id; }));
    if (ANSWER && !waiting) { showEnded('Звонок уже завершён', PEER.name + ' положил(а) трубку'); $('rejoinBtn').textContent = 'Перезвонить'; return; }
    join();
  }
  start();
})();
