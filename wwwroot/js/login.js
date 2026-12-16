// Экран входа: приветствие, «Продолжить как», Caps Lock, загрузка на кнопке.
(function () {
  'use strict';
  var KEY = 'ct-last-login';
  var form = document.getElementById('lgForm');
  var login = document.getElementById('login');
  var pass = document.getElementById('pass');
  if (!form || !login || !pass) return;

  var h = new Date().getHours();
  var hello = h < 5 ? 'Доброй ночи' : h < 12 ? 'Доброе утро' : h < 18 ? 'Добрый день' : 'Добрый вечер';
  document.getElementById('lgHello').textContent = hello;

  var last = '';
  try { last = localStorage.getItem(KEY) || ''; } catch (e) { /* хранилище недоступно */ }
  var cont = document.getElementById('lgContinue');
  if (last && !login.value) {
    document.getElementById('lgContinueName').textContent = last;
    document.getElementById('lgContinueAv').textContent = last.charAt(0).toUpperCase();
    cont.hidden = false;
    cont.addEventListener('click', function () {
      login.value = last;
      cont.classList.add('used');
      setTimeout(function () { cont.hidden = true; }, 220);
      pass.focus();
    });
  }
  if (login.value) pass.focus();

  var caps = document.getElementById('lgCaps');
  function checkCaps(e) {
    if (!e.getModifierState) return;
    caps.hidden = !e.getModifierState('CapsLock');
  }
  pass.addEventListener('keydown', checkCaps);
  pass.addEventListener('keyup', checkCaps);
  pass.addEventListener('blur', function () { caps.hidden = true; });

  form.addEventListener('submit', function () {
    try { localStorage.setItem(KEY, login.value.trim()); } catch (e) { /* ignore */ }
    var btn = document.getElementById('lgSubmit');
    btn.classList.add('loading');
    setTimeout(function () { btn.disabled = true; }, 0);
  });

  form.addEventListener('animationend', function () { form.classList.remove('shake'); });
})();
