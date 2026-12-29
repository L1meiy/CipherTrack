// Несколько человек правят одну таблицу через плохую сеть: запросы и ответы теряются, события опаздывают и пропадают.
// После всего у каждого должно получиться ровно то же, что на сервере. Запуск: node tests/sheet-sync.cjs [сколько прогонов]
const assert = require('assert');
const F = require('../wwwroot/js/sheet-sync.js');

let seed = 1;
const rnd = n => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return Math.floor(seed / 65536) % n; };
const sleep = ms => new Promise(r => setTimeout(r, ms));
const FAST = { flush: 1, gap: 12, retry: 2, longest: 8 };
const layoutOf = g => ({ rows: g.rows.slice(), cols: g.cols.map(c => c.slice()), fr: g.fr, fc: g.fc });
const cellsOf = g => [...g.cells.values()].flatMap(row => [...row.values()]).filter(x => g.rowAt.has(x.r) && g.colAt.has(x.c)).map(x => [x.r, x.c, x.v, x.s]);
const text = g => JSON.stringify([layoutOf(g), cellsOf(g).sort((a, b) => a[0] - b[0] || a[1] - b[1])]);
function fill(g, data) {
  g.cells = new Map();
  g.setLayout(data.layout);
  for (const [r, c, v, s] of data.cells) if (g.rowAt.has(r) && g.colAt.has(c)) g.set(r, c, v, s);
}

/** Сервер: те же правила, что SheetStore.SaveAsync. */
class Server {
  constructor() {
    this.g = new F.Grid();
    this.g.setLayout({ rows: [1, 2, 3, 4, 5, 6, 7, 8], cols: [[1, 100], [2, 100], [3, 100], [4, 100]] });
    this.rev = 1; this.clients = [];
  }
  data() { return JSON.parse(JSON.stringify({ rev: this.rev, sum: F.checksum(this.g), layout: layoutOf(this.g), cells: cellsOf(this.g) })); }
  save(body, big) {
    const g = this.g;
    for (const op of body.ops) F.applyOp(g, op);
    for (const [r, c, v, s] of body.cells) if (g.rowAt.has(r) && g.colAt.has(c)) g.set(r, c, v, s);
    this.rev++;
    const e = JSON.stringify({ rev: this.rev, sum: F.checksum(g), tab: body.tab, big, ops: big ? [] : body.ops, cells: big ? [] : body.cells });
    for (const c of this.clients) c.deliver(JSON.parse(e));
    return { ok: true, rev: this.rev, sum: F.checksum(g) };
  }
}

class Client {
  constructor(server, net) {
    this.server = server; this.net = net; this.loads = 0;
    const g = new F.Grid(), data = server.data();
    fill(g, data);
    this.m = new F.SheetModel(g);
    this.undo = [];
    this.sync = new F.SheetSync(this.m, data, {
      send: async body => {
        body = JSON.parse(JSON.stringify(body));
        await sleep(rnd(net.delay));
        if (rnd(100) < net.lose) throw new Error('request lost');
        const answer = server.save(body, rnd(100) < net.big);
        await sleep(rnd(net.delay));
        if (rnd(100) < net.lose) throw new Error('answer lost');
        return answer;
      },
      load: async () => {
        this.loads++;
        await sleep(rnd(net.delay));
        if (rnd(100) < net.lose) throw new Error('load lost');
        const data = server.data();
        await sleep(rnd(net.delay));
        return data;
      },
      remote: change => this.m.apply(change),
      reset: (data, mine) => { fill(this.m.g, data); if (mine) this.m.apply(mine); },
      status: () => {}, refused: t => { throw new Error('refused: ' + t); }, gone: t => { throw new Error('gone: ' + t); },
    }, FAST);
    server.clients.push(this);
  }
  /** Событие доходит с задержкой, иногда не по порядку, а иногда не доходит вовсе. */
  async deliver(e) {
    if (rnd(100) < this.net.drop) { await sleep(20); this.sync.catchUp(this.server.rev); return; } // соединение оборвалось и восстановилось
    await sleep(rnd(this.net.delay));
    this.sync.receive(e);
  }
  act() {
    const m = this.m, g = m.g, rows = g.rows.length, cols = g.cols.length, i = rnd(rows), j = rnd(cols), kind = rnd(20);
    let change;
    if (kind < 11) change = { ops: [], cells: [[g.rows[i], m.colId(j), ['', 'x' + rnd(99), String(rnd(500)), g.toStored('=A1+B2')][rnd(4)], ['', 'b', 'gred'][rnd(3)]]] };
    else if (kind === 11 && rows < 30) change = m.insertRows(i, 1 + rnd(3));
    else if (kind === 12 && rows > 4) change = m.deleteRows(i, i);
    else if (kind === 13 && cols < 9) change = m.insertCols(j, 1);
    else if (kind === 14 && cols > 3) change = m.deleteCols(j, j);
    else if (kind === 15) change = { ops: [['w', m.colId(j), 60 + rnd(200)]], cells: [] };
    else if (kind === 16) change = { ops: [['fz', rnd(3), rnd(3)]], cells: [] };
    else if (kind === 17) change = m.sort({ r1: 0, r2: rows - 1, c1: 0, c2: cols - 1 }, j, !!rnd(2));
    else if (this.undo.length) change = this.undo.pop();
    if (!change) return;
    this.undo.push(m.apply(change));
    this.sync.push(change);
  }
  get idle() { const s = this.sync; return !s.pending && !s.sent && !s.busy && !s.needLoad && !s.events.size && s.rev === this.server.rev; }
}

(async () => {
  const runs = +process.argv[2] || 60;
  let loads = 0, saves = 0;
  for (let run = 0; run < runs; run++) {
    seed = 1000 + run * 7919;
    const bad = run % 3, server = new Server();
    const net = { delay: 1 + rnd(6), lose: bad ? 12 : 0, drop: bad === 2 ? 8 : 0, big: run % 5 === 0 ? 10 : 0 };
    const people = Array.from({ length: 2 + rnd(3) }, () => new Client(server, net));
    for (let step = 0; step < 70; step++) { people[rnd(people.length)].act(); if (rnd(3)) await sleep(rnd(3)); }
    const until = Date.now() + 8000;
    while (!people.every(p => p.idle)) { if (Date.now() > until) assert.fail(`run ${run}: did not settle ${JSON.stringify(people.map(p => [p.sync.rev, server.rev, p.sync.kind, p.sync.events.size]))}`); await sleep(5); }
    await sleep(15);
    people.forEach((p, n) => assert.strictEqual(text(p.m.g), text(server.g), `run ${run}: person ${n} sees a different table`));
    loads += people.reduce((n, p) => n + p.loads, 0); saves += server.rev - 1;
  }
  console.log(`SHEET_SYNC=PASS runs=${runs} saves=${saves} reloads=${loads}`);
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
