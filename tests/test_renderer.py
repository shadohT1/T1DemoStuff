"""Checks wwwroot/renderer3d.js pose and motion sampling under Node, without a GL context."""

from pathlib import Path
import subprocess
import unittest

RENDERER_JS = Path(__file__).resolve().parent.parent / "wwwroot" / "renderer3d.js"

SCRIPT = r"""
const fs = require('fs'), vm = require('vm');
const g = {};
vm.runInNewContext(fs.readFileSync(process.argv[1], 'utf8'), { window: g, globalThis: g, Math, Map, Set, Number, Float32Array, Float64Array });
const { blendTransition } = g.ReplayRenderer3D.debug;
const fail = m => { console.error(m); process.exit(1); };
const pose = x => { const p = new Float32Array(12); p[0] = p[5] = p[10] = 1; p[3] = x; return p; };
const actor = {};
// Play: run, then root at 10 s starts a blend from the run pose.
blendTransition(actor, 'run', pose(1), 9990);
const mid = blendTransition(actor, 'root', pose(2), 10000)[3];
if (mid !== 1) fail('blend starts at the last drawn pose: ' + mid);
const half = blendTransition(actor, 'root', pose(2), 10060)[3];
if (Math.abs(half - 1.5) > 1e-3) fail('halfway through the blend: ' + half);
// Seek back while still in root: the plain pose, not one extrapolated from a blend that starts later.
const back = blendTransition(actor, 'root', pose(2), 5000)[3];
if (back !== 2) fail('pose after a seek back: ' + back);
console.log('ok');
"""


class RendererSampling(unittest.TestCase):
    def test_blend_survives_seek_back(self):
        r = subprocess.run(["node", "-e", SCRIPT, str(RENDERER_JS)], capture_output=True, text=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stderr + r.stdout)
        self.assertIn("ok", r.stdout)


if __name__ == "__main__":
    unittest.main()
