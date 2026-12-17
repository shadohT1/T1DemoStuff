'use strict';
// Dedicated ES-module Web Worker hosting T1DemoStudio.Wasm off the main UI thread.
// Handles recording indexing, persistent Cache-API asset downloads, archive mounting,
// and terrain/interior/shape/texture/audio decoding with zero UI freezes.

const CACHE_NAME = 't1-studio-assets-v1';

let wasmPromise = null;
let wasmApi = null;
let manifestPromise = null;
let manifestLabel = 'Stock Tribes 1';
const manifestMap = new Map();       // lowerBareName -> { name, url }
const registeredArchives = new Set(); // lowerBareName
const localArchives = new Set();      // lowerBareName
const inFlightArchives = new Map();   // lowerBareName -> Promise<boolean>

function encodeRelPath(rel) {
  return String(rel || '')
    .replace(/\\/g, '/')
    .replace(/^\/+/, '')
    .split('/')
    .filter(Boolean)
    .map(encodeURIComponent)
    .join('/');
}

function bareName(path) {
  const clean = String(path || '').replace(/\\/g, '/');
  const idx = clean.lastIndexOf('/');
  return idx >= 0 ? clean.slice(idx + 1) : clean;
}

function isAudioVolume(name) {
  const lower = String(name || '').replace(/\\/g, '/').toLowerCase();
  if (lower.includes('voices/') || lower.endsWith('sound.vol') || lower.endsWith('sound.zip')) return true;
  const base = bareName(lower).replace(/\.[^.]+$/, '');
  return base.startsWith('male') || base.startsWith('female');
}

function archiveCandidates(requested, isTed) {
  const bare = bareName(requested);
  if (!bare) return [];
  const list = [];
  if (isTed) {
    const stem = bare.replace(/\.[^.]+$/, '');
    list.push(stem + '.ted');
    if (bare.toLowerCase() !== (stem + '.ted').toLowerCase()) list.push(bare);
  } else {
    list.push(bare);
    if (/\.vol$/i.test(bare)) list.push(bare.slice(0, -4) + '.zip');
    else if (/\.zip$/i.test(bare)) list.push(bare.slice(0, -4) + '.vol');
    else { list.push(bare + '.vol'); list.push(bare + '.zip'); }
  }
  return list;
}

function emitProgress(opId, stage, detail, pct) {
  if (!opId) return;
  self.postMessage({ type: 'progress', opId, stage, detail, pct });
}

async function bootWasm(opId) {
  if (wasmApi) return wasmApi;
  if (!wasmPromise) {
    wasmPromise = (async () => {
      emitProgress(opId, 'engine', 'Starting WebAssembly engine…', 8);
      // Always revalidate blazor.boot.json so deploys never mix cached old/new _framework files.
      let bootHash = '';
      const bootUrl = new URL('_framework/blazor.boot.json', self.location.href).href;
      try {
        const br = await fetch(bootUrl, { cache: 'no-cache' });
        if (br.ok) {
          const bootJson = await br.json();
          bootHash = bootJson?.resources?.hash || '';
        }
      } catch {}
      const ver = bootHash ? '?v=' + encodeURIComponent(bootHash) : '';
      const dotnetUrl = new URL('_framework/dotnet.js' + ver, self.location.href).href;
      const mod = await import(dotnetUrl);
      let builder = mod.dotnet.withDiagnosticTracing(false);
      if (bootHash) {
        builder = builder
          .withConfigSrc(bootUrl + ver)
          .withResourceLoader((type, name, defaultUri, integrity) => {
            if (!defaultUri || defaultUri.includes('v=')) return null;
            const sep = defaultUri.includes('?') ? '&' : '?';
            return defaultUri + sep + 'v=' + encodeURIComponent(integrity || bootHash);
          });
      }
      const runtime = await builder.create();
      const cfg = runtime.getConfig();
      const exports = await runtime.getAssemblyExports(cfg.mainAssemblyName);
      wasmApi = exports.WasmStudioApi;
      if (!wasmApi) throw Error('WebAssembly module did not expose WasmStudioApi.');
      return wasmApi;
    })();
  }
  return wasmPromise;
}

