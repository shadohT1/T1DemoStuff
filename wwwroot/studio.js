'use strict';
const el = id => document.getElementById(id);
const key = location.hash.slice(1);
const library = [];
const cuts = [];
for (const kind of ['Round', 'TeamKill', 'Midair', 'Kill', 'Capture']) el('kind').add(new Option(kind), 2);
let demo, position = 0, playing = false, last = 0, recorder, pending = Promise.resolve();
let exporting = false, exportAborted = false, activeRenderId = null, preferVideo = false;
const video = el('video'), canvas = el('route'), ctx = canvas.getContext('2d');
const glCanvas = el('viewport3d'), hudCanvas = el('overlay3d');
const renderer3d = new ReplayRenderer3D(glCanvas, hudCanvas);
const audio = new ReplayAudioEngine(key);
audio.sequenceName = (shape, index) => renderer3d.shapeSequenceName(shape, index);
audio.surfaceAt = (scene, ms, x, y, z) => renderer3d.surfaceAt(scene, ms, x, y, z);
audio.indoors = (scene, ms, x, y, z) => renderer3d.indoors(scene, ms, x, y, z);

function say(message, error = false) {
  el('status').textContent = message;
  el('status').classList.toggle('error', error);
}
function setLoading(text, pct = null) {
  const banner = el('loadingBanner');
  if (!banner) return;
  if (!text) { banner.hidden = true; return; }
  banner.hidden = false;
  el('loadingText').textContent = text;
  if (pct !== null && Number.isFinite(pct)) {
    el('loadingFill').style.width = Math.max(4, Math.min(100, Math.round(pct))) + '%';
  }
}
let renderQueued = false;
function scheduleRender() {
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(() => {
    renderQueued = false;
    renderCurrentView();
  });
}
function clock(t) {
  return Math.floor(t / 60) + ':' + (t % 60).toFixed(1).padStart(4, '0');
}
async function post(path, body, headers = {}) {
  const r = await fetch('/api/' + path, { method: 'POST', headers: { 'X-Studio-Key': key, ...headers }, body });
  if (!r.ok) throw Error((await r.text()) || r.statusText);
  return r;
}
function button(parent, title, action, detail) {
  const b = document.createElement('button');
  if (detail) { const label = document.createElement('small'); label.textContent = detail; b.append(label); }
  b.append(document.createTextNode(title)); b.onclick = action; parent.append(b); return b;
}
function list() {
  const box = el('library'); box.replaceChildren();
  for (const item of library) button(box, item.file.name, () => select(item)).classList.toggle('sel', item === demo);
  events();
}

// Chat colours by message type, as the game's chat display picks its fonts: server white, errors red, team green.
const CHAT_CLASS = ['server', 'alert', 'global', 'team', 'alert'];
const isChat = mark => mark.kind === 'Chat';
const chatScope = mark => mark.msgType === 3 ? 'Team' : 'Global';
// Plain text opens anywhere and can be searched; the times are the viewer's, so a line leads back to its moment.
function chatText(item) {
  const missions = (item.info?.missions || []).map(m => m.name).join(', ');
  return [item.file.name, [missions, 'length ' + clock(item.duration / 1000)].filter(Boolean).join(' · '), '',
    ...item.marks.filter(isChat).map(m => `[${clock(m.ms / 1000).padStart(7)}] (${chatScope(m)}) ${m.text}`), ''].join('\r\n');
}

let shown = 120;
function events() {
  const box = el('events'), search = el('search').value.trim().toLowerCase(), kind = el('kind').value;
  box.replaceChildren(); let total = 0;
  for (const item of library) {
    for (const mark of kind === 'Highlights' ? barEvents(item) : item.marks) {
      if (kind !== 'All events' && kind !== 'Highlights' && kind !== mark.kind) continue;
      if (search && !(mark.text + ' ' + item.file.name).toLowerCase().includes(search)) continue;
      if (++total > shown) continue;
      // The text keeps its ~wsound tags, set apart by colour: they name the voice line or sound played with it.
      const b = button(box, '', () => {
        if (recorder && demo !== item) return say('Stop the capture before you change recordings.', true);
        select(item); const t = mark.ms / 1000;
        item.start = Math.max(0, t - 5); item.end = Math.min(item.duration / 1000, t + 3);
        el('from').value = item.start.toFixed(2); el('to').value = item.end.toFixed(2); seek(item.start);
      }, [clock(mark.ms / 1000), isChat(mark) ? chatScope(mark) + ' chat' : mark.kind, library.length > 1 && item.file.name].filter(Boolean).join(' · '));
      b.classList.add(CHAT_CLASS[mark.msgType] || 'server');
      for (const part of mark.text.split(/(~[^ ]+)/)) {
        if (!part.startsWith('~')) { b.append(part); continue; }
        const tag = document.createElement('span'); tag.className = 'tag'; tag.textContent = part; b.append(tag);
      }
    }
  }
  if (total > shown) button(box, 'Show more (' + (total - shown) + ')', () => { shown += 120; events(); });
  if (!total && library.length) box.textContent = 'No matching events.';
}

function importFiles(files) {
  const all = [...files];
  const recs = all.filter(f => /\.rec$/i.test(f.name));
  const archives = StudioBackend.isWeb ? all.filter(f => /\.(vol|zip|ted)$/i.test(f.name)) : [];
  if (!recs.length && !archives.length) return say(StudioBackend.isWeb ? 'Select .rec files (or .vol/.zip/.ted asset archives).' : 'Select one or more .rec files.', true);
  pending = pending.then(async () => {
    if (archives.length) {
      say('Loading ' + archives.length + ' local archive' + (archives.length === 1 ? '' : 's') + '…');
      setLoading('Loading local Tribes archives…', 10);
      const count = await StudioBackend.registerLocalFiles(archives, (done, total, name) => {
        if (name) {
          const msg = `Loading local assets (${done + 1}/${total}): ${name}`;
          say(msg);
          setLoading(msg, Math.round(((done + 1) / Math.max(1, total)) * 95));
        }
      });
      setLoading(null);
      await refreshAssetStatus();
      if (count && demo && !recs.length) {
        await renderer3d.loadDemoAssets(demo, key, () => scheduleRender(), p => {
          if (p?.detail) setLoading(p.detail, p.pct);
        });
        setLoading(null);
      }
      if (count && !recs.length) say(`Loaded ${count} local Tribes archive${count === 1 ? '' : 's'} in browser memory.`);
    }
    if (!recs.length) return;
    let failed = 0, opened = false;
    for (let idx = 0; idx < recs.length; idx++) {
      const file = recs[idx];
      el('importStatus').textContent = 'Reading ' + file.name;
      setLoading(`Reading ${file.name}…`, Math.round((idx / recs.length) * 40 + 10));
      try {
        const data = await StudioBackend.indexRecording(file, p => {
          if (p?.detail) setLoading(p.detail, p.pct);
        });
        const item = { ...data, file, offset: 0, start: 0, end: data.duration / 1000, at: 0 };
        library.push(item);
        if (!opened && !recorder) { opened = true; select(item); } // a drop opens its first recording
      } catch (e) { ++failed; say(file.name + ': ' + e.message, true); }
    }
    if (!demo || !renderer3d.assetStats.loading) setLoading(null);
    list(); el('importStatus').textContent = library.length + ' loaded' + (failed ? ' · ' + failed + ' failed' : '');
  });
}

function pause() { playing = false; renderer3d.isPlaying = false; video.pause(); audio.stopAll(); el('play').textContent = 'Play'; el('fsPlay').textContent = 'Play'; renderCurrentView(); }

