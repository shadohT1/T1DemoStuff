'use strict';
// Web Audio 3D sound engine for T1 Demo Studio (live playback + spatial cue extraction for MP4/MKV export).
(function (global) {
  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));

  function cueStartIndex(sounds, ms) {
    let lo = 0, hi = sounds.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      if (sounds[mid][0] <= ms) lo = mid + 1;
      else hi = mid;
    }
    return lo;
  }

  // The engine's fade (SoundBuffer::commit3D, software 3D, the only mode its options leave on): none up to the
  // sound's min distance, then evenly in decibels to -100 dB at its max distance, where it stops.
  const fade = (dist, [min, max]) => dist >= max ? 0 : dist <= min ? 1 : 10 ** (-5 * (dist - min) / (max - min));
  const DEFAULT_RANGE = [30, 300]; // the engine's, for a sound profile that names none
  const rangeOf = (scene, fileId) => scene.soundRanges?.[fileId] || DEFAULT_RANGE;

  // range: the sound's [min, max] distances; max 0 is a sound that is not placed in the world (rain, menu sounds).
  function spatialize(cue, cam, range = DEFAULT_RANGE) {
    const kind = cue[2] | 0;
    const baseGain = cue[6] ?? 0.8;
    if (kind !== 1 || !cam?.pos || !range[1]) return { gain: baseGain, pan: 0 };
    // The game listens from the eye of the player it follows, in third person too, not from the chase camera.
    const ear = cam.ear || cam.pos;
    const dx = cue[3] - ear[0], dy = cue[4] - ear[1], dz = cue[5] - ear[2];
    const dist = Math.sqrt(dx * dx + dy * dy + dz * dz);
    const att = fade(dist, range);
    if (!att) return { gain: 0, pan: 0 };
    let pan = 0;
    if (dist > 1) {
      const yaw = cam.yaw || 0;
      const rx = Math.cos(yaw), ry = Math.sin(yaw);
      pan = clamp((dx * rx + dy * ry) / dist, -0.95, 0.95);
    }
    return { gain: baseGain * att, pan };
  }

  // Loudness and direction of a loop: it follows its ghost, and the viewed player's own is not placed.
  function mixLoop(follow, x, y, z, gain, range, cam, byGhost) {
    const p = follow >= 0 ? byGhost.get(follow) : null;
    if (p?.dead) return { gain: 0, pan: 0 };
    if (p && cam?.firstPerson && cam.focus && p.ghost === cam.focus.ghost) return { gain, pan: 0 };
    // A player's loops come from its weapon or pack; a vehicle or projectile's from itself.
    return spatialize([0, 0, 1, p ? p.x : x, p ? p.y : y, p ? p.z + (p.jetting === undefined ? 0 : 1.4) : z, gain], cam, range);
  }
  // A footstep's file depends on what is under it (cue[7]: its row in scene.footSounds), known once the map is loaded.
  function cueFile(scene, cue, surfaceAt) {
    const row = cue[7] === undefined ? null : scene.footSounds?.[cue[7]];
    const id = row && surfaceAt ? row[surfaceAt(scene, cue[0], cue[3], cue[4], cue[5])] ?? -1 : -1;
    return id >= 0 ? id : cue[1] | 0;
  }
  const INDOOR_WEATHER = 10 ** (-35 / 20); // Snowfall::setRendering: rain and snow drop 35 dB deep indoors
  const ghostMap = movers => new Map((movers || []).map(p => [p.ghost, p]));

  class ReplayAudioEngine {
    constructor(apiKey) {
      this.apiKey = apiKey;
      this.ctx = null;
      this.master = null;
      this.volume = 0.8;
      this.muted = false;
      this.buffers = new Map(); // soundName -> AudioBuffer | null
      this.pending = new Set();
      this.active = new Set();
      this._jetLoop = null;
      this.loadedCount = 0;
      this._voices = new Map(); // scene loop key -> { src, gain, pan }
      this._voiceDemo = null;
      this._late = [];          // one-shots that waited for their buffer to load
      this.sequenceName = null; // (shape, dtsSequence) -> sequence name, set from the 3D renderer
      this.surfaceAt = null;    // (scene, ms, x, y, z) -> surface type underfoot, set from the 3D renderer
      this.indoors = null;      // (scene, ms, x, y, z) -> deep inside a building, set from the 3D renderer
      this._t = 0;              // playback time (s) of the last step
    }

    // A shape thread run's sound: the run names a DTS sequence number, the shape's own list names it, and the
    // datablock's sound set gives that name's sound. Null until the shape has loaded.
    _shapeRunSound(scene, run) {
      const set = scene.shapeSoundSets?.[run[5] | 0];
      const name = set && this.sequenceName ? this.sequenceName(set.shape, run[4] | 0) : null;
      const i = name ? set.sequences.indexOf(name) : -1;
      if (i < 0 || set.files[i] < 0) return null;
      return { file: scene.soundFiles[set.files[i]], loop: !!set.loops[i], range: rangeOf(scene, set.files[i]) };
    }

    // Looping sounds playing at ms: [file, followGhost, x, y, z, gain, key, range].
    // ponytail: linear scan of every loop each frame; index by time if recordings reach tens of thousands.
    _activeLoops(scene, ms) {
      const out = [];
      const loops = scene.soundLoops || [];
      for (let i = 0; i < loops.length && loops[i][0] <= ms; i++) {
        const l = loops[i];
        if (ms < l[1]) out.push([scene.soundFiles[l[2] | 0], l[3] | 0, l[4], l[5], l[6], l[7], 'L' + i, rangeOf(scene, l[2] | 0)]);
      }
      const runs = scene.shapeSounds || [];
      for (let i = 0; i < runs.length && runs[i][0] <= ms; i++) {
        const r = runs[i];
        if (ms >= r[1]) continue;
        const snd = this._shapeRunSound(scene, r);
        if (snd?.loop) out.push([snd.file, -1, r[6], r[7], r[8], 0.6, 'S' + i, snd.range]);
      }
      return out;
    }

    // Rain and snow are the only loops that are not placed in the world (max distance 0).
    _weather(scene, ms, cam, range) {
      return !range[1] && cam?.pos && this.indoors?.(scene, ms, ...(cam.ear || cam.pos)) ? INDOOR_WEATHER : 1;
    }

    _play(buf, gain, pan, speed) {
      try {
        const src = this.ctx.createBufferSource();
        src.buffer = buf;
        src.playbackRate.value = clamp(speed, 0.5, 2.0);
        const g = this.ctx.createGain();
        g.gain.value = clamp(gain, 0, 1.2);
        if (typeof this.ctx.createStereoPanner === 'function') {
          const p = this.ctx.createStereoPanner();
          p.pan.value = pan;
          src.connect(g); g.connect(p); p.connect(this.master);
        } else {
          src.connect(g); g.connect(this.master);
        }
        this.active.add(src);
        src.onended = () => this.active.delete(src);
        src.start();
      } catch {}
    }

    _stopVoice(v, fade) {
      const now = this.ctx?.currentTime ?? 0;
      try {
        if (fade) { v.gain.gain.setTargetAtTime(0, now, 0.03); v.src.stop(now + 0.2); }
        else v.src.stop();
      } catch {}
    }

    _updateSceneLoops(demo, cam, players, speed) {
      if (this._voiceDemo !== demo) { for (const v of this._voices.values()) this._stopVoice(v, false); this._voices.clear(); this._voiceDemo = demo; }
      const scene = demo?.scene;
      const now = this.ctx.currentTime;
      const want = [];
      if (scene && cam?.pos) {
        const byGhost = ghostMap(players);
        for (const [file, follow, x, y, z, gain, key, range] of this._activeLoops(scene, this._t * 1000)) {
          const s = mixLoop(follow, x, y, z, gain, range, cam, byGhost);
          // Weather fades over a second or so at a doorway, and keeps its place while it is muted.
          if (!range[1]) want.push({ key, file, gain: s.gain * this._weather(scene, this._t * 1000, cam, range), pan: 0, ease: 0.4 });
          else if (s.gain >= 0.02) want.push({ key, file, gain: s.gain, pan: s.pan, ease: 0.035 });
        }
      }
      want.sort((a, b) => b.gain - a.gain);
      const keep = new Set();
      for (const w of want.slice(0, 8)) {
        const buf = this.buffers.get(w.file);
        if (buf === undefined) { this._fetchBuffer(w.file); continue; }
        if (!buf) continue;
        let v = this._voices.get(w.key);
        if (!v) {
          try {
            const src = this.ctx.createBufferSource();
            src.buffer = buf;
            src.loop = true;
            const gain = this.ctx.createGain();
            gain.gain.setValueAtTime(0, now);
            const pan = typeof this.ctx.createStereoPanner === 'function' ? this.ctx.createStereoPanner() : null;
            src.connect(gain);
            if (pan) { pan.pan.setValueAtTime(w.pan, now); gain.connect(pan); pan.connect(this.master); }
            else gain.connect(this.master);
            src.start();
            v = { src, gain, pan };
            this._voices.set(w.key, v);
          } catch { continue; }
        }
        keep.add(w.key);
        v.src.playbackRate.setTargetAtTime(clamp(speed, 0.5, 2.0), now, 0.05);
        v.gain.gain.setTargetAtTime(clamp(w.gain, 0, 1), now, w.ease);
        if (v.pan) v.pan.pan.setTargetAtTime(w.pan, now, 0.035);
      }
      for (const [k, v] of this._voices) if (!keep.has(k)) { this._stopVoice(v, true); this._voices.delete(k); }
    }

    unlock() {
      const Ctx = global.AudioContext || global.webkitAudioContext;
      if (!Ctx) return false;
      if (!this.ctx) {
        this.ctx = new Ctx();
        this.master = this.ctx.createGain();
        this.master.gain.value = this.muted ? 0 : this.volume;
        this.master.connect(this.ctx.destination);
      }
      if (this.ctx.state === 'suspended') this.ctx.resume().catch(() => {});
      return true;
    }

    setVolume(v) {
      this.volume = clamp(Number(v) || 0, 0, 1);
      if (this.master) this.master.gain.value = this.muted ? 0 : this.volume;
    }

    setMuted(m) {
      this.muted = !!m;
      if (this.master) this.master.gain.value = this.muted ? 0 : this.volume;
      if (this.muted) this.stopAll();
    }

    stopLoops() {
      if (this._jetLoop) {
        try { this._jetLoop.src.stop(); } catch {}
        try { this._jetLoop.src.disconnect(); } catch {}
        try { this._jetLoop.gain.disconnect(); } catch {}
        try { this._jetLoop.pan?.disconnect(); } catch {}
        this._jetLoop = null;
      }
      for (const v of this._voices.values()) this._stopVoice(v, false);
      this._voices.clear();
    }

    stopAll() {
      for (const src of this.active) {
        try { src.stop(); } catch {}
      }
      this.active.clear();
      this._late = [];
      this.stopLoops();
    }

    _fetchBuffer(name) {
      if (!name || this.buffers.has(name) || this.pending.has(name) || !this.ctx) return;
      this.pending.add(name);
      const loader = global.StudioBackend
        ? global.StudioBackend.loadAudio(name)
        : fetch('/api/assets/audio?name=' + encodeURIComponent(name), { headers: { 'X-Studio-Key': this.apiKey } }).then(r => r.ok ? r.arrayBuffer() : null);
      loader
        .then(buf => buf && this.ctx ? this.ctx.decodeAudioData(buf) : null)
        .then(decoded => {
          this.buffers.set(name, decoded);
          if (decoded) this.loadedCount++;
        })
        .catch(() => this.buffers.set(name, null))
        .finally(() => this.pending.delete(name));
    }

    preloadDemo(demo) {
      if (!demo?.scene?.soundFiles?.length) return;
      if (!this.ctx) return;
      // The most used sounds first (loops always): a cue whose sound is still loading waits only 0.3 s.
      const sc = demo.scene, uses = new Map();
      const use = (id, n) => { if (id >= 0) uses.set(id, (uses.get(id) || 0) + n); };
      for (const s of sc.sounds || []) use(s[1] | 0, 1);
      for (const l of sc.soundLoops || []) use(l[2] | 0, 1e6);
      for (const set of sc.shapeSoundSets || []) for (const f of set.files) use(f, 1e6);
      const ids = [...uses.keys()].sort((a, b) => uses.get(b) - uses.get(a));
      for (const id of ids.slice(0, 160)) this._fetchBuffer(sc.soundFiles[id]);
      this._fetchBuffer('thrust.wav');
      this._fetchBuffer('heavy_thrust.wav');
    }

    updateLoops(demo, cam, players, playing, speed = 1) {
      if (!playing || this.muted || this.volume <= 0.001 || !this.ctx || this.ctx.state !== 'running') {
        this.stopLoops();
        return;
      }
      this._updateSceneLoops(demo, cam, players, speed);
      this._updateJet(demo, cam, players, speed);
    }

    _updateJet(demo, cam, players, speed) {
      if (!players || !players.length || !cam?.pos) {
        if (this._jetLoop) this._jetLoop.gain.gain.setTargetAtTime(0, this.ctx.currentTime, 0.045);
        return;
      }
      let bestGain = 0, bestPan = 0, bestHeavy = false;
      const yaw = cam.yaw || 0;
      const rx = Math.cos(yaw), ry = Math.sin(yaw);
      const ear = cam.ear || cam.pos, files = demo?.scene?.soundFiles || [];
      const range = rangeOf(demo?.scene || {}, files.findIndex(f => /thrust\.wav$/i.test(f)));
      for (const p of players) {
        if (!p.jetting || p.dead || p.mounted) continue;
        let g = 0, pan = 0;
        if (cam.firstPerson && cam.focus && p.ghost === cam.focus.ghost) {
          g = 0.42;
          pan = 0;
        } else {
          const dx = p.x - ear[0], dy = p.y - ear[1], dz = p.z - ear[2];
          const dist = Math.sqrt(dx * dx + dy * dy + dz * dz);
          g = 0.42 * fade(dist, range);
          if (!g) continue;
          if (dist > 1) pan = clamp((dx * rx + dy * ry) / dist, -0.95, 0.95);
        }
        if (g > bestGain) {
          bestGain = g;
          bestPan = pan;
          bestHeavy = (p.shape || '').toLowerCase().startsWith('h');
        }
      }
      const now = this.ctx.currentTime;
      if (bestGain < 0.02) {
        if (this._jetLoop) this._jetLoop.gain.gain.setTargetAtTime(0, now, 0.045);
        return;
      }
      let wantName = bestHeavy ? 'heavy_thrust.wav' : 'thrust.wav';
      let buf = this.buffers.get(wantName);
      if (buf === undefined) {
        this._fetchBuffer(wantName);
        if (bestHeavy) {
          wantName = 'thrust.wav';
          buf = this.buffers.get(wantName);
          if (buf === undefined) this._fetchBuffer(wantName);
        }
      } else if (!buf && bestHeavy) {
        wantName = 'thrust.wav';
        buf = this.buffers.get(wantName);
        if (buf === undefined) this._fetchBuffer(wantName);
      }
      if (!buf) {
        if (this._jetLoop) this._jetLoop.gain.gain.setTargetAtTime(0, now, 0.045);
        return;
      }
      if (this._jetLoop && this._jetLoop.name !== wantName) this.stopLoops();
      if (!this._jetLoop) {
        try {
          const src = this.ctx.createBufferSource();
          src.buffer = buf;
          src.loop = true;
          const gain = this.ctx.createGain();
          gain.gain.setValueAtTime(0, now);
          let pan = null;
          if (typeof this.ctx.createStereoPanner === 'function') {
            pan = this.ctx.createStereoPanner();
            pan.pan.setValueAtTime(bestPan, now);
            src.connect(gain); gain.connect(pan); pan.connect(this.master);
          } else {
            src.connect(gain); gain.connect(this.master);
          }
          src.start();
          this._jetLoop = { name: wantName, src, gain, pan };
        } catch {
          return;
        }
      }
      this._jetLoop.src.playbackRate.setTargetAtTime(clamp(speed, 0.5, 2.0), now, 0.05);
      this._jetLoop.gain.gain.setTargetAtTime(clamp(bestGain, 0, 0.6), now, 0.035);
      if (this._jetLoop.pan) this._jetLoop.pan.pan.setTargetAtTime(bestPan, now, 0.035);
    }

    // One-shot cues in (prevMs, endMs]: the scene's cues and the shape sequence sounds that started in view.
    _dueCues(scene, prevMs, endMs, cam) {
      const due = [];
      const sounds = scene.sounds || [];
      for (let i = cueStartIndex(sounds, prevMs); i < sounds.length && sounds[i][0] <= endMs; i++) {
        const { gain, pan } = spatialize(sounds[i], cam, rangeOf(scene, sounds[i][1] | 0));
        if (gain < 0.025) continue;
        const name = scene.soundFiles[cueFile(scene, sounds[i], this.surfaceAt)];
        if (name) due.push({ ms: sounds[i][0], name, gain, pan });
      }
      const runs = scene.shapeSounds || [];
      for (let i = cueStartIndex(runs, prevMs); i < runs.length && runs[i][0] <= endMs; i++) {
        const r = runs[i];
        if (!r[9]) continue;
        const snd = this._shapeRunSound(scene, r);
        if (!snd || snd.loop) continue;
        const { gain, pan } = spatialize([0, 0, 1, r[6], r[7], r[8], 0.8], cam, snd.range);
        if (gain >= 0.025) due.push({ ms: r[0], name: snd.file, gain, pan });
      }
      return due;
    }

    step(demo, prevSec, curSec, cam, speed = 1) {
      this._t = curSec;
      if (this.muted || this.volume <= 0.001 || !demo?.scene) return;
      if (curSec <= prevSec) return;
      if (!this.ctx || this.ctx.state !== 'running') return;
      // A slow frame (assets loading right after a seek) still plays its last 0.6 s of cues.
      prevSec = Math.max(prevSec, curSec - 0.6);
      const now = this.ctx.currentTime;
      const late = this._late;
      this._late = [];
      for (const l of late) {
        if (now - l.at > 0.3) continue;
        const buf = this.buffers.get(l.name);
        if (buf === undefined) this._late.push(l);
        else if (buf) this._play(buf, l.gain, l.pan, speed);
      }
      // The 12 loudest of a crowded frame, not the first 12.
      const due = this._dueCues(demo.scene, prevSec * 1000, curSec * 1000, cam).sort((a, b) => b.gain - a.gain).slice(0, 12);
      for (const d of due) {
        const buf = this.buffers.get(d.name);
        if (buf === undefined) { this._fetchBuffer(d.name); d.at = now; this._late.push(d); }
        else if (buf) this._play(buf, d.gain, d.pan, speed);
      }
    }

    collectExportCues(segments, camFor) {
      const audioCues = [];
      let timelineOffset = 0;
      for (const seg of segments) {
        const dur = Math.max(0, seg.end - seg.start);
        const sounds = seg.item?.scene?.sounds;
        const files = seg.item?.scene?.soundFiles;
        if (sounds?.length && files?.length && dur > 0) {
          const startIdx = cueStartIndex(sounds, seg.start * 1000 - 1);
          const endMs = seg.end * 1000;
          for (let i = startIdx; i < sounds.length && sounds[i][0] <= endMs; i++) {
            const cue = sounds[i];
            const cueSec = cue[0] / 1000;
            if (cueSec < seg.start) continue;
            const cam = camFor ? camFor(seg.item, cueSec) : null;
            const { gain, pan } = spatialize(cue, cam, rangeOf(seg.item.scene, cue[1] | 0));
            if (gain < 0.025) continue;
            const name = files[cueFile(seg.item.scene, cue, this.surfaceAt)];
            if (!name) continue;
            audioCues.push({
              t: Number((timelineOffset + (cueSec - seg.start)).toFixed(4)),
              file: name,
              gain: Number(gain.toFixed(3)),
              pan: Number(pan.toFixed(3))
            });
          }
        }
        // Loops (generator hum, station use) as one cue that repeats its sound for dur seconds, and the shape
        // sequence one-shots that started in view. A loop that follows a player, vehicle or projectile becomes
        // quarter-second pieces, each carrying on from the last (off) and fading to the next one's loudness (gain2).
        const scene = seg.item?.scene;
        if (scene?.soundFiles?.length && dur > 0) {
          const s0 = seg.start * 1000, s1 = seg.end * 1000;
          const add = (fromMs, toMs, file, x, y, z, g0, loop, range) => {
            const cam = camFor ? camFor(seg.item, fromMs / 1000) : null;
            const { gain, pan } = spatialize([0, 0, 1, x, y, z, g0], cam, range);
            if (!file || gain < 0.025) return;
            const cue = { t: Number((timelineOffset + (fromMs / 1000 - seg.start)).toFixed(4)), file, gain: Number(gain.toFixed(3)), pan: Number(pan.toFixed(3)) };
            if (loop) cue.dur = Number(((toMs - fromMs) / 1000).toFixed(4));
            audioCues.push(cue);
          };
          const cams = new Map(); // one camera per quarter second, shared by every loop
          const camAt = ms => {
            if (!cams.has(ms)) cams.set(ms, camFor ? camFor(seg.item, ms / 1000) : null);
            return cams.get(ms);
          };
          const follow = l => {
            const from = Math.max(l[0], s0), to = Math.min(l[1], s1), file = scene.soundFiles[l[2] | 0];
            const range = rangeOf(scene, l[2] | 0);
            const at = ms => {
              const cam = camAt(ms), mix = mixLoop(l[3] | 0, l[4], l[5], l[6], l[7], range, cam, ghostMap(cam?.movers));
              mix.gain *= this._weather(scene, ms, cam, range);
              return mix;
            };
            let last = null;
            for (let ms = from, a = at(from); ms < to && file;) {
              const next = Math.min(to, (Math.floor(ms / 250) + 1) * 250), b = at(next >= to ? Math.max(from, Math.floor(to / 250) * 250) : next);
              const steady = Math.abs(a.gain - b.gain) < 0.002 && Math.abs(a.pan - b.pan) < 0.02;
              if (last && steady && last.steady && Math.abs(last.gain - a.gain) < 0.002) last.cue.dur += (next - ms) / 1000;
              else if (a.gain < 0.02 && b.gain < 0.02) last = null;
              else {
                const cue = { t: Number((timelineOffset + (ms - s0) / 1000).toFixed(4)), file, gain: Number(a.gain.toFixed(3)), gain2: Number(b.gain.toFixed(3)),
                  pan: Number(((a.pan + b.pan) / 2).toFixed(3)), dur: (next - ms) / 1000, off: (ms - l[0]) / 1000 };
                audioCues.push(cue);
                last = { cue, steady, gain: a.gain };
              }
              ms = next; a = b;
            }
          };
          for (const l of scene.soundLoops || []) {
            if (l[0] >= s1) break;
            if (l[1] > s0 && (l[3] >= 0 || !rangeOf(scene, l[2] | 0)[1])) follow(l);
            else if (l[1] > s0) add(Math.max(l[0], s0), Math.min(l[1], s1), scene.soundFiles[l[2] | 0], l[4], l[5], l[6], l[7], true, rangeOf(scene, l[2] | 0));
          }
          for (const r of scene.shapeSounds || []) {
            if (r[0] >= s1) break;
            if (r[1] <= s0) continue;
            const snd = this._shapeRunSound(scene, r);
            if (snd?.loop) add(Math.max(r[0], s0), Math.min(r[1], s1), snd.file, r[6], r[7], r[8], 0.6, true, snd.range);
            else if (snd && r[9] && r[0] >= s0) add(r[0], r[0], snd.file, r[6], r[7], r[8], 0.8, false, snd.range);
          }
        }
        timelineOffset += dur;
      }
      audioCues.sort((a, b) => a.t - b.t);
      return { duration: Number(timelineOffset.toFixed(4)), audioCues };
    }
  }

  global.ReplayAudioEngine = ReplayAudioEngine;
})(globalThis);
