// Программа для Windows: зависшие процессы, закрытие, экраны ожидания, клавиши. Окна открываются на скрытом рабочем столе и никому не мешают.
// Запуск из корня после dotnet build desktop/CipherTrack.Desktop/CipherTrack.Desktop.csproj -c Release: node tests/desktop.cjs [шаг] [CipherTrack.exe].
// Нужны Node с playwright-core и WebView2. Сервер CipherTrack не нужен: страницы отдаёт сама проверка. Настройки и данные программы не трогает.
const { chromium } = require('playwright-core');
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const fs = require('node:fs'), http = require('node:http'), os = require('node:os'), path = require('node:path'), readline = require('node:readline');

const sleep = ms => new Promise(done => setTimeout(done, ms));
const EXE = path.resolve(process.argv[3] || 'desktop/CipherTrack.Desktop/bin/Release/net10.0-windows/CipherTrack.exe');
const HOST = 'ciphertrack.localhost'; // не просто localhost: для него программа включает свой сервер
const PAGE = `<!doctype html><meta charset="utf-8"><title>Страница</title><h1>CipherTrack</h1><input id="text"><input id="file" type="file" style="display:block;width:300px;height:60px"><p id="n">0</p>
<script>window.loaded = Math.random(); (function tick() { n.textContent = +n.textContent + 1; requestAnimationFrame(tick); })(); onkeydown = e => { if (e.code === 'KeyQ') for (;;); };</script>`;

async function open(dir) {
  const k = { delay: 0, dir, started: [] };
  const answer = async (q, r) => {
    if (k.delay) await sleep(k.delay);
    if (q.url === '/health') { r.end('ok'); return; }
    r.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }); r.end(PAGE);
  };
  k.serve = async () => { k.server = http.createServer(answer); await new Promise(done => k.server.listen(k.port || 0, '127.0.0.1', done)); k.port = k.server.address().port; };
  k.unserve = () => { k.server.closeAllConnections(); return new Promise(done => k.server.close(done)); };
  await k.serve();

  const debug = 9400 + (process.pid % 500);
  const env = { ...process.env, WEBVIEW2_USER_DATA_FOLDER: path.join(dir, 'WebView2'), WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${debug}` };
  const helper = spawn('dotnet', ['run', '--file', path.join(__dirname, 'desktop-window.cs'), '--', EXE, '--server', `http://${HOST}:${k.port}`], { env, windowsHide: true, stdio: ['pipe', 'pipe', 'inherit'] });
  const answers = [], waiting = [];
  readline.createInterface({ input: helper.stdout }).on('line', text => (waiting.length ? waiting.shift()(text) : answers.push(text)));
  k.do = async (...words) => { helper.stdin.write(words.join(' ') + '\n'); const text = answers.length ? answers.shift() : await new Promise(done => waiting.push(done)); return JSON.parse(text); };

  k.start = async () => { const pid = await k.do('start'); assert(pid > 0, 'Программа не запустилась'); k.started.push(pid); return pid; };
  k.windows = async pid => (await k.do('windows')).filter(w => w.pid === pid && w.form);
  k.until = async (check, seconds, what) => { for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(300)) { const value = await Promise.resolve(check()).catch(() => null); if (value) return value; } assert.fail(`Не дождались за ${seconds} с: ${what}`); };
  k.gone = (pid, seconds, what) => k.until(async () => !(await k.do('alive', pid)), seconds, what);
  /** Подключается к страницам программы заново: после перезапуска браузера прежнее подключение мертво. */
  k.page = async (seconds = 30, match = p => p.url().includes(HOST)) => {
    return k.until(async () => {
      const browser = await chromium.connectOverCDP(`http://127.0.0.1:${debug}`, { timeout: 3000 });
      const page = browser.contexts().flatMap(c => c.pages()).find(match);
      if (!page) { await browser.close(); return null; }
      k.browser = browser; return page;
    }, seconds, 'страница программы');
  };
  /** Спрашивает окно напрямую: пока переход не закончен, playwright не видит страницу, которая сейчас на экране. */
  k.look = async expression => {
    const target = (await (await fetch(`http://127.0.0.1:${debug}/json/list`)).json()).find(t => t.type === 'page');
    const socket = new WebSocket(target.webSocketDebuggerUrl);
    try {
      return await new Promise((done, fail) => {
        socket.onerror = fail; setTimeout(fail, 3000);
        socket.onopen = () => socket.send(JSON.stringify({ id: 1, method: 'Runtime.evaluate', params: { expression, returnByValue: true } }));
        socket.onmessage = e => done(JSON.parse(e.data).result.result.value);
      });
    } finally { socket.close(); }
  };
  k.process = async type => { const s = await k.browser.newBrowserCDPSession(); const { processInfo } = await s.send('SystemInfo.getProcessInfo'); await s.detach(); return processInfo.filter(p => p.type === type).map(p => p.id); };
  /** Рисует ли страница новые кадры. */
  k.draws = async page => { const n = () => page.evaluate(() => +document.getElementById('n').textContent), a = await n(); await sleep(400); return (await n()) > a; };
  k.quick = (promise, ms = 3000) => Promise.race([promise, sleep(ms).then(() => null)]);
  k.log = () => (fs.existsSync(path.join(dir, 'app.log')) ? fs.readFileSync(path.join(dir, 'app.log'), 'utf8') : '');
  k.end = async () => { await k.quick(Promise.resolve(k.browser?.close()).catch(() => {})); helper.stdin.end(); await k.quick(new Promise(done => helper.once('exit', done)), 8000); k.server.closeAllConnections(); k.server.close(); };
  return k;
}