function populateFocusPlayers(item) {
  const sel = el('focusPlayer'), rec = (item?.info?.recorder || '').trim();
  sel.replaceChildren(new Option(rec ? `Auto (recorder: ${rec})` : 'Auto player', '-1'));
  const teamNames = item?.scene?.teamNames || [];
  const multiTeam = teamNames.length > 1;
  const normTeam = t => (typeof t === 'number' && t >= 0 && t < 8 && (!teamNames.length || t < teamNames.length)) ? t : -1;
  const byName = new Map(); // lowerName -> { name, team, samples }
  const unnamed = new Map(); // clientId -> { name, team, samples }

  for (const a of item?.scene?.actors || []) {
    if (a.kind !== 'Player' || !a.samples?.length) continue;
    const rawName = (a.name || '').trim();
    const isGeneric = !rawName || /^Player \d+$/i.test(rawName);
    const t = normTeam(a.team);
    if (!isGeneric) {
      const key = rawName.toLowerCase();
      const prev = byName.get(key);
      if (!prev) byName.set(key, { name: rawName, team: t, samples: a.samples.length });
      else {
        if (prev.team < 0 && t >= 0) prev.team = t;
        prev.samples += a.samples.length;
      }
    } else if (a.clientId >= 0) {
      const prev = unnamed.get(a.clientId);
      if (!prev) unnamed.set(a.clientId, { id: a.clientId, name: rawName || ('Player ' + a.clientId), team: t, samples: a.samples.length });
      else prev.samples += a.samples.length;
    }
  }

  const list = [...byName.values()];
  list.sort((a, b) => {
    const ta = a.team >= 0 ? a.team : 99;
    const tb = b.team >= 0 ? b.team : 99;
    if (ta !== tb) return ta - tb;
    return a.name.localeCompare(b.name);
  });
  for (const p of list) {
    const tag = multiTeam && p.team >= 0 && teamNames[p.team] ? ` [${teamTag(teamNames[p.team])}]` : '';
    const isRec = rec && p.name.toLowerCase() === rec.toLowerCase();
    sel.add(new Option(p.name + tag + (isRec ? ' · recorder' : ''), 'name:' + p.name.toLowerCase()));
  }
  if (!list.length) {
    for (const p of unnamed.values()) {
      const tag = multiTeam && p.team >= 0 && teamNames[p.team] ? ` [${teamTag(teamNames[p.team])}]` : '';
      sel.add(new Option(p.name + tag, String(p.id)));
    }
  }
  renderer3d.focusClient = -1;
  renderer3d.focusTarget = '';
  const teamSel = el('mapTeam');
  if (teamSel) {
    teamSel.replaceChildren(new Option('All teams', 'all'));
    teamNames.forEach((name, idx) => teamSel.add(new Option(name || `Team ${idx}`, String(idx))));
    teamSel.value = 'all';
  }
  if (window.Heatmap2D) Heatmap2D.invalidate();
}

function usingVideo() { return !!(demo?.url && preferVideo); }
function isRoute2D() { return el('camMode').value === 'route2d'; }

function updateExportControls() {
  const hasDemo = !!demo;
  const hasVideo = !!(demo?.url);
  const srcSel = el('exportSource');
  srcSel.options[1].disabled = !hasVideo;
  if (!hasVideo && srcSel.value === 'video') srcSel.value = '3d';
  const toRec = el('format').value === 'rec';
  const is3dExport = !toRec && (StudioBackend.isWeb || srcSel.value === '3d');
  srcSel.disabled = toRec;
  el('exportRes').hidden = !is3dExport;
  el('exportFps').hidden = !is3dExport;
  el('export').disabled = !hasDemo || exporting;
  el('exportReel').disabled = !cuts.length || exporting;
  el('cancelExport').hidden = !exporting || (!StudioBackend.isWeb && !activeRenderId);
}

function mediaView() {
  const showVid = usingVideo();
  const show2d = !showVid && isRoute2D();
  const show3d = !showVid && !show2d;
  video.hidden = !showVid;
  canvas.hidden = !show2d;
  glCanvas.hidden = !show3d;
  hudCanvas.hidden = !show3d;
  if (demo?.url) {
    if (video.src !== demo.url) video.src = demo.url;
  } else {
    video.removeAttribute('src'); video.load();
  }
  el('toggleSource').hidden = !(demo?.url);
  el('toggleSource').textContent = showVid ? 'Show 3D view' : 'Show video capture';
  const modeLabels = { recorded: '3D · Recorded', third: '3D · 3rd Person', first: '3D · 1st Person', free: '3D · Free Cam', overview: '3D · Overview', route2d: '2D Player route' };
  el('view').textContent = showVid ? 'Video capture' : (modeLabels[el('camMode').value] || '3D Replay');
  el('offset').disabled = !(demo?.url);
  if (!show3d && renderer3d.editHud) setEditHudMode(false);
  if (el('editHud')) el('editHud').disabled = !show3d;
  for (const node of document.querySelectorAll('.route2d-only')) node.hidden = !show2d;
  updateExportControls();
  renderCurrentView();
}

function select(item) {
  if (recorder && demo !== item) return say('Stop the capture before you change recordings.', true);
  if (demo === item) { pause(); return; }
  if (demo) { demo.at = position; demo.start = Number(el('from').value); demo.end = Number(el('to').value); demo.map = null; }
  pause(); demo = item; preferVideo = !!item.url;
  el('name').textContent = item.file.name;
  const playerCount = item.scene?.players?.length || 0;
  const info = item.info || {}, seen = info.players || [];
  const missions = [...new Set((info.missions || []).map(m => m.name + (m.type ? ' (' + m.type + ')' : '')))];
  el('details').textContent = [
    info.recorder ? 'Recorded by ' + info.recorder.trim() : '',
    'Server ' + (info.serverVersion || 'version unknown') + (info.mods ? ' · ' + info.mods.trim() : ''),
    missions.join(', '),
    clock(item.duration / 1000),
    seen.length ? seen.length + ' players' + (seen.some(p => p.teams.every(t => t < 0)) ? ', ' + seen.filter(p => p.teams.every(t => t < 0)).length + ' only observing' : '') : (playerCount ? playerCount + ' players' : ''),
    'format ' + item.version,
  ].filter(Boolean).join(' · ');
  el('details').title = info.host ? 'Server: ' + info.host : '';
  el('statsPage').disabled = !info.statsHtml;
  el('saveChat').disabled = !item.marks.some(isChat);
  el('cutMaps').hidden = (info.missions || []).length < 2;
  for (const id of ['time', 'play', 'back', 'forward', 'native', 'attach', 'capture', 'markIn', 'markOut', 'keep', 'camMode', 'focusPlayer', 'fov', 'resetCam']) el(id).disabled = false;
  el('time').max = item.duration / 1000; el('from').value = item.start; el('to').value = item.end;
  el('offset').value = item.offset;
  populateFocusPlayers(item);
  renderer3d.resetCamera(item);
  const has3d = (item.scene?.actors?.length > 0 || item.scene?.controls?.length > 0 || item.scene?.statics?.length > 0);
  // A recording opens in its recorder's own view.
  if (!has3d && item.route?.length) el('camMode').value = 'route2d';
  else if (has3d) el('camMode').value = 'recorded';
  if (el('camMode').value !== 'route2d') renderer3d.setMode(el('camMode').value);
  if (item.url) el('exportSource').value = 'video'; else el('exportSource').value = '3d';
  mediaView(); seek(item.at); list(); drawTimelineTicks(item);
  if (has3d) {
    setLoading('Preparing 3D map assets…', 10);
    renderer3d.loadDemoAssets(item, key, () => { if (demo === item) scheduleRender(); }, p => {
      if (demo !== item || !p?.detail) return;
      setLoading(p.detail, p.pct);
      say(p.detail);
    }).then(() => {
      if (demo !== item) return;
      setLoading(null);
      if (renderer3d.assetStats.missingTerrain) {
        const miss = renderer3d.assetStats.missingTerrain;
        say(`Map terrain "${miss}" was not found in the loaded archives. ${StudioBackend.isWeb ? 'Drop ' + miss + ' (and its .zip/.vol) onto the page or click Assets to load a local folder.' : 'Point Tribes assets to the folder containing ' + miss + '.'}`, true);
      } else if (!item.warning) {
        say('Switch cameras (1–6) or select an event to inspect.');
      }
    });
  } else {
    setLoading(null);
  }
  say(item.warning || (has3d ? (StudioBackend.isWeb ? 'Loading 3D map assets… Switch cameras (1–6) or select an event.' : 'Switch cameras (1–6) or select an event to mark & export a clip.') : item.route.length ? 'Select an event to mark a clip.' : 'No player positions in this recording.' + (StudioBackend.isWeb ? '' : ' Use Play in Tribes for the game view.')), !!item.warning);
}

