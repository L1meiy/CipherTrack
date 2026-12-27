// Только данные. Список доступных каналов и ключ сессии приходят в свежем HTML.
(() => {
  'use strict';
  const prefix = 'ct-chat-v1:';
  const ttl = 12 * 3600000;
  const enc = new TextEncoder();
  function pack(bytes) {
    let s = '';
    for (let i = 0; i < bytes.length; i += 8192) s += String.fromCharCode(...bytes.subarray(i, i + 8192));
    return btoa(s);
  }
  function unpack(s) { return Uint8Array.from(atob(s), c => c.charCodeAt(0)); }

  window.createChatCache = data => {
    if (!window.crypto?.subtle || !data.cacheKey || !data.channel) return null;
    const scope = prefix + data.me.id + ':' + data.organizationId + ':';
    const channel = data.channel.id;
    const rowsKey = scope + 'rows';
    const messageKey = scope + channel;
    const key = crypto.subtle.importKey('raw', enc.encode(data.cacheKey), 'AES-GCM', false, ['encrypt','decrypt']);
    let generation = 0;
    let closed = false;

    async function read(name) {
      try {
        const raw = localStorage.getItem(name);
        if (!raw) return null;
        const {at,iv,body} = JSON.parse(raw);
        if (Date.now() - at > ttl) { localStorage.removeItem(name); return null; }
        const plain = await crypto.subtle.decrypt({name:'AES-GCM', iv:unpack(iv),
          additionalData:enc.encode(name + ':' + at)}, await key, unpack(body));
        return JSON.parse(new TextDecoder().decode(plain));
      } catch { return null; }
    }

    async function encode(name, value) {
      const at = Date.now(), iv = crypto.getRandomValues(new Uint8Array(12));
      const bytes = await crypto.subtle.encrypt({name:'AES-GCM', iv, additionalData:enc.encode(name + ':' + at)},
        await key, enc.encode(JSON.stringify(value)));
      return JSON.stringify({at,iv:pack(iv),body:pack(new Uint8Array(bytes))});
    }

    function prune(allowed) {
      const keep = [];
      for (const name of Object.keys(localStorage)) {
        if (!name.startsWith(prefix) || name === rowsKey) continue;
        if (!name.startsWith(scope) || !allowed.has(Number(name.slice(scope.length)))) {
          localStorage.removeItem(name);
          continue;
        }
        let at = 0;
        try { at = JSON.parse(localStorage.getItem(name)).at; } catch {}
        if (!at || Date.now() - at > ttl) localStorage.removeItem(name);
        else keep.push({name,at});
      }
      keep.sort((a,b) => b.at-a.at);
      keep.slice(6).forEach(x => localStorage.removeItem(x.name));
      return keep.slice(0,6).map(x => x.name.slice(scope.length)).join('.');
    }

    return {
      load: () => Promise.all([read(rowsKey), read(messageKey)]),
      stop: () => { closed = true; },
      clear() {
        closed = true;
        try {
          for (const name of Object.keys(localStorage)) if (name.startsWith(prefix)) localStorage.removeItem(name);
          document.cookie = 'ct-chat-warm=; Path=/Chats; Max-Age=0; SameSite=Lax';
        } catch {}
      },
      async write(rows, messages) {
        if (closed || data.jumpTo) return;
        const stamp = ++generation;
        try {
          // Ограничиваем объём. Картинки, голосовые и документы остаются на сервере.
          const tail = messages.slice(-40);
          while (tail.length > 1 && JSON.stringify(tail).length > 80000) tail.splice(0, Math.ceil(tail.length / 4));
          const [list, recent] = await Promise.all([encode(rowsKey,rows.slice(0,300)),encode(messageKey,tail)]);
          if (closed || stamp !== generation) return;
          localStorage.setItem(messageKey, recent);
          localStorage.setItem(rowsKey, list);
          const warm = prune(new Set(rows.map(row => row.id)));
          document.cookie = 'ct-chat-warm=' + warm + '; Path=/Chats; Max-Age=43200; SameSite=Lax';
        } catch { /* Нет места или хранилище запрещено. Синхронизация продолжит работу. */ }
      }
    };
  };
})();