async function loadManifest() {
  if (!manifestPromise) {
    manifestPromise = (async () => {
      try {
        const url = new URL('base/assets-manifest.json', self.location.href).href;
        // Always revalidate manifest so updated GitHub Pages asset packs are picked up immediately (esp. Firefox).
        const r = await fetch(url, { cache: 'no-cache' });
        if (!r.ok) return manifestMap;
        const data = await r.json();
        if (typeof data?.label === 'string' && data.label.trim()) manifestLabel = data.label.trim();
        const baseRoot = new URL(data?.baseUrl || 'base/', self.location.href);
        const files = Array.isArray(data?.files) ? data.files : [];
        for (const entry of files) {
          const rel = typeof entry === 'string' ? entry : entry?.path;
          if (!rel) continue;
          const bare = bareName(rel);
          const key = bare.toLowerCase();
          if (!manifestMap.has(key)) {
            manifestMap.set(key, { name: bare, url: new URL(encodeRelPath(rel), baseRoot).href });
          }
        }
      } catch {}
      return manifestMap;
    })();
  }
  return manifestPromise;
}

async function openAssetCache() {
  try {
    if (typeof caches !== 'undefined') return await caches.open(CACHE_NAME);
  } catch {}
  return null;
}

async function fetchArchiveBytes(entry, onBytes) {
  const cache = await openAssetCache();
  if (cache) {
    try {
      const cached = await cache.match(entry.url);
      if (cached && cached.ok) {
        const buf = await cached.arrayBuffer();
        if (onBytes) onBytes(buf.byteLength, buf.byteLength, true);
        return new Uint8Array(buf);
      }
    } catch {}
  }

  const res = await fetch(entry.url);
  if (!res.ok) return null;

  const contentLen = Number(res.headers.get('content-length')) || 0;
  let bytes;
  if (res.body && typeof res.body.getReader === 'function' && contentLen > 0) {
    const reader = res.body.getReader();
    const chunks = [];
    let received = 0;
    while (true) {
      const { done, value } = await reader.read();
      if (done) break;
      chunks.push(value);
      received += value.byteLength;
      if (onBytes) onBytes(received, contentLen, false);
    }
    bytes = new Uint8Array(received);
    let offset = 0;
    for (const c of chunks) { bytes.set(c, offset); offset += c.byteLength; }
  } else {
    const buf = await res.arrayBuffer();
    bytes = new Uint8Array(buf);
    if (onBytes) onBytes(bytes.byteLength, bytes.byteLength, false);
  }

  if (cache) {
    try {
      await cache.put(entry.url, new Response(bytes, {
        status: 200,
        headers: { 'Content-Type': 'application/octet-stream', 'Content-Length': String(bytes.byteLength) }
      }));
    } catch {}
  }
  return bytes;
}

async function fetchHostedArchive(entry, onBytes) {
  const key = entry.name.toLowerCase();
  if (registeredArchives.has(key) || localArchives.has(key)) return true;
  if (inFlightArchives.has(key)) return inFlightArchives.get(key);
  const job = (async () => {
    try {
      const [api, bytes] = await Promise.all([bootWasm(), fetchArchiveBytes(entry, onBytes)]);
      if (!bytes) return false;
      if (localArchives.has(key)) return true;
      if (api.RegisterArchive(entry.name, bytes)) {
        registeredArchives.add(key);
        return true;
      }
      return false;
    } catch {
      return false;
    } finally {
      inFlightArchives.delete(key);
    }
  })();
  inFlightArchives.set(key, job);
  return job;
}

function resolveHostedEntry(requested, isTed) {
  const cands = archiveCandidates(requested, isTed);
  for (const c of cands) {
    if (registeredArchives.has(c.toLowerCase()) || localArchives.has(c.toLowerCase())) {
      return { alreadyLoaded: true, entry: null };
    }
  }
  for (const c of cands) {
    const entry = manifestMap.get(c.toLowerCase());
    if (entry) return { alreadyLoaded: false, entry };
  }
  return { alreadyLoaded: false, entry: null };
}