function draw2D(targetCtx = ctx, w = null, h = null, item = demo, atSec = position) {
  const isLive = targetCtx === ctx && w === null && h === null;
  let drawW = w ?? canvas.width;
  let drawH = h ?? canvas.height;
  let dpr = 1;
  if (isLive) {
    dpr = Math.min(window.devicePixelRatio || 1, 2);
    const cw = Math.max(320, Math.round(canvas.clientWidth || 960));
    const ch = Math.max(200, Math.round(canvas.clientHeight || 460));
    const bw = Math.round(cw * dpr), bh = Math.round(ch * dpr);
    if (canvas.width !== bw || canvas.height !== bh) { canvas.width = bw; canvas.height = bh; }
    targetCtx.setTransform(dpr, 0, 0, dpr, 0, 0);
    drawW = cw; drawH = ch;
  }
  if (window.Heatmap2D) {
    Heatmap2D.render(targetCtx, drawW, drawH, item, atSec, {
      mapStyle: el('mapStyle')?.value || 'both',
      colorMode: el('mapColor')?.value || 'team',
      focusTarget: el('focusPlayer')?.value || '-1',
      teamFilter: el('mapTeam')?.value || 'all',
      showLabels: el('showNames')?.checked !== false && el('showLabels')?.checked !== false,
      dpr
    });
    return;
  }
  targetCtx.fillStyle = '#101819'; targetCtx.fillRect(0, 0, drawW, drawH);
}

// A recording that changes map loads the map of the mission at t; the loading bar closes when it is in.
let missionLoad = null;
function syncMap(item, t) {
  const load = renderer3d.syncMission(item, t);
  if (load && load !== missionLoad) {
    missionLoad = load;
    load.finally(() => { if (missionLoad === load) setLoading(null); });
  }
  return load;
}
function renderCurrentView() {
  if (usingVideo()) return;
  if (isRoute2D()) draw2D();
  else {
    if (!exporting) syncMap(demo, position); // an export loads its own frames' maps
    renderer3d.render(demo, position);
  }
}

const recorderOf = item => (item.info?.recorder || '').trim().toLowerCase();
// The player the bar follows: the Focus pick on the open recording, else the recorder.
function barPlayer(item) {
  const v = item === demo ? el('focusPlayer').value : '';
  return v.startsWith('name:') ? v.slice(5) : recorderOf(item);
}
// That player's kills, deaths and midairs (they killed, died or landed it), in time order.
function ownEvents(item, who) {
  const isRec = who === recorderOf(item), marks = item.marks || [];
  const named = (m, i) => {
    if (!m.who) return i === 0 && isRec && m.pov; // an index from before marks named their players
    const n = (m.who[i] || '').trim().toLowerCase();
    return n === who || (isRec && n === 'you');
  };
  const own = marks.filter(m => (m.kind === 'Kill' || m.kind === 'Death' || m.kind === 'Midair') && named(m, 0));
  // Only the recorder gets a Death mark for every death; someone else killed by another player has just the kill.
  const deaths = own.filter(m => m.kind === 'Death');
  const killedBy = marks.filter(m => (m.kind === 'Kill' || m.kind === 'TeamKill') && named(m, 1) &&
    !deaths.some(d => Math.abs(d.ms - m.ms) <= 1000)).map(m => ({ ...m, kind: 'Death' }));
  return own.concat(killedBy).sort((a, b) => a.ms - b.ms);
}
// Timeline events: every capture and round, and the followed player's kills, deaths and midairs. A recorder
// with fewer than 3 of those (an observer) keeps the OpenTribes rule instead: every midair and kill.
function barEvents(item) {
  const who = barPlayer(item);
  if (item._bar?.who === who) return item._bar.list;
  const marks = item.marks || [], own = ownEvents(item, who), strict = who !== recorderOf(item) || own.length >= 3;
  const list = strict
    ? marks.filter(m => m.kind === 'Capture' || m.kind === 'Round').concat(own).sort((a, b) => a.ms - b.ms)
    : marks.filter(m => m.kind === 'Capture' || m.kind === 'Round' || m.kind === 'Midair' || m.kind === 'Kill');
  item._bar = { who, own, list };
  return list;
}
// Where a recording that spans several maps loads the next one: each mission after the first.
const mapChanges = item => (item?.info?.missions || []).slice(1)
  .map(m => ({ ms: m.ms, kind: 'Map', text: m.name + (m.type ? ' (' + m.type + ')' : '') }));
const MAP_COLOR = '#ff00ff';
const TEAM_COLORS = ['#ff5638', '#38e0ff', '#c47cff', '#ffd23a', '#7cff8a', '#ff7cc8', '#b0b0b0', '#ffffff'];
const BAR_INSET = 8; // the range thumb's half width: event x matches the playhead at both ends
function barX(ms, dur, w) { return BAR_INSET + (ms / dur) * (w - 2 * BAR_INSET); }
function eventTag(item, m) {
  if (m.kind !== 'Capture' && m.kind !== 'Round') return m.kind.toUpperCase();
  const team = item.scene?.teamNames?.[m.team], what = m.kind === 'Round' ? 'WIN' : / destroyed /.test(m.text) ? 'DESTROY' : 'CAP';
  return team ? team.toUpperCase() + ' ' + what : what;
}
// "BE", "DS" for two-word team names, else the first four letters.
function teamTag(name) {
  const words = (name || '').trim().split(/\s+/).filter(Boolean);
  return (words.length > 1 ? words.map(w => w[0]).join('') : (words[0] || '?').slice(0, 4)).toUpperCase();
}
// The OpenTribes bar counters up to the playhead: team captures (or round wins), then kills and deaths.
function barCounts(item, ms) {
  const ev = barEvents(item).filter(m => m.ms <= ms), names = item.scene?.teamNames || [];
  const score = kind => names.map((n, t) => [t, ev.filter(m => m.kind === kind && m.team === t).length]);
  const rounds = barEvents(item).some(m => m.kind === 'Round');
  // A deathmatch (the mission playing at ms) or a single team scores neither captures nor rounds: only K and D
  const missions = item.info?.missions || [];
  const mission = missions.filter(m => m.ms <= ms).pop() || missions[0]; // before the first: that one
  const anyTeamEvent = barEvents(item).some(m => m.kind === 'Capture' || m.kind === 'Round');
  const dm = /^DM|Duel/i.test(mission?.type || '') || names.length <= 1 || (names.length > 4 && !anyTeamEvent);
  const parts = dm ? [] : score(rounds ? 'Round' : 'Capture').map(([t, n]) => teamTag(names[t]) + ':' + n);
  // K and D are the followed player's own, whatever the bar shows
  barEvents(item);
  const own = kind => item._bar.own.filter(m => m.kind === kind && m.ms <= ms).length;
  parts.push('K:' + own('Kill'), 'D:' + own('Death'));
  return parts.join(' ');
}
function drawTimelineTicks(item) {
  const c = el('timelineTicks');
  if (!c) return;
  const dpr = window.devicePixelRatio || 1;
  c.width = Math.max(1, Math.round(c.clientWidth * dpr)); c.height = Math.round(c.clientHeight * dpr);
  const g = c.getContext('2d');
  g.setTransform(dpr, 0, 0, dpr, 0, 0);
  const w = c.clientWidth, h = c.clientHeight;
  g.clearRect(0, 0, w, h);
  if (!item || !item.duration) return;
  const dur = Math.max(1, item.duration), events = barEvents(item);
  const prio = { Midair: 3, Kill: 2, Death: 1 }, cols = new Map();
  for (const m of events) {
    if (m.kind === 'Capture') continue;
    const x = Math.round(barX(m.ms, dur, w));
    if ((prio[m.kind] || 0) > (prio[cols.get(x)] || 0)) cols.set(x, m.kind);
  }
  for (const [x, kind] of cols) {
    if (kind === 'Midair') { g.fillStyle = '#ffdc40'; g.fillRect(x - 1, 0, 2, h); }
    else if (kind === 'Kill') { g.fillStyle = '#60e084'; g.fillRect(x - 1, 3, 2, h - 3); }
    else { g.fillStyle = '#cc7084'; g.fillRect(x - 1, 6, 2, h - 6); }
  }
  for (const m of events) {
    if (m.kind !== 'Capture' && m.kind !== 'Round') continue;
    const x = Math.round(barX(m.ms, dur, w));
    g.fillStyle = TEAM_COLORS[m.team] || '#c47cff'; g.fillRect(x - 1, 0, 3, h);
    // Captures carry a white cap at the top, round wins a white foot at the bottom.
    g.fillStyle = '#fff'; g.fillRect(x - 1, m.kind === 'Round' ? h - 2 : 0, 3, 2);
  }
  g.fillStyle = MAP_COLOR; // map changes on top of everything
  for (const m of mapChanges(item)) g.fillRect(Math.round(barX(m.ms, dur, w)) - 1, 0, 3, h);
}
// Hover text over a timeline: the time under the pointer and the nearest bar event, as in OpenTribes.
function timelineHover(range) {
  const tip = document.createElement('div'); tip.className = 'timeline-tip'; tip.hidden = true;
  range.parentElement.append(tip);
  const zone = range.parentElement.classList.contains('timeline-wrap') ? range.parentElement : range;
  zone.addEventListener('mousemove', e => {
    if (!demo || !demo.duration) { tip.hidden = true; return; }
    const r = range.getBoundingClientRect(), dur = demo.duration;
    const ms = Math.max(0, Math.min(1, (e.clientX - r.left - BAR_INSET) / (r.width - 2 * BAR_INSET))) * dur;
    // Captures win within 3 px, map changes within 6 (a cap often ends the map): their lines are drawn over the ticks.
    const capBias = 3 * dur / (r.width - 2 * BAR_INSET);
    let best = null, bestD = Math.max(1500, dur * 0.015);
    for (const m of mapChanges(demo).concat(barEvents(demo))) {
      const d = Math.abs(m.ms - ms) - (m.kind === 'Map' ? 2 * capBias : m.kind === 'Capture' || m.kind === 'Round' ? capBias : 0);
      if (d <= bestD) { best = m; bestD = d; }
    }
    tip.textContent = clock(ms / 1000) + (best ? ' | ' + eventTag(demo, best) + ': ' + best.text : '');
    tip.hidden = false;
    const p = range.parentElement.getBoundingClientRect(), half = tip.offsetWidth / 2;
    tip.style.left = Math.max(0, Math.min(p.width - tip.offsetWidth, e.clientX - p.left - half)) + 'px';
  });
  zone.addEventListener('mouseleave', () => { tip.hidden = true; });
}
timelineHover(el('time')); timelineHover(el('fsTime'));
window.addEventListener('resize', () => drawTimelineTicks(demo));

