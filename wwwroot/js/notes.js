// Заметки: создание и редактирование в модальном окне.
(function () {
  'use strict';
  var form = document.querySelector('#nt-modal form');
  if (!form) return;
  var id = document.getElementById('ntId');
  var title = document.getElementById('ntTitle');
  var body = document.getElementById('ntBody');
  var head = document.getElementById('nt-modal-title');

  function setColor(c) {
    var r = form.querySelector('input[name="color"][value="' + (c || 'default') + '"]');
    if (r) r.checked = true;
  }
  function open(note) {
    id.value = note ? note.id : '';
    title.value = note ? note.title : '';
    body.value = note ? note.body : '';
    setColor(note ? note.color : 'default');
    head.textContent = note ? 'Редактировать заметку' : 'Новая заметка';
    window.CT.openModal('nt-modal');
    setTimeout(function () { (note ? body : title).focus(); }, 40);
  }

  var btn = document.getElementById('ntNew');
  if (btn) btn.addEventListener('click', function () { open(null); });
  if (btn && location.hash === '#new') { history.replaceState(null, '', location.pathname + location.search); open(null); }

  document.querySelectorAll('.nt-card').forEach(function (card) {
    function edit(e) {
      if (e.target.closest('form, button, a')) return;
      var d = card.dataset;
      open({ id: d.id, title: d.title || '', body: d.body || '', color: d.color });
    }
    card.addEventListener('click', edit);
    card.addEventListener('keydown', function (e) { if (e.key === 'Enter') edit(e); });
  });

  form.addEventListener('keydown', function (e) {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); form.requestSubmit(); }
  });

  document.addEventListener('keydown', function (e) {
    if (!btn || e.ctrlKey || e.metaKey || e.altKey) return;
    var t = e.target;
    if (t.closest && t.closest('input, textarea, select, [contenteditable]')) return;
    if (e.key === 'n' || e.key === 'N' || e.key === 'т' || e.key === 'Т') { e.preventDefault(); open(null); }
  });
})();