async function ensureHostedArchives(requests, opId) {
  await loadManifest();
  const toFetch = [];
  const seen = new Set();
  for (const req of requests) {
    const { alreadyLoaded, entry } = resolveHostedEntry(req.name, req.isTed);
    if (alreadyLoaded || !entry) continue;
    const key = entry.name.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    toFetch.push(entry);
  }
  if (!toFetch.length) return;

  let done = 0;
  const total = toFetch.length;
  const fileProgress = new Map(); // name -> { got, total }
  let lastEmit = 0;
  const report = (labelName, force = false) => {
    if (!opId) return;
    const now = performance.now();
    if (!force && now - lastEmit < 80) return;
    lastEmit = now;
    let sumFrac = 0;
    let gotBytes = 0;
    let knownBytes = 0;
    for (const p of fileProgress.values()) {
      sumFrac += p.total > 0 ? Math.min(1, p.got / p.total) : (p.done ? 1 : 0.15);
      gotBytes += p.got;
      knownBytes += p.total;
    }
    const pct = Math.round(12 + (sumFrac / total) * 58);
    const mbText = knownBytes > 512 * 1024
      ? ` · ${(gotBytes / (1024 * 1024)).toFixed(1)} / ${(knownBytes / (1024 * 1024)).toFixed(1)} MB`
      : '';
    emitProgress(opId, 'download', `Loading map archives (${Math.min(done + 1, total)}/${total}: ${labelName}${mbText})`, pct);
  };

  const concurrency = Math.min(6, total);
  let cursor = 0;
  const worker = async () => {
    while (cursor < total) {
      const entry = toFetch[cursor++];
      fileProgress.set(entry.name, { got: 0, total: 0, done: false });
      report(entry.name, true);
      await fetchHostedArchive(entry, (got, len) => {
        fileProgress.set(entry.name, { got, total: len, done: got >= len && len > 0 });
        report(entry.name, false);
      });
      done++;
      const cur = fileProgress.get(entry.name) || { got: 0, total: 0 };
      fileProgress.set(entry.name, { got: Math.max(cur.got, cur.total || 1), total: cur.total || 1, done: true });
      report(entry.name, true);
    }
  };
  await Promise.all(Array.from({ length: concurrency }, worker));
}

async function ensureAudioArchivesFor(soundName) {
  await loadManifest();
  const clean = String(soundName || '').trim().replace(/\\/g, '/');
  const needed = [{ name: 'sound.vol', isTed: false }];
  const slash = clean.indexOf('/');
  if (slash > 0) {
    const pack = clean.slice(0, slash);
    if (pack) needed.unshift({ name: pack + '.vol', isTed: false });
  }
  await ensureHostedArchives(needed, 0);
}

