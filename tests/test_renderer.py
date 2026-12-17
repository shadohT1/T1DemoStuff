"""Checks wwwroot/renderer3d.js pose and motion sampling under Node, without a GL context."""

from pathlib import Path
import subprocess
import unittest

RENDERER_JS = Path(__file__).resolve().parent.parent / "wwwroot" / "renderer3d.js"

SCRIPT = r"""
const fs = require('fs'), vm = require('vm');
const g = {};
vm.runInNewContext(fs.readFileSync(process.argv[1], 'utf8'), { window: g, globalThis: g, Math, Map, Set, Number, Float32Array, Float64Array, Uint8Array });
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
// The surface under a foot: a building's floor (turned a quarter, 5 m up) where there is one, else the terrain square.
const world = {
  _buildingsAt: g.ReplayRenderer3D.prototype._buildingsAt,
  _interiors: new Map([['hall.dis', { faces: { tris: [[0, 0, 0, 10, 0, 0, 0, 4, 0, 3, true]], min: [0, 0, 0], max: [10, 4, 0] } }]]),
  _terrainGpu: { cells: [[100, 100]], tile: { stepX: 16, stepY: 16 }, ground: { minX: 0, minY: 0, step: 8, nx: 2, ny: 2, types: [0, 8, 0, 1] } }
};
const hall = { statics: [{ kind: 'Interior', shape: 'Hall.dis', x: 100, y: 100, z: 5, rotZ: Math.PI / 2, startMs: 0, endMs: 9000 }] };
const under = (ms, x, y, z) => g.ReplayRenderer3D.prototype.surfaceAt.call(world, hall, ms, x, y, z);
const { terrainGround, interiorFaces } = g.ReplayRenderer3D.debug;
const spots = [under(10, 99, 102, 5), under(10, 101, 98, 5), under(10, 99, 102, 0), under(9999, 99, 102, 5), under(10, 109, 101, 0), under(10, 109, 109, 0)].join();
const spin = [under(10, 101, 102, 5), under(10, 99, 102, 5)].sort().join();
if (spin !== '0,3') fail('floor on one side of the turned building: ' + spin);
if (under(10, 109, 101, 0) !== 8 || under(10, 109 + 16, 101 - 16, 0) !== 8) fail('terrain squares repeat: ' + spots);
if (under(10, 99, 102, 0) === 3 || under(9999, 99, 102, 5) === 3) fail('floor far above, or gone: ' + spots);
const square = (x, y) => [[x, y], [x + 8, y], [x + 8, y + 8], [x, y + 8]].flatMap(([a, b]) => [a, b, 0, 0, 0, 1, 0, 0, 0]);
const quad = (x, y, surface) => ({ surface, verts: new Float32Array(square(x, y)), indices: [0, 1, 2, 0, 2, 3] });
const ground = terrainGround([quad(8, 0, 8), quad(0, 8, 0), quad(0, 0, 0), quad(8, 8, 1)]);
if ([ground.nx, ground.ny, ground.step, ...ground.types].join() !== '2,2,8,0,8,0,1') fail('terrain types: ' + JSON.stringify(ground));
// Indoors: a closed 10 m room is, the same room without its east wall is not, nor is the ground outside or its roof.
const side = (axis, at) => {
  const corners = [[0, 0], [10, 0], [10, 10], [0, 10]].map(([a, b]) => { const p = [0, 0, 0]; p[axis] = at; p[(axis + 1) % 3] = a; p[(axis + 2) % 3] = b; return p; });
  const normal = [0, 0, 0]; normal[axis] = 1;
  return { surface: 3, verts: new Float32Array(corners.flatMap(p => [...p, ...normal, 0, 0, 0])), indices: [0, 1, 2, 0, 2, 3] };
};
const sides = [0, 1, 2].flatMap(axis => [side(axis, 0), side(axis, 10)]);
const indoors = (batches, ...at) => {
  world._interiors.set('hall.dis', { faces: interiorFaces(batches) });
  return g.ReplayRenderer3D.prototype.indoors.call(world, hall, 10, ...at);
};
if (interiorFaces(sides).tris.filter(t => t[10]).length !== 4) fail('floors and walls');
const rooms = [indoors(sides, 96, 103, 8), indoors(sides.filter((_, i) => i !== 1), 96, 103, 8), indoors(sides, 120, 103, 8), indoors(sides, 96, 103, 15.5)].join();
if (rooms !== 'true,false,false,false') fail('indoors: ' + rooms);
// In-game markers: a player the sensors see, not one they don't, nor one behind a hill; the name of the one under the
// crosshair with their damage. Nothing outside first person.
const flat = (x, y, z) => [[x, y], [x + 8, y], [x + 8, y + 8], [x, y + 8]].flatMap(([a, b]) => [a, b, z, 0, 0, 1, 0, 0, 0]);
const squares = []; for (let x = 0; x < 64; x += 8) for (let y = 0; y < 64; y += 8) squares.push(...flat(x, y, x === 32 && y >= 40 ? 9 : 0));
const R = g.ReplayRenderer3D.prototype;
let statics = [];
const field = { _interiors: new Map(), _shapes: new Map(), _terrainGpu: { cells: [[0, 0]], ground: terrainGround([{ surface: 0, verts: new Float32Array(squares) }]) },
  _armorMesh: () => null, sightBlocked: R.sightBlocked };
const man = (clientId, team, x, y, damage = 0) => ({ ghost: clientId, clientId, team, x, y, z: 0, yaw: 0, name: 'p' + clientId, shape: 'larmor.dts', damage });
const men = [man(2048, 0, 4, 20), man(2049, 1, 60, 20, 0.4), man(2050, 1, 40, 12), man(2051, 0, 60, 60), man(2084, 0, 50, 30)];
if (g.ReplayRenderer3D.debug.samplePlayer({ samples: [[0, 1, 2, 3, 0, 0, 0, 0, 0], [900, 1, 2, 3, 0, 0, 0, 0, 0]], damage: [[300, 0.4], [600, 0.7]] }, 500).damage !== 0.4) fail('damage at a time');
const demoOf = sensed => ({ info: {}, scene: { statics, teamNames: ['a', 'b'], sensed } });
const look1 = (over, sensed = [[0, 1 | 2 | 8, 16, 0, 0]], ms = 10) => {
  const cam = { pos: [4, 20, 1.8], firstPerson: true, isRecorderPov: true, hideGhost: 2048, vehicleGhost: -1, focus: men[0], ...over };
  const project = p => { const z = p[0] - 4; return z > 0.35 ? [320 - (p[1] - 20) / z * 320, 240 - (p[2] - 1.8) / z * 320, z] : null; };
  const { tags, target } = R._gameTags.call(field, demoOf(sensed), ms, cam, men, project, 1, 640, 480, 1);
  return tags.map(t => t.p.clientId + (t.friend ? 'f' : 'e')).join() + '|' + (target ? target.name + ' ' + target.damage : '');
};
if (look1({}) !== '2049e,2084f|p2049 0.4') fail('markers: ' + look1({}));
if (look1({}, [[0, 2, 0, 0, 0], [5, 0, 0, 0, 0]]) !== '|') fail('sensor contact lost: ' + look1({}, [[0, 2, 0, 0, 0], [5, 0, 0, 0, 0]]));
if (look1({}, [[0, 2, 0, 0, 0], [5, 0, 0, 0, 0]], 1) !== '2049e|p2049 0.4') fail('sensor contact before a seek back');
if (look1({ firstPerson: false }) !== '|' || look1({ observer: true }) !== '|') fail('markers outside first person');
// What stands in front of 2049: a screen facing the viewer hides them, unless it is seen from behind, lets things
// through, is destroyed or (a door) has gone up. An item counts as its whole box. The viewer's own vehicle does not.
const screen = interiorFaces([{ surface: 0, verts: new Float32Array([[0, -2, 0], [0, -2, 4], [0, 2, 4], [0, 2, 0]].flatMap(p => [...p, -1, 0, 0, 0, 0, 0])), indices: [0, 1, 2, 0, 2, 3] }]);
field._shapes.set('screen', { faces: screen, box: screen });
const put = over => ({ kind: 'Static', shape: 'screen', x: 30, y: 20, z: 0, rotZ: 0, startMs: 0, endMs: 9000, ...over });
const hides = (over, ms = 10) => { statics = [put(over)]; const seen = look1({}, undefined, ms); statics = []; return seen === '2084f|'; };
const blocked = { plain: hides({}), behind: hides({ rotZ: Math.PI }), open: hides({ solid: false }), item: hides({ kind: 'Item', rotZ: Math.PI }),
  before: hides({ damage: [[0, 0.2, 0], [5, 1, 2]] }, 1), destroyed: hides({ damage: [[0, 0.2, 0], [5, 1, 2]] }),
  shut: hides({ moves: [[0, 30, 20, 0, 0, 0, 0, 0, 0], [900, 30, 20, 8, 0, 0, 0, 0, 0]] }), up: hides({ moves: [[0, 30, 20, 0, 0, 0, 0, 0, 0], [5, 30, 20, 8, 0, 0, 0, 0, 0]] }) };
if (Object.keys(blocked).filter(k => blocked[k]).join() !== 'plain,item,before,shut') fail('hidden by: ' + JSON.stringify(blocked));
field.lastVehicles = [{ ghost: 7, shape: 'screen', x: 30, y: 20, z: 0 }];
if (look1({}) !== '2084f|' || look1({ vehicleGhost: 7 }) !== '2049e,2084f|p2049 0.4') fail('vehicle in the way');
field.lastVehicles = [];
// From a turret its own shape is not in the way, and it is not named.
statics = [put({ targets: [{ ms: 0, team: 0, name: 'Turret' }] })];
if (look1({ turret: statics[0] }) !== '2049e,2084f|p2049 0.4') fail('seen from a turret: ' + look1({ turret: statics[0] }));
statics = [];
// A fixture of the viewer's team under the crosshair: named, and its own shape is not in the way. Not the other team's,
// nor before it is known, nor with a building in front; a nearer player goes first.
const fixtureNamed = (over, ms = 10) => { statics = [].concat(over).map(put); const seen = look1({}, [[0, 0, 0, 0, 0]], ms); statics = []; return seen.split('|')[1]; };
const gen = { solid: true, targets: [{ ms: 5, team: 0, name: 'Generator' }, { ms: 50, team: 1, name: 'Taken' }], damage: [[0, 0, 0], [20, 0.5, 0]] };
const named = [fixtureNamed(gen), fixtureNamed(gen, 30), fixtureNamed(gen, 1), fixtureNamed(gen, 60), fixtureNamed([gen, { x: 15 }]), fixtureNamed({ ...gen, y: 30 }), fixtureNamed([{ ...gen, x: 40 }, gen])];
if (named.join() !== 'Generator 0,Generator 0.5,,,,,Generator 0') fail('fixture under the crosshair: ' + named);
// Rain: the same drops for the same moment whatever came before, spread over the ball, none nearer than asked, half as
// many at half strength; a drop falls at twice the wind's speed.
const { weatherVerts } = g.ReplayRenderer3D.debug;
const look = { right: [1, 0, 0], up: [0, 0, 1], forward: [0, 1, 0] };
const rain = (ms, share, near = 2) => Array.from(weatherVerts([0, 1e6, 2, share, 0, 0, -75], ms, { pos: [50, -20, 10] }, look, near));
const full = rain(5000, 1);
const drops = full.length / 54;
if (Math.abs(drops - 1024) > 100) fail('half of 2048 drops in front: ' + drops);
rain(9000, 1);
if (rain(5000, 1).join() !== full.join()) fail('rain differs after a seek back');
if (Math.abs(rain(5000, 0.5).length / 54 - drops / 2) > 60) fail('rain at half strength');
for (let i = 0; i < full.length; i += 54) if (Math.hypot(full[i] - 50, full[i + 1] + 20, full[i + 2] - 10) > 110.01) fail('drop outside the ball');
for (let i = 0, far = rain(5000, 1, 60); i < far.length; i += 54) if (far[i + 1] + 20 < 59.9) fail('drop inside the building');
const later = rain(5010, 1);
let fell = 0;
for (let i = 0; i < 540; i += 54) if (Math.abs(later[i + 2] - full[i + 2] + 1.5) < 1e-3) fell++;
if (!fell) fail('rain does not fall 1.5 m in 10 ms');
// Turret threads: opens over power with a level barrel, glides to its aim, plays a shot and holds its end, stays open
// while it turns back to 0, then closes. Without a power sequence it only aims.
const { turretThreads, turretPose } = g.ReplayRenderer3D.debug;
const thread = (duration, moved = new Map()) => ({ duration, moved, frames: 2, drawn: new Uint8Array([1, 1]) });
const gun = { low: -0.4, high: 0.6, threads: new Map([['power', thread(1)], ['fire', thread(2)], ['turn', thread(0.1)], ['elevate', thread(0.3)]]) };
const aims = [[1000, 0.95, 0.4, 2, 1000, -1e6], [2000, 0.05, 0.6, 3, 1000, -1e6], [3000, 0.05, 0.6, 3, 1000, 3000],
  [6000, 0.05, 0.6, 1, 1000, 3000], [7000, 0, 0.6, 1, 7000, 3000]];
const stands = (t, turret = gun) => Object.entries(turretThreads(turret, aims, t)).map(([k, v]) => k + ' ' + (Math.round(v * 1000) % 1000 === 0 && k === 'turn' ? 0 : +v.toFixed(3))).join(', ');
for (const [t, want] of [[1500, 'power 0.5, turn 0.95, elevate 0.4'], [1875, 'power 0.875, turn 0, elevate 0.4'], [2500, 'fire 1, turn 0.05, elevate 0.6'],
  [4000, 'fire 0.5, turn 0.05, elevate 0.6'], [5500, 'fire 1, turn 0.05, elevate 0.6'], [6500, 'power 1, turn 0.05, elevate 0.4'],
  [7250, 'power 0.75, turn 0, elevate 0.4'], [9000, 'power 0, turn 0, elevate 0.4'], [1500, 'power 0.5, turn 0.95, elevate 0.4']])
  if (stands(t) !== want) fail('turret at ' + t + ': ' + stands(t));
// One the recorder steers has its elevation in radians.
const steered = Object.values(turretThreads(gun, [[1000, 0.05, 0.1, 3, 0, 0, 1], [1200, 0.05, 0.3, 3, 0, 0, 1], [2000, 0.05, 0.9, 3, 0, 0]], 1100));
if (Math.abs(steered[2] - 0.6) > 1e-9) fail('steered turret: ' + steered);
const bare = { low: -0.4, high: 0.6, threads: new Map([['deploy', thread(1)], ['turn', thread(0.1)]]) };
if (stands(4000, bare) !== 'deploy 1, turn 0.05, elevate 0.6') fail('deployed turret: ' + stands(4000, bare));
// The pose: a thread of higher priority keeps its node, and a child follows its parent.
const at = x => [1, 0, 0, x, 0, 1, 0, 0, 0, 0, 1, 0], keys = (a, b) => new Float32Array([...at(a), ...at(b)]);
const rig = { parts: 1, rest: new Float32Array(12), scratch: new Float32Array(12), turret: { low: 0, high: 1, local: new Float32Array(12),
  nodes: [{ parent: -1, rest: at(100) }, { parent: 0, rest: at(0) }], worlds: [new Float32Array(12), new Float32Array(12)], slots: [{ node: 1, at: [1, 0, 0] }],
  threads: new Map([['deploy', thread(1, new Map([[0, keys(0, 8)]]))], ['turn', thread(1, new Map([[0, keys(50, 50)], [1, keys(0, 20)]]))]]) } };
if (Math.abs(turretPose(rig, aims, 4000)[3] - 10) > 1e-4) fail('turret pose: ' + turretPose(rig, aims, 4000)[3]);
// A door: still until its first update on the way, smooth between updates, fading out over 2.5 s and back after a seek.
const { staticPlace } = g.ReplayRenderer3D.debug;
const door = { moves: [[1000, 0, 0, 5, 0, 0, 0, 0, 0], [4000, 0, 0, 6, 0, 0, 0, 1, 4000], [4200, 0, 0, 8, 0, 0, 0, 1, 4000]] };
for (const [t, z, fade] of [[0, 5, 1], [3900, 5, 1], [4100, 7, 0.96], [5250, 8, 0.5], [9000, 8, 0], [1500, 5, 1]]) {
  const now = staticPlace(door, t);
  if (Math.abs(now.pos[2] - z) > 1e-6 || Math.abs(now.fade - fade) > 1e-6) fail('door at ' + t + ': ' + JSON.stringify(now));
}
// Chat text without its arguments: a wave, a mod's own tag, one that ends at a space, one in brackets.
const lines = ['Yes.~wyes', 'deployed~job:fin~job:am-wait~w', 'Hi ~wbye all', 'One~z[two words] three'].map(t => (g.ReplayRenderer3D.stripWaveTag || (x => x))(t)).join('|');
if (lines !== 'Yes.|deployed|Hi all|One three') fail('chat arguments: ' + lines);
console.log('ok');
"""


class RendererSampling(unittest.TestCase):
    def test_blend_after_seek_and_surface_underfoot(self):
        r = subprocess.run(["node", "-e", SCRIPT, str(RENDERER_JS)], capture_output=True, text=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stderr + r.stdout)
        self.assertIn("ok", r.stdout)


if __name__ == "__main__":
    unittest.main()
