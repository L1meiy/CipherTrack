// Нагрузка в простое: на странице, на которую не смотрят, ничего не должно двигаться. И видно ли, что нажатие в меню принято, пока сервер молчит.
const { run, assert, sleep, step } = require('./kit.cjs');

run(async k => {
  const p = await k.page({ reducedMotion: 'no-preference' });
  const endless = () => p.evaluate(() => document.getAnimations().filter(a => a.playState === 'running' && a.effect.getTiming().iterations === Infinity)
    .map(a => a.animationName + ' — ' + (a.effect.target.className || a.effect.target.tagName)));
  /** Перерисовок в секунду у самой частой из бесконечных анимаций; плавная рисует каждый кадр. */
  const smooth = () => p.evaluate(() => document.getAnimations().filter(a => a.effect.getTiming().iterations === Infinity && /nameFlow|proShine|Pulse/.test(a.animationName))
    .filter(a => !/steps/.test(getComputedStyle(a.effect.target).animationTimingFunction)).map(a => a.animationName));
  const quiet = async url => {
    await p.goto(url); await sleep(300);
    assert.deepEqual(await smooth(), [], url + ': украшение перерисовывается каждый кадр');
    await p.evaluate(() => dispatchEvent(new Event('blur')));
    assert.deepEqual(await endless(), [], url + ': анимация не остановилась. Добавьте её в список html.ct-rest в app.css');
  };

  for (const url of ['/Auth/Login', '/Auth/Register', '/Auth/CreateOrg']) await quiet(url);
  await k.create(p, 'Анна Смирнова', 'anna', 'Альфа');
  k.db.exec("UPDATE Users SET IsAdmin=1 WHERE Login='anna'");
  for (const url of ['/Chats/Index', '/Dashboard/Index', '/Tasks/Index', '/Tables/Index', '/Calendar/Index', '/Finance/Index', '/Teams/Index', '/Documents/Index', '/Notes/Index', '/Profile/Index', '/Settings/Index', '/Orgs/Index', '/Roles/Index', '/Forms/Index', '/Analytics/Index', '/Ai/Index', '/Help/Index', '/Pro/Index', '/Admin/Index']) await quiet(url);
  step('в простое ничего не движется');

  await p.goto('/Dashboard/Index'); assert((await endless()).length, 'пока смотрят, украшения живые');
  await p.evaluate(() => dispatchEvent(new Event('blur'))); await sleep(1100); await p.mouse.move(300, 300); await p.mouse.move(320, 320);
  await k.until(async () => (await endless()).length, 'движение мыши оживляет украшения');
  step('украшения оживают');

  // Пока переход придержан, playwright не пускает в страницу — она сама сообщает в консоль, что показывает.
  const seen = new Set(); p.on('console', m => seen.add(m.text()));
  await p.evaluate(() => setInterval(() => {
    if (document.querySelector('.ct-going')) console.log('полоска');
    if (/Сервер отвечает дольше/.test(document.querySelector('.ct-toasts')?.textContent)) console.log('пояснение');
  }, 200));
  let answer; const held = new Promise(done => { answer = done; });
  await p.route('**/Tasks/Index', async r => { await held; await r.continue(); });
  await p.evaluate(() => { setTimeout(() => document.querySelector('.sb a.sb-item[href*="/Tasks"]').click(), 0); });
  await k.until(() => seen.has('полоска'), 'полоска сверху'); await k.until(() => seen.has('пояснение'), 'пояснение');
  answer(); await p.waitForURL('**/Tasks/Index'); assert.equal(await p.locator('.ct-going').count(), 0);
  step('сервер молчит — видно, что нажатие принято');
});
