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
const morningZone = ['Etc/GMT+8','UTC','Etc/GMT-8'].find(z => { const h = Number(new Date().toLocaleString('en-US',{timeZone:z,hour:'2-digit',hourCycle:'h23'})); return h >= 10 && h < 22; });

async function test() {
  await new Promise(resolve => mail.listen(0,'127.0.0.1',resolve));
  const output = fs.openSync(path.join(dir,'server.log'),'w');
  const env = { ASPNETCORE_ENVIRONMENT:'Development', ConnectionStrings__Postgres:'',
    CIPHERTRACK_DB_PATH:path.join(dir,'app.db'), EMAIL_FROM:'service@example.org',
    RESEND_API_KEY:'test-only', RESEND_API_URL:'http://127.0.0.1:'+mail.address().port,
    REMINDER_SECONDS:'2',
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
  async function page(options = {}) {
    const ctx = await browser.newContext({baseURL:base,timezoneId:morningZone,...options});
    const p = await ctx.newPage();
    p.setDefaultTimeout(Number(process.env.TEST_TIMEOUT) || 8500);
    p.on('pageerror',err => errors.push(err.message));
    p.on('response',res => { if (res.status()>=500) errors.push(res.url()); });
    return p;
  }
  // Напоминания приходят с 9 утра по часам человека: берём пояс, где сейчас день.
  const user = login => db.prepare('SELECT * FROM Users WHERE Login=?').get(login);
  const notes = login => db.prepare('SELECT * FROM Notifications WHERE UserId=? ORDER BY Id').all(user(login).Id);
  const until = async (check,what) => { for(let i=0;i<80;i++) { if(await check()) return; await sleep(100); } assert.fail('Timeout: '+what); };
  const a = await page(), b = await page();
  await a.goto('/Auth/CreateOrg');
  await post(a,'/Auth/CreateOrg',{adminName:'Анна',login:'anna',orgName:'Example',password,email:'anna@example.org'});
  await post(a,'/Auth/VerifyEmail',{code:lastCode()});
  const org = db.prepare('SELECT * FROM Organizations').get();
  const channel = db.prepare("SELECT Id FROM Channels WHERE Type='text'").get().Id;
  const join = async (p,name,login) => {
    await p.goto('/Auth/Register');
    await post(p,'/Auth/Register',{name,login,password,password2:password,email:login+'@example.org',orgCode:org.InviteCode});
    await post(p,'/Auth/VerifyEmail',{code:lastCode()});
    assert(user(login),login);
  };
  await join(b,'Иван','ivan');
  const c = await page();
  await join(c,'Иван Петров','petrov');

  // Реакции: видны всем сразу, снимаются повторным нажатием, чужие эмодзи сервер не принимает.
  const url = '/Chats/Index?channelId='+channel;
  for (const p of [a,b]) { await p.goto(url); await p.waitForSelector('#conn.ok'); }
  await a.fill('#input','первая версия');
  await a.press('#input','Enter');
  const row = p => p.locator('#msgs .msg',{hasText:'версия'});
  await row(b).waitFor();
  const id = Number(await row(b).getAttribute('data-id'));
  await row(b).hover();
  await row(b).locator('.msg-tools button[title="Реакция"]').click();
  await b.locator('.react-pop button[title="🔥"]').click();
  await row(a).locator('.msg-react:not(.add)').waitFor();
  assert.equal(await row(a).locator('.msg-react:not(.add)').getAttribute('title'),'Иван');
  await row(a).locator('.msg-react:not(.add)').click();
  await b.waitForFunction(()=>document.querySelector('.msg-react b')?.textContent==='2');
  await row(b).locator('.msg-react.mine').click();
  await a.waitForFunction(()=>document.querySelector('.msg-react b')?.textContent==='1');
  await a.reload(); await a.waitForSelector('#conn.ok');
  assert.equal(await row(a).locator('.msg-react.mine').count(),1);
  const hubCall = (p,...args) => p.evaluate(async args => {
    const h = new signalR.HubConnectionBuilder().withUrl('/hubs/chat').build();
    await h.start();
    try { return await h.invoke(...args); } finally { await h.stop(); }
  },args);
  assert.equal(await hubCall(b,'React',id,'<b>'),false);
  assert.equal(await hubCall(b,'React',id,':nope:'),false);

  // Правка: только своё, пустым не сделать, у остальных меняется сразу с пометкой.
  await row(a).hover();
  await row(a).locator('.msg-tools button[title="Изменить"]').click();
  await a.fill('.msg-edit textarea','вторая версия');
  await a.press('.msg-edit textarea','Enter');
  await b.locator('#msgs .msg',{hasText:'вторая версия'}).locator('.msg-edited').waitFor();
  await a.locator('.msg-edit').waitFor({state:'detached'});
  assert.equal(await row(b).locator('.msg-react b').innerText(),'1');
  assert.match(await hubCall(b,'EditMessage',id,'взлом'),/только своё/);
  assert.match(await hubCall(a,'EditMessage',id,'  '),/пустым/);
  await row(b).hover();
  assert.equal(await row(b).locator('.msg-tools button[title="Изменить"]').count(),0);
  assert.equal(db.prepare('SELECT Text FROM ChatMessages WHERE Id=?').get(id).Text,'вторая версия');
  console.log('OK reactions and editing');

  // Колокольчик: Иван Петров не в сети, упоминание остаётся в истории; просто Иван его не получает.
  await a.fill('#input','@Иван Петров посмотри');
  await a.press('#input','Escape');
  await a.press('#input','Enter');
  await until(()=>notes('petrov').length===1,'mention');
  assert.equal(notes('petrov')[0].Kind,'mention');
  assert.equal(notes('ivan').length,0);
  await hubCall(b,'SendReply',id,'ответ в тред');
  await until(()=>notes('anna').some(n=>n.Kind==='reply'),'reply');
  const day = n => { const d = new Date(new Date().toLocaleString('en-US',{timeZone:morningZone})); d.setDate(d.getDate()+n);
    return d.getFullYear()+'-'+String(d.getMonth()+1).padStart(2,'0')+'-'+String(d.getDate()).padStart(2,'0'); };
  const save = (title,assigneeId,due,more={}) => post(a,'/Tasks/Save',{title,assigneeId:String(assigneeId),due,status:'todo',priority:'normal',id:'0',...more});
  await save('Сдать отчёт',user('petrov').Id,day(1));
  await save('Позвонить',user('petrov').Id,day(0));
  await save('Без исполнителя',0,day(1));
  await save('Готовая',user('petrov').Id,day(0),{status:'done'});
  await save('Нескоро',user('petrov').Id,day(5));
  await until(()=>notes('petrov').filter(n=>n.Kind==='due').length===2 && notes('anna').some(n=>n.Kind==='due'),'due');
  await sleep(4500);
  const due = notes('petrov').filter(n=>n.Kind==='due').map(n=>n.Title+'|'+n.Text).sort();
  assert.deepEqual(due,['Срок задачи — завтра|Сдать отчёт','Срок задачи — сегодня|Позвонить']);
  // Срок перенесли на сегодня: старое напоминание исчезает, приходит новое.
  const task = db.prepare("SELECT Id FROM OrgTasks WHERE Title='Сдать отчёт'").get().Id;
  await save('Сдать отчёт',user('petrov').Id,day(0),{id:String(task)});
  await until(()=>notes('petrov').filter(n=>n.TaskId===task && n.Kind==='due').map(n=>n.Title).join()==='Срок задачи — сегодня','moved due');

  await c.goto('/Dashboard/Index');
  const total = notes('petrov').length;
  assert.equal(await c.innerText('[data-bell-count]'),String(total));
  await c.click('[data-bell]');
  await c.waitForSelector('.bell-item');
  assert.equal(await c.locator('.bell-item.unread').count(),total);
  await c.locator('.bell-item',{hasText:'упоминание'}).click();
  await c.waitForURL(/Chats\/Index/);
  await c.waitForSelector('#msgs .mention');
  await until(()=>notes('petrov').find(n=>n.Kind==='mention').IsRead===1,'mention read');
  await c.waitForFunction(n=>document.querySelector('[data-bell-count]').textContent===n,String(total-1));
  // Чужие записи по номеру не отметить.
  await post(c,'/Notifications/Read',{id:String(notes('anna')[0].Id)});
  assert.equal(notes('anna')[0].IsRead,0);
  // Новое упоминание меняет счётчик без обновления страницы; удалили сообщение — исчез и его текст.
  await c.goto('/Dashboard/Index');
  const before = Number(await c.innerText('[data-bell-count]'));
  await hubCall(a,'SendMessage',channel,'@Иван Петров ещё раз');
  await c.waitForFunction(n=>document.querySelector('[data-bell-count]').textContent===n,String(before+1));
  const again = notes('petrov').at(-1);
  await hubCall(a,'EditMessage',again.MessageId,'@Иван Петров исправлено');
  assert.match(notes('petrov').at(-1).Text,/исправлено/);
  await hubCall(a,'DeleteMessage',again.MessageId);
  assert(!notes('petrov').some(n=>n.MessageId===again.MessageId));
  await c.click('[data-bell]');
  await c.click('[data-bell-all]');
  await until(()=>notes('petrov').every(n=>n.IsRead===1),'read all');
  console.log('OK bell history, mentions, replies, task and due reminders');

  // Смена пароля: это окно остаётся, второе устройство выходит само.
  const other = await page();
  await other.goto('/Auth/Login');
  await post(other,'/Auth/Login',{login:'ivan',password});
  await other.goto('/Dashboard/Index');
  await other.waitForTimeout(1200);
  const tab = await b.context().newPage();
  await tab.goto('/Dashboard/Index');
  await b.goto('/Settings/Index');
  await post(b,'/Settings/ChangePassword',{oldPassword:password,newPassword:'short77',newPassword2:'short77'});
  assert.equal(user('ivan').SessionStamp,'');
  const second = 'Second-'+randomUUID();
  await post(b,'/Settings/ChangePassword',{oldPassword:password,newPassword:second,newPassword2:second});
  assert.notEqual(user('ivan').SessionStamp,'');
  await other.waitForURL(/Auth\/Login/);
  await sleep(1500);
  await b.goto('/Profile/Index');
  assert.match(b.url(),/Profile/);
  assert.match(tab.url(),/Dashboard/);
  await other.goto('/Dashboard/Index');
  assert.match(other.url(),/Auth\/Login/);

  // Сброс по почте: неверный код и слабый пароль не проходят, ответ для чужого адреса такой же.
  const f = await page();
  await f.goto('/Auth/Login');
  await f.click('text=Забыли пароль?');
  const sent = letters.length;
  assert.deepEqual(await post(f,'/Auth/Forgot',{email:'nobody@example.org'}),[200,'/Auth/VerifyEmail']);
  assert.equal(letters.length,sent);
  await f.goto('/Auth/VerifyEmail');
  const same = (await f.innerText('.au-sub')).replace('nobody','X');
  await f.goto('/Auth/Forgot');
  await f.fill('#email','IVAN@example.org');
  await f.click('.au-submit');
  await f.waitForURL('**/Auth/VerifyEmail');
  assert.equal((await f.innerText('.au-sub')).replace('ivan','X'),same);
  assert.equal(letters.length,sent+1);
  const code = letters.at(-1).text.match(/\b\d{8}\b/)[0];
  const third = 'Third-'+randomUUID();
  await post(f,'/Auth/VerifyEmail',{code:'00000000',password:third,password2:third});
  await post(f,'/Auth/VerifyEmail',{code,password:'short77',password2:'short77'});
  const stamp = user('ivan').SessionStamp;
  await f.goto('/Auth/VerifyEmail');
  await f.fill('#code',code); await f.fill('#password',third); await f.fill('#password2',third);
  await f.click('.au-submit');
  await f.waitForSelector('.lg-ok');
  assert.notEqual(user('ivan').SessionStamp,stamp);
  await b.goto('/Dashboard/Index');
  assert.match(b.url(),/Auth\/Login/);
  assert.deepEqual(await post(f,'/Auth/Login',{login:'ivan',password:second}),[200,'/Auth/Login']);
  assert.deepEqual(await post(f,'/Auth/Login',{login:'ivan',password:third}),[200,'/Dashboard/Index']);
  assert.deepEqual(errors,[]);
  console.log('OK one password rule, sign-out on other devices and password reset by email');
}
test().catch(e=>{console.error(e,errors,dir);process.exitCode=1;}).finally(async()=>{
  await browser?.close();
  db?.close();
  server?.kill();
  mail.close();
});