const steps = {
  'закрытие в обычной работе': async k => {
    const pid = await k.start(), p = await k.page(); assert(await k.draws(p));
    await k.do('close', pid); await k.gone(pid, 5, 'обычное закрытие');
    assert.equal(k.log(), '');
  },
  'замер процесс графики': async k => {
    const pid = await k.start(), p = await k.page(); await k.do('activate', pid);
    await p.fill('#text', 'недописанное'); const loaded = await p.evaluate(() => loaded);
    await k.do('hold', (await k.process('GPU'))[0]);
    assert(!(await k.quick(k.draws(p))), 'кадров быть не должно');
    await k.until(() => k.quick(k.draws(p)), 30, 'кадры снова рисуются');
    assert.deepEqual([await p.inputValue('#text'), await p.evaluate(() => loaded)], ['недописанное', loaded], 'страница и введённое остались');
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие после восстановления');
  },
  'замер процесс браузера': async k => {
    const pid = await k.start(); await k.page(); await k.do('hold', (await k.process('browser'))[0]);
    const p = await k.page(45); assert(await k.draws(p)); assert.match(k.log(), /не отвечает/);
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие после восстановления');
  },
  'крестик во время зависания': async k => {
    for (const type of ['GPU', 'browser']) {
      const pid = await k.start(); await k.page(); await k.do('hold', (await k.process(type))[0]);
      await k.do('close', pid); await k.gone(pid, 12, 'закрытие, пока замер ' + type);
      const again = await k.start(), p = await k.page(); assert(await k.draws(p), 'новый запуск работает'); await k.do('close', again); await k.gone(again, 5, 'закрытие нового окна');
    }
  },
  'остался зависший браузер прошлого запуска': async k => {
    const pid = await k.start(); await k.page(); await k.do('hold', (await k.process('browser'))[0]); process.kill(pid); await k.gone(pid, 5, 'снятие через диспетчер');
    const again = await k.start(), p = await k.page(45); assert(await k.draws(p)); assert.match(k.log(), /прошлого запуска/);
    await k.do('close', again); await k.gone(again, 5, 'закрытие');
  },
  'замерло само окно': async k => {
    const pid = await k.start(); await k.page(); await k.do('holdwindow', pid);
    await k.gone(pid, 75, 'программа перезапускает себя');
    const fresh = await k.until(async () => (await k.do('windows')).find(w => w.form && w.pid !== pid), 30, 'новое окно'); await k.do('own', fresh.pid);
    assert(await k.draws(await k.page())); await k.do('close', fresh.pid); await k.gone(fresh.pid, 5, 'закрытие');
  },
  'бесконечный скрипт на странице': async k => {
    const pid = await k.start(), p = await k.page(); await k.do('activate', pid); const loaded = await p.evaluate(() => loaded);
    await k.browser.close(); // пока подключён отладчик, браузер не считает страницу зависшей
    for (let i = 0; i < 20 && !/заново/.test(k.log()); i++) { await k.do('key', pid, i ? '41' : '51'); await sleep(2500); }
    const fresh = await k.page(); assert.notEqual(await fresh.evaluate(() => loaded), loaded); assert(await k.draws(fresh));
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  },
  'вопрос, выбор файла и печать — не зависание': async k => {
    const pid = await k.start(), p = await k.page(); await k.do('activate', pid); const loaded = await p.evaluate(() => loaded), before = await k.process('GPU');
    const asked = p.waitForEvent('dialog'); const reply = p.evaluate(() => confirm('Удалить?')); const dialog = await asked; await sleep(32000); await dialog.accept(); assert.equal(await reply, true);
    p.on('filechooser', () => {}); // без этого playwright перехватил бы окно выбора; с ним проверяем только, что страница ждёт спокойно
    await p.evaluate(() => { document.body.style.background = '#123'; }); await sleep(12000);
    assert.deepEqual([await p.evaluate(() => loaded), await k.process('GPU'), k.log()], [loaded, before, '']);
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  },
  'сервер спит': async k => {
    k.delay = 12000; const pid = await k.start();
    await k.until(async () => { const [text, opacity] = await k.look('[document.body.innerText, getComputedStyle(document.body).opacity]'); return /Подключаюсь/.test(text) && opacity === '1'; }, 11, 'экран ожидания');
    k.delay = 0; assert(await k.draws(await k.page(30)));
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  },
  'сервер не отвечает': async k => {
    await k.unserve(); const pid = await k.start(), off = () => k.page(30, p => p.url() === 'about:blank');
    const offline = async () => { const p = await off(); await k.until(async () => /не отвечает/.test(await p.innerText('body')), 20, 'экран «Сервер не отвечает»'); return p; };
    await offline(); await k.serve(); await k.page(20); // сервер вернулся — открылось само
    for (const how of ['F5', 'кнопка']) {
      let p = await k.page(); await k.unserve(); await p.goto(`http://${HOST}:${k.port}/`).catch(() => {}); p = await offline(); await k.serve();
      if (how === 'F5') await k.do('key', pid, '74'); else await p.click('text=Повторить', { timeout: 3000 }).catch(() => {});
      await k.page(4);
    }
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  },
  'смена адреса сервера': async k => {
    const pid = await k.start(), p = await k.page(); await k.do('activate', pid); await k.do('key', pid, 'ctrl+shift+53');
    const ask = await k.until(async () => (await k.windows(pid)).find(w => /сервер/.test(w.title)), 5, 'окно адреса'); assert(ask.enabled && ask.answers);
    assert(await k.quick(k.draws(p)), 'страница под окном продолжает работать'); await sleep(20000); assert.equal(k.log(), '');
    await k.do('close', pid, ask.window); await k.until(async () => (await k.windows(pid)).length === 1 && (await k.windows(pid))[0].enabled, 5, 'главное окно снова доступно');
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  },
  'браузер упал при открытом выборе файла': async k => {
    const pid = await k.start(), p = await k.page(); const s = await p.context().newCDPSession(p);
    const at = await p.locator('#file').boundingBox(); for (const type of ['mousePressed', 'mouseReleased']) await s.send('Input.dispatchMouseEvent', { type, x: at.x + 40, y: at.y + 30, button: 'left', clickCount: 1 });
    await k.until(async () => (await k.windows(pid)).some(w => !w.enabled), 10, 'окно выбора файла');
    process.kill((await k.process('browser'))[0]);
    assert(await k.draws(await k.page())); assert((await k.windows(pid))[0].enabled, 'главное окно снова доступно');
    await k.do('close', pid); await k.gone(pid, 5, 'закрытие');
  }
};

(async () => {
  assert(fs.existsSync(EXE), 'Нет ' + EXE);
  const only = process.argv[2] && process.argv[2] !== '-' ? Object.keys(steps).filter(name => name.includes(process.argv[2])) : Object.keys(steps);
  assert(only.length, 'Нет такого шага');
  for (const name of only) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'ct-desktop-')); let k;
    try { k = await open(dir); await steps[name](k); console.log('·', name, new Date().toLocaleTimeString('sv')); }
    catch (e) { console.error('✗', name + '\n ', e.message, '\n  Журнал программы:\n' + (k?.log() || '  пуст')); process.exitCode = 1; }
    finally { if (process.env.TEST_LOG) console.log(k?.log()); await k?.end(); await sleep(700); fs.rmSync(dir, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }); }
  }
  console.log(process.exitCode ? 'FAIL' : 'PASS');
  process.exit();
})();
