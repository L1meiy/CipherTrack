(() => {
  'use strict';
  const sb = document.querySelector('.sb[data-me]');
  if (!sb || !sb.querySelector('.ct-look')) return;
  const key = 'ct-personal-' + sb.dataset.me + '-';
  const read = name => {
    try { return JSON.parse(localStorage.getItem(key + name)) || {}; } catch { return {}; }
  };
  function save(name, obj) {
    try { localStorage.setItem(key + name, JSON.stringify(obj)); }
    catch { window.CT?.toast('Браузер не сохранил настройки', 'err'); }
  }
  // Не сдвигаем начало отсутствия при переходах между разделами или вкладками.
  if (sb.dataset.org) {
    const visitKey = 'visit-' + sb.dataset.org;
    const period = document.getElementById('missed-hours');
    function trackVisit() {
      if (document.hidden) return;
      const now = Date.now(), visit = read(visitKey);
      if (now - visit.last >= 600000) visit.since = visit.last;
      visit.last = now;
      save(visitKey,visit);
      if (!period || !visit.since || now - visit.since > 604800000) return;
      const item = period.querySelector('[data-visit]') || new Option();
      item.dataset.visit = visit.since;
      item.value = 'visit';
      item.text = 'С ' + new Date(visit.since).toLocaleString('ru-RU',{day:'numeric',month:'short',hour:'2-digit',minute:'2-digit'});
      if (!item.parentNode) { period.prepend(item); period.value = 'visit'; }
    }
    trackVisit();
    document.addEventListener('visibilitychange', trackVisit);
    window.addEventListener('pagehide', () => {
      if (document.hasFocus()) trackVisit();
    });
    setInterval(trackVisit,60000);
  }
  const root = document.documentElement;
  const dialog = document.createElement('dialog');
  dialog.className = 'ct-prefs';
  dialog.innerHTML = `
    <header><strong>Оформление и фокус</strong><button class="btn sm" aria-label="Закрыть" data-close>✕</button></header>
    <label>Основной цвет <input type="color" id="ct-base"></label>
    <label>Цвет акцента <input type="color" id="ct-accent"></label>
    <label>Фон чатов <select id="ct-wall"><option value="">Однотонный</option><option value="dots">Точки</option><option value="grid">Сетка</option><option value="light">Сияние</option></select></label>
    <div class="ct-tools"><button class="btn sm" data-preset="#121c29,#78cfff">Океан</button>
    <button class="btn sm" data-preset="#221932,#c8a1ff">Ирис</button>
    <button class="btn sm" data-preset="#10221e,#69e1bc">Мята</button>
    <button class="btn sm" data-reset>Сбросить</button></div>
    <small>Тёмная тема и настройки сохраняются в этом браузере.</small>
    <section><strong id="ct-phase"></strong><output id="ct-clock"></output>
      <div class="ct-tools"><button class="btn primary" id="ct-run"></button><button class="btn" id="ct-skip"></button><button class="btn" id="ct-stop">Сбросить</button></div>
      <small>25 минут работы и 5 минут отдыха. Во время работы всплывающие уведомления и звук звонка отключены.</small>
    </section>`;
  document.body.append(dialog);
  const find = sel => dialog.querySelector(sel);
  const launch = sb.querySelector('.ct-look');
  launch.onclick = () => dialog.showModal();
  document.querySelector('[data-open-appearance]')?.addEventListener('click', launch.onclick);
  if (location.hash === '#appearance') dialog.showModal();
  find('[data-close]').onclick = () => dialog.close();
  const base = find('#ct-base'), accent = find('#ct-accent'), wall = find('#ct-wall');
  const walls = {
    dots: 'radial-gradient(circle, var(--border2) 1px, transparent 1px)',
    grid: 'linear-gradient(var(--border) 1px,transparent 1px),linear-gradient(90deg,var(--border) 1px,transparent 1px)',
    light: 'radial-gradient(ellipse at top right,var(--accent-soft),transparent 75%)'
  };
  function apply(theme) {
    base.value = theme.base || '#17191c';
    accent.value = theme.accent || '#6ac6fa';
    wall.value = theme.wall || '';
    const props = { bg:0, rail:3, surface:2, card:4, card2:7, hover:10, field:1, modal:3, border:14, border2:22 };
    const set = (k,v) => root.style.setProperty('--' + k, v || '');
    const brightest = Math.max(...base.value.slice(1).match(/../g).map(x => parseInt(x,16)));
    const strength = Math.min(65, Math.round(3600 / (brightest || 1)));
    for (const [k,p] of Object.entries(props)) {
      const dark = 'color-mix(in srgb,' + base.value + ' ' + strength + '%,#070b11)';
      set(k, theme.base && 'color-mix(in srgb,' + dark + ' ' + (100-p) + '%,white)');
    }
    const a = 'color-mix(in srgb,' + accent.value + ' 58%,white)';
    set('accent',theme.accent && a);
    set('accent2',theme.accent && a);
    set('on-accent',theme.accent && '#080b10');
    for (const k of ['accent-soft','active']) set(k,theme.accent && 'color-mix(in srgb,var(--accent) 17%,var(--bg))');
    set('wall',walls[wall.value]);
    set('wall-size',wall.value === 'dots' ? '18px 18px' : wall.value === 'grid' ? '32px 32px' : '');
  }
  apply(read('theme'));
  function update(value) { apply(value); save('theme',value); }
  base.oninput = accent.oninput = wall.onchange = () => update({base:base.value,accent:accent.value,wall:wall.value});
  dialog.querySelectorAll('[data-preset]').forEach(btn => btn.onclick = () => {
    const [base,accent] = btn.dataset.preset.split(',');
    update({base,accent,wall:wall.value});
  });
  find('[data-reset]').onclick = () => update({});

  let timer = read('focus');
  const run = find('#ct-run'), skip = find('#ct-skip');
  const duration = () => timer.rest ? 300 : 1500;
  function setTimer(value) { timer = value; save('focus', value); tick(); }
  function tick() {
    const seconds = timer.end ? Math.ceil((timer.end - Date.now()) / 1000) : timer.left || duration();
    if (seconds <= 0) {
      window.CT?.toast(timer.rest ? 'Перерыв завершён' : 'Время отдохнуть пять минут', 'ok');
      setTimer({rest:!timer.rest});
      return;
    }
    const clock = String(Math.floor(seconds/60)).padStart(2,'0') + ':' + String(seconds%60).padStart(2,'0');
    const label = timer.rest ? 'Перерыв' : 'Фокус';
    root.toggleAttribute('data-focusing', !!timer.end && !timer.rest);
    launch.querySelector('.sb-label').textContent = timer.end || timer.left ? label + ' · ' + clock : 'Оформление и фокус';
    find('#ct-clock').textContent = clock;
    find('#ct-phase').textContent = 'Pomodoro · ' + label;
    run.textContent = timer.end ? 'Пауза' : timer.left ? 'Продолжить' : 'Начать';
    skip.textContent = timer.rest ? 'К работе' : 'Перерыв';
  }
  run.onclick = () => setTimer(timer.end
    ? {rest:timer.rest,left:Math.max(1,Math.ceil((timer.end-Date.now())/1000))}
    : {rest:timer.rest,end:Date.now()+(timer.left || duration())*1000});
  skip.onclick = () => setTimer({rest:!timer.rest});
  find('#ct-stop').onclick = () => setTimer({});
  window.addEventListener('storage', e => {
    if (e.key === key+'focus') { timer = read('focus'); tick(); }
    if (e.key === key+'theme') apply(read('theme'));
  });
  tick();
  setInterval(() => { if (timer.end) tick(); },1000);
  window.addEventListener('pageshow', () => { timer = read('focus'); tick(); apply(read('theme')); });

  const area = document.getElementById('widgetsArea');
  if (!area) return;
  if (Number(sb.dataset.cover)) {
    const cover = new Image();
    cover.className = 'ct-cover';
    cover.alt = 'Обложка организации';
    cover.src = '/Orgs/Image/' + sb.dataset.cover;
    area.prepend(cover);
  }
  const toggle = document.getElementById('widgets'), editor = document.getElementById('widgetEditor');
  toggle.onclick = () => {
    editor.hidden = !editor.hidden;
    toggle.setAttribute('aria-expanded', String(!editor.hidden));
  };
  if (location.hash === '#widgets') toggle.click();
  const groups = [
    [area, ['ct-cover','dh-work','dh-wgrid','dh-stats','dh-grid','dh-org','dh-noorg'],
      ['Обложка','Показатели команды','Работа','Финансы','Обзор','Организация','Вступление']],
    [area.querySelector('.dh-wgrid'), ['tasks','meetings','projects'], ['Задачи','Встречи','Проекты']],
    [area.querySelector('.dh-grid'), ['quick','summary'], ['Быстрые действия','Сводка']]
  ];
  const storage = area.querySelector('.dh-work') ? 'widgets-team' : 'widgets-solo';
  const prefs = read(storage);
  groups.forEach(([parent,ids,titles],index) => {
    if (!parent) return;
    const nodes = ids.map((id,i) => index ? parent.children[i] : parent.querySelector('.'+id));
    const options = prefs[index] ||= {};
    const order = [...new Set([...(options.order || []), ...ids])].filter(id => nodes[ids.indexOf(id)]);
    const hidden = new Set(options.hidden);
    const box = document.createElement('div');
    editor.append(box);
    let drag;
    function move(from,to) {
      if (from === to || from < 0) return;
      order.splice(to,0,order.splice(from,1)[0]);
      options.order = order;
      save(storage,prefs);
      render();
    }
    function render() {
      box.innerHTML = '<h4>' + ['Разделы','Работа','Обзор'][index] + '</h4>';
      order.forEach((id,pos) => {
        const i = ids.indexOf(id), node = nodes[i], title = titles[i];
        parent.append(node);
        node.hidden = hidden.has(id);
        const row = document.createElement('div');
        row.className = 'ct-widget';
        row.draggable = true;
        row.innerHTML = '⠿ <input type="checkbox"><span></span><button class="btn sm">↑</button><button class="btn sm">↓</button>';
        row.querySelector('span').textContent = title;
        const check = row.querySelector('input');
        check.setAttribute('aria-label','Показывать ' + title);
        check.checked = !node.hidden;
        check.onchange = () => {
          node.hidden = !check.checked;
          if (node.hidden) hidden.add(id); else hidden.delete(id);
          options.hidden = [...hidden]; save(storage,prefs);
        };
        row.querySelectorAll('button').forEach((b,j) => {
          const to = pos + (j ? 1 : -1);
          b.setAttribute('aria-label',title + (j ? ' вниз' : ' вверх'));
          b.disabled = to < 0 || to >= order.length;
          b.onclick = () => move(pos,to);
        });
        row.ondragstart = e => { drag = pos; e.dataTransfer.setData('text/plain',id); };
        row.ondragover = e => { if (drag != null) { e.preventDefault(); row.classList.add('over'); } };
        row.ondragleave = () => row.classList.remove('over');
        row.ondragend = () => { drag = null; };
        row.ondrop = e => { e.preventDefault(); row.classList.remove('over'); if (drag != null) move(drag,pos); drag = null; };
        box.append(row);
      });
    }
    render();
  });
})();
