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
// A disc launcher's hum (heard to 40 m) follows its player and fades out as it walks off from 0 to 60 m in 3 s; in the
// export it is pieces that carry on through the sound, each one starting at the loudness the last one ended on.
const hum = { scene: { soundFiles: ['discloop.wav'], sounds: [], soundLoops: [[1000, 9000, 0, 7, 0, 0, 0, 0.45, 40]] } };
const walker = sec => [{ ghost: 7, x: (sec - 4) * 20, y: 0, z: -1.4, jetting: false }];
const heard = sec => {
  audio.step(hum, sec - 0.01, sec, cam);
  audio.buffers.set('discloop.wav', { name: 'discloop.wav' });
  audio.updateLoops(hum, cam, walker(sec), true);
  return audio._voices.get('L0')?.gain.gain.value || 0;
};
if (!(heard(4) > 0.44 && heard(5) > 0.1 && heard(5) < 0.12 && heard(6.5) === 0)) fail('hum by distance: ' + [4, 5, 6.5].map(heard));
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