self.addEventListener('message', async ev => {
  const msg = ev.data || {};
  const { id, op } = msg;
  if (!id || !op) return;
  try {
    if (op === 'warmup') {
      loadManifest();
      bootWasm(0).catch(() => {});
      self.postMessage({ id, ok: true, value: true });
      return;
    }

    if (op === 'getAssetStatus') {
      await loadManifest();
      self.postMessage({
        id,
        ok: true,
        value: {
          hasAssets: manifestMap.size > 0 || localArchives.size > 0,
          tribesRoot: '',
          label: manifestLabel,
          hostedCount: manifestMap.size,
          localCount: localArchives.size
        }
      });
      return;
    }

    if (op === 'registerLocalFile') {
      const api = await bootWasm(0);
      const bytes = new Uint8Array(msg.buffer);
      const bare = bareName(msg.name);
      const added = !!api.RegisterArchive(bare, bytes);
      if (added) {
        const key = bare.toLowerCase();
        registeredArchives.add(key);
        localArchives.add(key);
      }
      self.postMessage({ id, ok: true, value: added });
      return;
    }

    if (op === 'indexRecording') {
      const api = await bootWasm(id);
      emitProgress(id, 'index', `Parsing ${msg.name || 'recording'}…`, 50);
      const bytes = new Uint8Array(msg.buffer);
      const json = api.IndexRecording(bytes);
      self.postMessage({ id, ok: true, value: json });
      return;
    }

    if (op === 'cutByMap') {
      const api = await bootWasm(id);
      const buf = api.CutByMap(new Uint8Array(msg.buffer), msg.missions || []).slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'clip') {
      const api = await bootWasm(id);
      const buf = api.Clip(new Uint8Array(msg.buffer), msg.from, msg.to).slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'ensureSession') {
      const api = await bootWasm(id);
      await loadManifest();
      const { volumes = [], palette = '', ted = '' } = msg;
      const reqs = [];
      // The mission's TedFile volume holds its terrain even when named differently (FeudingNeighbors.ted: Rasputin.dtf).
      const missionTed = volumes.find(v => v && /\.ted$/i.test(v));
      if (missionTed) reqs.push({ name: missionTed, isTed: true });
      if (ted) {
        reqs.push({ name: ted, isTed: true });
        const stem = bareName(ted).replace(/\.[^.]+$/, '');
        if (stem) reqs.push({ name: stem + '.vol', isTed: false });
      }
      for (const v of volumes) {
        if (!v || isAudioVolume(v) || /\.ted$/i.test(v)) continue;
        reqs.push({ name: v, isTed: false });
      }
      // mudTerrain (steamvent*) and titanDML (tcol*) bitmaps are borrowed by stock shapes on any biome.
      for (const core of ['Interface.vol', 'Entities.vol', 'fonts.vol', 'human1DML.vol', 'mudTerrain.vol', 'titanDML.vol']) {
        reqs.push({ name: core, isTed: false });
      }
      const palPrefix = (String(palette || '').match(/^([a-z0-9_]+)\./i)?.[1] || 'lush').toLowerCase();
      let biomeFound = false;
      for (const suffix of ['DML.vol', 'Terrain.vol', 'World.vol']) {
        const res = resolveHostedEntry(palPrefix + suffix, false);
        if (res.alreadyLoaded || res.entry) biomeFound = true;
        reqs.push({ name: palPrefix + suffix, isTed: false });
      }
      // Only fetch lush fallback if the mission's own biome wasn't found.
      if (palPrefix !== 'lush' && !biomeFound) {
        for (const suffix of ['DML.vol', 'Terrain.vol', 'World.vol']) {
          reqs.push({ name: 'lush' + suffix, isTed: false });
        }
      }

      await ensureHostedArchives(reqs, id);
      if (!api.HasAssets()) {
        self.postMessage({ id, ok: true, value: JSON.stringify({ hasAssets: false, sessionKey: '', tribesRoot: '' }) });
        return;
      }
      emitProgress(id, 'mount', 'Mounting Tribes archives…', 74);
      const json = api.EnsureSession(JSON.stringify(volumes), palette, ted);
      self.postMessage({ id, ok: true, value: json });
      return;
    }

    if (op === 'loadTerrain') {
      const api = await bootWasm(0);
      const bytes = api.BuildTerrain(msg.sessionKey, msg.ted, Number(msg.ox) || 0, Number(msg.oy) || 0);
      if (!bytes || !bytes.length) { self.postMessage({ id, ok: true, value: null }); return; }
      const buf = bytes.slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'loadInterior') {
      const api = await bootWasm(0);
      const bytes = api.BuildInterior(msg.sessionKey, msg.path);
      if (!bytes || !bytes.length) { self.postMessage({ id, ok: true, value: null }); return; }
      const buf = bytes.slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'loadShape') {
      const api = await bootWasm(0);
      const bytes = api.BuildShape(msg.sessionKey, msg.path);
      if (!bytes || !bytes.length) { self.postMessage({ id, ok: true, value: null }); return; }
      const buf = bytes.slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'loadTexture') {
      const api = await bootWasm(0);
      const bytes = api.BuildTexture(msg.sessionKey, msg.path, msg.skin || '');
      if (!bytes || !bytes.length) { self.postMessage({ id, ok: true, value: null }); return; }
      const buf = bytes.slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    if (op === 'loadAudio') {
      await ensureAudioArchivesFor(msg.name);
      const api = await bootWasm(0);
      let bytes = api.ReadAudio(msg.name);
      // A bare voice clip missing from sound.vol falls back to the male1 pack (fetched only then).
      if ((!bytes || !bytes.length) && !String(msg.name || '').includes('/')) {
        await ensureHostedArchives([{ name: 'male1.vol', isTed: false }], 0);
        bytes = api.ReadAudio(msg.name);
      }
      if (!bytes || !bytes.length) { self.postMessage({ id, ok: true, value: null }); return; }
      const buf = bytes.slice().buffer;
      self.postMessage({ id, ok: true, value: buf }, [buf]);
      return;
    }

    throw Error('Unknown worker op: ' + op);
  } catch (err) {
    self.postMessage({ id, ok: false, error: err?.message || String(err) });
  }
});
