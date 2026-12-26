// Страница профиля: кадрирование аватара и обложки, живое превью карточки, несохранённые изменения.
(function () {
  'use strict';
  var $ = function (id) { return document.getElementById(id); };
  var form = $('profileForm');
  if (!form) return;
  var MAX_BYTES = 5 * 1024 * 1024;

  // Та же проверка, что и на сервере (ProfileController.SanitizeBanner): цвет или градиент из hex-цветов.
  var HEX = /^#[0-9a-fA-F]{3,8}$/;
  var GRAD = /^linear-gradient\(\s*\d{1,3}deg(\s*,\s*#[0-9a-fA-F]{3,8}(\s+\d{1,3}%)?){2,6}\s*\)$/;

  var dirty = false;
  function markDirty() {
    if (dirty) return;
    dirty = true;
    form.classList.add('is-dirty');
    $('dirtyNote').hidden = false;
    $('undoBtn').hidden = false;
  }
  $('undoBtn').addEventListener('click', function () { dirty = false; location.reload(); });

  // ---------- имя и статус ----------
  var nameInput = $('fName'), statusInput = $('fStatus');
  function paintText() {
    var name = nameInput.value.trim() || '…';
    document.querySelectorAll('[data-live-name]').forEach(function (el) { el.textContent = name; });
    var st = statusInput.value.trim();
    document.querySelectorAll('[data-live-status]').forEach(function (el) {
      if (el.classList.contains('pr-status')) {
        el.textContent = st || 'Статус не указан';
        el.classList.toggle('empty', !st);
      } else {
        el.textContent = st;
        el.hidden = !st;
      }
    });
    $('statusCount').textContent = statusInput.value.length + ' / ' + statusInput.maxLength;
  }
  nameInput.addEventListener('input', function () { paintText(); markDirty(); });
  statusInput.addEventListener('input', function () { paintText(); markDirty(); });
  const expiry = form.elements.statusMinutes;
  expiry.addEventListener('change', markDirty);
  if (expiry.value === '-1') {
    setTimeout(() => {
      if (expiry.value === '-1' && statusInput.value === statusInput.defaultValue) {
        statusInput.value = '';
        paintText();
      }
      expiry.querySelector('[value="-1"]')?.remove();
    }, Math.max(0, Number(expiry.dataset.expires) - Date.now()));
  }
  form.querySelector('[name=email]').addEventListener('input', markDirty);

  // ---------- кадрирование ----------
  // Перерисовка — не чаще кадра; итоговая картинка (toDataURL) собирается один раз при сохранении.
  function Cropper(o) {
    var canvas = $(o.canvas), ctx = canvas.getContext('2d');
    var zoom = $(o.zoom), box = $(o.box);
    var s = { img: null, gif: '', scale: 1, min: 1, x: 0, y: 0, drag: null, queued: false };

    function clamp() {
      var w = s.img.width * s.scale, h = s.img.height * s.scale;
      s.x = Math.min(0, Math.max(canvas.width - w, s.x));
      s.y = Math.min(0, Math.max(canvas.height - h, s.y));
    }
    function draw() {
      s.queued = false;
      if (!s.img) return;
      clamp();
      ctx.fillStyle = '#161a21';
      ctx.fillRect(0, 0, canvas.width, canvas.height);
      ctx.imageSmoothingQuality = 'high';
      ctx.drawImage(s.img, s.x, s.y, s.img.width * s.scale, s.img.height * s.scale);
      o.onDraw(canvas);
    }
    function queue() {
      if (s.queued) return;
      s.queued = true;
      requestAnimationFrame(draw);
    }
    function fit() {
      s.min = Math.max(canvas.width / s.img.width, canvas.height / s.img.height);
      s.scale = s.min;
      zoom.min = s.min.toFixed(3);
      zoom.max = (s.min * 4).toFixed(3);
      zoom.value = s.min.toFixed(3);
      s.x = (canvas.width - s.img.width * s.scale) / 2;
      s.y = (canvas.height - s.img.height * s.scale) / 2;
      queue();
    }
    function zoomTo(next, cx, cy) {
      next = Math.min(s.min * 4, Math.max(s.min, next));
      var r = next / s.scale;
      s.x = cx - (cx - s.x) * r;
      s.y = cy - (cy - s.y) * r;
      s.scale = next;
      zoom.value = next.toFixed(3);
      queue();
    }
    // Экранные пиксели → пиксели холста (холст показан уменьшенным).
    function ratio() { return canvas.width / (canvas.clientWidth || canvas.width); }

    this.load = function (file) {
      if (!file) return;
      if (file.type === 'image/gif' && !window.CT_PRO) { alertMsg('GIF доступен с CipherTrack Pro'); return; }
      if (!/^image\/(png|jpeg|webp|gif)$/.test(file.type)) { alertMsg('Подойдёт PNG, JPG или WebP'); return; }
      if (file.size > MAX_BYTES) { alertMsg('Файл больше 5 МБ'); return; }
      var url = URL.createObjectURL(file);
      var img = new Image();
      img.onload = function () {
        s.img = img;
        s.gif = '';
        box.hidden = false;
        box.classList.toggle('is-gif', file.type === 'image/gif');
        if (file.type === 'image/gif') {
          // GIF сохраняется целиком, иначе пропадёт анимация.
          var reader = new FileReader();
          reader.onload = function () { s.gif = reader.result; };
          reader.readAsDataURL(file);
          o.onGif(url);
        } else {
          o.onGif(null);
        }
        fit();
        o.onLoad();
        markDirty();
      };
      img.onerror = function () { URL.revokeObjectURL(url); alertMsg('Не удалось открыть картинку'); };
      img.src = url;
    };
    this.clear = function () {
      s.img = null; s.gif = '';
      box.hidden = true;
    };
    this.has = function () { return !!s.img; };
    this.result = function () {
      if (!s.img) return '';
      if (s.gif) return s.gif;
      draw();
      return canvas.toDataURL(o.type || 'image/jpeg', o.quality || 0.9);
    };

    zoom.addEventListener('input', function () {
      if (s.img) zoomTo(Number(zoom.value), canvas.width / 2, canvas.height / 2);
    });
    $(o.reset).addEventListener('click', function () { if (s.img) fit(); });
    canvas.addEventListener('wheel', function (e) {
      if (!s.img) return;
      e.preventDefault();
      var r = ratio(), rect = canvas.getBoundingClientRect();
      zoomTo(s.scale * (e.deltaY < 0 ? 1.08 : 1 / 1.08), (e.clientX - rect.left) * r, (e.clientY - rect.top) * r);
    }, { passive: false });
    canvas.addEventListener('pointerdown', function (e) {
      if (!s.img) return;
      s.drag = { px: e.clientX, py: e.clientY, x: s.x, y: s.y, r: ratio() };
      canvas.setPointerCapture(e.pointerId);
      canvas.classList.add('grabbing');
    });
    canvas.addEventListener('pointermove', function (e) {
      if (!s.drag) return;
      s.x = s.drag.x + (e.clientX - s.drag.px) * s.drag.r;
      s.y = s.drag.y + (e.clientY - s.drag.py) * s.drag.r;
      queue();
    });
    function stop(e) {
      if (!s.drag) return;
      s.drag = null;
      canvas.classList.remove('grabbing');
      if (canvas.hasPointerCapture(e.pointerId)) canvas.releasePointerCapture(e.pointerId);
    }
    canvas.addEventListener('pointerup', stop);
    canvas.addEventListener('pointercancel', stop);
  }

  function alertMsg(text) {
    if (window.CT && CT.toast) CT.toast(text, 'err'); else alert(text);
  }

  // Живые копии кадра: маленькие холсты в шапке, форме и превью карточки.
  function mirror(selector, src) {
    document.querySelectorAll(selector).forEach(function (c) {
      var w = c.clientWidth || c.parentNode.clientWidth, h = c.clientHeight || c.parentNode.clientHeight;
      var dpr = Math.min(2, window.devicePixelRatio || 1);
      var cw = Math.max(1, Math.round(w * dpr)), ch = Math.max(1, Math.round(h * dpr));
      if (c.width !== cw) c.width = cw;
      if (c.height !== ch) c.height = ch;
      var cx = c.getContext('2d');
      // как background-size:cover
      var k = Math.max(cw / src.width, ch / src.height);
      var dw = src.width * k, dh = src.height * k;
      cx.drawImage(src, (cw - dw) / 2, (ch - dh) / 2, dw, dh);
    });
  }
  function showLive(selector, on) {
    document.querySelectorAll(selector).forEach(function (c) {
      c.hidden = !on;
      c.parentNode.classList.toggle('has-live', on);
      var gif = c.parentNode.querySelector('img[data-gif]');
      if (gif && !on) gif.remove();
    });
  }
  function showGif(selector, url) {
    document.querySelectorAll(selector).forEach(function (c) {
      var holder = c.parentNode;
      var img = holder.querySelector('img[data-gif]');
      if (!url) { if (img) img.remove(); return; }
      if (!img) { img = document.createElement('img'); img.setAttribute('data-gif', ''); img.alt = ''; img.className = 'pr-live-gif'; holder.appendChild(img); }
      img.src = url;
    });
  }

  // ---------- аватар ----------
  var avatarCrop = new Cropper({
    canvas: 'avatarCanvas', zoom: 'avatarZoom', reset: 'avatarReset', box: 'avatarCrop', quality: 0.92,
    onDraw: function (c) { mirror('[data-avatar-live]', c); },
    onLoad: function () { showLive('[data-avatar-live]', true); $('avatarRemove').hidden = false; },
    onGif: function (url) { showGif('[data-avatar-live]', url); }
  });
  $('avatarFile').addEventListener('change', function () { avatarCrop.load(this.files && this.files[0]); this.value = ''; });
  $('avatarRemove').addEventListener('click', function () {
    avatarCrop.clear();
    showLive('[data-avatar-live]', false);
    $('avatarUrl').value = '';
    var initial = (nameInput.value.trim()[0] || '?').toUpperCase();
    document.querySelectorAll('.pr-av').forEach(function (av) {
      var img = av.querySelector('img:not([data-gif])');
      if (img) { var span = document.createElement('span'); span.textContent = initial; av.replaceChild(span, img); }
    });
    this.hidden = true;
    markDirty();
  });

  // ---------- обложка ----------
  var bannerInput = $('bannerColor'), custom = $('bannerCustom'), hint = $('bannerHint');
  var swatches = document.querySelectorAll('.pr-swatch[data-banner]');
  var uploadSwatch = document.querySelector('.pr-swatch-upload');
  function paintBanner(css) {
    ['heroBanner', 'pvBanner'].forEach(function (id) { $(id).style.background = css; });
  }
  function selectSwatch(css) {
    swatches.forEach(function (b) {
      var on = b.getAttribute('data-banner') === css;
      b.classList.toggle('on', on);
      b.setAttribute('aria-checked', on ? 'true' : 'false');
    });
    uploadSwatch.classList.toggle('on', css === null);
  }
  function dropBannerImage() {
    if (bannerCrop.has()) { bannerCrop.clear(); showLive('[data-banner-live]', false); }
  }
  var bannerCrop = new Cropper({
    canvas: 'bannerCanvas', zoom: 'bannerZoom', reset: 'bannerReset', box: 'bannerCrop', quality: 0.88,
    onDraw: function (c) { mirror('[data-banner-live]', c); },
    onLoad: function () { showLive('[data-banner-live]', true); selectSwatch(null); custom.value = ''; hint.textContent = 'Своя картинка — выберите фрагмент ниже'; hint.classList.remove('bad'); },
    onGif: function (url) { showGif('[data-banner-live]', url); }
  });
  swatches.forEach(function (b) {
    b.addEventListener('click', function () {
      var css = b.getAttribute('data-banner');
      dropBannerImage();
      bannerInput.value = css;
      custom.value = '';
      hint.textContent = 'Готовая обложка';
      hint.classList.remove('bad');
      paintBanner(css);
      selectSwatch(css);
      markDirty();
    });
  });
  $('bannerFile').addEventListener('change', function () { bannerCrop.load(this.files && this.files[0]); this.value = ''; });
  custom.addEventListener('input', function () {
    var v = custom.value.trim();
    markDirty();
    if (!v) return;
    if (HEX.test(v) || GRAD.test(v)) {
      dropBannerImage();
      bannerInput.value = v;
      paintBanner(v);
      selectSwatch(v);
      hint.textContent = 'Свой цвет';
      hint.classList.remove('bad');
    } else {
      hint.textContent = 'Нужен цвет вида #1e293b или linear-gradient(135deg,#0078d4,#00bcf2)';
      hint.classList.add('bad');
    }
  });

  // ---------- сохранение ----------
  form.addEventListener('submit', function (e) {
    var v = custom.value.trim();
    if (v && !(HEX.test(v) || GRAD.test(v)) && !bannerCrop.has()) {
      e.preventDefault();
      custom.focus();
      alertMsg('Проверьте цвет обложки');
      return;
    }
    $('avatarData').value = avatarCrop.result();
    $('bannerData').value = bannerCrop.result();
    dirty = false;
    var btn = $('saveBtn');
    btn.disabled = true;
    btn.lastChild.textContent = 'Сохраняем…';
  });
  window.addEventListener('beforeunload', function (e) {
    if (!dirty) return;
    e.preventDefault();
    e.returnValue = '';
  });

  // ---------- пароль ----------
  var pw1 = $('pw1'), pw2 = $('pw2');
  function checkPw() { pw2.setCustomValidity(pw2.value && pw1.value !== pw2.value ? 'Пароли не совпадают' : ''); }
  pw1.addEventListener('input', checkPw);
  pw2.addEventListener('input', checkPw);
})();
