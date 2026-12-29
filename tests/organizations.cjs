// Несколько организаций у одного человека: обновление старой базы, вступление, переключение, права, уведомления, выход и удаление.
const { run, assert, sleep, step } = require('./kit.cjs');

run(async k => {
  const root = await k.page(), rootLogin = k.one('SELECT Login FROM Users WHERE IsPlatformAdmin=1').Login;
  let a = await k.page(), b = await k.page();
  await k.create(a, 'Анна', 'anna', 'Альфа');
  await k.register(b, 'Борис Котов', 'boris', k.org('Альфа').InviteCode);
  await k.login(root, rootLogin, k.root);
  await root.goto('/Auth/CreateOrg'); await k.post(root, '/Auth/CreateOrg', { orgName: 'Дом' });
  await root.goto('/Platform/Index'); await k.post(root, '/Platform/EnterOrg', { id: k.org('Альфа').Id });
  assert.equal(k.user(rootLogin).OrgCode, k.org('Альфа').InviteCode);

  // ----- База прошлой версии: организация одна и записана в профиле -----
  await k.down();
  const { DatabaseSync } = require('node:sqlite'), old = new DatabaseSync(require('node:path').join(k.dir, 'app.db'));
  old.exec(`UPDATE Users SET Role='Финансист', RolesJson='["Финансист"]', ExtraPermsJson='["Управлять задачами"]' WHERE Login='boris';
    DROP TABLE OrgMembers; DROP TABLE OrgSheetCells; DROP TABLE OrgSheets; DROP INDEX IX_Logs_OrganizationId_CreatedAt; ALTER TABLE Logs DROP COLUMN OrganizationId;`);
  old.close();
  for (let start = 0; start < 2; start++) { // второй запуск ничего не удваивает
    await k.up();
    assert.equal(k.count('OrgMembers'), 3);
    if (!start) await k.down();
  }
  const was = k.member('boris', 'Альфа');
  assert.deepEqual([was.IsAdmin, was.Role, was.RolesJson, was.ExtraPermsJson], [0, 'Финансист', '["Финансист"]', '["Управлять задачами"]']);
  assert.equal(k.member('anna', 'Альфа').IsAdmin, 1);
  assert(k.member(rootLogin, 'Дом') && !k.member(rootLogin, 'Альфа'), 'просмотр чужой организации — не членство');
  assert.equal(k.count("Logs WHERE OrganizationId=? AND Action='CREATE_ORG'", k.org('Альфа').Id), 1);
  assert.equal(k.count("Logs WHERE OrganizationId IS NOT NULL AND Action LIKE 'PLATFORM%'"), 0);
  step('обновление прошлой базы');

  // ----- Администратор платформы: из просмотра возвращается в свою -----
  const admin = await k.page(); await k.login(admin, rootLogin, k.root); await admin.goto('/Dashboard/Index');
  assert.equal(await k.openOrg(admin), 'Альфа');
  a = await k.page(); b = await k.page(); await k.login(a, 'anna'); await k.login(b, 'boris');
  await a.goto('/Admin/Index'); assert.equal(await a.locator('.user-row').count(), 2, 'смотрящий в участниках не числится');
  await admin.click('.sb-inspect-btn'); await admin.goto('/Dashboard/Index'); assert.equal(await k.openOrg(admin), 'Дом');
  // Демо-организация: участники на месте, все разделы открываются, удаляется без следа
  await admin.goto('/Platform/Index'); await k.post(admin, '/Platform/CreateDemo', {}); const demo = k.org('Пиксель и Ко');
  assert.equal(k.count('OrgMembers WHERE OrganizationId=?', demo.Id), k.count("Users WHERE Login LIKE 'demo.%'")); assert.equal(k.one('SELECT IsAdmin FROM OrgMembers WHERE UserId=?', demo.OwnerId).IsAdmin, 1);
  await k.post(admin, '/Platform/EnterOrg', { id: demo.Id });
  for (const area of ['Dashboard', 'Chats', 'Tasks', 'Projects', 'Documents', 'Tables', 'Calendar', 'Teams', 'Finance', 'Departments', 'Roles', 'Admin', 'Analytics', 'Logs', 'Forms', 'Budget']) { const r = await admin.goto('/' + area + '/Index'); assert.equal(r.status(), 200, area); assert.equal(await k.openOrg(admin), 'Пиксель и Ко', area); }
  await admin.goto('/Platform/Index'); await k.post(admin, '/Platform/DeleteDemo', {}); assert(!k.org('Пиксель и Ко')); assert.equal(k.count('OrgMembers'), 3); await admin.goto('/Dashboard/Index'); assert.equal(await k.openOrg(admin), 'Дом', 'из удалённой вернулся в свою');
  step('режим просмотра и демо');

  // ----- Вступление во вторую по коду и переключатель -----
  const v = await k.page(); await k.create(v, 'Вера', 'vera', 'Бета');
  await b.goto('/Orgs/Index'); await b.fill('[name=inviteCode]', k.org('Бета').InviteCode); await b.click('text=Вступить по коду'); await b.waitForURL('**/Chats/Index**');
  assert.equal(await k.openOrg(b), 'Бета');
  await b.click('.sb-space'); await b.waitForSelector('.sb-orgs-row'); assert.equal(await b.locator('.sb-orgs-row').count(), 2); await k.shot(b, 'orgs-switcher');
  await b.click('.sb-orgs-row:has-text("Альфа")'); await k.waitOrg(b, 'Альфа');
  assert.equal(k.user('boris').Role, 'Финансист'); assert(k.member('boris', 'Бета'));
  // Свою Борис создаёт, не выходя из остальных
  await b.goto('/Auth/CreateOrg'); await k.post(b, '/Auth/CreateOrg', { orgName: 'Гамма' }); assert.equal(k.user('boris').IsAdmin, 1);
  await b.goto('/Orgs/Index'); assert.equal(await b.locator('.og-my-row').count(), 3); await k.shot(b, 'orgs-mine');
  step('вступление и создание');

  // ----- Права не переносятся из своей организации в чужую -----
  await b.click('.sb-space'); await b.click('.sb-orgs-row:has-text("Альфа")'); await k.waitOrg(b, 'Альфа');
  await k.post(b, '/Roles/SetExtraPerms', { userId2: k.user('boris').Id, permissionsJson: '["Все права"]' });
  assert.equal(k.member('boris', 'Альфа').ExtraPermsJson, '["Управлять задачами"]');
  await k.post(b, '/Settings/UpdateOrg', { orgName: 'Взлом', orgColor: '#000000' }); assert(!k.org('Взлом'));
  // Роль выдали, пока у человека открыта другая: в той она не видна, в этой действует
  await a.goto('/Roles/Index'); await k.post(a, '/Roles/Create', { name: 'Старший', permissionsJson: '["Читать каналы","Писать в каналах"]' });
  await b.goto('/Orgs/Open?id=' + k.org('Гамма').Id); assert.equal(await k.openOrg(b), 'Гамма');
  await k.post(a, '/Roles/AssignRole', { userId2: k.user('boris').Id, role: 'Старший' });
  await b.goto('/Dashboard/Index'); assert.equal(k.user('boris').Role, '');
  await b.goto('/Orgs/Open?id=' + k.org('Альфа').Id + '&to=/Tasks/Index'); assert.match(b.url(), /Tasks\/Index/); assert.equal(k.user('boris').Role, 'Старший');
  step('права');

  // ----- Соседняя вкладка идёт следом, а несохранённое не уходит не туда -----
  const b2 = await k.page({ ctx: b.context() }); await b2.goto('/Projects/Index'); await b.goto('/Dashboard/Index'); await sleep(1000);
  await b.click('.sb-space'); await b.click('.sb-orgs-row:has-text("Бета")'); await k.waitOrg(b, 'Бета');
  await b2.bringToFront(); await k.waitOrg(b2, 'Бета'); assert.match(b2.url(), /Projects\/Index/); await sleep(1000);
  await b2.evaluate(() => { const i = document.createElement('input'); i.type = 'text'; i.id = 'draft'; document.querySelector('.main').prepend(i); });
  await b2.fill('#draft', 'черновик');
  await b.click('.sb-space'); await b.click('.sb-orgs-row:has-text("Альфа")'); await k.waitOrg(b, 'Альфа');
  await b2.waitForSelector('.ct-orgbar'); await k.shot(b2, 'orgs-bar');
  const stale = await k.post(b2, '/Projects/Save', { id: 0, name: 'Не туда', color: '#338ced' }); assert.equal(stale.status, 409); assert.equal(k.count('OrgProjects'), 0);
  await b2.click('.ct-orgbar .btn.primary'); await b2.waitForSelector('.ct-orgbar', { state: 'detached' });
  assert.equal(k.user('boris').OrgCode, k.org('Бета').InviteCode); assert.equal(await b2.inputValue('#draft'), 'черновик'); await k.waitOrg(b, 'Бета');
  await b2.close();
  step('соседние вкладки');

  // ----- Уведомление из другой организации подписано и открывает её -----
  const channel = k.one("SELECT Id FROM Channels WHERE OrganizationId=? AND Type='text'", k.org('Альфа').Id).Id;
  await a.goto('/Chats/Index?channelId=' + channel); await a.waitForSelector('#conn.ok'); await sleep(1000);
  await a.fill('#input', '@Борис Котов посмотри отчёт'); await a.press('#input', 'Escape'); await a.press('#input', 'Enter');
  await b.waitForSelector('.ct-ncard'); assert.match(await b.innerText('.ct-ncard'), /Альфа/); await k.shot(b, 'orgs-card');
  await b.waitForFunction(() => document.querySelector('.sb-space').classList.contains('has-news'));
  await b.waitForFunction(() => document.querySelector('[data-bell-count]').textContent === '1');
  // Сервер отвечает медленно: старая страница не перебивает начатый переход своим обновлением
  await b.route('**/Orgs/Open**', async r => { const answer = await r.fetch({ maxRedirects: 0 }); await sleep(3000); await r.fulfill({ response: answer }); });
  await b.click('[data-bell]'); await b.click('.bell-item'); await k.waitOrg(b, 'Альфа'); assert.match(b.url(), /Chats\/Index/); await b.unroute('**/Orgs/Open**');
  step('уведомления');

  // ----- Заявку одобрили: человек принят, но из открытой организации его не выдернули -----
  await v.goto('/Orgs/Index'); await v.click(`[data-og-request="${k.org('Альфа').Id}"]`); await v.fill('#ogRequestMsg', 'возьмите'); await v.click('#ogRequestModal .btn.primary'); await v.waitForLoadState();
  await v.goto('/Dashboard/Index'); await sleep(1000);
  await a.goto('/Orgs/Manage'); await k.post(a, '/Orgs/Approve', { id: k.one("SELECT Id FROM OrgJoinRequests WHERE Status='pending'").Id });
  assert(k.member('vera', 'Альфа')); assert.equal(k.user('vera').OrgCode, k.org('Бета').InviteCode);
  await v.waitForFunction(() => document.querySelector('[data-bell-count]').textContent === '1');
  step('заявка');

  // ----- Исключили из открытой — открылась другая своя; личные сообщения бывшему участнику не приходят -----
  await a.goto('/Chats/Dm/' + k.user('boris').Id); await a.waitForSelector('#conn.ok'); const dm = a.url().match(/channelId=(\d+)/)[1];
  await b.goto('/Tasks/Index'); await sleep(1000); assert.equal(await k.openOrg(b), 'Альфа');
  await k.post(a, '/Roles/KickMember', { userId2: k.user('boris').Id });
  await b.waitForFunction(id => { const now = document.querySelector('.sb')?.dataset.org; return now && now !== id; }, String(k.org('Альфа').Id));
  assert(!k.member('boris', 'Альфа')); await sleep(1500);
  await a.fill('#input', 'секретный план'); await a.press('#input', 'Enter'); await a.waitForSelector('#msgs .msg:has-text("секретный план")'); await sleep(700);
  assert.equal(await b.locator('.ct-ncard').count(), 0, 'бывшему участнику ничего не приходит');
  await b.goto('/Chats/Index?channelId=' + dm); assert(!b.url().includes(dm + '&') && !(await b.content()).includes('секретный план'));
  await a.goto('/Calls/Room/' + dm); await a.waitForSelector('#lobbyErr:has-text("больше не состоит")');
  step('исключение');

  // ----- Выход: из неоткрытой, передача владельцем, удаление единственным участником -----
  await b.goto('/Orgs/Open?id=' + k.org('Гамма').Id); await b.goto('/Orgs/Index');
  await b.click('.og-my-row:has-text("Бета") button:has-text("Выйти")'); await k.until(() => !k.member('boris', 'Бета'), 'выход'); assert.equal(k.user('boris').OrgCode, k.org('Гамма').InviteCode);
  assert.match(k.dialogs.at(-1), /«Бета»/); await b.waitForLoadState(); await sleep(1000);
  await b.click('.og-my-row:has-text("Гамма") a:has-text("Выйти")'); await b.waitForURL('**/Settings/Index**');
  await b.fill('[name=confirmName]', 'гамма'); await b.click('#leave-org button[type=submit]'); await b.waitForSelector('.ct-toast.err'); assert(k.org('Гамма'), 'название не совпало');
  await b.fill('[name=confirmName]', 'Гамма'); await b.click('#leave-org button[type=submit]'); await b.waitForURL('**/Orgs/Index');
  assert(!k.org('Гамма')); assert.equal(k.user('boris').OrgCode, ''); assert.equal(k.count("Logs WHERE Action='ORG_DELETE_BY_OWNER' AND OrganizationId IS NULL"), 1);
  await a.goto('/Settings/Index#leave-org'); await k.post(a, '/Settings/LeaveOrg', { back: 'orgs', orgId: k.org('Альфа').Id, newOwnerId: k.user('vera').Id });
  assert.equal(k.org('Альфа').OwnerId, k.user('vera').Id); assert.equal(k.member('vera', 'Альфа').IsAdmin, 1); assert(!k.member('anna', 'Альфа')); assert.equal(k.user('anna').OrgCode, '');
  step('выход и передача');

  // ----- Платформа удалила открытую организацию -----
  await v.goto('/Orgs/Open?id=' + k.org('Альфа').Id); assert.equal(await k.openOrg(v), 'Альфа');
  await admin.goto('/Platform/Index?tab=orgs'); await k.post(admin, '/Platform/DeleteOrg', { id: k.org('Альфа').Id, confirmName: 'Альфа' });
  assert(!k.org('Альфа')); assert.equal(k.user('vera').OrgCode, k.org('Бета').InviteCode); assert.equal(k.count('OrgMembers'), 2);
  step('удаление');

  // ----- Телефон -----
  const m = await k.phone(); await k.login(m, 'vera'); await m.goto('/Dashboard/Index'); await k.post(m, '/Auth/CreateOrg', { orgName: 'Организация с очень длинным названием' });
  await m.goto('/Orgs/Index'); assert(await m.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'страница не шире экрана'); await k.shot(m, 'orgs-phone');
  await m.tap('.tb-burger'); await sleep(400); await m.tap('.sb-space'); await m.waitForSelector('.sb-orgs-row'); await m.tap('.sb-orgs-row:has-text("Бета")'); await k.waitOrg(m, 'Бета');
  step('телефон');
});