function update(t) {
  position = Math.max(0, Math.min(demo.duration / 1000, t));
  el('clock').value = clock(position) + ' / ' + clock(demo.duration / 1000);
  el('barCounts').value = barCounts(demo, position * 1000);
  el('time').value = position;
  if (document.fullscreenElement) syncFsBar();
  renderCurrentView();
}
function syncFsBar() {
  el('fsPlay').textContent = playing ? 'Pause' : 'Play';
  if (!demo) return;
  el('fsTime').max = demo.duration / 1000; el('fsTime').value = position;
  el('fsClock').value = el('clock').value;
  el('fsCounts').value = el('barCounts').value;
}
function seek(t) {
  audio.stopAll();
  update(t);
  if (demo?.url && video.readyState && Number.isFinite(video.duration))
    video.currentTime = Math.max(0, Math.min(video.duration, position + demo.offset));
}
function frame(now) {
  const dt = last ? (now - last) / 1000 : 0;
  let needRedraw = false;
  if (demo && !usingVideo() && !isRoute2D() && renderer3d.stepFreeCam(dt)) needRedraw = true;
  if (playing && demo) {
    const prevPos = position;
    const spd = Number(el('speed').value);
    if (usingVideo()) update(video.currentTime - demo.offset);
    else {
      update(position + dt * spd);
      audio.step(demo, prevPos, position, renderer3d.lastCam, spd);
      audio.updateLoops(demo, renderer3d.lastCam, renderer3d.lastMovers, !isRoute2D(), spd);
    }
    if (position >= demo.duration / 1000 || (usingVideo() && video.ended)) pause();
    needRedraw = false;
  }
  if (needRedraw) renderCurrentView();
  last = now;
  requestAnimationFrame(frame);
}

renderer3d.onCameraMoved = () => { if (demo && !usingVideo() && !isRoute2D()) renderer3d.render(demo, position); };
renderer3d.onSeek = t => { if (demo) seek(t); };
renderer3d.onModeChanged = nextMode => {
  el('camMode').value = nextMode;
  mediaView();
};

function setCamMode(mode) {
  if (!demo) return;
  el('camMode').value = mode;
  preferVideo = false;
  if (mode !== 'route2d') renderer3d.setMode(mode);
  mediaView();
}

el('camMode').onchange = () => setCamMode(el('camMode').value);
el('focusPlayer').onchange = () => {
  const val = el('focusPlayer').value || '-1';
  if (val.startsWith('name:')) {
    renderer3d.focusTarget = val;
    renderer3d.focusClient = -1;
  } else {
    renderer3d.focusTarget = '';
    renderer3d.focusClient = Number(val);
  }
  // Picking a specific player while in Recorded or Free Cam jumps straight to their 1st Person view.
  if (val !== '-1' && (el('camMode').value === 'recorded' || el('camMode').value === 'free')) {
    setCamMode('first');
  } else {
    renderCurrentView();
  }
  if (demo) { // the bar and K/D follow the Focus player
    drawTimelineTicks(demo); el('barCounts').value = el('fsCounts').value = barCounts(demo, position * 1000);
    if (el('kind').value === 'Highlights') events();
  }
  if (val.startsWith('name:') && demo && !isRoute2D()) {
    const want = val.slice(5);
    const curName = (renderer3d.lastCam?.focus?.name || '').trim().toLowerCase();
    if (curName !== want) {
      const ms = position * 1000;
      let nearest = null, bestDist = Infinity;
      for (const a of demo.scene?.actors || []) {
        if (a.kind !== 'Player' || (a.name || '').trim().toLowerCase() !== want || !a.samples?.length) continue;
        const t0 = a.samples[0][0], t1 = a.samples[a.samples.length - 1][0];
        const d = ms < t0 ? t0 - ms : ms > t1 ? ms - t1 : 0;
        if (d < bestDist) { bestDist = d; nearest = ms < t0 ? t0 : t1; }
      }
      const label = el('focusPlayer').selectedOptions[0]?.textContent || want;
      if (nearest !== null) say(`${label} is out of recording scope at ${clock(position)} (nearest visible at ${clock(nearest / 1000)}).`);
    }
  }
};
el('mapStyle').onchange = () => { if (isRoute2D()) renderCurrentView(); };
el('mapColor').onchange = () => { if (isRoute2D()) renderCurrentView(); };
el('mapTeam').onchange = () => { if (isRoute2D()) renderCurrentView(); };
el('fov').oninput = () => { renderer3d.fov = Number(el('fov').value); renderCurrentView(); };
el('resetCam').onclick = () => { if (!demo) return; renderer3d.resetCamera(demo); renderCurrentView(); };
el('showHud').onchange = () => {
  renderer3d.showHud = el('showHud').checked;
  if (!renderer3d.showHud && renderer3d.editHud) setEditHudMode(false);
  renderCurrentView();
};
el('showLabels').onchange = () => { renderer3d.showLabels = el('showLabels').checked; renderCurrentView(); };
if (el('showNames')) {
  try {
    const savedNames = localStorage.getItem('t1studio.showNames');
    if (savedNames === '0') { el('showNames').checked = false; renderer3d.showNames = false; }
  } catch {}
  el('showNames').onchange = () => {
    renderer3d.showNames = el('showNames').checked;
    try { localStorage.setItem('t1studio.showNames', renderer3d.showNames ? '1' : '0'); } catch {}
    renderCurrentView();
  };
}
el('showTrails').onchange = () => { renderer3d.showTrails = el('showTrails').checked; renderCurrentView(); };
el('showProjectiles').onchange = () => { renderer3d.showProjectiles = el('showProjectiles').checked; renderCurrentView(); };
// Kill popup: a server centre print for each kill of the bar's followed player (Focus pick, else the recorder), in the
// wording of the KillPop client module, sent centred: remoteCP(2048, "<JC><F2>You <F1>killed <F2>name", 3). Name tags are dropped.
function killPrints(item) {
  barEvents(item);
  return item._bar.prints ??= item._bar.own.filter(m => m.kind === 'Kill')
    .map(m => ({ ms: m.ms, kind: 'CP', timeout: 3, text: '<JC><F2>You <F1>killed <F2>' + (m.who?.[1] || '').replace(/[<>]/g, '') }));
}
el('showKills').onchange = () => {
  renderer3d.prints = el('showKills').checked ? killPrints : null;
  renderCurrentView();
};

