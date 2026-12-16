'use strict';
// Unified backend adapter for T1 Demo Studio.
// Desktop mode talks to the local ASP.NET Core server (/api/* with X-Studio-Key).
// Static web mode (GitHub Pages) runs T1DemoStudio.Wasm inside a dedicated Web Worker
// (wasm-worker.js) so indexing, downloading, mounting, and mesh/texture decoding never
// block the browser UI thread.
(function (global) {
  const apiKey = location.hash.slice(1);
  let isWeb = false;
  let initialized = false;
  let worker = null;
  let nextReqId = 1;
  const pendingReqs = new Map(); // id -> { resolve, reject, onProgress }

  function ensureWorker() {
    if (worker) return worker;
    const url = new URL('wasm-worker.js?v=5', document.baseURI);
    worker = new Worker(url, { type: 'module' });
    worker.onmessage = ev => {
      const msg = ev.data || {};
      if (msg.type === 'progress') {
        const entry = pendingReqs.get(msg.opId);
        if (entry?.onProgress) entry.onProgress(msg);
        return;
      }
      const entry = pendingReqs.get(msg.id);
      if (!entry) return;
      pendingReqs.delete(msg.id);
      if (msg.ok) entry.resolve(msg.value);
      else entry.reject(Error(msg.error || 'WebAssembly worker error'));
    };
    worker.onerror = err => {
      const message = err?.message || 'WebAssembly worker failed to start.';
      for (const entry of pendingReqs.values()) entry.reject(Error(message));
      pendingReqs.clear();
      worker = null;
    };
    return worker;
  }

  function callWorker(op, payload = {}, transfer = [], onProgress = null) {
    return new Promise((resolve, reject) => {
      const w = ensureWorker();
      const id = nextReqId++;
      pendingReqs.set(id, { resolve, reject, onProgress });
      w.postMessage({ id, op, ...payload }, transfer);
    });
  }

  function unpackTexturePayload(buf) {
    if (!buf || buf.byteLength < 8) return null;
    const u8 = new Uint8Array(buf);
    // Tagged raw RGBA ("RGBA" + uint32 width + uint32 height + RGBA8 pixels)
    if (u8.byteLength >= 12 && u8[0] === 82 && u8[1] === 71 && u8[2] === 66 && u8[3] === 65) {
      const dv = new DataView(buf);
      const width = dv.getUint32(4, true);
      const height = dv.getUint32(8, true);
      if (width > 0 && height > 0 && u8.byteLength >= 12 + width * height * 4) {
        return { kind: 'rgba', width, height, data: new Uint8Array(buf, 12, width * height * 4) };
      }
    }
    return { kind: 'png', blob: new Blob([buf], { type: 'image/png' }) };
  }

  const StudioBackend = {
    get isWeb() { return isWeb; },
    get apiKey() { return apiKey; },

    async init() {
      if (initialized) return { isWeb };
      initialized = true;
      if (apiKey) {
        isWeb = false;
        return { isWeb };
      }
      try {
        const probe = await fetch(new URL('_framework/dotnet.js', document.baseURI).href, { method: 'HEAD' });
        isWeb = probe.ok;
      } catch {
        isWeb = false;
      }
      if (isWeb) {
        callWorker('warmup').catch(() => {});
      }
      return { isWeb };
    },

    async getAssetStatus() {
      if (!initialized) await this.init();
      if (!isWeb) {
        const r = await fetch('/api/assets/status', { headers: { 'X-Studio-Key': apiKey } });
        if (!r.ok) return null;
        return r.json();
      }
      return callWorker('getAssetStatus');
    },

    async registerLocalFiles(files, onProgress) {
      if (!initialized) await this.init();
      const list = [...files].filter(f => /\.(vol|zip|ted)$/i.test(f.name));
      if (!list.length) return 0;
      let loaded = 0;
      for (let i = 0; i < list.length; i++) {
        const file = list[i];
        if (onProgress) onProgress(i, list.length, file.name);
        const buf = await file.arrayBuffer();
        const added = await callWorker('registerLocalFile', { name: file.name, buffer: buf }, [buf]);
        if (added) loaded++;
      }
      if (onProgress) onProgress(list.length, list.length, '');
      return loaded;
    },

    async indexRecording(file, onProgress) {
      if (!initialized) await this.init();
      if (!isWeb) {
        const r = await fetch('/api/index', { method: 'POST', headers: { 'X-Studio-Key': apiKey }, body: file });
        if (!r.ok) throw Error((await r.text()) || r.statusText);
        return r.json();
      }
      const buf = await file.arrayBuffer();
      const json = await callWorker('indexRecording', { name: file.name, buffer: buf }, [buf], onProgress);
      return JSON.parse(json);
    },

    // One standalone recording per listed mission, packed: u32 count, then u32 start ms, u32 length, bytes.
    async cutByMap(file, missionMs) {
      if (!initialized) await this.init();
      if (!isWeb) {
        const r = await fetch('/api/cut?missions=' + missionMs.join(','), { method: 'POST', headers: { 'X-Studio-Key': apiKey }, body: file });
        if (!r.ok) throw Error((await r.text()) || r.statusText);
        return r.arrayBuffer();
      }
      const buf = await file.arrayBuffer();
      return callWorker('cutByMap', { buffer: buf, missions: missionMs }, [buf]);
    },

    // fromMs to toMs of a recording as a recording of its own.
    async clip(file, fromMs, toMs) {
      if (!initialized) await this.init();
      if (!isWeb) {
        const r = await fetch(`/api/clip?from=${fromMs}&to=${toMs}`, { method: 'POST', headers: { 'X-Studio-Key': apiKey }, body: file });
        if (!r.ok) throw Error((await r.text()) || r.statusText);
        return r.arrayBuffer();
      }
      const buf = await file.arrayBuffer();
      return callWorker('clip', { buffer: buf, from: fromMs, to: toMs }, [buf]);
    },

    async ensureSession(volumes, palette, ted, onProgress) {
      if (!initialized) await this.init();
      if (!isWeb) {
        const res = await fetch('/api/assets/session', {
          method: 'POST',
          headers: { 'X-Studio-Key': apiKey, 'Content-Type': 'application/json' },
          body: JSON.stringify({ volumes: volumes || [], palette: palette || '', ted: ted || '' })
        });
        if (!res.ok) return null;
        return res.json();
      }
      try {
        const json = await callWorker('ensureSession', {
          volumes: volumes || [],
          palette: palette || '',
          ted: ted || ''
        }, [], onProgress);
        return JSON.parse(json);
      } catch {
        return { hasAssets: false, sessionKey: '', tribesRoot: '' };
      }
    },

    async loadTerrain(sessionKey, ted, ox, oy) {
      if (!isWeb) {
        const q = new URLSearchParams({ session: sessionKey, ted, ox: String(ox ?? 0), oy: String(oy ?? 0) });
        const r = await fetch('/api/assets/terrain?' + q, { headers: { 'X-Studio-Key': apiKey } });
        return r.ok ? r.arrayBuffer() : null;
      }
      try {
        return await callWorker('loadTerrain', { sessionKey, ted, ox, oy });
      } catch {
        return null;
      }
    },

    async loadInterior(sessionKey, path) {
      if (!isWeb) {
        const q = new URLSearchParams({ session: sessionKey, path });
        const r = await fetch('/api/assets/interior?' + q, { headers: { 'X-Studio-Key': apiKey } });
        return r.ok ? r.arrayBuffer() : null;
      }
      try {
        return await callWorker('loadInterior', { sessionKey, path });
      } catch {
        return null;
      }
    },

    async loadShape(sessionKey, path) {
      if (!isWeb) {
        const q = new URLSearchParams({ session: sessionKey, path });
        const r = await fetch('/api/assets/shape?' + q, { headers: { 'X-Studio-Key': apiKey } });
        return r.ok ? r.arrayBuffer() : null;
      }
      try {
        return await callWorker('loadShape', { sessionKey, path });
      } catch {
        return null;
      }
    },

    async loadTexture(sessionKey, path, skin) {
      if (!isWeb) {
        const q = new URLSearchParams({ session: sessionKey, path });
        if (skin) q.set('skin', skin);
        const r = await fetch('/api/assets/texture?' + q, { headers: { 'X-Studio-Key': apiKey } });
        return r.ok ? { kind: 'png', blob: await r.blob() } : null;
      }
      try {
        const buf = await callWorker('loadTexture', { sessionKey, path, skin: skin || '' });
        return unpackTexturePayload(buf);
      } catch {
        return null;
      }
    },

    async loadAudio(name) {
      if (!isWeb) {
        const r = await fetch('/api/assets/audio?name=' + encodeURIComponent(name), { headers: { 'X-Studio-Key': apiKey } });
        return r.ok ? r.arrayBuffer() : null;
      }
      try {
        return await callWorker('loadAudio', { name });
      } catch {
        return null;
      }
    }
  };

  global.StudioBackend = StudioBackend;
})(window);
