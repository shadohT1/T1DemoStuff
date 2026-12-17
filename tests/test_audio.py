"""Checks wwwroot/audio.js scheduling under Node with a fake Web Audio context."""

from pathlib import Path
import subprocess
import unittest

AUDIO_JS = Path(__file__).resolve().parent.parent / "wwwroot" / "audio.js"

SCRIPT = r"""
const fs = require('fs'), vm = require('vm');
const started = [];
class Param { setValueAtTime(v) { this.value = v; } setTargetAtTime(v) { this.value = v; } }
class Node { connect() {} disconnect() {} }
class Ctx {
  constructor() { this.state = 'running'; this.currentTime = 0; this.destination = new Node(); }
  createGain() { const n = new Node(); n.gain = new Param(); return n; }
  createStereoPanner() { const n = new Node(); n.pan = new Param(); return n; }
  createBufferSource() {
    const n = new Node(); n.playbackRate = new Param();
    n.start = () => started.push({ name: n.buffer.name, loop: !!n.loop }); n.stop = () => {};
    return n;
  }
}
const g = { AudioContext: Ctx };
vm.runInNewContext(fs.readFileSync(process.argv[1], 'utf8'), { globalThis: g, Math, Map, Set, Number });
const audio = new g.ReplayAudioEngine('k');
audio.unlock();
for (const n of ['machinegun.wav', 'pku_weap.wav', 'inv_use.wav', 'inv_activate.wav']) audio.buffers.set(n, { name: n });
audio.sequenceName = (shape, i) => shape === 'inventory_sta' ? ['use', 'power', 'x', 'activate'][i] : null;
const scene = {
  soundFiles: ['machinegun.wav', 'pku_weap.wav', 'inv_use.wav', 'inv_activate.wav'],
  sounds: [[5000, 1, 1, 0, 0, 0, 0.8]],
  soundLoops: [[1000, 9000, 0, 7, 0, 0, 0, 0.85]],
  shapeSounds: [[2000, 8000, 30, 2, 0, 0, 10, 0, 0, 1], [4950, 6000, 30, 1, 3, 0, 10, 0, 0, 1], [4960, 6000, 31, 1, 3, 0, 10, 0, 0, 0]],
  shapeSoundSets: [{ shape: 'inventory_sta', sequences: ['activate', 'use'], files: [3, 2], loops: [false, true] }]
};
const demo = { scene }, cam = { pos: [0, 0, 0], yaw: 0 };
const fail = m => { console.error(m); process.exit(1); };
// A slow 2 s frame (asset loading after a seek) still plays the cues of its last 0.6 s.
audio.step(demo, 3.0, 5.0, cam);
const names = started.map(s => s.name).sort().join(',');
if (names !== 'inv_activate.wav,pku_weap.wav') fail('one-shots after slow frame: ' + names);
// Seeking into a burst: the chaingun and station use loops are live, the player loop follows its ghost.
started.length = 0;
audio.updateLoops(demo, cam, [{ ghost: 7, x: 3, y: 0, z: 0 }], true);
const loops = started.filter(s => s.loop).map(s => s.name).sort().join(',');
if (loops !== 'inv_use.wav,machinegun.wav') fail('loops at 5 s: ' + loops);
// After the loops end, their voices stop.
audio.step(demo, 9.5, 9.6, cam);
audio.updateLoops(demo, cam, [], true);
if (audio._voices.size !== 0) fail('voices left after loops end: ' + audio._voices.size);
// Export: a loop is one cue with a duration, clipped to the segment.
const out = audio.collectExportCues([{ item: demo, start: 4, end: 7 }], () => cam);
const mg = out.audioCues.find(c => c.file === 'machinegun.wav');
if (!mg || mg.t !== 0 || mg.dur !== 3) fail('export loop cue: ' + JSON.stringify(mg));
if (out.audioCues.filter(c => c.file === 'inv_activate.wav').length !== 1) fail('export one-shot shape cue');
// Tribes fades evenly in decibels from the sound's min to -100 dB at its max distance: a weapon switch (5 to 40 m) is
// silent at 60 m and an explosion (8 to 500 m) is far down but there at 100 m. Rain (max 0) is heard anywhere.
const field = { soundFiles: ['pku_weap.wav', 'explo3.wav', 'rain.wav'], soundRanges: [[5, 40], [8, 500], [0, 0]], soundLoops: [[0, 9000, 2, -1, 0, 0, 0, 0.5]],
  sounds: [[1000, 0, 1, 60, 0, 0, 0.7], [1000, 1, 1, 100, 0, 0, 0.9], [2000, 0, 1, 4, 0, 0, 0.7]] };
const field1 = audio._dueCues(field, 500, 1000, cam);
if (field1.length !== 1 || field1[0].name !== 'explo3.wav' || Math.abs(field1[0].gain - 0.9 * 10 ** (-5 * 92 / 492)) > 1e-6) fail('one-shots by distance: ' + JSON.stringify(field1));
if (audio._dueCues(field, 1500, 2000, cam)[0]?.gain !== 0.7) fail('within min distance a sound is at full loudness');
audio.buffers.set('rain.wav', { name: 'rain.wav' });
audio.step({ scene: field }, 2.9, 3, { pos: [900, 0, 0] });
audio.updateLoops({ scene: field }, { pos: [900, 0, 0] }, [], true);
if (audio._voices.get('L0')?.gain.gain.value !== 0.5) fail('rain far from the origin');
// Deep indoors rain drops 35 dB, live and in an export that walks in from the rain at 1.5 s; the voice carries on.
audio.indoors = (scene, ms, x) => x < 800;
audio.updateLoops({ scene: field }, { pos: [0, 0, 0] }, [], true);
const muted = audio._voices.get('L0')?.gain.gain.value;
const shower = audio.collectExportCues([{ item: { scene: field }, start: 1, end: 2 }], (item, sec) => ({ pos: [sec < 1.5 ? 900 : 0, 0, 0] })).audioCues.filter(c => c.file === 'rain.wav');
if (!(muted > 0 && muted < 0.01)) fail('rain indoors: ' + muted);
if (shower.length !== 2 || shower[0].gain !== 0.5 || shower[1].gain2 > 0.01 || Math.abs(shower[0].dur + shower[1].dur - 0.5) > 1e-9) fail('exported rain: ' + JSON.stringify(shower));
audio.indoors = null;
// Third person listens from the player's eye, not the camera 10 m behind.
if (audio._dueCues(field, 1500, 2000, { pos: [-10, 0, 0], ear: [0, 0, 0] })[0]?.gain !== 0.7) fail('listener in third person');
// A footstep plays the sound of the surface under it; unknown ground keeps the cue's own.
const steps = { soundFiles: ['soft.wav', 'snow.wav'], soundRanges: [[2, 30], [2, 30]], sounds: [[1000, 0, 1, 1, 0, 0, 0.3, 0]], footSounds: [[0, 0, 0, 0, 0, 0, 0, 0, 1]] };
for (const [type, want] of [[8, 'snow.wav'], [0, 'soft.wav'], [14, 'soft.wav']]) {
  audio.surfaceAt = () => type;
  const got = audio._dueCues(steps, 500, 1000, cam)[0]?.name;
  const exported = audio.collectExportCues([{ item: { scene: steps }, start: 0, end: 2 }], () => cam).audioCues[0]?.file;
  if (got !== want || exported !== want) fail('footstep on surface ' + type + ': ' + got + ', exported ' + exported);
}
// A disc launcher's hum (heard from 2 to 40 m) follows its player and fades out as it walks off at 4 m/s; in the
// export it is pieces that carry on through the sound, each one starting at the loudness the last one ended on.
const hum = { scene: { soundFiles: ['discloop.wav'], sounds: [], soundRanges: [[2, 40]], soundLoops: [[1000, 9000, 0, 7, 0, 0, 0, 0.45]] } };
const walker = sec => [{ ghost: 7, x: (sec - 4) * 4, y: 0, z: -1.4, jetting: false }];
const heard = sec => {
  audio.step(hum, sec - 0.01, sec, cam);
  audio.buffers.set('discloop.wav', { name: 'discloop.wav' });
  audio.updateLoops(hum, cam, walker(sec), true);
  return audio._voices.get('L0')?.gain.gain.value || 0;
};
if (!(heard(4) > 0.44 && heard(5) > 0.24 && heard(5) < 0.25 && heard(8.5) === 0)) fail('hum by distance: ' + [4, 5, 8.5].map(heard));
const pieces = audio.collectExportCues([{ item: hum, start: 4, end: 7 }], (item, sec) => ({ ...cam, movers: walker(sec) })).audioCues;
if (pieces.length < 6 || pieces[0].off !== 3) fail('hum pieces: ' + JSON.stringify(pieces));
for (let i = 1; i < pieces.length; i++)
  if (pieces[i].gain !== pieces[i - 1].gain2 || Math.abs(pieces[i].t - pieces[i - 1].t - pieces[i - 1].dur) > 1e-6) fail('hum jumps at piece ' + i);
// Seen through its own eyes it stays one steady sound.
const eyes = audio.collectExportCues([{ item: hum, start: 4, end: 7 }], (item, sec) => ({ ...cam, firstPerson: true, focus: { ghost: 7 }, movers: walker(sec) })).audioCues;
if (eyes.length !== 1 || eyes[0].dur !== 3 || eyes[0].gain !== 0.45) fail('own hum: ' + JSON.stringify(eyes));
console.log('ok');
"""


class AudioScheduling(unittest.TestCase):
    def test_loops_late_frames_and_export(self):
        r = subprocess.run(["node", "-e", SCRIPT, str(AUDIO_JS)], capture_output=True, text=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stderr + r.stdout)
        self.assertIn("ok", r.stdout)


if __name__ == "__main__":
    unittest.main()