// Customizable Tribes 1 HUD layout (drag & drop + per-panel hide, saved in localStorage)
function saveHudLayout() {
  try { localStorage.setItem('t1studio.hudLayout', JSON.stringify(renderer3d.hudLayout || {})); } catch {}
}
try {
  const savedHud = JSON.parse(localStorage.getItem('t1studio.hudLayout') || '{}');
  if (savedHud && typeof savedHud === 'object') renderer3d.hudLayout = savedHud;
} catch {}
renderer3d.onHudLayoutChanged = saveHudLayout;
function setEditHudMode(on) {
  if (on && !renderer3d.showHud) {
    renderer3d.showHud = true;
    el('showHud').checked = true;
  }
  renderer3d.editHud = !!on;
  document.body.classList.toggle('hud-editing', !!on);
  if (el('editHud')) {
    el('editHud').textContent = on ? 'Done HUD' : 'Edit HUD';
    el('editHud').setAttribute('aria-pressed', String(!!on));
  }
  if (el('hudEditBar')) el('hudEditBar').hidden = !on;
  if (!on) hudCanvas.style.cursor = '';
  renderCurrentView();
}
if (el('editHud')) el('editHud').onclick = () => setEditHudMode(!renderer3d.editHud);
if (el('hudDone')) el('hudDone').onclick = () => setEditHudMode(false);
if (el('hudShowAll')) el('hudShowAll').onclick = () => {
  for (const id of Object.keys(renderer3d.hudLayout)) {
    if (renderer3d.hudLayout[id]) renderer3d.hudLayout[id].hidden = false;
  }
  saveHudLayout();
  renderCurrentView();
};
if (el('hudReset')) el('hudReset').onclick = () => {
  renderer3d.hudLayout = {};
  saveHudLayout();
  renderCurrentView();
};
el('toggleSource').onclick = () => {
  if (!demo?.url) return;
  pause();
  preferVideo = !preferVideo;
  mediaView();
};
el('exportSource').onchange = updateExportControls;

el('play').onclick = async () => {
  if (playing) return pause();
  try {
    if (position >= demo.duration / 1000) seek(0);
    if (usingVideo()) { video.playbackRate = Number(el('speed').value); await video.play(); }
    else if (audio.unlock()) { audio.preloadDemo(demo); }
    playing = true; renderer3d.isPlaying = true; renderer3d.playbackSpeed = Number(el('speed').value) || 1; el('play').textContent = 'Pause'; el('fsPlay').textContent = 'Pause'; last = performance.now(); renderCurrentView();
  } catch (e) { say(e.message, true); }
};
el('mute').onclick = () => {
  audio.setMuted(!audio.muted);
  video.muted = audio.muted;
  el('mute').textContent = audio.muted ? 'Unmute' : 'Mute';
};
el('volume').oninput = () => {
  const v = Number(el('volume').value);
  audio.setVolume(v);
  video.volume = v;
  if (v > 0 && audio.muted) { audio.setMuted(false); video.muted = false; el('mute').textContent = 'Mute'; }
};
el('back').onclick = () => seek(position - 5);
el('forward').onclick = () => seek(position + 5);
el('time').oninput = () => seek(Number(el('time').value));
el('speed').onchange = () => { video.playbackRate = Number(el('speed').value); renderer3d.playbackSpeed = Number(el('speed').value) || 1; renderCurrentView(); };
el('offset').onchange = () => { demo.offset = Number(el('offset').value) || 0; seek(position); };
el('markIn').onclick = () => el('from').value = position.toFixed(2);
el('markOut').onclick = () => el('to').value = position.toFixed(2);
el('add').onclick = () => el('files').click();
el('files').onchange = e => { importFiles(e.target.files); e.target.value = ''; };
el('search').oninput = el('kind').onchange = () => { shown = 120; events(); };
ondragover = e => { e.preventDefault(); document.body.classList.add('drag'); };
ondragleave = () => document.body.classList.remove('drag');
ondrop = e => { e.preventDefault(); document.body.classList.remove('drag'); importFiles(e.dataTransfer.files); };

// Collapsible recordings/events panel (B) — remembered across visits
function setPanelCollapsed(collapsed) {
  document.body.classList.toggle('panel-collapsed', collapsed);
  el('toggleSidebar').textContent = collapsed ? '▶ Panel' : '◀ Panel';
  el('toggleSidebar').setAttribute('aria-expanded', String(!collapsed));
  try { localStorage.setItem('t1studio.panelCollapsed', collapsed ? '1' : '0'); } catch {}
}
el('toggleSidebar').onclick = () => setPanelCollapsed(!document.body.classList.contains('panel-collapsed'));
try { setPanelCollapsed(localStorage.getItem('t1studio.panelCollapsed') === '1'); } catch {}

const screenBox = document.querySelector('.screen');
// Theater view (T): expands playback viewport while keeping all camera, HUD, and transport controls visible
let panelBeforeTheater = null;
function setTheaterMode(on, fromInit = false) {
  const was = document.body.classList.contains('theater');
  document.body.classList.toggle('theater', on);
  if (el('theater')) {
    el('theater').textContent = on ? 'Standard' : 'Theater';
    el('theater').setAttribute('aria-pressed', String(on));
  }
  if (!fromInit && on !== was) {
    if (on) {
      panelBeforeTheater = document.body.classList.contains('panel-collapsed');
      setPanelCollapsed(true);
    } else if (panelBeforeTheater !== null) {
      setPanelCollapsed(panelBeforeTheater);
      panelBeforeTheater = null;
    }
    screenBox.style.height = '';
  } else if (fromInit && on) {
    setPanelCollapsed(true);
  }
  try { localStorage.setItem('t1studio.theater', on ? '1' : '0'); } catch {}
  drawTimelineTicks(demo);
  renderCurrentView();
}

