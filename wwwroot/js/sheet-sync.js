// Обмен таблицы с сервером: своя очередь правок, чужие правки строго по порядку, восстановление после обрыва связи.
// Сеть и страница передаются снаружи (host), поэтому обмен целиком проверяется в Node.
(function (root) {
  'use strict';
  const node = typeof module !== 'undefined' && module.exports;
  const F = node ? require('./sheet-model.js') : root.CTSheet;
  const WAIT = { flush: 400, most: 2000, gap: 2500, retry: 2000, longest: 30000 };

  /**
   * host.send(body)   → {ok, rev, sum} или {ok: false, status, error}; исключение — нет связи, повторим
   * host.load()       → содержимое /Tables/Data или {gone: текст}; исключение — нет связи
   * host.remote(change) — чужая правка; host.reset(data, mine) — таблицу перечитали, mine — мои ещё не сохранённые правки
   * host.status(kind) — saved | saving | offline; host.refused(текст); host.gone(текст)
   */
  class SheetSync {
    constructor(model, data, host, wait) {
      this.m = model; this.host = host; this.wait = { ...WAIT, ...wait };
      this.rev = data.rev; this.sum = data.sum;
      this.tab = Math.random().toString(36).slice(2, 12) + Date.now().toString(36);
      this.pending = null; // накопленное: {ops, cells: Map, lines: строки и столбцы, которые я удалял или добавлял}
      this.sent = null;    // отправлено, ответа ещё нет или до него не дошла очередь
      this.events = new Map(); // правки, дошедшие раньше предыдущих
      this.due = false; this.needLoad = false; this.busy = false; this.stopped = false;
      this.fails = 0; this.checked = -1; this.kind = 'saved'; this.count = 0;
    }

    // ----- Свои правки -----
    push(change) {
      if (this.stopped || (!change.ops.length && !change.cells.length)) return;
      const p = this.pending ||= { tag: this.tab + ':' + ++this.count, ops: [], cells: new Map(), lines: new Set(), since: Date.now() };
      for (const op of change.ops) {
        p.ops.push(op);
        if (/^[di][rc]$/.test(op[0])) for (const id of op[0][0] === 'd' ? op[1] : op[2]) p.lines.add(op[0][1] + (id[0] || id));
      }
      for (const cell of change.cells) p.cells.set(cell[0] + ':' + cell[1], cell);
      this.show();
      // Ждём паузу в правках, но не дольше двух секунд: коллеги видят работу по ходу дела.
      clearTimeout(this.flushTimer);
      this.flushTimer = setTimeout(() => this.flush(), Math.max(0, Math.min(this.wait.flush, p.since + this.wait.most - Date.now())));
    }
    /** Отправить накопленное сейчас, не дожидаясь паузы. */
    flush() { clearTimeout(this.flushTimer); this.due = true; this.pump(); }
    get dirty() { return !!(this.pending || (this.sent && !this.sent.done)); }
    /** Правка для сервера. Ячейки строк и столбцов, которые коллега уже удалил, забываем: иначе они всплывут, если он их вернёт. */
    body(job) {
      const g = this.m.g;
      for (const [k, c] of job.cells) if (!g.rowAt.has(c[0]) || !g.colAt.has(c[1])) job.cells.delete(k);
      return { tab: job.tag, ops: job.ops, cells: [...job.cells.values()] };
    }
    /** Страницу закрывают: то, что ещё не ушло, — чтобы отправить вслед. */
    leave() {
      const p = this.pending;
      if (!p || this.stopped) return null;
      clearTimeout(this.flushTimer);
      this.pending = null; this.needLoad = true; // вернутся на страницу кнопкой «Назад» — перечитаем
      return this.body(p);
    }

    // ----- Чужие правки -----
    /** Событие «sheet» от сервера, в том числе эхо своей правки. */
    receive(e) {
      if (this.stopped || e.rev <= this.rev) return;
      this.events.set(e.rev, e);
      this.drain();
    }
    /** Сервер сообщил номер последней правки: если она мимо нас прошла, перечитаем таблицу. */
    catchUp(rev) { this.newest = Math.max(this.newest || 0, rev); this.drain(); this.wake(); }
    /** Мои правки, которых на сервере ещё нет: они новее любой чужой. */
    get ahead() { return [this.sent && !this.sent.settled ? this.sent : null, this.pending].filter(Boolean); }
    /** Чужое значение сюда не попадёт: я уже поменял эту ячейку, удаляю её строку или столбец либо только добавляю их. */
    mine(r, c) { return this.ahead.some(p => p.cells.has(r + ':' + c) || p.lines.has('r' + r) || p.lines.has('c' + c)); }
    /** Чужая правка как бы под моими: если строку удалили и вернули, мои значения в ней появляются снова. */
    beneath(e) {
      const cells = e.cells.filter(c => !this.mine(c[0], c[1]));
      if (e.ops.some(op => /^[di][rc]$/.test(op[0]))) for (const p of this.ahead) cells.push(...p.cells.values());
      return { ops: e.ops, cells };
    }
    drain() {
      for (let e; !this.needLoad && (e = this.events.get(this.rev + 1));) {
        this.events.delete(this.rev + 1);
        const mine = e.tab.startsWith(this.tab), now = mine && this.sent && this.sent.tag === e.tab && !this.sent.settled;
        // Ответ на первую отправку потерялся, и правка записалась дважды: чужое, что пришло между записями, затёрто. Перечитываем.
        if (mine ? !now : e.big) { this.needLoad = true; break; }
        if (mine) this.sent.settled = true;
        else this.host.remote(this.beneath(e));
        this.rev++; this.sum = e.sum;
      }
      if (this.sent && this.sent.done && this.sent.settled) this.sent = null;
      clearTimeout(this.gapTimer);
      if (this.events.size || (this.newest || 0) > this.rev || (this.sent && this.sent.done)) this.gapTimer = setTimeout(() => { this.needLoad = true; this.pump(); }, this.wait.gap);
      this.pump();
    }

    // ----- Очередь: одновременно идёт только один запрос -----
    async pump() {
      if (this.busy || this.stopped) return;
      this.busy = true;
      try {
        while (!this.stopped) {
          if (this.needLoad && (!this.sent || this.sent.done)) await this.load();
          else if (this.sent && !this.sent.done) await this.post();
          else if (!this.sent && this.pending && this.due) { this.sent = this.pending; this.pending = null; this.due = false; }
          else break;
        }
      } finally { this.busy = false; }
      this.verify();
      this.show();
    }
    async post() {
      const job = this.sent;
      let answer;
      try { answer = await this.host.send(this.body(job)); }
      catch { if (!job.settled) return this.pause(); answer = { ok: true }; } // ответ потерялся, но эхо дошло: правка записана
      if (this.stopped) return;
      this.fails = 0;
      if (answer.ok) {
        job.done = true;
        if (answer.rev) this.receive({ rev: answer.rev, sum: answer.sum, tab: job.tag });
        this.drain();
        return;
      }
      if (answer.status === 404) return this.stop(answer.error);
      this.sent = null; this.needLoad = true;
      if (answer.status === 403) this.pending = null;
      this.host.refused(answer.error);
    }
    async load() {
      let data;
      try { data = await this.host.load(); }
      catch { return this.pause(); }
      if (this.stopped) return;
      this.fails = 0;
      if (data.gone) return this.stop(data.gone);
      // Свой запрос к этому времени выполнен, значит, он уже в прочитанном.
      this.sent = null; this.needLoad = false;
      this.rev = data.rev; this.sum = data.sum; this.checked = data.rev;
      for (const rev of [...this.events.keys()]) if (rev <= data.rev) this.events.delete(rev);
      this.host.reset(data, this.pending ? { ops: this.pending.ops, cells: [...this.pending.cells.values()] } : null);
      this.drain();
    }
    pause() {
      this.fails++;
      this.show();
      const ms = Math.min(this.wait.longest, this.wait.retry * 2 ** (this.fails - 1));
      return new Promise(done => { const timer = setTimeout(done, ms); this.wakeUp = () => { clearTimeout(timer); done(); }; });
    }
    /** Связь вернулась — не ждём конца паузы. */
    wake() { if (this.wakeUp) { this.wakeUp(); this.wakeUp = null; } }
    /** Перечитать таблицу целиком. */
    reload() { this.needLoad = true; this.pump(); }
    stop(text) {
      if (this.stopped) return;
      this.stopped = true;
      clearTimeout(this.flushTimer); clearTimeout(this.gapTimer);
      this.pending = this.sent = null;
      this.host.gone(text);
    }

    /** Всё отправлено и получено, а порядок строк не такой, как на сервере (двое вставляли строки разом) — перечитываем. */
    verify() {
      if (this.stopped || this.pending || this.sent || this.needLoad || this.events.size || this.checked === this.rev) return;
      this.checked = this.rev;
      if (F.checksum(this.m.g) !== this.sum) this.reload();
    }
    show() {
      const kind = this.stopped ? 'stopped' : this.fails ? 'offline' : this.pending || (this.sent && !this.sent.done) ? 'saving' : 'saved';
      if (kind !== this.kind) { this.kind = kind; this.host.status(kind); }
    }
  }

  F.SheetSync = SheetSync;
  if (node) module.exports = F;
})(typeof window === 'undefined' ? globalThis : window);
