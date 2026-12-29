// Общая обвязка браузерных проверок: временная база SQLite, сервер на loopback и Chrome. Рабочую базу и её настройки не трогает.
// Запуск из корня после dotnet build: node tests/organizations.cjs [путь к CipherTrack.dll]. Нужны Chrome, Node с node:sqlite и playwright-core.
// TEST_TIMEOUT — сколько ждать элемент на медленном компьютере (мс), TEST_SHOTS — папка для снимков экрана.
const { chromium } = require('playwright-core');
const { DatabaseSync } = require('node:sqlite');
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const fs = require('node:fs'), os = require('node:os'), path = require('node:path');
const { randomUUID } = require('node:crypto');

const sleep = ms => new Promise(done => setTimeout(done, ms));
const password = 'Пароль-' + randomUUID();
const TIMEOUT = Number(process.env.TEST_TIMEOUT) || 15000;

async function start(dir) {
  const k = { dir, errors: [], dialogs: [], root: 'Admin-' + randomUUID() };
  const dbPath = path.join(dir, 'app.db'), logPath = path.join(dir, 'server.log');

  // ----- Сервер. Его можно остановить, поправить базу и запустить снова: так проверяется обновление. -----
  k.log = () => fs.readFileSync(logPath, 'utf8');
  k.up = async () => {
    const out = fs.openSync(logPath, 'w');
    const env = { ASPNETCORE_ENVIRONMENT: 'Development', ConnectionStrings__Postgres: '', CIPHERTRACK_DB_PATH: dbPath, PlatformAdmin__Password: k.root };
    for (const key of ['PATH', 'SystemRoot', 'TEMP', 'TMP', 'HOME', 'USERPROFILE', 'LOCALAPPDATA', 'DOTNET_ROOT']) if (process.env[key]) env[key] = process.env[key];
    k.server = spawn('dotnet', [process.argv[2] || 'bin/Debug/net10.0/CipherTrack.dll', '--urls', 'http://127.0.0.1:0'], { env, windowsHide: true, stdio: ['ignore', out, out] });
    fs.closeSync(out);
    k.base = null;
    for (let i = 0; i < 400 && !k.base && k.server.exitCode === null; i++) { await sleep(150); k.base = k.log().match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1]; }
    assert(k.base, 'Сервер не запустился, см. ' + logPath);
    k.db = new DatabaseSync(dbPath);
  };
  k.down = async () => {
    k.db?.close(); k.db = null;
    if (!k.server || k.server.exitCode !== null) return;
    const gone = new Promise(done => k.server.once('exit', done));
    k.server.kill();
    await Promise.race([gone, sleep(5000)]);
  };

  // ----- База -----
  k.one = (sql, ...a) => k.db.prepare(sql).get(...a);
  k.all = (sql, ...a) => k.db.prepare(sql).all(...a);
  k.count = (sql, ...a) => k.one('SELECT COUNT(*) n FROM ' + sql, ...a).n;
  k.user = login => k.one('SELECT * FROM Users WHERE Login=?', login);
  k.org = name => k.one('SELECT * FROM Organizations WHERE Name=?', name);
  k.member = (login, org) => k.one('SELECT m.* FROM OrgMembers m JOIN Users u ON u.Id=m.UserId JOIN Organizations o ON o.Id=m.OrganizationId WHERE u.Login=? AND o.Name=?', login, org);
  k.until = async (check, what) => { for (let i = 0; i < TIMEOUT / 100; i++) { if (await check()) return; await sleep(100); } assert.fail('Не дождались: ' + what); };

  // ----- Браузер -----
  k.browser = await chromium.launch({ channel: 'chrome', headless: true, args: ['--disable-gpu', '--disable-renderer-backgrounding', '--disable-background-timer-throttling', '--disable-backgrounding-occluded-windows'] });
  /** Новое окно со своим входом; {ctx} — вкладка в том же браузере, что и другая. */
  k.page = async ({ ctx, ...options } = {}) => {
    ctx ||= await k.browser.newContext({ baseURL: k.base, locale: 'ru-RU', viewport: { width: 1280, height: 800 }, reducedMotion: 'reduce', ...options });
    const p = await ctx.newPage();
    p.setDefaultTimeout(TIMEOUT);
    p.on('pageerror', e => k.errors.push(p.url() + ' ' + e.message));
    p.on('response', r => { if (r.status() >= 500) k.errors.push(r.status() + ' ' + r.url()); });
    p.on('dialog', d => { k.dialogs.push(d.message()); d.accept().catch(() => {}); });
    return p;
  };
  k.phone = options => k.page({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2, ...options });
  k.shot = async (p, name) => { if (process.env.TEST_SHOTS) await p.screenshot({ path: path.join(process.env.TEST_SHOTS, name + '.png') }); };
  /** Отправка формы со страницы p — с её токеном и её организацией, как это делает сама страница. */
  k.post = (p, url, fields, headers = {}) => p.evaluate(async ([url, fields, headers]) => {
    const body = new URLSearchParams(fields), token = document.querySelector('[name=__RequestVerificationToken]');
    if (token) body.set('__RequestVerificationToken', token.value);
    const r = await fetch(url, { method: 'POST', body, headers });
    return { status: r.status, path: new URL(r.url).pathname, text: await r.text() };
  }, [url, fields, headers]);
  k.create = async (p, name, login, orgName) => { await p.goto('/Auth/CreateOrg'); await k.post(p, '/Auth/CreateOrg', { adminName: name, login, orgName, password, email: login + '@example.org' }); assert(k.org(orgName), orgName); };
  k.register = async (p, name, login, orgCode = '') => { await p.goto('/Auth/Register'); await k.post(p, '/Auth/Register', { name, login, password, password2: password, email: login + '@example.org', orgCode }); assert(k.user(login), login); };
  k.login = async (p, login, secret = password) => { await p.goto('/Auth/Login'); return k.post(p, '/Auth/Login', { login, password: secret }); };
  k.logout = async p => { await p.goto('/Dashboard/Index'); await p.locator('form[action*="Logout"] button').first().click(); await p.waitForURL(u => u.pathname === '/'); };
  /** Какая организация открыта на странице. */
  k.openOrg = p => p.getAttribute('.sb', 'data-org').then(id => (id ? k.one('SELECT Name FROM Organizations WHERE Id=?', +id).Name : ''));
  k.waitOrg = (p, name) => p.waitForFunction(id => document.querySelector('.sb')?.dataset.org === id, String(k.org(name).Id));

  await k.up();
  return k;
}

/** Выполняет проверку; ошибка страницы или ответ 5xx — тоже провал. */
exports.run = async test => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'ct-test-'));
  let k;
  try {
    k = await start(dir);
    await test(k);
    assert.deepEqual(k.errors, []);
    console.log('PASS');
  } catch (e) {
    console.error(e);
    if (k?.errors.length) console.error('Ошибки страниц:', k.errors.slice(0, 10));
    if (k?.server) console.error(k.log().split('\n').filter(line => /fail:|Exception|^ +at CipherTrack/.test(line)).slice(0, 20).join('\n'));
    console.error('Папка проверки:', dir);
    process.exitCode = 1;
  } finally {
    await k?.browser?.close().catch(() => {});
    await k?.down();
    if (!process.exitCode) fs.rmSync(dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
  }
};
Object.assign(exports, { assert, sleep, step: text => console.log('·', text) });