// Fullscreen playback (F / Esc) with an auto-hiding transport bar
if (el('theater')) {
  el('theater').onclick = () => setTheaterMode(!document.body.classList.contains('theater'));
  try { if (localStorage.getItem('t1studio.theater') === '1') setTheaterMode(true, true); } catch {}
}
let idleTimer = 0;
function toggleFullscreen() {
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  else screenBox.requestFullscreen().catch(e => say('Fullscreen is not available: ' + e.message, true));
}
function wakeFsBar() {
  screenBox.classList.remove('idle');
  clearTimeout(idleTimer);
  if (document.fullscreenElement) idleTimer = setTimeout(() => screenBox.classList.add('idle'), 2500);
}
document.addEventListener('fullscreenchange', () => {
  const fs = !!document.fullscreenElement;
  el('fullscreen').textContent = fs ? 'Exit fullscreen' : 'Fullscreen';
  if (fs) { syncFsBar(); hudCanvas.focus({ preventScroll: true }); }
  wakeFsBar();
  renderCurrentView();
});
screenBox.addEventListener('pointermove', wakeFsBar);
el('fullscreen').onclick = toggleFullscreen;
el('fsExit').onclick = toggleFullscreen;
el('fsPlay').onclick = () => el('play').click();
el('fsBack').onclick = () => el('back').click();
el('fsForward').onclick = () => el('forward').click();
el('fsTime').oninput = () => { if (demo) seek(Number(el('fsTime').value)); };
// The stat sheet opens in its own tab; the page is self-contained HTML built by the indexer.
el('statsPage').onclick = () => {
  if (!demo?.info?.statsHtml) return;
  const html = demo.info.statsHtml.replace('<title>Demo Stats</title>', '<title>' + demo.file.name.replace(/[<&]/g, '') + ' · Stats</title>');
  window.open(URL.createObjectURL(new Blob([html], { type: 'text/html' })), '_blank');
};
// Redraw at the new size whenever the viewport box changes (panel animation, fullscreen, window resize)
new ResizeObserver(() => { if (demo && !usingVideo()) renderCurrentView(); }).observe(screenBox);

// Keyboard shortcuts for camera switching and transport
document.addEventListener('keydown', e => {
  const tag = e.target?.tagName;
  if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
  if (e.key.toLowerCase() === 'b' && !e.ctrlKey && !e.metaKey && !(renderer3d.mode === 'free' && e.target === hudCanvas)) { e.preventDefault(); el('toggleSidebar').click(); return; }
  if (e.key.toLowerCase() === 't' && !e.ctrlKey && !e.metaKey && !(renderer3d.mode === 'free' && e.target === hudCanvas)) { e.preventDefault(); setTheaterMode(!document.body.classList.contains('theater')); return; }
  if (document.fullscreenElement) {
    if (e.key === 'Escape') { document.exitFullscreen().catch(() => {}); return; }
    wakeFsBar();
  } else if (e.key === 'Escape' && renderer3d.editHud) {
    setEditHudMode(false);
    return;
  }
  if (!demo) return;
  const inFreeViewport = renderer3d.mode === 'free' && e.target === hudCanvas;
  const map = { '1': 'recorded', '2': 'third', '3': 'first', '4': 'free', '5': 'overview', '6': 'route2d' };
  if (map[e.key]) { e.preventDefault(); setCamMode(map[e.key]); return; }
  if (e.key.toLowerCase() === 'c' && !inFreeViewport) {
    const order = ['recorded', 'third', 'first', 'free', 'overview', 'route2d'];
    const idx = (order.indexOf(el('camMode').value) + 1) % order.length;
    e.preventDefault(); setCamMode(order[idx]); return;
  }
  if (e.key === ' ' && !inFreeViewport) { e.preventDefault(); el('play').click(); return; }
  if (e.key.toLowerCase() === 'f' && !e.ctrlKey && !e.metaKey) { e.preventDefault(); toggleFullscreen(); return; }
  if (e.key.toLowerCase() === 'j' && !e.ctrlKey && !e.metaKey && !inFreeViewport) {
    const os = renderer3d.lastCam?.outOfScope;
    const jms = os ? (os.nextMs >= 0 ? os.nextMs : os.prevMs) : -1;
    if (jms >= 0) { e.preventDefault(); seek(jms / 1000); return; }
  }
  if (e.key.toLowerCase() === 'm' && !inFreeViewport) { e.preventDefault(); el('mute').click(); return; }
  if (e.key.toLowerCase() === 'h' && !inFreeViewport) { e.preventDefault(); renderer3d.showHud = !renderer3d.showHud; el('showHud').checked = renderer3d.showHud; renderCurrentView(); return; }
  if (e.key === '[' && !e.ctrlKey) { el('from').value = position.toFixed(2); return; }
  if (e.key === ']' && !e.ctrlKey) { el('to').value = position.toFixed(2); return; }
  if (!inFreeViewport && e.key === 'ArrowLeft') { e.preventDefault(); seek(position - 5); }
  if (!inFreeViewport && e.key === 'ArrowRight') { e.preventDefault(); seek(position + 5); }
});

function attach(blob, item) {
  if (item.url) URL.revokeObjectURL(item.url);
  item.blob = blob; item.url = URL.createObjectURL(blob); item.offset = 0;
  if (demo === item) {
    pause(); preferVideo = true; el('offset').value = 0; el('exportSource').value = 'video';
    mediaView();
    say('Video attached. Set the time offset if the capture and the demo start at different times.');
  }
}
video.onloadedmetadata = () => { if (demo?.url) seek(position); };
video.onerror = () => { if (demo?.url) say('The browser cannot play this capture. Use an MP4 with H.264 video.', true); };
el('attach').onclick = () => el('media').click();
el('media').onchange = e => { if (e.target.files[0]) attach(e.target.files[0], demo); e.target.value = ''; };
el('native').onclick = async () => {
  try {
    const at = position;
    // With the kill popup on, Tribes gets the same prints in the recording it plays.
    const prints = el('showKills').checked ? killPrints(demo).map(p => [p.ms, p.kind, p.text, p.timeout]) : [];
    await post('native?at=' + at, demo.file, prints.length ? { 'X-Prints': encodeURIComponent(JSON.stringify(prints)) } : {});
    say(at > 0 ? 'Tribes is advancing to ' + clock(at) + '.' : 'Native playback started. Close Tribes when you finish.');
  } catch (e) { say(e.message, true); }
};

// One .rec per map: <recording>-<n>-<map>.rec. A file covers the missions that start inside it; it takes the first one's name.
el('cutMaps').onclick = async () => {
  const item = demo, missions = item.info?.missions || [];
  el('cutMaps').disabled = true;
  say('Cutting ' + item.file.name + ' by map…');
  try {
    const buf = await StudioBackend.cutByMap(item.file, missions.map(m => m.ms));
    const dv = new DataView(buf), maps = [];
    for (let at = 4, n = dv.getUint32(0, true); maps.length < n; ) {
      const length = dv.getUint32(at + 4, true);
      maps.push({ start: dv.getUint32(at, true), bytes: new Uint8Array(buf, at + 8, length) });
      at += 8 + length;
    }
    const base = item.file.name.replace(/\.rec$/i, '');
    for (let i = 0; i < maps.length; i++) {
      const end = maps[i + 1]?.start ?? Infinity;
      const m = missions.find(m => m.ms >= maps[i].start && m.ms < end) || missions.filter(m => m.ms <= maps[i].start).pop();
      const name = (m?.name || 'map').replace(/[^\w.-]+/g, '_');
      download(new Blob([maps[i].bytes], { type: 'application/octet-stream' }), `${base}-${i + 1}-${name}.rec`);
      await new Promise(r => setTimeout(r, 300)); // one download at a time, so the browser keeps them all
    }
    say('Downloaded ' + maps.length + ' recordings, one per map.');
  } catch (e) { say(e.message, true); }
  finally { el('cutMaps').disabled = false; }
};

el('saveChat').onclick = () => {
  download(new Blob([chatText(demo)], { type: 'text/plain;charset=utf-8' }), demo.file.name.replace(/\.rec$/i, '') + '-chat.txt');
};

function download(blob, name) {
  const a = document.createElement('a'); const url = URL.createObjectURL(blob);
  a.href = url; a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(url), 30000);
}

