// Аналитика: подсказки при наведении на столбики и строки графиков.
(function () {
  'use strict';
  var tip = document.getElementById('an-tip');
  if (!tip) return;
  var current = null;

  function place(x, y) {
    var w = tip.offsetWidth, h = tip.offsetHeight;
    var left = x + 14, top = y + 14;
    if (left + w > window.innerWidth - 8) left = x - w - 14;
    if (top + h > window.innerHeight - 8) top = y - h - 14;
    tip.style.left = Math.max(8, left) + 'px';
    tip.style.top = Math.max(8, top) + 'px';
  }
  function hide() { tip.hidden = true; current = null; }

  document.addEventListener('mousemove', function (e) {
    var el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (el !== current) {
      current = el;
      if (!el) { tip.hidden = true; return; }
      tip.textContent = el.getAttribute('data-tip'); // только текст
      tip.hidden = false;
    }
    if (el) place(e.clientX, e.clientY);
  });
  // На телефоне — по касанию.
  document.addEventListener('click', function (e) {
    var el = e.target.closest ? e.target.closest('[data-tip]') : null;
    if (!el) { hide(); return; }
    tip.textContent = el.getAttribute('data-tip');
    tip.hidden = false;
    current = el;
    var r = el.getBoundingClientRect();
    place(r.left + r.width / 2, r.top);
  });
  document.addEventListener('scroll', hide, true);
})();
