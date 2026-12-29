// Запуск из корня после dotnet build. Нужны Node с node:sqlite, playwright-core и Chrome.
// Все данные и письма остаются на loopback. Рабочую БД и её настройки тест не использует.
const { chromium } = require('playwright-core');
const { DatabaseSync } = require('node:sqlite');
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const http = require('node:http');
const fs = require('node:fs'), os = require('node:os'), path = require('node:path');
const { randomUUID } = require('node:crypto');
const dir = fs.mkdtempSync(path.join(os.tmpdir(),'ct-regression-'));
const letters = [], errors = [];
const mail = http.createServer((req,res) => {
  let data = '';
  req.setEncoding('utf8');
  req.on('data',s => data += s);
  req.on('end',() => {
    const body = JSON.parse(data);
    if (req.url !== '/emails' || req.headers.authorization !== 'Bearer test-only') return res.writeHead(401).end();
    if (body.to[0] === 'failed@example.org') return res.writeHead(503).end();
    letters.push(body);
    res.writeHead(200,{'Content-Type':'application/json'}).end(JSON.stringify({id:randomUUID()}));
  });
});
const lastCode = () => letters.at(-1).text.match(/\b\d{6}\b/)[0];
const sleep = ms => new Promise(resolve => setTimeout(resolve,ms));
let server, browser, db;
const password = randomUUID();
async function post(page,url,fields) {
  return page.evaluate(async ([url,fields]) => {
    const body = new URLSearchParams(fields);
    body.set('__RequestVerificationToken',document.querySelector('[name=__RequestVerificationToken]').value);
    const r = await fetch(url,{method:'POST',body});
    return [r.status,new URL(r.url).pathname];
  },[url,fields]);
}
async function test() {
  await new Promise(resolve => mail.listen(0,'127.0.0.1',resolve));
  const output = fs.openSync(path.join(dir,'server.log'),'w');
  const env = { ASPNETCORE_ENVIRONMENT:'Development', ConnectionStrings__Postgres:'',
    CIPHERTRACK_DB_PATH:path.join(dir,'app.db'), EMAIL_FROM:'service@example.org',
    RESEND_API_KEY:'test-only', RESEND_API_URL:'http://127.0.0.1:'+mail.address().port,
    PlatformAdmin__Password:randomUUID() };
  for (const key of ['PATH','SystemRoot','TEMP','TMP','HOME','USERPROFILE','LOCALAPPDATA','DOTNET_ROOT'])
    if (process.env[key]) env[key] = process.env[key];
  server = spawn('dotnet',[process.argv[2] || 'bin/Debug/net10.0/CipherTrack.dll','--urls','http://127.0.0.1:0'],
    {env,windowsHide:true,stdio:['ignore',output,output]});
  fs.closeSync(output);
  let base;
  for (let i=0;i<120 && !base;i++) {
    await sleep(150);
    base = fs.readFileSync(path.join(dir,'server.log'),'utf8').match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
  }
  assert(base,'Server did not start, see '+dir);
  db = new DatabaseSync(env.CIPHERTRACK_DB_PATH);
  browser = await chromium.launch({channel:'chrome',headless:true,args:['--disable-gpu','--disable-renderer-backgrounding','--disable-background-timer-throttling']});
  async function page() {
    const ctx = await browser.newContext({baseURL:base});
    const p = await ctx.newPage();
    p.setDefaultTimeout(Number(process.env.TEST_TIMEOUT) || 8500);
    p.on('pageerror',err => errors.push(err.message));
    p.on('response',res => { if (res.status()>=500) errors.push(res.url()); });
    return p;
  }
  const a = await page(), b = await page();
  const user = login => db.prepare('SELECT * FROM Users WHERE Login=?').get(login);
  const owner = {adminName:'Test',login:'owner',orgName:'Example',password,email:'Owner@example.org'};
  const member = {name:'Guest',login:'guest',password,password2:password,email:'guest@example.org'};
  const entry = await a.goto('/Auth/CreateOrg');
  assert.match(entry.headers()['cache-control'],/no-store/);
  const cssUrl = await a.locator('link[rel=stylesheet]').first().getAttribute('href');
  assert.match((await a.request.get(cssUrl)).headers()['cache-control'],/immutable/);
  assert.match((await a.request.get('/js/chats.js?v='+'a'.repeat(43))).headers()['cache-control'],/no-cache/);
  assert.match((await a.request.get('/js/chats.js')).headers()['cache-control'],/no-cache/);
  assert.deepEqual(await post(a,'/Auth/CreateOrg',owner),[200,'/Auth/VerifyEmail']);
  assert(!user('owner') && !db.prepare('SELECT * FROM Organizations').get());
  assert.equal(letters.at(-1).to[0],'owner@example.org');
  assert(letters.at(-1).html.includes(lastCode()));
  await a.goto('/Auth/VerifyEmail');
  await post(a,'/Auth/ResendEmail',{});
  assert.equal(letters.length,1);
  await a.fill('#code',lastCode());
  await a.click('form[action="/Auth/VerifyEmail"] button');
  await a.waitForURL('**/Dashboard/Index');
  const org = db.prepare('SELECT * FROM Organizations').get();
  const channel = db.prepare("SELECT Id FROM Channels WHERE Type='text'").get().Id;
  assert(user('owner').EmailConfirmedAt && org.OwnerId === user('owner').Id);
  await b.goto('/Auth/Register');
  for (const invalid of [{email:'invalid'},{email:'OWNER@example.org'},{login:'OWNER'},{password2:'different'},{orgCode:'invalid'}])
    assert.deepEqual(await post(b,'/Auth/Register',{...member,...invalid}),[200,'/Auth/Register']);
  assert.equal(letters.length,1);
  await post(b,'/Auth/Register',{...member,email:'failed@example.org'});
  assert(!user('guest') && !db.prepare('SELECT * FROM EmailChallenges').get());
  await post(b,'/Auth/Register',{...member,orgCode:org.InviteCode});
  const first = lastCode();
  for(let i=0;i<5;i++) await post(b,'/Auth/VerifyEmail',{code:'wrong'});
  await post(b,'/Auth/VerifyEmail',{code:first});
  assert(!user('guest'));
  db.exec("UPDATE EmailChallenges SET SentAt=datetime('now','-2 minutes')");
  await post(b,'/Auth/ResendEmail',{});
  assert.equal(letters.length,3);
  if(first !== lastCode()) await post(b,'/Auth/VerifyEmail',{code:first});
  assert(!user('guest'));
  await post(b,'/Auth/VerifyEmail',{code:lastCode()});
  assert.equal(user('guest').OrgCode,org.InviteCode);
  await b.goto('/Settings/Index');
  await post(b,'/Settings/UpdateAccount',{name:'Guest',email:'new@example.org'});
  assert.equal(user('guest').Email,member.email);
  await post(b,'/Auth/VerifyEmail',{code:lastCode()});
  assert.equal(user('guest').Email,'new@example.org');
  const expired = await page();
  await expired.goto('/Auth/Register');
  await post(expired,'/Auth/Register',{...member,email:'late@example.org',login:'late'});
  assert.equal(letters.at(-1).to[0],'late@example.org');
  db.exec("UPDATE EmailChallenges SET ExpiresAt=datetime('now','-1 minute')");
  await post(expired,'/Auth/VerifyEmail',{code:lastCode()});
  assert(!user('late'));
  await expired.close();
  console.log('OK registration, delivery failure, resend, attempts, email change and HTTP cache');

  const url = '/Chats/Index?channelId='+channel;
  let syncCount = 0;
  a.on('websocket',ws => ws.on('framesent',e => {if(String(e.payload).includes('"SyncChats"')) syncCount++;}));
  await a.goto(url);
  await a.waitForSelector('#conn.ok');
  await b.goto(url);
  await b.waitForSelector('#conn.ok');
  await b.fill('#input','cached text');
  await b.click('#sendBtn');
  await a.waitForSelector('#msgs .msg');
  await sleep(450);
  assert(await a.evaluate(()=>Object.keys(localStorage).some(k=>k.startsWith('ct-chat-v1:')&&k.endsWith(':rows'))));
  assert(!(await a.evaluate(()=>JSON.stringify(localStorage))).includes('cached text'));
  let release;
  const gate = new Promise(r=>release=r);
  await a.route('**/hubs/chat/negotiate*',async route=>{await gate; await route.continue();},{times:1});
  await a.reload({waitUntil:'domcontentloaded'});
  await a.waitForSelector('#msgs[aria-busy] .msg');
  assert.match(await a.innerText('#msgs'),/cached text/);
  assert.match(await a.innerText('#chatList'),/cached text/);
  release();
  await a.waitForSelector('#conn.ok');
  await a.fill('#input','unsent draft');
  await a.evaluate(()=>window.testDocument = 42);
  const insert = db.prepare("INSERT INTO ChatMessages(Text,IsPinned,FileKind,FileName,FileSize,Duration,CreatedAt,ChannelId,UserId) VALUES(?,0,'','',0,0,datetime('now','localtime'),?,?)");
  const missed = insert.run('missed message',channel,user('guest').Id).lastInsertRowid;
  db.exec("DELETE FROM ChatMessages WHERE Text='cached text'");
  await sleep(700);
  const before = syncCount;
  await a.evaluate(()=>{window.onAppResume(); window.onAppResume();});
  await a.waitForSelector('#msgs .msg[data-id="'+missed+'"]');
  assert.equal(syncCount,before+1);
  assert.doesNotMatch(await a.innerText('#msgs'),/cached text/);
  assert.equal(await a.inputValue('#input'),'unsent draft');
  assert.equal(await a.evaluate(()=>window.testDocument),42);
  await a.context().setOffline(true);
  await sleep(600);
  insert.run('after reconnect',channel,user('guest').Id);
  await a.context().setOffline(false);
  await a.evaluate(()=>window.dispatchEvent(new Event('online')));
  await a.getByText('after reconnect',{exact:true}).first().waitFor();
  assert.equal(await a.evaluate(()=>window.testDocument),42);
  const sync = await a.request.get('/Chats/Sync?organizationId='+org.Id+'&channelId='+channel);
  assert.match(sync.headers()['cache-control'],/no-store/);
  const forbidden = await a.request.get('/Chats/Sync?organizationId='+org.Id+'&channelId=987654');
  assert.equal(forbidden.status(),403);
  const other = await a.context().newPage();
  const announce = db.prepare("SELECT Id FROM Channels WHERE Type='announce'").get().Id;
  await other.goto('/Chats/Index?channelId='+announce);
  await other.waitForSelector('#conn.ok');
  assert.equal(await other.evaluate(()=>JSON.parse(document.getElementById('chat-data').textContent).deferredHistory),false);
  await a.locator('.tb form[action="/Auth/Logout"] button').click();
  await a.waitForURL(url => ['/', '/Auth', '/Auth/Login'].includes(url.pathname));
  await a.waitForSelector('form[action="/Auth/Login"]');
  await other.waitForSelector('form[action="/Auth/Login"]',{timeout:5000});
  assert(!await a.evaluate(()=>Object.keys(localStorage).some(k=>/^ct-(chat-v1|draft):/.test(k))));
  await post(a,'/Auth/Login',{login:member.login,password});
  await a.goto(url);
  await a.waitForSelector('#conn.ok');
  assert.equal(await a.evaluate(()=>JSON.parse(document.getElementById('chat-data').textContent).me.id),user('guest').Id);
  assert.equal(await a.inputValue('#input'),'');
  assert.deepEqual(errors,[]);
  console.log('OK encrypted previews, WebSocket resume, stale message deletion, drafts, offline, authorization and logout');
}
test().catch(e=>{console.error(e,errors,dir);process.exitCode=1;}).finally(async()=>{
  await browser?.close();
  db?.close();
  server?.kill();
  mail.close();
});