function showCuts() {
  const box = el('clips'); box.replaceChildren();
  el('saveList').disabled = !cuts.length;
  updateExportControls();
  for (const cut of cuts) {
    const row = document.createElement('div'); row.className = 'strip'; box.append(row);
    button(row, cut.name + ' · ' + clock(cut.start) + ' – ' + clock(cut.end), () => {
      const item = library.find(d => d.file.name === cut.name && d.file.size === cut.size && d.file.lastModified === cut.modified);
      if (!item) return say('Open the original recording: ' + cut.name, true);
      if (recorder && item !== demo) return say('Stop the capture first.', true);
      select(item); el('from').value = cut.start; el('to').value = cut.end; seek(cut.start);
    });
    button(row, 'Remove', () => { cuts.splice(cuts.indexOf(cut), 1); showCuts(); });
  }
}
function keep(c) {
  for (let i = cuts.length - 1; i >= 0; i--) {
    const old = cuts[i];
    if (old.name === c.name && old.size === c.size && old.modified === c.modified && old.start <= c.end && old.end >= c.start) {
      c.start = Math.min(c.start, old.start); c.end = Math.max(c.end, old.end); cuts.splice(i, 1);
    }
  }
  cuts.push(c); cuts.sort((a, b) => a.name.localeCompare(b.name) || a.start - b.start);
}
el('keep').onclick = () => {
  const start = el('from').valueAsNumber, end = el('to').valueAsNumber;
  if (!Number.isFinite(start + end) || start < 0 || end <= start || end > demo.duration / 1000 + .001) return say('Select a range inside the demo.', true);
  keep({ name: demo.file.name, size: demo.file.size, modified: demo.file.lastModified, start, end });
  showCuts(); say('Clip added to the cut list.');
};
el('saveList').onclick = () => download(new Blob([JSON.stringify({ version: 1, cuts }, null, 2)], { type: 'application/json' }), 't1-cut-list.json');
el('openList').onclick = () => el('cutFile').click();
el('cutFile').onchange = async e => {
  try {
    const file = e.target.files[0]; if (!file) return;
    if (file.size > 2000000) throw Error('Cut list is too large.');
    const list = JSON.parse(await file.text());
    if (list.version !== 1 || !Array.isArray(list.cuts) || list.cuts.length > 5000 || !list.cuts.every(c => c &&
      typeof c.name === 'string' && Number.isSafeInteger(c.size) && Number.isSafeInteger(c.modified) &&
      Number.isFinite(c.start) && Number.isFinite(c.end) && c.start >= 0 && c.end > c.start)) throw Error('Invalid cut list.');
    list.cuts.forEach(keep); showCuts(); say('Cut list loaded. Open its original recordings to review the clips.');
  } catch (err) { say(err.message, true); } finally { e.target.value = ''; }
};

el('capture').onclick = async () => {
  if (recorder) { recorder.stop(); return; }
  const item = demo; let stream;
  try {
    stream = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: true, systemAudio: 'include' });
    const mime = ['video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm'].find(type => MediaRecorder.isTypeSupported(type));
    if (!mime) throw Error('Use a browser with WebM capture support.');
    const chunks = []; const r = new MediaRecorder(stream, { mimeType: mime }); recorder = r; el('capture').textContent = 'Stop capture';
    r.ondataavailable = e => { if (e.data.size) chunks.push(e.data); };
    r.onstop = async () => {
      stream.getTracks().forEach(t => t.stop()); el('capture').disabled = true; say('Preparing the capture for seeking…');
      let blob = new Blob(chunks, { type: r.mimeType });
      try { blob = await (await post('finalize', blob)).blob(); attach(blob, item); }
      catch (e) { say('Saved the raw capture. ' + e.message, true); }
      finally { download(blob, item.file.name + '.webm'); recorder = null; el('capture').textContent = 'Record window'; el('capture').disabled = false; }
    };
    stream.getVideoTracks()[0].onended = () => { if (r.state !== 'inactive') r.stop(); };
    r.start(1000); say(stream.getAudioTracks().length ? 'Recording video and shared audio.' : 'Recording video only. The selected source has no shared audio.', !stream.getAudioTracks().length);
  } catch (e) { stream?.getTracks().forEach(t => t.stop()); recorder = null; el('capture').textContent = 'Record window'; say(e.message, true); }
};

// Direct 3D (or 2D route) offline frame-accurate MP4/MKV export (WebCodecs in browser, FFmpeg on desktop)
async function renderSegmentsToVideo(segments, format, filename) {
  const fps = Number(el('exportFps').value) || 30;
  const [w, h] = (el('exportRes').value || '1280x720').split('x').map(Number);
  const use2d = isRoute2D();
  pause();
  exporting = true; exportAborted = false;
  updateExportControls();

  if (StudioBackend.isWeb) {
    try {
      if (!window.WebVideoExporter) throw Error('Web video exporter failed to load.');
      say(`Preparing ${format.toUpperCase()} export (${w}×${h} @ ${fps} fps)…`);
      const res = await window.WebVideoExporter.exportSegments({
        segments,
        width: w,
        height: h,
        fps,
        format,
        frameReady: use2d ? null : syncMap,
        renderFrame: (canvas, ctx, item, t) => {
          if (use2d) {
            draw2D(ctx, w, h, item, t);
          } else {
            renderer3d.render(item, t, { w, h });
            renderer3d.compositeTo(canvas);
          }
        },
        audioEngine: audio,
        camFor: (item, sec) => {
          if (use2d) return null;
          renderer3d.render(item, sec, { w: 320, h: 180 });
          return { ...renderer3d.lastCam, movers: renderer3d.lastMovers };
        },
        isAborted: () => exportAborted,
        onStatus: msg => say(msg)
      });
      const finalName = res.actualExt && res.actualExt !== format
        ? filename.replace(/\.[^.]+$/, '') + '.' + res.actualExt
        : filename;
      download(res.blob, finalName);
      const mb = (res.blob.size / (1024 * 1024)).toFixed(2);
      say(`Exported ${finalName} (${res.frames} frames at ${fps} fps, ${mb} MB${res.hasAudio ? ', with 3D audio' : ''}).`);
    } catch (e) {
      say(e.message, true);
    } finally {
      exporting = false; exportAborted = false;
      updateExportControls();
      renderCurrentView();
    }
    return;
  }

  const offscreen = document.createElement('canvas');
  offscreen.width = w; offscreen.height = h;
  const offCtx = offscreen.getContext('2d');
  let renderId = null;
  try {
    const audioPayload = audio.muted ? { duration: 0, audioCues: [] } : audio.collectExportCues(segments, (item, sec) => {
      if (use2d) return null;
      renderer3d.render(item, sec, { w: 320, h: 180 });
      return { ...renderer3d.lastCam, movers: renderer3d.lastMovers };
    });
    const startRes = await (await fetch(`/api/render/start?format=${encodeURIComponent(format)}&fps=${fps}`, {
      method: 'POST',
      headers: { 'X-Studio-Key': key, 'Content-Type': 'application/json' },
      body: JSON.stringify(audioPayload)
    })).json();
    renderId = startRes.id;
    activeRenderId = renderId;
    updateExportControls();

    let totalFrames = 0;
    for (const seg of segments) totalFrames += Math.max(1, Math.round((seg.end - seg.start) * fps));
    let doneFrames = 0;
    let batch = [];
    const flushBatch = async () => {
      if (!batch.length) return;
      const body = new Blob(batch, { type: 'application/octet-stream' });
      batch = [];
      await post(`render/${renderId}/frames`, body);
    };

    for (const seg of segments) {
      const count = Math.max(1, Math.round((seg.end - seg.start) * fps));
      for (let i = 0; i < count; i++) {
        if (exportAborted) throw Error('Export cancelled.');
        const t = Math.min(seg.end, seg.start + i / fps);
        if (use2d) {
          draw2D(offCtx, w, h, seg.item, t);
        } else {
          await syncMap(seg.item, t);
          renderer3d.render(seg.item, t, { w, h });
          renderer3d.compositeTo(offscreen);
        }
        const jpg = await new Promise((resolve, reject) =>
          offscreen.toBlob(b => b ? resolve(b) : reject(Error('Canvas frame encode failed.')), 'image/jpeg', 0.92));
        batch.push(jpg);
        doneFrames++;
        if (batch.length >= 20) {
          await flushBatch();
          say(`Rendering ${format.toUpperCase()} (${Math.round(doneFrames * 100 / totalFrames)}%, ${doneFrames}/${totalFrames} frames)…`);
          await new Promise(r => setTimeout(r, 0));
        }
      }
    }
    if (exportAborted) throw Error('Export cancelled.');
    await flushBatch();
    say(`Encoding ${format.toUpperCase()}…`);
    const outRes = await post(`render/${renderId}/finish`);
    renderId = null;
    activeRenderId = null;
    download(await outRes.blob(), filename);
    say(`Exported ${filename} (${doneFrames} frames at ${fps} fps).`);
  } catch (e) {
    if (renderId) { post(`render/${renderId}/cancel`).catch(() => {}); }
    say(e.message, true);
  } finally {
    exporting = false; activeRenderId = null; exportAborted = false;
    updateExportControls();
    renderCurrentView();
  }
}

