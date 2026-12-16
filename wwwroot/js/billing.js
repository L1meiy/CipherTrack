// Подписка: форматирование полей карты, живое превью карты, подстановка тестовых карт, состояние кнопки оплаты.
(function () {
  'use strict';

  function $(sel, root) { return (root || document).querySelector(sel); }

  var num = $('#cardNumber'), exp = $('#cardExp'), cvc = $('#cardCvc'), name = $('#cardName');
  var vizNum = $('#vizNum'), vizExp = $('#vizExp'), vizName = $('#vizName'), vizBrand = $('#vizBrand'), viz = $('#cardViz');

  function brandOf(d) {
    if (/^4/.test(d)) return 'VISA';
    if (/^(5[1-5]|2[2-7])/.test(d)) return 'Mastercard';
    return '';
  }

  function renderNumber() {
    if (!num) return;
    var d = num.value.replace(/\D/g, '').slice(0, 16);
    num.value = d.replace(/(.{4})/g, '$1 ').trim();
    if (vizNum) {
      var padded = (d + '################').slice(0, 16).replace(/#/g, '•');
      vizNum.textContent = padded.replace(/(.{4})/g, '$1 ').trim();
    }
    var b = brandOf(d);
    if (vizBrand) vizBrand.textContent = b;
    if (viz) viz.classList.toggle('mc', b === 'Mastercard');
  }

  function renderExp(e) {
    if (!exp) return;
    var d = exp.value.replace(/\D/g, '').slice(0, 4);
    if (e && e.inputType === 'deleteContentBackward' && exp.value.endsWith('/')) d = d.slice(0, 1);
    exp.value = d.length > 2 ? d.slice(0, 2) + '/' + d.slice(2) : (d.length === 2 && !(e && e.inputType && e.inputType.indexOf('delete') === 0) ? d + '/' : d);
    if (vizExp) vizExp.textContent = exp.value || 'ММ/ГГ';
  }

  function renderName() {
    if (vizName && name) vizName.textContent = name.value.trim() || 'ИМЯ ВЛАДЕЛЬЦА';
  }

  if (num) num.addEventListener('input', renderNumber);
  if (exp) exp.addEventListener('input', renderExp);
  if (cvc) cvc.addEventListener('input', function () { cvc.value = cvc.value.replace(/\D/g, '').slice(0, 3); });
  if (name) name.addEventListener('input', renderName);
  renderNumber(); renderExp(); renderName();

  // Кнопки тестовых карт подставляют номер, срок и CVC.
  document.querySelectorAll('[data-testcard]').forEach(function (btn) {
    btn.addEventListener('click', function () {
      if (!num) { if (window.CT) CT.copy(btn.getAttribute('data-testcard')); return; }
      num.value = btn.getAttribute('data-testcard');
      var y = (new Date().getFullYear() + 3) % 100;
      exp.value = '12/' + (y < 10 ? '0' + y : y);
      cvc.value = '123';
      renderNumber(); renderExp();
      num.focus();
    });
  });

  // Кнопка оплаты: крутилка и защита от двойного нажатия.
  var form = $('#payForm');
  if (form) {
    form.addEventListener('submit', function () {
      var btn = $('.bl-paybtn', form);
      if (btn) { btn.classList.add('loading'); btn.querySelector('.lbl').textContent = 'Обработка платежа…'; }
    });
  }

  var print = $('[data-print]');
  if (print) print.addEventListener('click', function () { window.print(); });
})();