// Cut ranges out of the recordings themselves: one .rec per range.
async function exportRecs(segments) {
  exporting = true; updateExportControls(); say('Cutting the recording…');
  try {
    for (const { item, start, end } of segments) {
      const bytes = await StudioBackend.clip(item.file, Math.round(start * 1000), Math.round(end * 1000));
      download(new Blob([bytes], { type: 'application/octet-stream' }), `${item.file.name.replace(/\.rec$/i, '')}-${start.toFixed(2)}-${end.toFixed(2)}.rec`);
      await new Promise(r => setTimeout(r, 300)); // one download at a time, so the browser keeps them all
    }
    say(segments.length === 1 ? 'Downloaded the clip as a recording.' : `Downloaded ${segments.length} recordings, one per clip.`);
  } catch (e) { say(e.message, true); }
  finally { exporting = false; updateExportControls(); }
}

el('format').addEventListener('change', updateExportControls);
el('cancelExport').onclick = () => { exportAborted = true; say('Cancelling export…'); };

el('export').onclick = async () => {
  const item = demo, format = el('format').value.toLowerCase(), a = el('from').valueAsNumber, b = el('to').valueAsNumber;
  if (!Number.isFinite(a + b) || a < 0 || b <= a || b > item.duration / 1000 + .001)
    return say('Select a valid time range inside the demo.', true);
  if (format === 'rec') return exportRecs([{ item, start: a, end: b }]);

  if (StudioBackend.isWeb || el('exportSource').value === '3d') {
    const outName = item.file.name.replace(/\.rec$/i, '') + '-' + el('camMode').value + '-' + a.toFixed(2) + '-' + b.toFixed(2) + '.' + format;
    await renderSegmentsToVideo([{ item, start: a, end: b }], format, outName);
    return;
  }

  if (!item.blob || a + item.offset < 0 || (Number.isFinite(video.duration) && b + item.offset > video.duration + .001))
    return say('Select a range inside the recording and the capture.', true);
  exporting = true; updateExportControls(); say('Exporting clip…');
  try {
    const q = new URLSearchParams({ format, start: a + item.offset, end: b + item.offset });
    const res = await post('export?' + q, item.blob);
    download(await res.blob(), item.file.name.replace(/\.rec$/i, '') + '-' + a.toFixed(2) + '-' + b.toFixed(2) + '.' + format);
    say('Clip exported.');
  } catch (e) { say(e.message, true); } finally { exporting = false; updateExportControls(); }
};

el('exportReel').onclick = async () => {
  if (!cuts.length) return;
  const format = el('format').value.toLowerCase();
  const segments = [];
  for (const cut of cuts) {
    const item = library.find(d => d.file.name === cut.name && d.file.size === cut.size && d.file.lastModified === cut.modified);
    if (!item) return say('Open the original recording before exporting the cut list: ' + cut.name, true);
    segments.push({ item, start: cut.start, end: cut.end });
  }
  if (format === 'rec') return exportRecs(segments);
  await renderSegmentsToVideo(segments, format, 't1-highlight-reel.' + format);
};

let currentTribesRoot = '';
async function refreshAssetStatus() {
  try {
    const info = await StudioBackend.getAssetStatus();
    if (!info) return;
    const btn = el('tribesFolder');
    if (StudioBackend.isWeb) {
      if (info.hostedCount > 0 && info.localCount > 0) {
        btn.textContent = `Assets: ${info.label} + ${info.localCount} local`;
        btn.title = 'Stock Tribes assets are built in; click to add a local mod or custom map folder (.vol/.zip/.ted)';
      } else if (info.hostedCount > 0) {
        btn.textContent = 'Assets: ' + info.label;
        btn.title = 'Stock Tribes assets load automatically on demand; click to overlay a local mod or custom map folder';
      } else if (info.localCount > 0) {
        btn.textContent = `Assets: ${info.localCount} local`;
        btn.title = 'Loaded local Tribes archives in browser memory (click to add more)';
      } else {
        btn.textContent = 'Load Tribes folder…';
        btn.title = 'Select your local Tribes base\\ folder (.vol/.zip/.ted) — files stay in your browser and are never uploaded';
      }
      return;
    }
    currentTribesRoot = info.tribesRoot || '';
    if (info.hasAssets) {
      const folderName = currentTribesRoot.split(/[\\/]/).filter(Boolean).pop() || 'Tribes';
      btn.textContent = 'Assets: ' + folderName;
      btn.title = 'Loaded local Tribes assets from ' + currentTribesRoot + ' (click to change)';
    } else {
      btn.textContent = 'Set Tribes folder…';
      btn.title = 'Point to your local Tribes folder (containing base\\*.vol or *.zip) for real terrain, buildings, and models';
    }
  } catch {}
}
el('tribesFolder').onclick = async () => {
  if (StudioBackend.isWeb) {
    el('tribesFiles').click();
    return;
  }
  const next = prompt('Enter the path to your local Tribes installation folder (contains base\\*.vol or *.zip):', currentTribesRoot);
  if (!next || !next.trim()) return;
  try {
    const r = await fetch('/api/assets/tribes-root', {
      method: 'POST',
      headers: { 'X-Studio-Key': key, 'Content-Type': 'application/json' },
      body: JSON.stringify({ path: next.trim() })
    });
    if (!r.ok) throw Error(await r.text());
    await refreshAssetStatus();
    if (demo) await renderer3d.loadDemoAssets(demo, key, () => renderCurrentView());
    say('Loaded Tribes assets from ' + currentTribesRoot);
  } catch (e) { say(e.message, true); }
};
el('tribesFiles').onchange = async e => {
  const files = e.target.files;
  if (!files || !files.length) return;
  try {
    setLoading('Loading local Tribes archives…', 10);
    const count = await StudioBackend.registerLocalFiles(files, (done, total, name) => {
      if (name) {
        const msg = `Loading local assets (${done + 1}/${total}): ${name}`;
        say(msg);
        setLoading(msg, Math.round(((done + 1) / Math.max(1, total)) * 95));
      }
    });
    setLoading(null);
    await refreshAssetStatus();
    if (!count) {
      say('No Tribes .vol, .zip, or .ted archives found in that folder.', true);
    } else {
      if (demo) {
        await renderer3d.loadDemoAssets(demo, key, () => scheduleRender(), p => {
          if (p?.detail) setLoading(p.detail, p.pct);
        });
        setLoading(null);
      }
      say(`Loaded ${count} local Tribes archive${count === 1 ? '' : 's'} in browser memory.`);
    }
  } catch (err) { setLoading(null); say(err.message, true); } finally { e.target.value = ''; }
};

async function openLaunchFiles() {
  await StudioBackend.init();
  if (StudioBackend.isWeb) {
    document.body.classList.add('web-mode');
    await refreshAssetStatus();
    say('Drop a Tribes .rec file (1.11, 1.40/1.41 or Tribes XT server) to inspect, play in 3D, and export MP4/MKV clips — everything runs locally in your browser.');
    return;
  }
  await refreshAssetStatus();
  const headers = { 'X-Studio-Key': key };
  const response = await fetch('/api/opened', { headers });
  if (!response.ok) throw Error('Open the local address that the studio shows at startup.');
  for (const meta of await response.json()) {
    const r = await fetch('/api/opened/' + meta.id, { headers });
    if (!r.ok) throw Error('Cannot read ' + meta.name);
    importFiles([new File([await r.blob()], meta.name, { lastModified: meta.modified })]);
    await pending;
  }
}

window.addEventListener('resize', () => { if (demo && !usingVideo()) renderCurrentView(); });
renderer3d.render(null, 0);
requestAnimationFrame(frame);
openLaunchFiles().catch(e => say(e.message, true));
