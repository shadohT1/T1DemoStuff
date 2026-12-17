'use strict';
// Textured WebGL 3D replay renderer + Tribes asset loader + camera switcher for T1 Demo Studio.
(function (global) {
  const clamp = (v, lo, hi) => Math.max(lo, Math.min(hi, v));
  const lerp = (a, b, t) => a + (b - a) * t;
  const lerpAngle = (a, b, t) => a + Math.atan2(Math.sin(b - a), Math.cos(b - a)) * t;
  const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
  const mul = (a, s) => [a[0] * s, a[1] * s, a[2] * s];
  const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
  const hypot3 = (x, y, z) => Math.sqrt(x * x + y * y + z * z);
  const isPow2 = n => n > 0 && (n & (n - 1)) === 0;

  function cameraBasis(yaw, pitch) {
    const cp = Math.cos(pitch), sp = Math.sin(pitch);
    const sy = Math.sin(yaw), cy = Math.cos(yaw);
    const forward = [-sy * cp, cy * cp, sp];
    const right = [cy, sy, 0];
    const up = cross(right, forward);
    return { forward, right, up };
  }

  // Exact DarkStar Euler rotation (column-major 3x3 for GLSL mat3 * vec3).
  function tribesEulerMat3(rx, ry, rz) {
    const sx = Math.sin(rx), cx = Math.cos(rx);
    const sy = Math.sin(ry), cy = Math.cos(ry);
    const sz = Math.sin(rz), cz = Math.cos(rz);
    const r1 = cy * cz, r2 = cy * sz, r3 = sy * cz, r4 = sy * sz;
    return new Float32Array([
      r1 - r4 * sx, r2 + r3 * sx, -cx * sy,
      -cx * sz,     cx * cz,       sx,
      r3 + r2 * sx, r4 - r1 * sx,  cx * cy
    ]);
  }
  const IDENTITY_MAT3 = new Float32Array([1, 0, 0, 0, 1, 0, 0, 0, 1]);

  function teamRgb(team) {
    if (team === 0) return [1.0, 0.37, 0.30];
    if (team === 1) return [0.28, 0.67, 1.0];
    if (team === 2) return [0.98, 0.78, 0.25];
    if (team === 3) return [0.76, 0.45, 1.0];
    return [0.58, 0.90, 0.78];
  }
  function teamCss(team) {
    const [r, g, b] = teamRgb(team);
    return `rgb(${Math.round(r * 255)},${Math.round(g * 255)},${Math.round(b * 255)})`;
  }

  function sampleIndexAt(samples, ms) {
    let lo = 0, hi = samples.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      if (samples[mid][0] <= ms) lo = mid + 1;
      else hi = mid;
    }
    return lo - 1;
  }

  function samplePlayer(actor, ms) {
    const list = actor.samples;
    if (!list || !list.length) return null;
    const i = sampleIndexAt(list, ms);
    if (i < 0) return null;
    const a = list[i];
    const flags = a[6] | 0;
    if (flags & 16) return null; // deleted
    let x = a[1], y = a[2], z = a[3], yaw = a[4], pitch = a[5], vx = 0, vy = 0, vz = 0;
    // Ground distance walked so far: the run cycle phase must follow distance, not time * speed.
    if (!actor._walk) {
      const w = actor._walk = new Float64Array(list.length);
      for (let k = 1; k < list.length; k++) {
        const d = Math.hypot(list[k][1] - list[k - 1][1], list[k][2] - list[k - 1][2]);
        w[k] = w[k - 1] + (d < 40 ? d : 0);
      }
    }
    let walk = actor._walk[i];
    const b = list[i + 1];
    if (b && !((b[6] | 0) & 16) && b[0] > a[0] && b[0] - a[0] <= 500) {
      const dx = b[1] - a[1], dy = b[2] - a[2], dz = b[3] - a[3];
      const dt = (b[0] - a[0]) / 1000;
      if (hypot3(dx, dy, dz) < 40) {
        const f = clamp((ms - a[0]) / (b[0] - a[0]), 0, 1);
        walk = lerp(actor._walk[i], actor._walk[i + 1], f);
        x = lerp(a[1], b[1], f);
        y = lerp(a[2], b[2], f);
        z = lerp(a[3], b[3], f);
        yaw = lerpAngle(a[4], b[4], f);
        pitch = lerp(a[5], b[5], f);
        if (dt > 0.001) { vx = dx / dt; vy = dy / dt; vz = dz / dt; }
      }
    }
    let lastFireMs = -1e9;
    for (let k = i; k >= 0 && list[i][0] - list[k][0] <= 1500; k--) {
      if ((list[k][6] | 0) & 128) { lastFireMs = list[k][0]; break; }
    }
    const weaponId = a.length > 7 ? (a[7] | 0) : -1;
    let sw = i;
    while (sw > 0 && (list[sw - 1].length > 7 ? (list[sw - 1][7] | 0) : -1) === weaponId && list[i][0] - list[sw - 1][0] < 3000) sw--;
    const switchAgeSec = sw > 0 && (list[sw - 1].length > 7 ? (list[sw - 1][7] | 0) : -1) !== weaponId
      ? Math.max(0, (ms - list[sw][0]) / 1000) : 99;
    // Time since the current dead / jetting state began (drives one-shot die / jet sequences)
    const stateSince = bit => {
      let k = i;
      while (k > 0 && ((list[k - 1][6] | 0) & bit) && list[i][0] - list[k - 1][0] < 10000) k--;
      return Math.max(0, (ms - list[k][0]) / 1000);
    };
    return {
      ghost: actor.ghost,
      clientId: actor.clientId,
      team: actor.team,
      name: actor.name,
      shape: actor.shape || 'larmor.dts',
      skin: actor.skin || 'base',
      kind: actor.kind,
      weaponId,
      packId: a.length > 8 ? (a[8] | 0) : -1,
      damage: actor.damage?.[sampleIndexAt(actor.damage, ms)]?.[1] || 0,
      x, y, z, yaw, pitch, vx, vy, vz,
      speed: hypot3(vx, vy, vz),
      dead: !!(flags & 1),
      jetting: !!(flags & 2),
      crouching: !!(flags & 4),
      contact: !!(flags & 8),
      mounted: !!(flags & 32),
      hasFlag: !!(flags & 64),
      fireAgeSec: lastFireMs > -1e8 ? Math.max(0, (ms - lastFireMs) / 1000) : 99,
      switchAgeSec,
      deadSec: (flags & 1) ? stateSince(1) : 0,
      jetSec: (flags & 2) ? stateSince(2) : 0,
      walkSec: walk / 8, // run sequences play at 1x at 8 m/s
      sampleIndex: i
    };
  }

  // Stock Tribes armor sequence choice from recorded movement state (main animation thread).
  // ponytail: no separate "looks" pitch thread; part matrices are world-space so threads can't be layered here.
  function playerSequence(anim, p, timeSec) {
    const has = n => anim.sequences.has(n);
    const pick = (...names) => names.find(has) || null;
    if (p.dead) {
      if (p.crouching && has('crouch die')) return ['crouch die', p.deadSec];
      const dies = [...anim.sequences.keys()].filter(n => n.startsWith('die ')).sort();
      if (!dies.length) return [null, 0];
      return [dies[Math.abs((p.clientId | 0) * 31 + (p.ghost | 0)) % dies.length], p.deadSec];
    }
    if (p.mounted) return [pick('apc pilot', 'flyer root', 'apc root', 'root'), timeSec];
    const fwd = [-Math.sin(p.yaw), Math.cos(p.yaw)], right = [Math.cos(p.yaw), Math.sin(p.yaw)];
    const vF = p.vx * fwd[0] + p.vy * fwd[1], vR = p.vx * right[0] + p.vy * right[1];
    const ground = Math.hypot(vF, vR);
    if (p.jetting && has('jet')) return ['jet', p.jetSec];
    if (!p.contact && ground + Math.abs(p.vz) > 2.5) return [pick('fall', 'fall controlled', 'jump run'), 99];
    const walk = p.walkSec || 0;
    if (p.crouching) {
      if (ground > 0.8) return [pick('crouch forward', 'run'), walk];
      return [pick('crouch root', 'root'), timeSec];
    }
    if (ground > 0.8) {
      if (Math.abs(vR) > Math.abs(vF) * 1.2 && has('side left')) return ['side left', (vR < 0 ? 1 : -1) * walk];
      return vF >= 0 ? [pick('run'), walk] : [pick('runback', 'run'), walk];
    }
    return [pick('root'), timeSec];
  }

  // Stock compass line table (FearGui::CompassHud 004e7e5c, in pixels from the 64 px bitmap centre): N, E, the E bar,
  // W, S and the four diagonal ticks.
  const COMPASS_GLYPHS = [
    [-2, -18, -2, -24, 2, -18, 2, -24],
    [18, 2, 18, -2, 24, -2, 24, 2],
    [21, -2, 21, 2],
    [-24, 4, -18, 2, -24, 0, -18, -2, -24, -4],
    [2, 20, 1, 19, -1, 19, -2, 20, -2, 21, -1, 22, 1, 22, 2, 23, 2, 24, 1, 25, -1, 25, -2, 24],
    [15, -14, 19, -18], [15, 14, 19, 18], [-14, 14, -18, 18], [-14, -14, -18, -18],
  ];

  // One-pixel palette line between integer HUD points, both ends drawn, in the current fill style.
  function hudLine(ctx, x0, y0, x1, y1) {
    const n = Math.max(Math.abs(x1 - x0), Math.abs(y1 - y0));
    for (let i = 0; i <= n; i++) {
      const t = n ? i / n : 0;
      ctx.fillRect(Math.round(x0 + (x1 - x0) * t), Math.round(y0 + (y1 - y0) * t), 1, 1);
    }
  }

  // Weapon image sequences: activation on switch, fire on shot, then reload; chaingun spins while firing.
  // Stock image state sequences (ImageStateMachine): Activate plays "activation"; a disc type (weaponType 3) then
  // reloads (the disc slides into the front cradle) and is Ready with the "spin" thread turning the loaded disc; Fire
  // plays "fire", then Reload holds "reload"'s end pose. A spinning type (1) runs "spin" only while firing.
  function weaponPose(anim, fireAge, switchAge, timeSec, weaponType = 0, ammo = -1) {
    if (!anim) return null;
    const seq = n => anim.sequences.get(n);
    const act = seq('activation'), fire = seq('fire'), reload = seq('reload'), spin = seq('spin'), ambient = seq('ambient');
    const actDur = act ? act.duration : 0;
    if (act && switchAge < actDur) return samplePose(anim, 'activation', switchAge);
    const firedSinceSwitch = fireAge < switchAge;
    if (weaponType === 3 && reload && !firedSinceSwitch && switchAge < actDur + reload.duration)
      return samplePose(anim, 'reload', switchAge - actDur);
    if (fire && fireAge < fire.duration) return samplePose(anim, 'fire', fireAge);
    if (weaponType === 3 && ammo === 0 && fire) return samplePose(anim, 'fire', fire.duration); // NoAmmo: nothing loaded
    if (reload && fire && fireAge < fire.duration + reload.duration) return samplePose(anim, 'reload', fireAge - fire.duration);
    if (spin && (weaponType === 3 || (weaponType === 1 && fireAge < 0.9))) return samplePose(anim, 'spin', timeSec);
    if (reload && (firedSinceSwitch || weaponType === 3)) return samplePose(anim, 'reload', reload.duration);
    if (ambient && ambient.cyclic) return samplePose(anim, 'ambient', timeSec);
    if (act) return samplePose(anim, 'activation', actDur);
    return null;
  }

  function sampleHud(hudSamples, ms) {
    if (!hudSamples || !hudSamples.length) return null;
    const i = sampleIndexAt(hudSamples, ms);
    if (i < 0) return null;
    const a = hudSamples[i];
    const b = hudSamples[i + 1];
    let health = a[1], energy = a[2], damageFlash = a[3];
    if (b && b[0] > a[0] && b[0] - a[0] <= 300) {
      const f = clamp((ms - a[0]) / (b[0] - a[0]), 0, 1);
      health = lerp(a[1], b[1], f);
      energy = lerp(a[2], b[2], f);
      damageFlash = lerp(a[3], b[3], f);
    }
    const fireCount = a[10] | 0;
    let lastFireMs = -1e9;
    if (fireCount > 0) {
      let k = i;
      while (k > 0 && (hudSamples[k - 1][10] | 0) === fireCount) k--;
      if (k > 0 || (hudSamples[0][10] | 0) > 0) lastFireMs = hudSamples[k][0];
    }
    let sw = i;
    while (sw > 0 && (hudSamples[sw - 1][4] | 0) === (a[4] | 0) && a[0] - hudSamples[sw - 1][0] < 3000) sw--;
    const switchAgeSec = sw > 0 && (hudSamples[sw - 1][4] | 0) !== (a[4] | 0) ? Math.max(0, (ms - hudSamples[sw][0]) / 1000) : 99;
    return {
      switchAgeSec,
      health: clamp(health, 0, 1),
      energy: clamp(energy, 0, 1),
      damageFlash: clamp(damageFlash, 0, 1),
      weaponId: a[4] | 0,
      ammo: a[5] | 0,
      packId: a[6] | 0,
      grenades: a[7] | 0,
      mines: a[8] | 0,
      kit: a[9] | 0,
      fireCount,
      fireAgeSec: lastFireMs > -1e8 ? Math.max(0, (ms - lastFireMs) / 1000) : 99,
      sensor: a[11] | 0, // control state sensor bits: 1 pinged, 2 jammed
      sensorSec: (() => { let k = i; while (k > 0 && (hudSamples[k - 1][11] | 0) === (a[11] | 0)) k--; return Math.max(0, (ms - hudSamples[k][0]) / 1000); })()
    };
  }

  function sampleTeamScores(teamNames, teamScores, ms) {
    if (!teamScores || !teamScores.length) return [];
    const cur = new Map();
    for (const s of teamScores) {
      if (s[0] > ms) break;
      cur.set(s[1] | 0, s[2] | 0);
    }
    const out = [];
    for (const [tid, score] of [...cur.entries()].sort((a, b) => a[0] - b[0])) {
      const raw = (teamNames && teamNames[tid]) || `T${tid}`;
      const words = raw.trim().split(/\s+/).filter(Boolean);
      const abbr = words.length >= 2 ? words.map(w => w[0]).join('').toUpperCase().slice(0, 3) : raw.toUpperCase().slice(0, 3);
      out.push({ team: tid, name: raw, abbr, score });
    }
    return out;
  }

  function stripWaveTag(text) {
    // As the game's chat display cuts them: an argument runs from its ~ up to the next space, or ~x[...] to the bracket.
    return (text || '').replace(/~.\[[^\]]*(\]|$)|~[^ ]*( |$)/g, '').replace(/<[^>]+>/g, '').trim();
  }

  // The flag status sprites (1.11 .bmp and 1.40 .png) carry no transparency: pure black is the background.
  function keyBlack(bmp) {
    const c = new OffscreenCanvas(bmp.width, bmp.height), g = c.getContext('2d');
    g.drawImage(bmp, 0, 0); bmp.close();
    const img = g.getImageData(0, 0, c.width, c.height), d = img.data;
    for (let i = 0; i < d.length; i += 4) if (d[i] <= 2 && d[i + 1] <= 2 && d[i + 2] <= 2) d[i + 3] = 0;
    g.putImageData(img, 0, 0);
    return createImageBitmap(c);
  }

  // Where a fixture is: doors and elevators move. fade: 1 solid, 0 gone (an open force field fades out in 2.5 s).
  function staticPlace(s, ms) {
    const list = s.moves;
    if (!list?.length) return { pos: [s.x, s.y, s.z], rot: [s.rotX || 0, s.rotY || 0, s.rotZ || 0], fade: 1 };
    const a = list[Math.max(0, sampleIndexAt(list, ms))], b = list[list.indexOf(a) + 1];
    // Updates come every 0.1 to 0.3 s while it moves; the first one after standing still is a jump, as in the game.
    const f = b && b[0] - a[0] <= 500 ? clamp((ms - a[0]) / (b[0] - a[0]), 0, 1) : 0;
    const at = k => f ? lerp(a[k], b[k], f) : a[k];
    const far = clamp((Math.max(ms, a[0]) - a[8]) / 2500, 0, 1);
    return {
      pos: [at(1), at(2), at(3)],
      rot: [4, 5, 6].map(k => f ? lerpAngle(a[k], b[k], f) : a[k]),
      fade: a[7] === 1 ? 1 - far : a[7] === 2 ? far : 1
    };
  }

  function sampleVehicle(actor, ms) {
    const list = actor.samples;
    if (!list || !list.length) return null;
    const i = sampleIndexAt(list, ms);
    if (i < 0) return null;
    const a = list[i];
    const hasFull = a.length >= 8;
    const flags = (hasFull ? a[7] : a[6]) | 0;
    if (flags & 16) return null;
    let x = a[1], y = a[2], z = a[3], rotZ = a[4], rotX = hasFull ? a[5] : 0, rotY = hasFull ? a[6] : a[5];
    let vx = 0, vy = 0, vz = 0;
    const b = list[i + 1];
    if (b && !(((b.length >= 8 ? b[7] : b[6]) | 0) & 16) && b[0] > a[0] && b[0] - a[0] <= 500) {
      const dx = b[1] - a[1], dy = b[2] - a[2], dz = b[3] - a[3];
      const dt = (b[0] - a[0]) / 1000;
      if (hypot3(dx, dy, dz) < 80) {
        const f = clamp((ms - a[0]) / (b[0] - a[0]), 0, 1);
        x = lerp(a[1], b[1], f);
        y = lerp(a[2], b[2], f);
        z = lerp(a[3], b[3], f);
        rotZ = lerpAngle(a[4], b[4], f);
        if (hasFull && b.length >= 8) {
          rotX = lerpAngle(a[5], b[5], f);
          rotY = lerpAngle(a[6], b[6], f);
        }
        if (dt > 0.001) { vx = dx / dt; vy = dy / dt; vz = dz / dt; }
      }
    }
    return {
      ghost: actor.ghost,
      team: actor.team,
      name: actor.name,
      shape: actor.shape || 'flyer',
      x, y, z, rotX, rotY, rotZ, yaw: rotZ, pitch: rotX,
      speed: hypot3(vx, vy, vz),
      jetting: false,
      dead: false
    };
  }

  function sampleProjectile(actor, ms, gravity) {
    const list = actor.samples;
    if (!list || !list.length) return null;
    const i = sampleIndexAt(list, ms);
    if (i < 0) return null;
    const a = list[i];
    const flags = a[7] | 0;
    if (flags & 16) return null;
    const age = (ms - a[0]) / 1000;
    const exploded = !!(flags & 1);
    const isBeam = !!(flags & 2);
    if (exploded) {
      if (age > 0.28) return null;
      return { cls: actor.class, shape: actor.shape || '', x: a[1], y: a[2], z: a[3], exploded: true, flash: 1 - age / 0.28 };
    }
    const resting = !!(flags & 4); // grenade, mortar or hand grenade lying still
    if (age > 6.0 && !resting) return null;
    if (isBeam) {
      if (age > 0.35) return null;
      return { cls: actor.class, shape: actor.shape || '', x: a[1], y: a[2], z: a[3], ex: a[4], ey: a[5], ez: a[6], beam: true };
    }
    const lobbed = actor.class === 'Grenade' || actor.class === 'Mine';
    const g = lobbed && !resting ? gravity : 0.0; // the mission's, as the indexer used
    let x = a[1] + a[4] * age;
    let y = a[2] + a[5] * age;
    let z = a[3] + a[6] * age + 0.5 * g * age * age;
    const next = list[i + 1];
    // No terrain or bounces here: distribute only the endpoint discrepancy across the span so a true ballistic
    // arc keeps its real speed and shape while still arriving at the next server position without a jump.
    if (lobbed && !resting && next && next[0] > a[0] && !(next[7] & 16)) {
      const span = (next[0] - a[0]) / 1000;
      const w = Math.min(1, age / span);
      x += (next[1] - (a[1] + a[4] * span)) * w;
      y += (next[2] - (a[2] + a[5] * span)) * w;
      z += (next[3] - (a[3] + a[6] * span + 0.5 * g * span * span)) * w;
    }
    const totalAge = Math.max(0, (ms - list[0][0]) / 1000);
    return { ghost: actor.ghost, cls: actor.class, shape: actor.shape || '', x, y, z, vx: a[4], vy: a[5], vz: a[6] + g * age, age, totalAge, resting, exploded: false, beam: false };
  }

  function sampleControl(controls, ms) {
    if (!controls || !controls.length) return null;
    const i = sampleIndexAt(controls, ms);
    if (i < 0) return null;
    const a = controls[i];
    const b = controls[i + 1];
    let x = a[3], y = a[4], z = a[5], yaw = a[6], pitch = a[7], dist = a[9];
    if (b && b[1] === a[1] && b[2] === a[2] && b[8] === a[8] && b[0] > a[0] && b[0] - a[0] <= 250) {
      const d = hypot3(b[3] - a[3], b[4] - a[4], b[5] - a[5]);
      if (d < 25) {
        const f = clamp((ms - a[0]) / (b[0] - a[0]), 0, 1);
        x = lerp(a[3], b[3], f);
        y = lerp(a[4], b[4], f);
        z = lerp(a[5], b[5], f);
        yaw = lerpAngle(a[6], b[6], f);
        pitch = lerp(a[7], b[7], f);
        dist = lerp(a[9], b[9], f);
      }
    }
    return { kind: a[1] | 0, ghost: a[2] | 0, x, y, z, yaw, pitch, targetGhost: a[8] | 0, orbitDist: dist };
  }

  function pushTri(out, a, b, c, col) {
    out.push(a[0], a[1], a[2], col[0], col[1], col[2],
             b[0], b[1], b[2], col[0], col[1], col[2],
             c[0], c[1], c[2], col[0], col[1], col[2]);
  }
  function pushBox(out, cx, cy, cz, sx, sy, sz, yaw, col) {
    const hx = sx * 0.5, hy = sy * 0.5, hz = sz * 0.5;
    const c = Math.cos(yaw), s = Math.sin(yaw);
    const xf = (lx, ly, lz) => [cx + lx * c - ly * s, cy + lx * s + ly * c, cz + lz];
    const p = [
      xf(-hx, -hy, -hz), xf(hx, -hy, -hz), xf(hx, hy, -hz), xf(-hx, hy, -hz),
      xf(-hx, -hy,  hz), xf(hx, -hy,  hz), xf(hx, hy,  hz), xf(-hx, hy,  hz)
    ];
    const top = [col[0] * 1.12, col[1] * 1.12, col[2] * 1.12];
    const side1 = [col[0] * 0.90, col[1] * 0.90, col[2] * 0.90];
    const side2 = [col[0] * 0.72, col[1] * 0.72, col[2] * 0.72];
    const bot = [col[0] * 0.52, col[1] * 0.52, col[2] * 0.52];
    pushTri(out, p[4], p[5], p[6], top); pushTri(out, p[4], p[6], p[7], top);
    pushTri(out, p[0], p[2], p[1], bot); pushTri(out, p[0], p[3], p[2], bot);
    pushTri(out, p[0], p[1], p[5], side1); pushTri(out, p[0], p[5], p[4], side1);
    pushTri(out, p[2], p[3], p[7], side1); pushTri(out, p[2], p[7], p[6], side1);
    pushTri(out, p[1], p[2], p[6], side2); pushTri(out, p[1], p[6], p[5], side2);
    pushTri(out, p[3], p[0], p[4], side2); pushTri(out, p[3], p[4], p[7], side2);
  }
  function pushLine(out, a, b, col) {
    out.push(a[0], a[1], a[2], col[0], col[1], col[2],
             b[0], b[1], b[2], col[0], col[1], col[2]);
  }

  function parseBatches(buf, offset = 0) {
    const dv = new DataView(buf);
    const td = new TextDecoder();
    let p = offset;
    const count = dv.getUint32(p, true); p += 4;
    const batches = [];
    for (let i = 0; i < count; i++) {
      const nameLen = dv.getUint16(p, true); p += 2;
      const texName = td.decode(new Uint8Array(buf, p, nameLen)); p += nameLen;
      const flags = dv.getUint8(p), surface = dv.getUint8(p + 1); p += 2;
      const vCount = dv.getUint32(p, true); p += 4;
      const iCount = dv.getUint32(p, true); p += 4;
      const vBytes = vCount * 9 * 4;
      const verts = new Float32Array(buf.slice(p, p + vBytes)); p += vBytes;
      const iBytes = iCount * 4;
      const indices = new Uint32Array(buf.slice(p, p + iBytes)); p += iBytes;
      batches.push({ texName, flags, surface, vCount, iCount, verts, indices });
    }
    return { batches, nextOffset: p };
  }

  // Surface type and corner heights (counterclockwise) of every terrain square, from its batch (each square is four
  // vertices, the low corner first). An empty square has no height (NaN).
  function terrainGround(batches) {
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity, step = 0;
    for (const { verts: v } of batches) for (let i = 0; i < v.length; i += 36) {
      step = step || v[i + 9] - v[i];
      minX = Math.min(minX, v[i]); maxX = Math.max(maxX, v[i]); minY = Math.min(minY, v[i + 1]); maxY = Math.max(maxY, v[i + 1]);
    }
    if (!(step > 0)) return null;
    const nx = Math.round((maxX - minX) / step) + 1, ny = Math.round((maxY - minY) / step) + 1;
    const types = new Uint8Array(nx * ny), heights = new Float32Array(nx * ny * 4).fill(NaN);
    for (const { verts: v, surface } of batches) for (let i = 0; i < v.length; i += 36) {
      const at = Math.round((v[i + 1] - minY) / step) * nx + Math.round((v[i] - minX) / step);
      types[at] = surface;
      for (let k = 0; k < 4; k++) heights[at * 4 + k] = v[i + k * 9 + 2];
    }
    return { minX, minY, step, nx, ny, types, heights };
  }

  // A building's faces: [x0, y0, z0, x1, y1, z1, x2, y2, z2, surface type, is a floor (not a wall)], and their box.
  function interiorFaces(batches) {
    const tris = [], min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
    for (const { verts: v, indices, surface } of batches) for (let i = 0; i + 2 < indices.length; i += 3) {
      const t = [];
      for (let k = 0; k < 3; k++) for (let a = 0; a < 3; a++) {
        const c = v[indices[i + k] * 9 + a];
        t.push(c); min[a] = Math.min(min[a], c); max[a] = Math.max(max[a], c);
      }
      t.push(surface, Math.abs(v[indices[i] * 9 + 5]) > 0.3);
      tris.push(t);
    }
    return { tris, min, max };
  }

  // Where the line through p along an axis (0 x, 1 y, 2 z) meets a face, as a coordinate on that axis; NaN if it misses.
  function faceOnAxis(t, axis, p) {
    const i = (axis + 1) % 3, j = (axis + 2) % 3;
    const d = (t[3 + j] - t[6 + j]) * (t[i] - t[6 + i]) + (t[6 + i] - t[3 + i]) * (t[j] - t[6 + j]);
    if (!d) return NaN;
    const u = ((t[3 + j] - t[6 + j]) * (p[i] - t[6 + i]) + (t[6 + i] - t[3 + i]) * (p[j] - t[6 + j])) / d;
    const w = ((t[6 + j] - t[j]) * (p[i] - t[6 + i]) + (t[i] - t[6 + i]) * (p[j] - t[6 + j])) / d;
    return u < 0 || w < 0 || u + w > 1 ? NaN : u * t[axis] + w * t[3 + axis] + (1 - u - w) * t[6 + axis];
  }

  // A shape's faces as it stands at rest: its vertices are kept per part, in that part's own place.
  function shapeFaces(batches, anim) {
    return interiorFaces(batches.map(b => {
      if (!anim || !b.parts) return b;
      const verts = b.verts.slice();
      for (let i = 0; i < b.parts.length; i++) {
        const m = b.parts[i] * 12, v = i * 9, [x, y, z] = [verts[v], verts[v + 1], verts[v + 2]];
        for (let k = 0; k < 3; k++) verts[v + k] = anim.rest[m + k * 4] * x + anim.rest[m + k * 4 + 1] * y + anim.rest[m + k * 4 + 2] * z + anim.rest[m + k * 4 + 3];
      }
      return { ...b, verts };
    }));
  }

  // Whether the segment from a along d meets faces standing at pos. how: 'front' for their front sides alone, as the game
  // tests a shape (CelAnimMesh::collideLine), 'box' for just their box, as it tests an item.
  function meetsFaces(faces, pos, rot, a, d, how = '') {
    const { min, max, tris } = faces;
    const near = faces.reach ??= Math.hypot(...min.map((c, i) => Math.max(Math.abs(c), Math.abs(max[i]))));
    const ax = a[0] - pos[0], ay = a[1] - pos[1], az = a[2] - pos[2];
    const f = clamp(-(ax * d[0] + ay * d[1] + az * d[2]) / (d[0] * d[0] + d[1] * d[1] + d[2] * d[2] || 1), 0, 1);
    if (!(hypot3(ax + d[0] * f, ay + d[1] * f, az + d[2] * f) <= near)) return false;
    const m = tribesEulerMat3(...rot);
    const local = v => [0, 3, 6].map(i => m[i] * v[0] + m[i + 1] * v[1] + m[i + 2] * v[2]);
    const p = local([ax, ay, az]), q = local(d);
    let t0 = 0, t1 = 1; // the part of the segment inside the box
    for (let k = 0; k < 3; k++) {
      const lo = (min[k] - p[k]) / q[k], hi = (max[k] - p[k]) / q[k];
      if (q[k]) { t0 = Math.max(t0, Math.min(lo, hi)); t1 = Math.min(t1, Math.max(lo, hi)); }
      else if (p[k] < min[k] || p[k] > max[k]) t1 = -1;
    }
    return t0 <= t1 && (how === 'box' || tris.some(t => crossesFace(t, p, q, how === 'front')));
  }

  // Whether the segment from a to a + d passes through a face (front: from its front side).
  function crossesFace(t, a, d, front = false) {
    const e1x = t[3] - t[0], e1y = t[4] - t[1], e1z = t[5] - t[2], e2x = t[6] - t[0], e2y = t[7] - t[1], e2z = t[8] - t[2];
    const px = d[1] * e2z - d[2] * e2y, py = d[2] * e2x - d[0] * e2z, pz = d[0] * e2y - d[1] * e2x;
    const det = e1x * px + e1y * py + e1z * pz;
    if (front ? det < 1e-9 : Math.abs(det) < 1e-9) return false;
    const sx = a[0] - t[0], sy = a[1] - t[1], sz = a[2] - t[2], u = (sx * px + sy * py + sz * pz) / det;
    if (u < 0 || u > 1) return false;
    const qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
    const v = (d[0] * qx + d[1] * qy + d[2] * qz) / det;
    if (v < 0 || u + v > 1) return false;
    const f = (e2x * qx + e2y * qy + e2z * qz) / det;
    return f > 0 && f < 1;
  }

  // The sides of p with no wall, floor or ceiling in the way: bits 1 and 2 along +x and -x, then y and z.
  function openSides(tris, p) {
    let open = 63;
    for (const t of tris) for (let axis = 0; axis < 3; axis++) {
      if (!(open >> (2 * axis) & 3)) continue;
      const at = faceOnAxis(t, axis, p);
      if (at > p[axis]) open &= ~(1 << (2 * axis)); else if (at < p[axis]) open &= ~(2 << (2 * axis));
      if (!open) return 0;
    }
    return open;
  }

  // Rain and snow (Snowfall::Image): drops fall at the wind's speed inside a ball round the camera and are drawn as flat
  // shapes, without haze or light. Where each one is follows from the time alone, so a paused, sought or exported frame
  // shows the same weather. w = the scene's weather entry. Returns triangles in the fx shader's layout.
  // ponytail: a flake's drift is a steady sway of the stock ±5 m/s, not its random jumps.
  const DROPS = 4096, FX_STRIDE = 9;
  const hash01 = n => { const s = Math.sin(n * 12.9898) * 43758.5453; return s - Math.floor(s); };
  let dropSeeds, dropVerts;
  function weatherVerts(w, ms, cam, basis, near) {
    const rain = w[2] === 2, R = rain ? 110 : 200, box = 2 * R, t = ms / 1000, fall = rain ? 2 : 1;
    dropSeeds ||= Float32Array.from({ length: DROPS * 3 }, (_, i) => hash01(i + 1));
    dropVerts ||= new Float32Array(DROPS * 12 * FX_STRIDE);
    // The stock count is for the ball; drops are spread over the cube around it, which holds 6/π times as many.
    const count = Math.min(DROPS, Math.round((rain ? 2048 : 1024) * w[3] * 6 / Math.PI));
    const grey = rain ? 170 / 255 : 1, alpha = rain ? 0.55 : 1;
    const { right, up, forward } = basis, [cx, cy, cz] = cam.pos;
    const len = hypot3(w[4], w[5], 1), dir = [w[4] / len, w[5] / len, -1 / len];
    const side = cross(forward, dir);
    const out = dropVerts;
    let o = 0;
    const vert = (x, y, z) => {
      out[o] = x; out[o + 1] = y; out[o + 2] = z; out[o + 3] = out[o + 4] = 0.5;
      out[o + 5] = out[o + 6] = out[o + 7] = grey; out[o + 8] = alpha; o += FX_STRIDE;
    };
    for (let i = 0; i < count; i++) {
      const a = dropSeeds[i * 3], b = dropSeeds[i * 3 + 1], c = dropSeeds[i * 3 + 2];
      // Offset from the camera, wrapped into the cube; the drop itself stays put in the world as the camera moves.
      let x = a * box + w[4] * fall * t - cx, y = b * box + w[5] * fall * t - cy, z = c * box + w[6] * fall * t - cz;
      if (!rain) {
        const f = 2 + a * 2, g = 5 / f;
        x += g * Math.sin(f * t + b * 6.28); y += g * Math.sin(f * t + c * 6.28); z += g * Math.sin(f * t + a * 6.28);
      }
      x -= Math.floor((x + R) / box) * box; y -= Math.floor((y + R) / box) * box; z -= Math.floor((z + R) / box) * box;
      const depth = x * forward[0] + y * forward[1] + z * forward[2];
      if (depth < near || x * x + y * y + z * z > R * R) continue;
      x += cx; y += cy; z += cz;
      if (rain) {
        // A kite 2.25 m long and 0.15 m wide, thin end up. Not the engine's: never thinner than a pixel of the game's
        // 640 wide screen, as antialiasing at today's sizes fades the far ones out.
        const half = Math.max(0.075, depth / 640);
        const ex = x + dir[0] * 2, ey = y + dir[1] * 2, ez = z + dir[2] * 2;
        for (const s of [-half, half]) {
          vert(x, y, z);
          vert(ex + side[0] * s, ey + side[1] * s, ez + side[2] * s);
          vert(x + dir[0] * 2.25, y + dir[1] * 2.25, z + dir[2] * 2.25);
        }
        continue;
      }
      // Six points round the flake, 0.3 to 0.75 m: a star or a hexagon near by, one triangle beyond 150 m.
      const m = 0.3 + 0.45 * i / count;
      const p = (r, u) => vert(x + (right[0] * r * 0.86 + up[0] * u) * m, y + (right[1] * r * 0.86 + up[1] * u) * m, z + (right[2] * r * 0.86 + up[2] * u) * m);
      p(0, 1); p(1, -0.5); p(-1, -0.5);
      if (depth > 150) continue;
      p(0, -1); p(-1, 0.5); p(1, 0.5);
      if ((i & 3) === 0) continue;
      p(0, 1); p(1, 0.5); p(1, -0.5);
      p(0, 1); p(-1, 0.5); p(-1, -0.5);
    }
    return out.subarray(0, o);
  }

  // Optional "ANM1" block after a shape's batches (see TribesGameFiles.TryBuildAnimatedShapeBinary):
  // per-vertex rigid part indices + rest pose + sampled DTS sequences as per-part 3x4 row matrices.
  const MAX_PARTS = 64;
  function parseShapeAnim(buf, p, batches) {
    if (buf.byteLength < p + 8) return null;
    const dv = new DataView(buf);
    if (String.fromCharCode(dv.getUint8(p), dv.getUint8(p + 1), dv.getUint8(p + 2), dv.getUint8(p + 3)) !== 'ANM1') return null;
    p += 4;
    const parts = dv.getUint32(p, true); p += 4;
    const nodeCount = dv.getUint8(p); p += 1;
    const nodes = new Map();
    for (let k = 0; k < nodeCount; k++) {
      const len = dv.getUint8(p); p += 1;
      nodes.set(new TextDecoder().decode(new Uint8Array(buf, p, len)), parts + k); p += len;
    }
    const n = (parts + nodeCount) * 12;
    const readF = count => { const a = new Float32Array(count); for (let i = 0; i < count; i++, p += 4) a[i] = dv.getFloat32(p, true); return a; };
    const rest = readF(n);
    for (const b of batches) {
      const a = new Float32Array(b.vCount);
      for (let i = 0; i < b.vCount; i++, p += 2) a[i] = dv.getUint16(p, true);
      b.parts = a;
    }
    const seqCount = dv.getUint32(p, true); p += 4;
    const td = new TextDecoder();
    const sequences = new Map();
    const seqNames = []; // by DTS sequence number, as a ghost's threads name them
    for (let s = 0; s < seqCount; s++) {
      const len = dv.getUint16(p, true); p += 2;
      const name = td.decode(new Uint8Array(buf, p, len)).toLowerCase(); p += len;
      seqNames.push(name);
      const duration = dv.getFloat32(p, true); p += 4;
      const cyclic = dv.getUint8(p) === 1; p += 1;
      const frameCount = dv.getUint16(p, true); p += 2;
      const frames = [];
      for (let f = 0; f < frameCount; f++) frames.push(readF(n));
      if (!sequences.has(name)) sequences.set(name, { name, duration, cyclic, frames });
    }
    return { parts, nodes, rest, sequences, seqNames, scratch: new Float32Array(n), turret: parseTurret(dv, p, parts, nodeCount - 1) };
  }

  // Optional "TRE1" block after the sequences: a turret's node tree and what each of its threads moves.
  function parseTurret(dv, p, parts, mounts) {
    if (dv.byteLength < p + 4 || dv.getUint32(p) !== 0x54524531) return null;
    p += 4;
    const u16 = () => { p += 2; return dv.getUint16(p - 2, true); };
    const f32 = count => { const a = new Float32Array(count); for (let i = 0; i < count; i++, p += 4) a[i] = dv.getFloat32(p, true); return a; };
    const nodes = Array.from({ length: u16() }, () => { const parent = (u16() << 16) >> 16; return { parent, rest: f32(12) }; });
    const slots = Array.from({ length: parts }, () => ({ node: u16(), at: f32(3) }));
    for (let i = 0; i < mounts; i++) slots.push({ node: u16(), at: [0, 0, 0] });
    const [low, high] = f32(2), threads = new Map();
    for (let n = dv.getUint8(p++); n > 0; n--) {
      let name = '';
      for (let len = u16(); len > 0; len--) name += String.fromCharCode(dv.getUint8(p++));
      const duration = f32(1)[0], frames = u16(), moved = new Map();
      for (let m = u16(); m > 0; m--) moved.set(u16(), f32(frames * 12));
      threads.set(name, { duration, frames, moved, drawn: new Uint8Array(dv.buffer.slice(p, p += frames * parts)) });
    }
    return { nodes, slots, low, high, threads, worlds: nodes.map(() => new Float32Array(12)), local: new Float32Array(12) };
  }

  // The shape's own box, last in its file when it has one.
  function parseShapeBox(buf) {
    const p = buf.byteLength - 28;
    if (p < 0 || new DataView(buf).getUint32(p) !== 0x424f5831) return null;
    const v = new Float32Array(buf.slice(p + 4));
    return { min: v.slice(0, 3), max: v.slice(3), tris: [] };
  }

  // Optional "MRF1" block: whole-mesh frames of a cel-animated DTS (jet flames). Returns frame timing.
  function parseShapeMorph(buf, p, batches) {
    if (buf.byteLength < p + 13) return null;
    const dv = new DataView(buf);
    if (String.fromCharCode(dv.getUint8(p), dv.getUint8(p + 1), dv.getUint8(p + 2), dv.getUint8(p + 3)) !== 'MRF1') return null;
    p += 4;
    const frameCount = dv.getUint32(p, true); p += 4;
    const duration = dv.getFloat32(p, true); p += 4;
    const cyclic = dv.getUint8(p) === 1; p += 1;
    for (const b of batches) b.frames = [];
    for (let f = 0; f < frameCount; f++) {
      for (const b of batches) {
        const n = b.vCount * 9;
        b.frames.push(new Float32Array(buf.slice(p, p + n * 4))); p += n * 4;
      }
    }
    return { frameCount, duration, cyclic };
  }
  function morphFrame(morph, timeSec) {
    let u = timeSec / Math.max(0.001, morph.duration);
    u = morph.cyclic ? u - Math.floor(u) : clamp(u, 0, 1);
    return Math.min(morph.frameCount - 1, Math.floor(u * (morph.cyclic ? morph.frameCount : morph.frameCount - 1) + (morph.cyclic ? 0 : 0.5)));
  }

  // Shape-space 3x4 row matrix of a mount node ('dummy eye', 'dummy hand', 'dummy midback', 'dummy lowback', 'dummy muzzle').
  function nodeMatrix(anim, pose, key) {
    const slot = anim && anim.nodes.get(key);
    if (slot == null) return null;
    const m = (pose || anim.rest).subarray(slot * 12, slot * 12 + 12);
    return (m[0] === 0 && m[5] === 0 && m[10] === 0 && m[3] === 0) ? null : m;
  }
  const xformPoint = (m, v) => [m[0] * v[0] + m[1] * v[1] + m[2] * v[2] + m[3], m[4] * v[0] + m[5] * v[1] + m[6] * v[2] + m[7], m[8] * v[0] + m[9] * v[1] + m[10] * v[2] + m[11]];
  // Column-major mat3 product a*b (GLSL layout, as tribesEulerMat3 returns) and row-matrix rotation -> column-major.
  function mat3Mul(a, b) {
    const o = new Float32Array(9);
    for (let c = 0; c < 3; c++) for (let r = 0; r < 3; r++)
      o[c * 3 + r] = a[r] * b[c * 3] + a[3 + r] * b[c * 3 + 1] + a[6 + r] * b[c * 3 + 2];
    return o;
  }
  const rowsToMat3 = m => new Float32Array([m[0], m[4], m[8], m[1], m[5], m[9], m[2], m[6], m[10]]);
  const mat3Apply = (r, v) => [r[0] * v[0] + r[3] * v[1] + r[6] * v[2], r[1] * v[0] + r[4] * v[1] + r[7] * v[2], r[2] * v[0] + r[5] * v[1] + r[8] * v[2]];

  // Stock image local transform (Player_getImageMountTransform): Euler(mountRotation) at mountOffset, inside the
  // mount frame (pos, rot). mount = [mountPoint, ox, oy, oz, rx, ry, rz] from the image datablock.
  // ponytail: WeaponPullback (server-side, added to oy for mount point 0) is not in the recording, so it stays 0.
  function imageLocal(mount, pos, rot) {
    if (!mount) return [pos, rot];
    return [add(pos, mat3Apply(rot, [mount[1], mount[2], mount[3]])), mat3Mul(rot, tribesEulerMat3(mount[4], mount[5], mount[6]))];
  }

  // Stock run time transition (RenderInstance.StartTransition, 0.12 s): when a player's sequence changes, blend from the
  // last drawn pose. State lives on the actor; a seek (time going back or jumping over 250 ms) cuts without a blend.
  // Returns a per-actor buffer, so callers may keep it while other players reuse anim.scratch.
  function blendTransition(holder, seqName, pose, ms) {
    if (!pose) return pose;
    const n = pose.length;
    let st = holder._seqBlend;
    if (!st || st.prev.length !== n)
      st = holder._seqBlend = { seq: seqName, start: -1e9, last: -1e9, prev: new Float32Array(n), from: new Float32Array(n), out: new Float32Array(n) };
    const continuous = ms >= st.last && ms - st.last < 250;
    // Within one sequence too: after a seek back, a blend started later would run at a negative f and fling the parts.
    if (!continuous) st.start = -1e9;
    if (seqName !== st.seq) {
      st.start = continuous ? ms : -1e9;
      if (continuous) st.from.set(st.prev);
      st.seq = seqName;
    }
    st.last = ms;
    const f = (ms - st.start) / 120;
    if (f >= 1) st.out.set(pose);
    else {
      const a = st.from, out = st.out;
      for (let o = 0; o < n; o += 12) {
        const aHidden = a[o] === 0 && a[o + 5] === 0 && a[o + 10] === 0 && a[o + 1] === 0;
        const bHidden = pose[o] === 0 && pose[o + 5] === 0 && pose[o + 10] === 0 && pose[o + 1] === 0;
        const src = (aHidden || bHidden) ? (f < 0.5 ? a : pose) : null;
        for (let k = 0; k < 12; k++) out[o + k] = src ? src[o + k] : a[o + k] + (pose[o + k] - a[o + k]) * f;
      }
    }
    st.prev.set(st.out);
    return st.out;
  }

  // Pose at sequence time (seconds). Cyclic sequences wrap; one-shots clamp on their last frame.
  function samplePose(anim, seqName, timeSec) {
    const seq = seqName && anim.sequences.get(seqName);
    if (!seq) return anim.rest;
    const fc = seq.frames.length;
    let u = timeSec / Math.max(0.001, seq.duration);
    u = seq.cyclic ? u - Math.floor(u) : clamp(u, 0, 1);
    const fpos = u * (seq.cyclic ? fc : fc - 1);
    const i0 = Math.min(fc - 1, Math.floor(fpos));
    const i1 = seq.cyclic ? (i0 + 1) % fc : Math.min(fc - 1, i0 + 1);
    const f = fpos - Math.floor(fpos);
    const a = seq.frames[i0], b = seq.frames[i1], out = anim.scratch;
    const slots = anim.parts + anim.nodes.size;
    for (let p = 0; p < slots; p++) {
      const o = p * 12;
      // Hidden parts are zero matrices: switch visibility discretely instead of shrinking.
      const aHidden = a[o] === 0 && a[o + 5] === 0 && a[o + 10] === 0 && a[o + 1] === 0;
      const bHidden = b[o] === 0 && b[o + 5] === 0 && b[o + 10] === 0 && b[o + 1] === 0;
      const src = (aHidden || bHidden) ? (f < 0.5 ? a : b) : null;
      for (let k = 0; k < 12; k++) out[o + k] = src ? src[o + k] : a[o + k] + (b[o + k] - a[o + k]) * f;
    }
    return out;
  }

  // Repair gun, targeting laser and ELF gun (shotgun.dts) fire beams: no gunshot muzzle flash.
  const isBeamWeapon = shapeKey => /^(repairgun|paintgun|shotgun)(\.dts)?$/.test(shapeKey);

  // Static shapes as they stand in play: a one-shot "deploy" (deployables) or "power" (base turrets) held at its
  // end, except mine.dts, which stands on its legs at deploy 0 (its end buries it); a cyclic power, ambient or idle
  // (radars, generators, solar panels, flags) runs on the clock. Otherwise the rest pose (null).
  // ponytail: one sequence per shape, since each exported pose holds a single thread; a deployable with its own
  // cyclic thread shows deployed and still.
  function staticPose(anim, shapeKey, timeSec) {
    if (!anim) return null;
    const seqs = anim.sequences;
    const deploy = seqs.get('deploy');
    if (deploy && !deploy.cyclic) return samplePose(anim, 'deploy', /^mine(\.dts)?$/.test(shapeKey) ? 0 : deploy.duration);
    const power = seqs.get('power');
    if (power && !power.cyclic) return samplePose(anim, 'power', power.duration);
    for (const name of ['power', 'ambient', 'idle']) {
      const s = seqs.get(name);
      if (s && s.cyclic) return samplePose(anim, name, timeSec);
    }
    return null;
  }

  // Where a turret's threads stand at ms (0-1 each), as the game runs them: it opens over its power sequence with the
  // barrel level, plays its fire sequence from the start at each shot and holds its end, and to close turns back to 0
  // first, then runs power backward. One without a power sequence (deployed) only turns and aims, and shows no shot.
  // The aim comes several times a second and the game jumps to each; here it glides over the last 250 ms before one.
  function turretThreads(turret, list, ms) {
    const i = Math.max(0, sampleIndexAt(list, ms)), a = list[i], b = list[i + 1];
    const raised = rad => turret.high === turret.low ? 0.5 : clamp((rad - turret.low) / (turret.high - turret.low), 0, 1);
    const up = s => s[6] ? raised(s[2]) : s[2];
    let [, rot, , state, since, shot] = a, elevate = up(a);
    const f = b ? clamp(1 - (b[0] - ms) / Math.min(250, Math.max(1, b[0] - a[0])), 0, 1) : 0;
    if (f > 0) {
      rot += (b[1] - rot - Math.round(b[1] - rot)) * f;
      rot -= Math.floor(rot);
      elevate += (up(b) - elevate) * f;
    }
    const power = turret.threads.get('power'), fire = turret.threads.get('fire');
    const run = (thread, from) => clamp((ms - from) / 1000 / Math.max(0.001, thread.duration), 0, 1);
    if (!power) return { deploy: 1, turn: rot, elevate };
    if (state === 3 && fire) return { fire: run(fire, shot), turn: rot, elevate };
    const open = state === 3 ? 1 : state === 2 ? run(power, since) : a[1] !== 0 ? 1 : 1 - run(power, since);
    return { power: open, turn: rot, elevate: raised(0) };
  }

  // The pose those threads give: each node follows the first of them that moves it, else its default transform.
  function turretPose(anim, list, ms) {
    const t = anim.turret, at = turretThreads(t, list, ms), out = anim.scratch, l = t.local;
    const on = [...t.threads].filter(([name]) => at[name] != null).map(([name, th]) => {
      const x = at[name] * (th.frames - 1), k = Math.min(th.frames - 2, Math.floor(x));
      return { th, k, f: x - k };
    });
    t.nodes.forEach((node, n) => {
      const by = on.find(o => o.th.moved.has(n));
      let m = node.rest;
      if (by) {
        const keys = by.th.moved.get(n), o = by.k * 12;
        for (let j = 0; j < 12; j++) l[j] = keys[o + j] + (keys[o + 12 + j] - keys[o + j]) * by.f;
        m = l;
      }
      const w = t.worlds[n], p = node.parent < 0 ? null : t.worlds[node.parent];
      if (!p) w.set(m);
      else for (let r = 0; r < 12; r += 4) for (let c = 0; c < 4; c++)
        w[r + c] = p[r] * m[c] + p[r + 1] * m[4 + c] + p[r + 2] * m[8 + c] + (c === 3 ? p[r + 3] : 0);
    });
    out.set(anim.rest);
    const show = on[0]; // power, fire or deploy: the parts a shot shows (its flash) and hides
    t.slots.forEach(({ node, at: v }, s) => {
      const w = t.worlds[node], o = s * 12;
      if (s < anim.parts && !show.th.drawn[Math.round(show.k + show.f) * anim.parts + s]) { out.fill(0, o, o + 12); return; }
      for (let r = 0; r < 12; r += 4) {
        out[o + r] = w[r]; out[o + r + 1] = w[r + 1]; out[o + r + 2] = w[r + 2];
        out[o + r + 3] = w[r + 3] + w[r] * v[0] + w[r + 1] * v[1] + w[r + 2] * v[2];
      }
    });
    return out;
  }

  // A recording that changes map carries each mission's scene (scene.missions, each from its startMs on): the one in
  // force at ms, the key that says whether two need different assets, and the scene as that mission draws it.
  function missionAt(scene, ms) {
    const list = scene?.missions;
    if (!list || !list.length) return null;
    let m = list[0];
    for (const x of list) if (x.startMs <= ms) m = x;
    return m;
  }
  const missionKey = m => m ? `${m.terrain?.ted}|${m.palette}|${(m.volumes || []).join(',')}`.toLowerCase() : '';
  function missionScene(scene, m) {
    if (!m) return scene;
    return { ...scene, terrain: m.terrain, palette: m.palette || scene.palette, volumes: m.volumes || [],
             skyDml: m.skyDml, skyColor: m.skyColor, hazeColor: m.hazeColor, sun: m.sun || scene.sun };
  }

  function parseTerrainBinary(buf) {
    const dv = new DataView(buf);
    let p = 0;
    const cellCount = dv.getUint32(p, true); p += 4;
    const cells = [];
    for (let i = 0; i < cellCount; i++) {
      cells.push([dv.getFloat32(p, true), dv.getFloat32(p + 4, true)]);
      p += 8;
    }
    const { batches } = parseBatches(buf, p);
    return { cells, batches };
  }

  function createGlContext(canvas) {
    const gl = canvas.getContext('webgl', { antialias: true, preserveDrawingBuffer: true, alpha: false });
    if (!gl) return null;
    const uintExt = gl.getExtension('OES_element_index_uint');
    const anisoExt = gl.getExtension('EXT_texture_filter_anisotropic') || gl.getExtension('WEBKIT_EXT_texture_filter_anisotropic');

    const compile = (type, src) => {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if (!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) throw Error(gl.getShaderInfoLog(sh));
      return sh;
    };
    const link = (vs, fs) => {
      const prog = gl.createProgram();
      gl.attachShader(prog, compile(gl.VERTEX_SHADER, vs));
      gl.attachShader(prog, compile(gl.FRAGMENT_SHADER, fs));
      gl.linkProgram(prog);
      if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) throw Error(gl.getProgramInfoLog(prog));
      return prog;
    };

    // 1. Sky gradient shader
    const skyProg = link(`
      attribute vec2 aClip;
      varying vec2 vClip;
      void main() { vClip = aClip; gl_Position = vec4(aClip, 0.9999, 1.0); }`, `
      precision mediump float;
      uniform vec3 uForward, uRight, uUp, uSkyColor, uHazeColor, uSunDir;
      uniform vec2 uInvScale;
      varying vec2 vClip;
      void main() {
        vec3 dir = normalize(uForward + uRight * (vClip.x * uInvScale.x) + uUp * (vClip.y * uInvScale.y));
        float elev = clamp(dir.z * 2.2, 0.0, 1.0);
        vec3 col = mix(uHazeColor, uSkyColor, pow(elev, 0.65));
        float sunAmt = max(0.0, dot(dir, uSunDir));
        col += vec3(1.0, 0.95, 0.80) * pow(sunAmt, 48.0) * 0.45;
        gl_FragColor = vec4(col, 1.0);
      }`);
    const skyBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, skyBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);

    // 2. Textured lit mesh shader (terrain, interiors, DTS models)
    const texProg = link(`
      attribute vec3 aPos;
      attribute vec3 aNormal;
      attribute vec2 aUv;
      attribute float aShade;
      attribute float aPart;
      uniform vec4 uParts[${MAX_PARTS * 3}];
      uniform float uSkinned;
      uniform vec3 uModelPos;
      uniform mat3 uModelRot;
      uniform vec3 uEye, uRight, uUp, uForward;
      uniform vec2 uScale;
      uniform vec2 uClip; // near, far (viewmodel pass uses its own tight range)
      varying vec2 vUv;
      varying vec3 vNormal;
      varying float vDist;
      varying float vShade;
      uniform float uLightMap; // terrain: aShade is the stock light map word R G B (4 bits each), or -1 without one
      varying vec3 vLight;
      void main() {
        vec3 lp = aPos;
        vec3 ln = aNormal;
        if (uSkinned > 0.5) {
          int pi = int(aPart + 0.5) * 3;
          vec4 r0 = uParts[pi], r1 = uParts[pi + 1], r2 = uParts[pi + 2];
          lp = vec3(dot(r0.xyz, aPos) + r0.w, dot(r1.xyz, aPos) + r1.w, dot(r2.xyz, aPos) + r2.w);
          ln = vec3(dot(r0.xyz, aNormal), dot(r1.xyz, aNormal), dot(r2.xyz, aNormal));
        }
        vec3 worldPos = uModelPos + uModelRot * lp;
        vec3 d = worldPos - uEye;
        float z = dot(d, uForward);
        float near = uClip.x;
        float far = uClip.y;
        float ndcZ = (z * (far + near) - 2.0 * far * near) / (far - near);
        gl_Position = vec4(dot(d, uRight) * uScale.x, dot(d, uUp) * uScale.y, ndcZ, z);
        vUv = aUv;
        vNormal = uModelRot * ln + vec3(0.0, 0.0, 1e-5);
        vDist = length(d);
        vShade = uLightMap > 0.5 ? 1.0 : aShade;
        vLight = vec3(-1.0);
        if (uLightMap > 0.5 && uLightMap < 1.5 && aShade >= 0.0)
          vLight = vec3(floor(aShade / 256.0), mod(floor(aShade / 16.0), 16.0), mod(aShade, 16.0)) / 15.0;
      }`, `
      precision mediump float;
      uniform sampler2D uTex;
      uniform vec3 uSunDir, uSunCol, uAmbCol, uFogColor, uTint;
      uniform float uFogStart, uFogEnd, uAlphaCutout;
      uniform float uAdditive, uUnlit; // uAdditive: batch flag 2; uUnlit: flag 8 (ShadingNone) or 2 (additive glows are self-lit)
      varying vec2 vUv;
      varying vec3 vNormal;
      varying float vDist;
      varying float vShade;
      varying vec3 vLight;
      void main() {
        vec4 tex = texture2D(uTex, vUv);
        if (uAlphaCutout > 0.0 && tex.a < uAlphaCutout) discard;
        vec3 lit;
        if (uUnlit > 0.5) {
          lit = tex.rgb * uTint;
        } else if (vLight.x >= 0.0) {
          // Stock terrain: texture times the baked light map (sun and ambient are in it)
          lit = tex.rgb * uTint * vLight;
        } else {
          vec3 n = normalize(vNormal);
          float ndl = max(0.0, dot(n, uSunDir));
          float hemi = 0.5 + 0.5 * n.z;
          vec3 light = (uAmbCol * (0.76 + 0.24 * hemi) + uSunCol * ndl) * vShade;
          lit = tex.rgb * uTint * clamp(light, 0.45, 1.38);
        }
        float fog = clamp((vDist - uFogStart) / max(1.0, uFogEnd - uFogStart), 0.0, 1.0);
        // Additive (ONE, ONE) glows fade out into the fog: mixing toward the fog colour would add it on top.
        gl_FragColor = uAdditive > 0.5 ? vec4(lit * (1.0 - fog), tex.a) : vec4(mix(lit, uFogColor, fog), tex.a);
      }`);

    // 3. Untextured color / line shader (trails, beams, explosions, fallback markers)
    const colProg = link(`
      attribute vec3 aPos;
      attribute vec3 aColor;
      uniform vec3 uEye, uRight, uUp, uForward;
      uniform vec2 uScale;
      uniform float uPointSize;
      varying vec3 vColor;
      varying float vDist;
      void main() {
        vec3 d = aPos - uEye;
        float z = dot(d, uForward);
        float near = 0.25;
        float far = 6000.0;
        float ndcZ = (z * (far + near) - 2.0 * far * near) / (far - near);
        gl_Position = vec4(dot(d, uRight) * uScale.x, dot(d, uUp) * uScale.y, ndcZ, z);
        gl_PointSize = uPointSize;
        vColor = aColor;
        vDist = length(d);
      }`, `
      precision mediump float;
      uniform vec3 uFogColor;
      uniform float uFogStart, uFogEnd;
      varying vec3 vColor;
      varying float vDist;
      void main() {
        float fog = clamp((vDist - uFogStart) / max(1.0, uFogEnd - uFogStart), 0.0, 1.0);
        gl_FragColor = vec4(mix(vColor, uFogColor, fog), 1.0);
      }`);

    // 4. Textured billboard / volumetric ribbon shader (explosions, shockwaves, smoke, beams, jet glow)
    const fxProg = link(`
      attribute vec3 aPos;
      attribute vec2 aUv;
      attribute vec4 aColor;
      uniform vec3 uEye, uRight, uUp, uForward;
      uniform vec2 uScale;
      uniform vec2 uClip;
      varying vec2 vUv;
      varying vec4 vColor;
      varying float vDist;
      void main() {
        vec3 d = aPos - uEye;
        float z = dot(d, uForward);
        float near = uClip.x;
        float far = uClip.y;
        float ndcZ = (z * (far + near) - 2.0 * far * near) / (far - near);
        gl_Position = vec4(dot(d, uRight) * uScale.x, dot(d, uUp) * uScale.y, ndcZ, z);
        vUv = aUv;
        vColor = aColor;
        vDist = length(d);
      }`, `
      precision mediump float;
      uniform sampler2D uTex;
      uniform float uFogStart, uFogEnd, uAdditive;
      varying vec2 vUv;
      varying vec4 vColor;
      varying float vDist;
      void main() {
        vec4 tex = texture2D(uTex, vUv);
        float fog = clamp((vDist - uFogStart) / max(1.0, uFogEnd - uFogStart), 0.0, 1.0);
        vec4 c = tex * vColor;
        if (uAdditive > 0.5) {
          c.rgb *= c.a * (1.0 - fog);
          gl_FragColor = vec4(c.rgb, 1.0);
        } else {
          c.a *= (1.0 - fog);
          if (c.a < 0.01) discard;
          gl_FragColor = c;
        }
      }`);

    // Fallback 1x1 white texture
    const whiteTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, whiteTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([188, 194, 190, 255]));
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

    // Soft radial glow texture (fallback if an effect sprite hasn't finished loading)
    const radSz = 64;
    const radPx = new Uint8Array(radSz * radSz * 4);
    for (let y = 0; y < radSz; y++) {
      for (let x = 0; x < radSz; x++) {
        const dx = (x + 0.5) / radSz * 2 - 1, dy = (y + 0.5) / radSz * 2 - 1;
        const r = Math.min(1, Math.hypot(dx, dy));
        const v = Math.round(Math.pow(1 - r, 2.1) * 255);
        const o = (y * radSz + x) * 4;
        radPx[o] = radPx[o + 1] = radPx[o + 2] = 255; radPx[o + 3] = v;
      }
    }
    const radialTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, radialTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, radSz, radSz, 0, gl.RGBA, gl.UNSIGNED_BYTE, radPx);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);

    const getU = (prog, names) => Object.fromEntries(names.map(n => [n, gl.getUniformLocation(prog, n)]));
    return {
      gl, uintExt, anisoExt, whiteTex, radialTex,
      skyProg, skyBuf, skyAttr: gl.getAttribLocation(skyProg, 'aClip'),
      skyU: getU(skyProg, ['uForward', 'uRight', 'uUp', 'uSkyColor', 'uHazeColor', 'uSunDir', 'uInvScale']),
      texProg,
      texAttr: {
        pos: gl.getAttribLocation(texProg, 'aPos'),
        normal: gl.getAttribLocation(texProg, 'aNormal'),
        uv: gl.getAttribLocation(texProg, 'aUv'),
        shade: gl.getAttribLocation(texProg, 'aShade'),
        part: gl.getAttribLocation(texProg, 'aPart')
      },
      texU: getU(texProg, ['uModelPos', 'uModelRot', 'uEye', 'uRight', 'uUp', 'uForward', 'uScale', 'uClip', 'uParts', 'uSkinned',
        'uSunDir', 'uSunCol', 'uAmbCol', 'uFogColor', 'uFogStart', 'uFogEnd', 'uTex', 'uTint', 'uAlphaCutout', 'uLightMap', 'uAdditive', 'uUnlit']),
      colProg,
      colAttr: [gl.getAttribLocation(colProg, 'aPos'), gl.getAttribLocation(colProg, 'aColor')],
      colU: getU(colProg, ['uEye', 'uRight', 'uUp', 'uForward', 'uScale', 'uPointSize', 'uFogColor', 'uFogStart', 'uFogEnd']),
      fxProg,
      fxAttr: {
        pos: gl.getAttribLocation(fxProg, 'aPos'),
        uv: gl.getAttribLocation(fxProg, 'aUv'),
        color: gl.getAttribLocation(fxProg, 'aColor')
      },
      fxU: getU(fxProg, ['uEye', 'uRight', 'uUp', 'uForward', 'uScale', 'uClip', 'uTex', 'uFogStart', 'uFogEnd', 'uAdditive']),
      fxBuf: gl.createBuffer(),
      fallbackTriBuf: gl.createBuffer(), fallbackTriCount: 0,
      fallbackLineBuf: gl.createBuffer(), fallbackLineCount: 0,
      dynTriBuf: gl.createBuffer(),
      dynLineBuf: gl.createBuffer()
    };
  }

  class ReplayRenderer3D {
    constructor(glCanvas, hudCanvas) {
      this.glCanvas = glCanvas;
      this.hudCanvas = hudCanvas;
      this.hudCtx = hudCanvas.getContext('2d');
      try { this.gpu = createGlContext(glCanvas); } catch { this.gpu = null; }
      this.mode = 'recorded';
      this.focusClient = -1;
      this.focusTarget = '';
      this.fov = 90;
      this.showLabels = 'game'; // IFF markers and player names: 'game' as the game shows them, 'always' or 'off'
      this.showNames = 'game';
      this.showHud = true;
      this.editHud = false;
      this.hudLayout = {}; // id -> { dx, dy, hidden }
      this._hudHandles = [];
      this.onHudLayoutChanged = null;
      this.prints = null; // demo -> server prints to draw [{ ms, kind, text, timeout }] in time order, or null
      this.showTrails = false; // clean authentic game look by default; toggleable in toolbar
      this.showStatics = true;
      this.showProjectiles = true;
      this.isPlaying = false;
      this.playbackSpeed = 1;
      this._timelineRect = null;
      this._lastDemo = null;
      this._effectManifest = {};
      this._hudImages = new Map();
      this._hudFonts = new Map();
      this._fxAdditive = new Map();
      this._fxAlpha = new Map();

      this.chaseYawOffset = 0;
      this.chasePitchOffset = -0.18;
      this.chaseDistance = 10;
      this.overview = { yaw: 0.65, pitch: -0.62, distance: 260 };
      this.freeCam = { pos: [0, -80, 45], yaw: 0, pitch: -0.25, speed: 65 };
      this.freeKeys = new Set();
      this.lastCam = null;

      // Asset GPU cache per demo session
      this._sessionKey = null;
      this._terrainGpu = null;
      this._interiors = new Map(); // disPath -> { batches } | null
      this._shapes = new Map();    // dtsPath -> { batches } | null
      this._textures = new Map();  // key -> WebGLTexture
      this._pendingTextures = new Set();
      this._texQueue = [];
      this._texInFlight = 0;
      this._translucentDraws = [];
      this._loadToken = 0;
      this.assetStats = { active: false, terrain: false, missingTerrain: '', interiors: 0, shapes: 0, textures: 0, loading: false };

      this._fallbackDemo = null;
      this._groundZ = 0;
      this._bindInputs();
    }

    _bindInputs() {
      let drag = null;
      let hudDrag = null;
      let scrubTimeline = false;
      const target = this.hudCanvas;
      target.tabIndex = 0;
      const hitHudHandle = (x, y) => {
        const list = this._hudHandles || [];
        for (let i = list.length - 1; i >= 0; i--) {
          const h = list[i];
          const tr = h.toggleRect;
          if (tr && x >= tr.x && x <= tr.x + tr.w && y >= tr.y && y <= tr.y + tr.h) return { handle: h, onToggle: true };
          if (x >= h.bx && x <= h.bx + h.bw && y >= h.by && y <= h.by + h.bh) return { handle: h, onToggle: false };
        }
        return null;
      };
      const toggleHudHidden = id => {
        const cur = this.hudLayout[id] || { dx: 0, dy: 0, hidden: false };
        this.hudLayout[id] = { dx: cur.dx || 0, dy: cur.dy || 0, hidden: !cur.hidden };
        if (this.onHudLayoutChanged) this.onHudLayoutChanged();
        if (this.onCameraMoved) this.onCameraMoved();
      };
      const tryScrubAt = (clientX, clientY) => {
        const r = this._timelineRect;
        if (!r || !this._lastDemo || !this.showHud || !this.onSeek) return false;
        const rect = target.getBoundingClientRect();
        const x = clientX - rect.left, y = clientY - rect.top;
        if (x >= r.x - 4 && x <= r.x + r.w + 4 && y >= r.y - 6 && y <= r.y + r.h + 6) {
          const frac = clamp((x - r.x) / Math.max(1, r.w), 0, 1);
          this.onSeek(frac * (this._lastDemo.duration / 1000));
          return true;
        }
        return false;
      };
      target.addEventListener('contextmenu', e => {
        if (!this.editHud) return;
        const rect = target.getBoundingClientRect();
        const hit = hitHudHandle(e.clientX - rect.left, e.clientY - rect.top);
        if (hit) {
          e.preventDefault();
          toggleHudHidden(hit.handle.id);
        }
      });
      target.addEventListener('pointerdown', e => {
        if (e.button !== 0) return;
        const rect = target.getBoundingClientRect();
        const lx = e.clientX - rect.left, ly = e.clientY - rect.top;
        if (this.editHud) {
          const hit = hitHudHandle(lx, ly);
          if (hit) {
            if (hit.onToggle) {
              toggleHudHidden(hit.handle.id);
              return;
            }
            target.setPointerCapture(e.pointerId);
            const h = hit.handle;
            const cur = this.hudLayout[h.id] || { dx: 0, dy: 0, hidden: false };
            hudDrag = {
              id: h.id, defX: h.defX, defY: h.defY, w: h.w, h: h.h,
              scale: h.scale, W: h.W, H: h.H,
              startX: e.clientX, startY: e.clientY,
              origDx: cur.dx || 0, origDy: cur.dy || 0,
              hidden: !!cur.hidden
            };
          }
          return;
        }
        const sr = this._scopeJumpRect;
        if (sr && this._scopeJumpMs >= 0 && this.onSeek) {
          if (lx >= sr.x && lx <= sr.x + sr.w && ly >= sr.y && ly <= sr.y + sr.h) {
            this.onSeek(this._scopeJumpMs / 1000);
            return;
          }
        }
        target.setPointerCapture(e.pointerId);
        target.focus({ preventScroll: true });
        if (tryScrubAt(e.clientX, e.clientY)) { scrubTimeline = true; return; }
        drag = [e.clientX, e.clientY];
      });
      const endDrag = () => {
        if (hudDrag) {
          hudDrag = null;
          if (this.onHudLayoutChanged) this.onHudLayoutChanged();
        }
        drag = null;
        scrubTimeline = false;
      };
      target.addEventListener('pointerup', endDrag);
      target.addEventListener('pointercancel', endDrag);
      target.addEventListener('pointermove', e => {
        if (hudDrag) {
          const ndx = hudDrag.origDx + (e.clientX - hudDrag.startX) / hudDrag.scale;
          const ndy = hudDrag.origDy + (e.clientY - hudDrag.startY) / hudDrag.scale;
          const minDx = -hudDrag.defX, maxDx = Math.max(0, hudDrag.W - hudDrag.w) - hudDrag.defX;
          const minDy = -hudDrag.defY, maxDy = Math.max(0, hudDrag.H - hudDrag.h) - hudDrag.defY;
          this.hudLayout[hudDrag.id] = {
            dx: Math.round(clamp(ndx, minDx, maxDx)),
            dy: Math.round(clamp(ndy, minDy, maxDy)),
            hidden: hudDrag.hidden
          };
          if (this.onCameraMoved) this.onCameraMoved();
          return;
        }
        if (this.editHud) {
          const rect = target.getBoundingClientRect();
          const hit = hitHudHandle(e.clientX - rect.left, e.clientY - rect.top);
          target.style.cursor = !hit ? 'default' : hit.onToggle ? 'pointer' : 'move';
          return;
        }
        if (target.style.cursor) target.style.cursor = '';
        if (scrubTimeline) { tryScrubAt(e.clientX, e.clientY); return; }
        if (!drag) return;
        const dx = e.clientX - drag[0], dy = e.clientY - drag[1];
        drag = [e.clientX, e.clientY];
        if (this.mode === 'free') {
          this.freeCam.yaw -= dx * 0.005;
          this.freeCam.pitch = clamp(this.freeCam.pitch - dy * 0.005, -1.52, 1.52);
        } else if (this.mode === 'third') {
          this.chaseYawOffset -= dx * 0.006;
          this.chasePitchOffset = clamp(this.chasePitchOffset - dy * 0.005, -1.25, 0.75);
        } else if (this.mode === 'overview') {
          this.overview.yaw -= dx * 0.0055;
          this.overview.pitch = clamp(this.overview.pitch - dy * 0.0055, -1.48, -0.08);
        } else if (Math.abs(dx) + Math.abs(dy) > 2) {
          this.setMode('free');
          this.freeCam.yaw -= dx * 0.005;
          this.freeCam.pitch = clamp(this.freeCam.pitch - dy * 0.005, -1.52, 1.52);
          if (this.onModeChanged) this.onModeChanged('free');
        }
        if (this.onCameraMoved) this.onCameraMoved();
      });
      target.addEventListener('wheel', e => {
        e.preventDefault();
        if (this.mode === 'third') {
          this.chaseDistance = clamp(this.chaseDistance * Math.exp(e.deltaY * 0.0012), 3, 60);
        } else if (this.mode === 'overview') {
          this.overview.distance = clamp(this.overview.distance * Math.exp(e.deltaY * 0.0012), 18, 2500);
        } else if (this.mode === 'free') {
          const b = cameraBasis(this.freeCam.yaw, this.freeCam.pitch);
          this.freeCam.pos = add(this.freeCam.pos, mul(b.forward, -e.deltaY * 0.08));
        }
        if (this.onCameraMoved) this.onCameraMoved();
      }, { passive: false });
      target.addEventListener('keydown', e => {
        const k = e.key.toLowerCase();
        if (this.mode === 'free' && ['w', 'a', 's', 'd', 'q', 'e', 'c', ' ', 'arrowup', 'arrowdown', 'arrowleft', 'arrowright', 'shift', 'alt', 'control'].includes(k)) {
          this.freeKeys.add(k);
          e.preventDefault();
        }
      });
      target.addEventListener('keyup', e => this.freeKeys.delete(e.key.toLowerCase()));
      target.addEventListener('blur', () => this.freeKeys.clear());
    }

    setMode(nextMode) {
      if (nextMode === 'free' && this.mode !== 'free' && this.lastCam) {
        const b = cameraBasis(this.lastCam.yaw, this.lastCam.pitch);
        // Step back slightly when detaching from 1st-person so the player's own model is immediately visible
        this.freeCam.pos = this.lastCam.firstPerson
          ? add(sub(this.lastCam.pos, mul(b.forward, 5.5)), [0, 0, 1.1])
          : this.lastCam.pos.slice();
        this.freeCam.yaw = this.lastCam.yaw;
        this.freeCam.pitch = this.lastCam.pitch;
      }
      if (nextMode === 'third' && this.mode !== 'third') {
        this.chaseYawOffset = 0;
        this.chasePitchOffset = -0.18;
      }
      this.mode = nextMode;
    }

    resetCamera(demo) {
      this.chaseYawOffset = 0;
      this.chasePitchOffset = -0.18;
      this.chaseDistance = 10;
      const b = demo?.scene?.bounds || [-100, -100, 0, 100, 100, 50];
      const span = Math.max(80, Math.hypot(b[3] - b[0], b[4] - b[1]));
      this.overview = { yaw: 0.65, pitch: -0.62, distance: clamp(span * 0.55, 60, 750) };
      this.freeCam.pos = [(b[0] + b[3]) * 0.5, b[1] - span * 0.35, b[5] + 35];
      this.freeCam.yaw = 0;
      this.freeCam.pitch = -0.3;
    }

    stepFreeCam(dtSec) {
      if (this.mode !== 'free' || !this.freeKeys.size || dtSec <= 0) return false;
      const dt = Math.min(dtSec, 0.1);
      const b = cameraBasis(this.freeCam.yaw, this.freeCam.pitch);
      let move = [0, 0, 0];
      if (this.freeKeys.has('w') || this.freeKeys.has('arrowup')) move = add(move, b.forward);
      if (this.freeKeys.has('s') || this.freeKeys.has('arrowdown')) move = sub(move, b.forward);
      if (this.freeKeys.has('d') || this.freeKeys.has('arrowright')) move = add(move, b.right);
      if (this.freeKeys.has('a') || this.freeKeys.has('arrowleft')) move = sub(move, b.right);
      if (this.freeKeys.has('e') || this.freeKeys.has(' ')) move[2] += 1;
      if (this.freeKeys.has('q') || this.freeKeys.has('c') || this.freeKeys.has('control')) move[2] -= 1;
      const len = hypot3(move[0], move[1], move[2]);
      if (len < 1e-4) return false;
      let speed = this.freeCam.speed;
      if (this.freeKeys.has('shift')) speed *= 3.0;
      if (this.freeKeys.has('alt')) speed *= 0.3;
      this.freeCam.pos = add(this.freeCam.pos, mul(move, (speed * dt) / len));
      return true;
    }

    _clearGpuAssets() {
      if (!this.gpu) return;
      this._disableVertexAttribs();
      const gl = this.gpu.gl;
      const freeMesh = m => {
        if (!m?.batches) return;
        for (const b of m.batches) {
          gl.deleteBuffer(b.vbo); gl.deleteBuffer(b.ibo);
          if (b.partVbo) gl.deleteBuffer(b.partVbo);
          if (b.frameVbos) for (const fv of b.frameVbos) gl.deleteBuffer(fv);
        }
      };
      freeMesh(this._terrainGpu);
      for (const m of this._interiors.values()) freeMesh(m);
      for (const m of this._shapes.values()) freeMesh(m);
      for (const tex of this._textures.values()) gl.deleteTexture(tex);
      for (const img of this._hudImages.values()) { try { img.close(); } catch {} }
      for (const f of this._hudFonts.values()) { try { f.img.close(); } catch {} }
      this._hudFonts.clear();
      this._terrainGpu = null;
      this._interiors.clear();
      this._shapes.clear();
      this._textures.clear();
      this._hudImages.clear();
      this._pendingTextures.clear();
      this._texQueue.length = 0;
      this._sessionKey = null;
      this.assetStats = { active: false, terrain: false, missingTerrain: '', interiors: 0, shapes: 0, textures: 0, loading: false };
    }

    _uploadBatches(batches) {
      const gl = this.gpu.gl;
      const use32 = !!this.gpu.uintExt;
      const uploaded = [];
      for (const b of batches) {
        if (!b.vCount || !b.iCount) continue;
        // If browser lacks OES_element_index_uint, chunk or cast to Uint16 if small
        if (!use32 && b.vCount > 65535) continue;
        const vbo = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, vbo);
        gl.bufferData(gl.ARRAY_BUFFER, b.verts, gl.STATIC_DRAW);
        const ibo = gl.createBuffer();
        gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ibo);
        const idxArr = use32 ? b.indices : new Uint16Array(b.indices);
        gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, idxArr, gl.STATIC_DRAW);
        const frameVbos = b.frames ? b.frames.map(data => {
          const fv = gl.createBuffer();
          gl.bindBuffer(gl.ARRAY_BUFFER, fv);
          gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW);
          return fv;
        }) : null;
        let partVbo = null;
        if (b.parts) {
          partVbo = gl.createBuffer();
          gl.bindBuffer(gl.ARRAY_BUFFER, partVbo);
          gl.bufferData(gl.ARRAY_BUFFER, b.parts, gl.STATIC_DRAW);
        }
        uploaded.push({
          texName: b.texName,
          flags: b.flags,
          vbo, ibo, partVbo, frameVbos,
          iCount: b.iCount,
          idxType: use32 ? gl.UNSIGNED_INT : gl.UNSIGNED_SHORT
        });
      }
      return uploaded;
    }

    _enqueueAssetFetch(job) {
      this._texQueue.push(job);
      this._drainTexQueue();
    }

    _drainTexQueue() {
      const limit = global.StudioBackend?.isWeb ? 6 : 4;
      while (this._texInFlight < limit && this._texQueue.length) {
        const job = this._texQueue.shift();
        if (job.token !== this._loadToken) continue;
        this._texInFlight++;
        job.run().finally(() => {
          this._texInFlight--;
          this._drainTexQueue();
        });
      }
    }

    _decodeBitmap(payload) {
      if (!payload) return Promise.resolve(null);
      if (payload.kind === 'rgba') {
        const clamped = new Uint8ClampedArray(payload.data.buffer, payload.data.byteOffset, payload.data.byteLength);
        return createImageBitmap(new ImageData(clamped, payload.width, payload.height));
      }
      const blob = payload.kind === 'png' ? payload.blob : payload;
      return blob ? createImageBitmap(blob) : Promise.resolve(null);
    }

    _uploadGlTexture(source, bw, bh, isRawRgba, clampEdges) {
      const gl = this.gpu.gl;
      const tex = gl.createTexture();
      gl.bindTexture(gl.TEXTURE_2D, tex);
      gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
      if (isRawRgba) {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, bw, bh, 0, gl.RGBA, gl.UNSIGNED_BYTE, source);
      } else {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, source);
      }
      if (isPow2(bw) && isPow2(bh)) {
        const wrap = clampEdges ? gl.CLAMP_TO_EDGE : gl.REPEAT;
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrap);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrap);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
        gl.generateMipmap(gl.TEXTURE_2D);
        if (this.gpu.anisoExt) {
          const maxA = gl.getParameter(this.gpu.anisoExt.MAX_TEXTURE_MAX_ANISOTROPY_EXT);
          gl.texParameterf(gl.TEXTURE_2D, this.gpu.anisoExt.TEXTURE_MAX_ANISOTROPY_EXT, Math.min(8, maxA));
        }
      } else {
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
      }
      return tex;
    }

    _queueTexture(texName, skin, apiKey, token, onReady, clampEdges = false) {
      if (!texName || texName.startsWith('#rgba:') || !this._sessionKey || !this.gpu) return;
      const normSkin = (skin && skin.toLowerCase() !== 'base') ? skin.toLowerCase() : '';
      const cacheKey = normSkin ? `${normSkin}|${texName.toLowerCase()}` : texName.toLowerCase();
      if (this._textures.has(cacheKey) || this._pendingTextures.has(cacheKey)) return;
      this._pendingTextures.add(cacheKey);
      const sessionKey = this._sessionKey;
      this._enqueueAssetFetch({
        token,
        run: () => {
          const loadTex = global.StudioBackend
            ? global.StudioBackend.loadTexture(sessionKey, texName, normSkin)
            : (() => {
                const q = new URLSearchParams({ session: sessionKey, path: texName });
                if (normSkin) q.set('skin', normSkin);
                return fetch('/api/assets/texture?' + q, { headers: { 'X-Studio-Key': apiKey } })
                  .then(r => r.ok ? r.blob() : null)
                  .then(blob => blob ? { kind: 'png', blob } : null);
              })();
          return loadTex
            .then(payload => {
              if (!payload || token !== this._loadToken || !this.gpu) return;
              if (payload.kind === 'rgba') {
                const tex = this._uploadGlTexture(payload.data, payload.width, payload.height, true, clampEdges);
                this._textures.set(cacheKey, tex);
                this.assetStats.textures = this._textures.size;
                if (onReady) onReady();
                return;
              }
              return this._decodeBitmap(payload).then(bmp => {
                if (!bmp || token !== this._loadToken || !this.gpu) { try { bmp?.close(); } catch {} return; }
                const tex = this._uploadGlTexture(bmp, bmp.width, bmp.height, false, clampEdges);
                bmp.close();
                this._textures.set(cacheKey, tex);
                this.assetStats.textures = this._textures.size;
                if (onReady) onReady();
              });
            })
            .catch(() => {})
            .finally(() => this._pendingTextures.delete(cacheKey));
        }
      });
    }

    // Recordings that change map: load the map of the mission at timeSec when playback, a seek or an export crosses
    // into one on another map. Resolves when that mission's assets are loaded.
    syncMission(demo, timeSec) {
      if (demo?.scene?.missions?.length && demo === this._assetDemo && this._assetArgs &&
          missionKey(missionAt(demo.scene, timeSec * 1000)) !== this._assetMissionKey)
        this._assetLoad = this.loadDemoAssets(demo, ...this._assetArgs, timeSec);
      return this._assetLoad;
    }

    async loadDemoAssets(demo, apiKey, onUpdate, onProgress, timeSec) {
      if (!this.gpu || !demo?.scene) return false;
      const token = ++this._loadToken;
      this._clearGpuAssets();
      const mission = missionAt(demo.scene, (timeSec ?? (this._lastDemo === demo ? this._lastTimeSec || 0 : 0)) * 1000);
      const sc = missionScene(demo.scene, mission);
      this._assetDemo = demo;
      this._assetScene = sc;
      this._assetMissionKey = missionKey(mission);
      this._assetArgs = [apiKey, onUpdate, onProgress];
      // Statics of this map: those overlapping any mission that loads the same assets (a restart keeps its map).
      const list = demo.scene.missions || [];
      const ranges = list.map((m, i) => [i ? m.startMs : 0, i + 1 < list.length ? list[i + 1].startMs : Infinity, missionKey(m)])
        .filter(r => r[2] === this._assetMissionKey);
      const onThisMap = s => !mission || ranges.some(r => s.startMs < r[1] && s.endMs > r[0]);
      this.assetStats.loading = true;
      if (onUpdate) onUpdate();
      try {
        let info;
        if (global.StudioBackend) {
          info = await global.StudioBackend.ensureSession(sc.volumes || [], sc.palette || '', sc.terrain?.ted || '', onProgress);
        } else {
          const res = await fetch('/api/assets/session', {
            method: 'POST',
            headers: { 'X-Studio-Key': apiKey, 'Content-Type': 'application/json' },
            body: JSON.stringify({
              volumes: sc.volumes || [],
              palette: sc.palette || '',
              ted: sc.terrain?.ted || ''
            })
          });
          info = res.ok ? await res.json() : null;
        }
        if (!info || token !== this._loadToken) return false;
        if (!info.hasAssets || !info.sessionKey || token !== this._loadToken) {
          this.assetStats.loading = false;
          if (onUpdate) onUpdate();
          return false;
        }
        this._sessionKey = info.sessionKey;
        this._effectManifest = info.effects || {};
        this.assetStats.active = true;
        // Load real stock Tribes 1 HUD sprites (Interface.vol / Entities.vol) first via bounded queue
        if (info.hudSprites) {
          const sk = this._sessionKey;
          // The crosshair's icon over each kind of fixture (GameBase::loadDatFile), by its datablock's own name.
          const icons = [...new Set((demo.scene?.statics || []).map(s => s.icon).filter(Boolean))].map(i => ['map:' + i, i + '_green.bmp']);
          for (const [hKey, bmpName] of [...Object.entries(info.hudSprites), ...icons]) {
            this._enqueueAssetFetch({
              token,
              run: () => {
                const loadTex = global.StudioBackend
                  ? global.StudioBackend.loadTexture(sk, bmpName, '')
                  : fetch('/api/assets/texture?' + new URLSearchParams({ session: sk, path: bmpName }), { headers: { 'X-Studio-Key': apiKey } }).then(r => r.ok ? r.blob() : null);
                return loadTex
                  .then(payload => this._decodeBitmap(payload))
                  .then(bmp => bmp && hKey.startsWith('flag') ? keyBlack(bmp) : bmp)
                  .then(bmp => {
                    if (!bmp || token !== this._loadToken) { try { bmp?.close(); } catch {} return; }
                    this._hudImages.set(hKey, bmp);
                    if (onUpdate) onUpdate();
                  })
                  .catch(() => {});
              }
            });
          }
        }
        this._guiPalette = info.guiPalette || {};
        // Stock HUD PFT fonts: glyph metrics from the server, glyph page as "<font>.000.png"
        for (const [fName, meta] of Object.entries(info.hudFonts || {})) {
          const sk = this._sessionKey;
          this._enqueueAssetFetch({
            token,
            run: () => {
              const loadTex = global.StudioBackend
                ? global.StudioBackend.loadTexture(sk, fName + '.000.png', '')
                : fetch('/api/assets/texture?' + new URLSearchParams({ session: sk, path: fName + '.000.png' }), { headers: { 'X-Studio-Key': apiKey } }).then(r => r.ok ? r.blob() : null);
              return loadTex
                .then(payload => this._decodeBitmap(payload))
                .then(img => {
                  if (!img || token !== this._loadToken) { try { img?.close(); } catch {} return; }
                  this._hudFonts.set(fName.toLowerCase(), { ...meta, img });
                  if (onUpdate) onUpdate();
                })
                .catch(() => {});
            }
          });
        }

        // 1. Load terrain + its textures FIRST so the ground is crisp immediately
        if (sc.terrain?.ted) {
          if (onProgress) onProgress({ stage: 'terrain', detail: 'Building terrain…', pct: 76 });
          try {
            let buf;
            if (global.StudioBackend) {
              buf = await global.StudioBackend.loadTerrain(this._sessionKey, sc.terrain.ted, sc.terrain.originX ?? 0, sc.terrain.originY ?? 0);
            } else {
              const q = new URLSearchParams({
                session: this._sessionKey,
                ted: sc.terrain.ted,
                ox: String(sc.terrain.originX ?? 0),
                oy: String(sc.terrain.originY ?? 0)
              });
              const r = await fetch('/api/assets/terrain?' + q, { headers: { 'X-Studio-Key': apiKey } });
              buf = r.ok ? await r.arrayBuffer() : null;
            }
            if (buf && token === this._loadToken) {
              const parsed = parseTerrainBinary(buf);
              if (token === this._loadToken) {
                const uploaded = this._uploadBatches(parsed.batches);
                let tile = null;
                if (parsed.cells.length > 1) {
                  const xs = [...new Set(parsed.cells.map(c => c[0]))].sort((a, b) => a - b);
                  const ys = [...new Set(parsed.cells.map(c => c[1]))].sort((a, b) => a - b);
                  if (xs.length >= 2 && ys.length >= 2) {
                    const stepX = xs[1] - xs[0], stepY = ys[1] - ys[0];
                    if (stepX > 64 && stepY > 64) tile = { baseX: xs[0], baseY: ys[0], stepX, stepY };
                  }
                }
                this._terrainGpu = { cells: parsed.cells, batches: uploaded, tile, ground: terrainGround(parsed.batches) };
                this.assetStats.terrain = true;
                // Each terrain square maps one whole tile: REPEAT would filter the opposite edge into every border (grid seams).
                for (const b of uploaded) this._queueTexture(b.texName, '', apiKey, token, onUpdate, true);
                if (onUpdate) onUpdate();
              }
            } else if (token === this._loadToken) {
              const bare = String(sc.terrain.ted).replace(/\\/g, '/').split('/').pop() || sc.terrain.ted;
              this.assetStats.missingTerrain = bare.replace(/\.[^.]+$/, '') + '.ted';
              if (onUpdate) onUpdate();
            }
          } catch {
            if (token === this._loadToken) {
              const bare = String(sc.terrain.ted).replace(/\\/g, '/').split('/').pop() || sc.terrain.ted;
              this.assetStats.missingTerrain = bare.replace(/\.[^.]+$/, '') + '.ted';
            }
          }
        }

        const tasks = [];

        // 2. Unique .dis interiors
        const interiorPaths = new Set();
        const shapePaths = new Set();
        const playerSkins = new Set();
        for (const s of sc.statics || []) {
          if (!s.shape || !onThisMap(s)) continue;
          if (s.kind === 'Interior') interiorPaths.add(s.shape);
          else shapePaths.add(s.shape);
        }
        for (const a of sc.actors || []) {
          if (a.shape) shapePaths.add(a.shape);
          if (a.kind === 'Player' && a.skin && a.skin !== 'base') playerSkins.add(a.skin);
        }
        for (const ws of sc.weaponShapes || []) if (ws) shapePaths.add(ws);
        for (const ps of sc.packShapes || []) if (ps) shapePaths.add(ps);
        for (const es of sc.effectShapes || []) if (es) shapePaths.add(es);

        const totalModels = interiorPaths.size + shapePaths.size;
        let doneModels = 0;
        const reportModel = () => {
          doneModels++;
          if (onProgress && totalModels > 0) {
            const pct = Math.round(80 + (doneModels / totalModels) * 12);
            onProgress({ stage: 'models', detail: `Loading buildings & models (${doneModels}/${totalModels})…`, pct });
          }
        };

        for (const dis of interiorPaths) {
          tasks.push((async () => {
            let buf;
            if (global.StudioBackend) {
              buf = await global.StudioBackend.loadInterior(this._sessionKey, dis);
            } else {
              const q = new URLSearchParams({ session: this._sessionKey, path: dis });
              const r = await fetch('/api/assets/interior?' + q, { headers: { 'X-Studio-Key': apiKey } });
              buf = r.ok ? await r.arrayBuffer() : null;
            }
            if (!buf || token !== this._loadToken) { this._interiors.set(dis.toLowerCase(), null); return; }
            const { batches } = parseBatches(buf);
            if (token !== this._loadToken) return;
            const uploaded = this._uploadBatches(batches);
            this._interiors.set(dis.toLowerCase(), { batches: uploaded, faces: interiorFaces(batches) });
            this.assetStats.interiors = [...this._interiors.values()].filter(Boolean).length;
            for (const b of uploaded) this._queueTexture(b.texName, '', apiKey, token, onUpdate);
            if (onUpdate) onUpdate();
          })().catch(() => this._interiors.set(dis.toLowerCase(), null)).finally(reportModel));
        }

        for (const dts of shapePaths) {
          tasks.push((async () => {
            let buf;
            if (global.StudioBackend) {
              buf = await global.StudioBackend.loadShape(this._sessionKey, dts);
            } else {
              const q = new URLSearchParams({ session: this._sessionKey, path: dts });
              const r = await fetch('/api/assets/shape?' + q, { headers: { 'X-Studio-Key': apiKey } });
              buf = r.ok ? await r.arrayBuffer() : null;
            }
            if (!buf || token !== this._loadToken) { this._shapes.set(dts.toLowerCase(), null); return; }
            const { batches, nextOffset } = parseBatches(buf);
            const anim = parseShapeAnim(buf, nextOffset, batches);
            const morph = anim ? null : parseShapeMorph(buf, nextOffset, batches);
            if (token !== this._loadToken) return;
            const uploaded = this._uploadBatches(batches);
            uploaded.anim = anim; // rigid DTS parts + sequences (null for static shapes)
            uploaded.morph = morph; // cel-animated mesh frames (jet flames)
            const faces = shapeFaces(batches, anim);
            this._shapes.set(dts.toLowerCase(), { batches: uploaded, anim, morph, faces, box: parseShapeBox(buf) || faces });
            this.assetStats.shapes = [...this._shapes.values()].filter(Boolean).length;
            for (const b of uploaded) {
              this._queueTexture(b.texName, '', apiKey, token, onUpdate);
              if (/^base\./i.test(b.texName)) {
                for (const sk of playerSkins) this._queueTexture(b.texName, sk, apiKey, token, onUpdate);
              }
            }
            if (onUpdate) onUpdate();
          })().catch(() => this._shapes.set(dts.toLowerCase(), null)).finally(reportModel));
        }

        await Promise.all(tasks);
        // Queue Tribes animated explosion, shockwave, smoke, laser, lightning, and flame textures after core geometry
        for (const list of Object.values(this._effectManifest)) {
          for (const texName of list || []) this._queueTexture(texName, '', apiKey, token, onUpdate);
        }
        const totalPendingStart = Math.max(1, this._pendingTextures.size + this._textures.size);
        const deadline = performance.now() + 8000;
        while (this._pendingTextures.size > 0 && token === this._loadToken && performance.now() < deadline) {
          if (onProgress) {
            const doneTex = this._textures.size;
            const totTex = Math.max(totalPendingStart, doneTex + this._pendingTextures.size);
            const pct = Math.round(92 + Math.min(1, doneTex / Math.max(1, totTex)) * 8);
            onProgress({ stage: 'textures', detail: `Streaming textures (${doneTex}/${totTex})…`, pct });
          }
          await new Promise(r => setTimeout(r, 60));
        }
        if (token === this._loadToken) {
          this.assetStats.loading = false;
          if (onUpdate) onUpdate();
        }
        return true;
      } catch {
        if (token === this._loadToken) {
          this.assetStats.loading = false;
          if (onUpdate) onUpdate();
        }
        return false;
      }
    }

    _ensureFallbackBuffers(demo) {
      if (this._fallbackDemo === demo) return;
      this._fallbackDemo = demo;
      const b = demo?.scene?.bounds || [-150, -150, 0, 150, 150, 50];
      const groundZ = b[2] - 0.5;
      this._groundZ = groundZ;
      if (!this.gpu) return;
      const cx = (b[0] + b[3]) * 0.5, cy = (b[1] + b[4]) * 0.5;
      const half = Math.max(250, Math.max(b[3] - b[0], b[4] - b[1]) * 0.65 + 160);
      const tris = [];
      const lines = [];
      const gCol = [0.09, 0.14, 0.15];
      pushTri(tris, [cx - half, cy - half, groundZ], [cx + half, cy - half, groundZ], [cx + half, cy + half, groundZ], gCol);
      pushTri(tris, [cx - half, cy - half, groundZ], [cx + half, cy + half, groundZ], [cx - half, cy + half, groundZ], gCol);
      const step = half > 900 ? 80 : 40;
      const x0 = Math.floor((cx - half) / step) * step, x1 = Math.ceil((cx + half) / step) * step;
      const y0 = Math.floor((cy - half) / step) * step, y1 = Math.ceil((cy + half) / step) * step;
      for (let x = x0; x <= x1; x += step) pushLine(lines, [x, y0, groundZ + 0.05], [x, y1, groundZ + 0.05], [0.16, 0.25, 0.25]);
      for (let y = y0; y <= y1; y += step) pushLine(lines, [x0, y, groundZ + 0.05], [x1, y, groundZ + 0.05], [0.16, 0.25, 0.25]);
      const gl = this.gpu.gl;
      gl.bindBuffer(gl.ARRAY_BUFFER, this.gpu.fallbackTriBuf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(tris), gl.STATIC_DRAW);
      this.gpu.fallbackTriCount = tris.length / 6;
      gl.bindBuffer(gl.ARRAY_BUFFER, this.gpu.fallbackLineBuf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(lines), gl.STATIC_DRAW);
      this.gpu.fallbackLineCount = lines.length / 6;
    }

    _nearestFocusSample(demo, ms) {
      const actors = demo?.scene?.actors;
      if (!actors || !actors.length) return null;
      const byName = this.focusTarget && this.focusTarget.startsWith('name:');
      const wantName = byName ? this.focusTarget.slice(5) : '';
      let displayName = '';
      let prev = null, next = null;
      for (const a of actors) {
        if (a.kind !== 'Player' || !a.samples || !a.samples.length) continue;
        if (byName) {
          if ((a.name || '').trim().toLowerCase() !== wantName) continue;
        } else if (this.focusClient >= 0) {
          if (a.clientId !== this.focusClient) continue;
        } else continue;
        if (!displayName && a.name) displayName = a.name;
        const list = a.samples;
        const idx = sampleIndexAt(list, ms);
        for (let k = idx; k >= 0; k--) {
          const s = list[k];
          if (!((s[6] | 0) & 16)) {
            if (!prev || s[0] > prev.ms) prev = { ms: s[0], x: s[1], y: s[2], z: s[3], yaw: s[4], pitch: s[5] };
            break;
          }
        }
        for (let k = Math.max(0, idx + 1); k < list.length; k++) {
          const s = list[k];
          if (s[0] > ms && !((s[6] | 0) & 16)) {
            if (!next || s[0] < next.ms) next = { ms: s[0], x: s[1], y: s[2], z: s[3], yaw: s[4], pitch: s[5] };
            break;
          }
        }
      }
      if (!prev && !next) return null;
      return { name: displayName || wantName || ('Player ' + this.focusClient), prev, next };
    }

    _resolveCamera(demo, ms, players, vehicles, ctrl) {
      let focus = null;
      let focusVeh = null;
      const mode = this.mode;
      const explicitFocus = mode !== 'recorded' && ((this.focusTarget && this.focusTarget.startsWith('name:')) || this.focusClient >= 0);
      if (this.focusTarget && this.focusTarget.startsWith('name:')) {
        const want = this.focusTarget.slice(5);
        focus = players.find(p => (p.name || '').trim().toLowerCase() === want && !p.dead)
          || players.find(p => (p.name || '').trim().toLowerCase() === want) || null;
      } else if (this.focusClient >= 0) {
        focus = players.find(p => p.clientId === this.focusClient && !p.dead) || players.find(p => p.clientId === this.focusClient) || null;
      }
      if (!focus && !explicitFocus && ctrl) {
        if (ctrl.kind === 0) focus = players.find(p => p.ghost === ctrl.ghost) || null;
        else if (ctrl.kind === 2) {
          focusVeh = vehicles.find(v => v.ghost === ctrl.ghost) || {
            ghost: ctrl.ghost, name: 'Scout', x: ctrl.x, y: ctrl.y, z: ctrl.z,
            yaw: ctrl.yaw, pitch: ctrl.pitch, rotX: ctrl.pitch, rotY: ctrl.orbitDist, rotZ: ctrl.yaw,
            speed: 0, jetting: false, dead: false
          };
        }
        else if (ctrl.targetGhost >= 0) focus = players.find(p => p.ghost === ctrl.targetGhost) || null;
      }
      if (!focus && !focusVeh && !explicitFocus && players.length) {
        // Recorder observing, dead or not spawned yet: their own player if it is in the scene, then anyone.
        const rec = (demo?.info?.recorder || '').trim().toLowerCase();
        focus = (rec && players.find(p => (p.name || '').trim().toLowerCase() === rec)) || players.find(p => !p.dead) || players[0];
      }

      let cam = null;
      if (mode === 'free') {
        cam = { pos: this.freeCam.pos.slice(), yaw: this.freeCam.yaw, pitch: this.freeCam.pitch, hideGhost: -1, vehicleGhost: -1, firstPerson: false, label: 'Free Cam', focus: null };
      } else if (explicitFocus && !focus && !focusVeh && (mode === 'first' || mode === 'third' || mode === 'overview')) {
        // Focused player is currently outside the recording client's network visibility scope.
        // Hold near their last/next known spot instead of snapping back to the recorder's POV.
        const info = this._nearestFocusSample(demo, ms);
        const anchor = info ? (info.prev || info.next) : null;
        if (anchor) {
          const yaw = anchor.yaw + (mode === 'overview' ? this.overview.yaw : this.chaseYawOffset);
          const pitch = mode === 'overview' ? this.overview.pitch : clamp(this.chasePitchOffset - 0.12, -1.35, 0.5);
          const dist = mode === 'overview' ? this.overview.distance : Math.max(8, this.chaseDistance);
          const b = cameraBasis(yaw, pitch);
          const pos = sub([anchor.x, anchor.y, anchor.z + 2.2], mul(b.forward, dist));
          cam = {
            pos, yaw, pitch, hideGhost: -1, vehicleGhost: -1, firstPerson: false, isRecorderPov: false,
            label: `${info.name} (out of scope)`,
            focus: null,
            outOfScope: { name: info.name, prevMs: info.prev ? info.prev.ms : -1, nextMs: info.next ? info.next.ms : -1 }
          };
        }
      } else if (mode === 'recorded' && ctrl) {
        if (ctrl.kind === 0) {
          const self = players.find(p => p.ghost === ctrl.ghost);
          cam = {
            pos: (self && !self.dead) ? this._eyeWorld(ctrl.x, ctrl.y, ctrl.z, ctrl.yaw, ctrl.pitch, self.shape, self.crouching, 1.75) : [ctrl.x, ctrl.y, ctrl.z + 1.75],
            yaw: ctrl.yaw, pitch: ctrl.pitch,
            hideGhost: ctrl.ghost, vehicleGhost: -1, firstPerson: true, isRecorderPov: true,
            label: 'Recorded (1st Person)' + (focus ? ' · ' + focus.name : ''),
            focus
          };
        } else if (ctrl.kind === 3) {
          // The turret the recorder steers, seen from its "dummy eye" (Turret::getEyeTransform).
          const s = (demo.scene.statics || []).find(s => s.turret && hypot3(s.x - ctrl.x, s.y - ctrl.y, s.z - ctrl.z) < 0.1 && ms >= s.startMs && ms <= s.endMs);
          const anim = s && (this._shapes.get(s.shape.toLowerCase()) || this._shapes.get(s.shape.toLowerCase() + '.dts'))?.anim;
          const eye = anim?.turret && nodeMatrix(anim, turretPose(anim, s.turret, ms), 'dummy eye');
          cam = {
            pos: add([ctrl.x, ctrl.y, ctrl.z], eye ? mat3Apply(tribesEulerMat3(s.rotX || 0, s.rotY || 0, s.rotZ || 0), [eye[3], eye[7], eye[11]]) : [0, 0, 1.5]),
            yaw: ctrl.yaw, pitch: ctrl.pitch,
            hideGhost: -1, vehicleGhost: -1, turret: s, firstPerson: true, isRecorderPov: true,
            label: 'Recorded Turret', focus
          };
        } else if (ctrl.kind === 2) {
          const b = cameraBasis(ctrl.yaw, ctrl.pitch);
          const pos = add(add([ctrl.x, ctrl.y, ctrl.z + 1.95], mul(b.forward, 1.35)), mul(b.up, 0.25));
          cam = {
            pos, yaw: ctrl.yaw, pitch: ctrl.pitch,
            hideGhost: -1, vehicleGhost: ctrl.ghost, firstPerson: true, isRecorderPov: true,
            label: 'Recorded Pilot · ' + (focusVeh?.name || 'Vehicle'),
            focus: focusVeh
          };
        } else {
          const obsMode = ctrl.kind - 10;
          const target = players.find(p => p.ghost === ctrl.targetGhost);
          if (obsMode === 3 && target) {
            const d = ctrl.orbitDist;
            const fp = d < 0;
            const yaw = fp ? target.yaw : ctrl.yaw;
            const pitch = fp ? target.pitch : ctrl.pitch;
            const b = cameraBasis(yaw, pitch);
            const eye = this._eyeWorld(target.x, target.y, target.z, target.yaw, target.pitch, target.shape, target.crouching, target.crouching ? 1.2 : 1.75);
            const pos = fp ? eye : sub(eye, mul(b.forward, Math.max(2, d)));
            cam = { pos, yaw, pitch, hideGhost: fp ? target.ghost : -1, vehicleGhost: -1, firstPerson: fp, observer: true, label: 'Recorded Observer · ' + target.name, focus: target };
          } else {
            const b = cameraBasis(ctrl.yaw, ctrl.pitch);
            const pos = obsMode === 4 ? sub([ctrl.x, ctrl.y, ctrl.z], mul(b.forward, ctrl.orbitDist || 0)) : [ctrl.x, ctrl.y, ctrl.z];
            cam = { pos, yaw: ctrl.yaw, pitch: ctrl.pitch, hideGhost: -1, vehicleGhost: -1, firstPerson: false, label: 'Recorded Observer', focus: null };
          }
        }
      } else if (mode === 'third' && (focusVeh || focus)) {
        const tgt = focusVeh || focus;
        const yaw = tgt.yaw + this.chaseYawOffset;
        const pitch = clamp(tgt.pitch * 0.45 + this.chasePitchOffset, -1.45, 1.0);
        const b = cameraBasis(yaw, pitch);
        const dist = focusVeh ? Math.max(8, this.chaseDistance * 1.35) : this.chaseDistance;
        const anchor = [tgt.x, tgt.y, tgt.z + (focusVeh ? 2.1 : tgt.dead ? 0.9 : 2.0)];
        const pos = sub(anchor, mul(b.forward, dist));
        cam = { pos, ear: anchor, yaw, pitch, hideGhost: -1, vehicleGhost: focusVeh ? focusVeh.ghost : -1, firstPerson: false, label: '3rd Person · ' + tgt.name, focus: tgt };
      } else if (mode === 'first' && (focusVeh || focus)) {
        const tgt = focusVeh || focus;
        if (focusVeh) {
          const b = cameraBasis(tgt.yaw, tgt.pitch);
          const pos = add(add([tgt.x, tgt.y, tgt.z + 1.95], mul(b.forward, 1.35)), mul(b.up, 0.25));
          cam = { pos, yaw: tgt.yaw, pitch: tgt.pitch, hideGhost: -1, vehicleGhost: focusVeh.ghost, firstPerson: true, label: '1st Person · ' + tgt.name, focus: tgt };
        } else {
          const eyeH = tgt.dead ? 0.45 : tgt.crouching ? 1.2 : 1.75;
          const eyePos = tgt.dead ? [tgt.x, tgt.y, tgt.z + eyeH] : this._eyeWorld(tgt.x, tgt.y, tgt.z, tgt.yaw, tgt.pitch, tgt.shape, tgt.crouching, eyeH);
          const isRecorderPov = !!(ctrl && ctrl.kind === 0 && tgt.ghost === ctrl.ghost);
          cam = { pos: eyePos, yaw: tgt.yaw, pitch: tgt.pitch, hideGhost: tgt.ghost, vehicleGhost: -1, firstPerson: true, isRecorderPov, label: '1st Person · ' + tgt.name, focus: tgt };
        }
      }

      if (!cam) {
        const tgt = focusVeh || focus;
        let center;
        if (tgt) center = [tgt.x, tgt.y, tgt.z + 2];
        else if (players.length) {
          center = [0, 0, 0];
          for (const p of players) { center[0] += p.x; center[1] += p.y; center[2] += p.z; }
          center = mul(center, 1 / players.length);
        } else {
          const b = demo?.scene?.bounds || [-100, -100, 0, 100, 100, 50];
          center = [(b[0] + b[3]) * 0.5, (b[1] + b[4]) * 0.5, (b[2] + b[5]) * 0.5];
        }
        const b = cameraBasis(this.overview.yaw, this.overview.pitch);
        const pos = sub(center, mul(b.forward, this.overview.distance));
        cam = {
          pos, yaw: this.overview.yaw, pitch: this.overview.pitch,
          hideGhost: -1, vehicleGhost: -1, firstPerson: false,
          label: (mode === 'overview' ? 'Overview' : 'Overview (no target)') + (tgt ? ' · ' + tgt.name : ''),
          focus: tgt
        };
      }
      this.lastCam = cam;
      return cam;
    }

    _resolveTexture(texName, normSkin) {
      if (!texName) return this.gpu.whiteTex;
      if (texName.startsWith('#rgba:')) {
        let tex = this._textures.get(texName);
        if (!tex) {
          const parts = texName.slice(6).split(',').map(Number);
          const rgba = new Uint8Array([parts[0] || 128, parts[1] || 128, parts[2] || 128, parts[3] ?? 255]);
          const gl = this.gpu.gl;
          tex = gl.createTexture();
          gl.bindTexture(gl.TEXTURE_2D, tex);
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, rgba);
          gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
          gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
          this._textures.set(texName, tex);
        }
        return tex;
      }
      const key = texName.toLowerCase();
      return (normSkin && this._textures.get(`${normSkin}|${key}`)) || this._textures.get(key) || this.gpu.whiteTex;
    }

    _bindAndDrawBatch(b, normSkin, frame = -1) {
      const { gl, texAttr, texU } = this.gpu;
      gl.bindTexture(gl.TEXTURE_2D, this._resolveTexture(b.texName, normSkin));
      gl.uniform1f(texU.uAlphaCutout, (b.flags & 1) ? 0.45 : 0.0);
      gl.uniform1f(texU.uAdditive, (b.flags & 2) ? 1.0 : 0.0);
      gl.uniform1f(texU.uUnlit, (b.flags & 10) ? 1.0 : 0.0);
      gl.bindBuffer(gl.ARRAY_BUFFER, (frame >= 0 && b.frameVbos) ? b.frameVbos[frame] : b.vbo);
      gl.enableVertexAttribArray(texAttr.pos);
      gl.vertexAttribPointer(texAttr.pos, 3, gl.FLOAT, false, 36, 0);
      gl.enableVertexAttribArray(texAttr.normal);
      gl.vertexAttribPointer(texAttr.normal, 3, gl.FLOAT, false, 36, 12);
      gl.enableVertexAttribArray(texAttr.uv);
      gl.vertexAttribPointer(texAttr.uv, 2, gl.FLOAT, false, 36, 24);
      gl.enableVertexAttribArray(texAttr.shade);
      gl.vertexAttribPointer(texAttr.shade, 1, gl.FLOAT, false, 36, 32);
      if (b.partVbo) {
        gl.bindBuffer(gl.ARRAY_BUFFER, b.partVbo);
        gl.enableVertexAttribArray(texAttr.part);
        gl.vertexAttribPointer(texAttr.part, 1, gl.FLOAT, false, 4, 0);
      } else {
        gl.disableVertexAttribArray(texAttr.part);
        gl.vertexAttrib1f(texAttr.part, 0);
      }
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, b.ibo);
      gl.drawElements(gl.TRIANGLES, b.iCount, b.idxType, 0);
    }

    _setPose(pose, parts) {
      const { gl, texU } = this.gpu;
      gl.uniform1f(texU.uSkinned, pose ? 1 : 0);
      if (pose) gl.uniform4fv(texU.uParts, pose.subarray(0, parts * 12));
    }

    // pose: per-part matrices from samplePose() (rigid DTS meshes default to their rest "root" pose),
    // or a frame index from morphFrame() for cel-animated meshes.
    // fade below 1 draws the whole shape see-through.
    _drawTexturedMesh(batches, pos, rotMat3, skin = '', tint = [1, 1, 1], pose = null, fade = 1) {
      const { gl, texU } = this.gpu;
      const normSkin = (skin && skin.toLowerCase() !== 'base') ? skin.toLowerCase() : '';
      const frame = typeof pose === 'number' ? pose : -1;
      if (frame >= 0) pose = null;
      if (!pose && batches.anim) pose = batches.anim.rest;
      let boundUniforms = false;
      let deferredPose = null;
      for (const b of batches) {
        if (b.flags & 6 || fade < 1) {
          if (pose && !deferredPose) deferredPose = pose.slice();
          this._translucentDraws.push({ b, pos, rotMat3, normSkin, tint, pose: deferredPose, parts: batches.anim ? batches.anim.parts : 0, frame, fade });
          continue;
        }
        if (!boundUniforms) {
          gl.uniform3fv(texU.uModelPos, pos);
          gl.uniformMatrix3fv(texU.uModelRot, false, rotMat3);
          gl.uniform3fv(texU.uTint, tint);
          this._setPose(pose, batches.anim ? batches.anim.parts : 0);
          boundUniforms = true;
        }
        this._bindAndDrawBatch(b, normSkin, frame);
      }
    }

    _effectTex(seqKey, frac = 0) {
      const list = this._effectManifest?.[seqKey];
      if (list && list.length) {
        const idx = clamp(Math.floor(clamp(frac, 0, 0.9999) * list.length), 0, list.length - 1);
        const tex = this._textures.get(list[idx].toLowerCase());
        if (tex) return tex;
      }
      return this.gpu.radialTex;
    }

    _pushFxQuad(additive, tex, p0, p1, p2, p3, rgba) {
      const map = additive ? this._fxAdditive : this._fxAlpha;
      let arr = map.get(tex);
      if (!arr) { arr = []; map.set(tex, arr); }
      const [r, g, b, a] = rgba;
      arr.push(
        p0[0], p0[1], p0[2], 0, 1, r, g, b, a,
        p1[0], p1[1], p1[2], 1, 1, r, g, b, a,
        p2[0], p2[1], p2[2], 1, 0, r, g, b, a,
        p0[0], p0[1], p0[2], 0, 1, r, g, b, a,
        p2[0], p2[1], p2[2], 1, 0, r, g, b, a,
        p3[0], p3[1], p3[2], 0, 0, r, g, b, a
      );
    }

    _pushBillboard(additive, tex, center, radius, basis, rgba, rotRad = 0) {
      const cr = Math.cos(rotRad), sr = Math.sin(rotRad);
      const rx = (basis.right[0] * cr - basis.up[0] * sr) * radius;
      const ry = (basis.right[1] * cr - basis.up[1] * sr) * radius;
      const rz = (basis.right[2] * cr - basis.up[2] * sr) * radius;
      const ux = (basis.right[0] * sr + basis.up[0] * cr) * radius;
      const uy = (basis.right[1] * sr + basis.up[1] * cr) * radius;
      const uz = (basis.right[2] * sr + basis.up[2] * cr) * radius;
      const [cx, cy, cz] = center;
      this._pushFxQuad(additive, tex,
        [cx - rx - ux, cy - ry - uy, cz - rz - uz],
        [cx + rx - ux, cy + ry - uy, cz + rz - uz],
        [cx + rx + ux, cy + ry + uy, cz + rz + uz],
        [cx - rx + ux, cy - ry + uy, cz - rz + uz],
        rgba);
    }

    _pushHorizontalQuad(additive, tex, center, radius, rgba, rotRad = 0) {
      const c = Math.cos(rotRad) * radius, s = Math.sin(rotRad) * radius;
      const [cx, cy, cz] = center;
      this._pushFxQuad(additive, tex,
        [cx - c + s, cy - s - c, cz],
        [cx + c + s, cy + s - c, cz],
        [cx + c - s, cy + s + c, cz],
        [cx - c - s, cy - s + c, cz],
        rgba);
    }

    _pushBeam(additive, tex, pA, pB, halfWidth, camPos, rgba) {
      const dx = pB[0] - pA[0], dy = pB[1] - pA[1], dz = pB[2] - pA[2];
      const mid = [(pA[0] + pB[0]) * 0.5, (pA[1] + pB[1]) * 0.5, (pA[2] + pB[2]) * 0.5];
      const toCam = sub(camPos, mid);
      const side = cross([dx, dy, dz], toCam);
      const slen = hypot3(side[0], side[1], side[2]);
      if (slen < 1e-4) return;
      const s = mul(side, halfWidth / slen);
      this._pushFxQuad(additive, tex,
        sub(pA, s), add(pA, s), add(pB, s), sub(pB, s), rgba);
    }

    _disableVertexAttribs() {
      const gl = this.gpu?.gl;
      if (!gl) return;
      for (let a = 0; a < 6; a++) gl.disableVertexAttribArray(a);
    }

    _flushFx(cam, basis, sx, sy, fogStart, fogEnd, clip = [0.2, 6000]) {
      if (!this._fxAlpha.size && !this._fxAdditive.size) return;
      const { gl, fxProg, fxAttr, fxU, fxBuf } = this.gpu;
      this._disableVertexAttribs();
      gl.useProgram(fxProg);
      gl.uniform2f(fxU.uClip, clip[0], clip[1]);
      gl.activeTexture(gl.TEXTURE0);
      gl.uniform1i(fxU.uTex, 0);
      gl.uniform3fv(fxU.uEye, cam.pos);
      gl.uniform3fv(fxU.uRight, basis.right);
      gl.uniform3fv(fxU.uUp, basis.up);
      gl.uniform3fv(fxU.uForward, basis.forward);
      gl.uniform2f(fxU.uScale, sx, sy);
      gl.uniform1f(fxU.uFogStart, fogStart);
      gl.uniform1f(fxU.uFogEnd, fogEnd);
      gl.enable(gl.BLEND);
      gl.depthMask(false);
      gl.bindBuffer(gl.ARRAY_BUFFER, fxBuf);
      gl.enableVertexAttribArray(fxAttr.pos);
      gl.enableVertexAttribArray(fxAttr.uv);
      gl.enableVertexAttribArray(fxAttr.color);
      const stride = 9 * 4;
      const drawMap = (map, additive) => {
        if (!map.size) return;
        gl.uniform1f(fxU.uAdditive, additive ? 1.0 : 0.0);
        if (additive) gl.blendFunc(gl.ONE, gl.ONE);
        else gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
        for (const [tex, data] of map) {
          if (!data.length) continue;
          gl.bindTexture(gl.TEXTURE_2D, tex);
          gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.DYNAMIC_DRAW);
          gl.vertexAttribPointer(fxAttr.pos, 3, gl.FLOAT, false, stride, 0);
          gl.vertexAttribPointer(fxAttr.uv, 2, gl.FLOAT, false, stride, 12);
          gl.vertexAttribPointer(fxAttr.color, 4, gl.FLOAT, false, stride, 20);
          gl.drawArrays(gl.TRIANGLES, 0, data.length / 9);
        }
        map.clear();
      };
      drawMap(this._fxAlpha, false);
      drawMap(this._fxAdditive, true);
      gl.depthMask(true);
      gl.disable(gl.BLEND);
    }

    _drawFirstPersonWeapon(cam, basis, sx, sy, sunDir, sunCol, ambCol, hazeCol, fogStart, fogEnd, hud, scene, timeSec) {
      if (!cam.firstPerson || cam.vehicleGhost >= 0 || cam.turret) return;
      const focus = cam.focus;
      if (focus && (focus.dead || focus.mounted)) return;
      const recPov = !!cam.isRecorderPov;
      const wShapes = scene.weaponShapes || [];
      const wId = recPov
        ? ((hud && hud.weaponId >= 0) ? hud.weaponId : (focus && focus.weaponId >= 0 ? focus.weaponId : -1))
        : (focus && focus.weaponId >= 0 ? focus.weaponId : -1);
      if (wId < 0 || wId >= wShapes.length) return;
      const wk = wShapes[wId].toLowerCase();
      const wm = this._shapes.get(wk) || this._shapes.get(wk + '.dts');
      if (!wm) return;

      const { gl, texProg, texU } = this.gpu;
      const speed = focus ? focus.speed : 0;
      const bobAmt = clamp(speed / 22, 0, 1) * (focus && focus.contact ? 1.0 : 0.35);
      const bobX = Math.sin(timeSec * 6.5) * 0.012 * bobAmt;
      const bobY = Math.abs(Math.cos(timeSec * 6.5)) * 0.014 * bobAmt;
      const fireAge = recPov
        ? Math.min(hud ? hud.fireAgeSec : 99, focus ? focus.fireAgeSec : 99)
        : (focus ? focus.fireAgeSec : 99);
      const recoil = fireAge < 0.22 ? Math.sin((1 - fireAge / 0.22) * Math.PI * 0.5) : 0;

      // Render viewmodel in camera-local coordinates with cleared depth so it never clips walls
      gl.clear(gl.DEPTH_BUFFER_BIT);
      gl.useProgram(texProg);
      gl.activeTexture(gl.TEXTURE0);
      gl.uniform1i(texU.uTex, 0);
      gl.uniform3fv(texU.uEye, [0, 0, 0]);
      gl.uniform3fv(texU.uRight, [1, 0, 0]);
      gl.uniform3fv(texU.uUp, [0, 0, 1]);
      gl.uniform3fv(texU.uForward, [0, 1, 0]);
      gl.uniform2f(texU.uScale, sx, sy);
      // Dedicated viewmodel projection: the weapon sits 0.1–1 m from the eye, so the world's 0.25 m
      // near plane would slice it open. A tight near/far also keeps its depth precise.
      gl.uniform2f(texU.uClip, 0.02, 40);
      // Transform sun into camera-local space so weapon lighting matches the world
      const localSun = [dot(sunDir, basis.right), dot(sunDir, basis.forward), dot(sunDir, basis.up)];
      gl.uniform3fv(texU.uSunDir, localSun);
      gl.uniform3fv(texU.uSunCol, sunCol);
      gl.uniform3fv(texU.uAmbCol, [Math.max(0.55, ambCol[0]), Math.max(0.57, ambCol[1]), Math.max(0.60, ambCol[2])]);
      gl.uniform3fv(texU.uFogColor, hazeCol);
      gl.uniform1f(texU.uFogStart, 50);
      gl.uniform1f(texU.uFogEnd, 200);

      // Stock Tribes first person: the eye node (looks thread at the view pitch) sits on the camera and the
      // weapon image hangs on the hand node of that pose with a pitch-only mount rotation, so in camera space
      // (x right, y forward, z up) the image is unrotated at Euler(-pitch) * (hand - eye).
      const nodes = this._firstPersonNodes(this._armorMesh(focus && focus.shape)?.anim, cam.pitch, focus && focus.crouching);
      const mountOff = (nodes && nodes.hand)
        ? mat3Apply(tribesEulerMat3(-cam.pitch, 0, 0), sub(nodes.hand, nodes.eye)) : [0.30, 0.44, -0.37];
      const [lPos, lRot] = imageLocal((scene.weaponMounts || [])[wId], [mountOff[0] + bobX, mountOff[1], mountOff[2] - bobY], IDENTITY_MAT3);
      const [pos, rot] = this._imageXf(wm.anim, lPos, lRot);
      const switchAge = recPov
        ? (hud ? hud.switchAgeSec : 99)
        : (focus ? focus.switchAgeSec : 99);
      const ammo = (recPov && hud) ? hud.ammo : -1;
      const wImage = (scene.weaponMounts || [])[wId];
      const wPose = weaponPose(wm.anim, fireAge, switchAge, timeSec, wImage ? wImage[7] | 0 : 0, ammo);
      this._drawTexturedMesh(wm.batches, pos, rot, '', [1, 1, 1], wPose);
      this._flushTranslucent();

      // Brief additive muzzle flash at weapon tip on shot (beam weapons fire no shell)
      if (fireAge < 0.085 && !isBeamWeapon(wk)) {
        const mfAlpha = (1 - fireAge / 0.085) * 0.9;
        const mz = nodeMatrix(wm.anim, wPose, 'dummy muzzle');
        const tip = mz ? add(pos, mat3Apply(rot, [mz[3], mz[7], mz[11]])) : [pos[0] - 0.01, pos[1] + 0.48, pos[2] + 0.18];
        const mfTex = this._effectTex(wk.includes('disc') ? 'discGlow' : 'flashExp', fireAge / 0.085);
        const mfCol = wk.includes('disc') ? [0.45, 0.92, 1.0, mfAlpha] : [1.0, 0.85, 0.45, mfAlpha];
        const camLocalBasis = { right: [1, 0, 0], forward: [0, 1, 0], up: [0, 0, 1] };
        this._pushBillboard(true, mfTex, tip, 0.18 + recoil * 0.12, camLocalBasis, mfCol, timeSec * 17);
        this._flushFx({ pos: [0, 0, 0] }, camLocalBasis, sx, sy, 50, 200, [0.02, 40]);
      }
    }

    // Mounted images put their node-0 default transform in front of the mount transform.
    _imageXf(anim, pos, rot) {
      const rd = nodeMatrix(anim, null, 'root delta');
      if (!rd) return [pos, rot];
      return [add(pos, mat3Apply(rot, [rd[3], rd[7], rd[11]])), mat3Mul(rot, rowsToMat3(rd))];
    }

    // Mount a node's full transform (mount point 2 = "dummy midback"), then the image's mountOffset in that frame.
    _mountNode(armorAnim, pose, p, bodyRot, offset, fallback, key = 'dummy midback') {
      const n = nodeMatrix(armorAnim, pose, key);
      if (!n) return [add([p.x, p.y, p.z], fallback), tribesEulerMat3(0, 0, p.yaw)];
      const local = add([n[3], n[7], n[11]], [
        n[0] * offset[0] + n[1] * offset[1] + n[2] * offset[2],
        n[4] * offset[0] + n[5] * offset[1] + n[6] * offset[2],
        n[8] * offset[0] + n[9] * offset[1] + n[10] * offset[2]]);
      return [add([p.x, p.y, p.z], mat3Apply(bodyRot, local)), mat3Mul(bodyRot, rowsToMat3(n))];
    }

    // First person eye and hand (object space) with the "looks" thread at the view pitch, as stock Tribes poses them.
    _firstPersonNodes(armorAnim, pitch, crouching) {
      if (!armorAnim) return null;
      const lookSeq = (crouching && armorAnim.sequences.has('crouch looks')) ? 'crouch looks' : 'looks';
      const seq = armorAnim.sequences.get(lookSeq);
      const pose = seq ? samplePose(armorAnim, lookSeq, clamp(0.5 - pitch * 0.6511 * 0.5, 0, 1) * seq.duration) : armorAnim.rest;
      const eye = nodeMatrix(armorAnim, pose, 'dummy eye');
      const hand = nodeMatrix(armorAnim, pose, 'dummy hand');
      return eye ? { eye: [eye[3], eye[7], eye[11]], hand: hand ? [hand[3], hand[7], hand[11]] : null } : null;
    }

    // World eye position of an armor (Player_getEyeTransform): the yaw-turned "dummy eye" node, else a fixed height.
    _eyeWorld(x, y, z, yaw, pitch, shape, crouching, fallbackH) {
      const nodes = this._firstPersonNodes(this._armorMesh(shape)?.anim, pitch, crouching);
      if (!nodes) return [x, y, z + fallbackH];
      return add([x, y, z], mat3Apply(tribesEulerMat3(0, 0, yaw), nodes.eye));
    }

    // A loaded shape's DTS sequence name by number (null until the shape has loaded): sequence sounds need it.
    shapeSequenceName(shape, index) {
      const k = (shape || '').toLowerCase();
      const m = this._shapes.get(k) || this._shapes.get(k + '.dts');
      return m?.anim?.seqNames[index] ?? null;
    }

    // Buildings whose box holds (x, y, z): each one's faces and the point in its own coordinates.
    _buildingsAt(scene, ms, x, y, z) {
      const out = [];
      for (const s of scene.statics || []) {
        if (s.kind !== 'Interior' || ms < s.startMs || ms > s.endMs) continue;
        const faces = this._interiors.get((s.shape || '').toLowerCase())?.faces;
        if (!faces) continue;
        const m = tribesEulerMat3(s.rotX || 0, s.rotY || 0, s.rotZ || 0), dx = x - s.x, dy = y - s.y, dz = z - s.z;
        const p = [0, 3, 6].map(i => m[i] * dx + m[i + 1] * dy + m[i + 2] * dz);
        if (p.every((c, i) => c > faces.min[i] - 1 && c < faces.max[i] + 1)) out.push({ tris: faces.tris, p, min: faces.min, max: faces.max });
      }
      return out;
    }

    // Deep inside a building, where the game nearly mutes rain and snow (InteriorShape::getWeatherDistance).
    // ponytail: the game asks the building's BSP leaf whether it can see out; here the six straight lines out do.
    indoors(scene, ms, x, y, z) {
      return this._buildingsAt(scene, ms, x, y, z).some(b => !openSides(b.tris, b.p));
    }

    // How far from the camera rain and snow start (Snowfall::processQuery): 2 m, but inside a building only past its
    // edge on the open sides, and not at all (Infinity) where it is closed in.
    _weatherNear(scene, ms, pos) {
      let near = 2;
      for (const { tris, p, min, max } of this._buildingsAt(scene, ms, ...pos)) {
        const open = openSides(tris, p);
        if (!open) return Infinity;
        for (let a = 0; a < 3; a++) {
          if (open >> (2 * a) & 1) near = Math.max(near, max[a] - p[a]);
          if (open >> (2 * a) & 2) near = Math.max(near, p[a] - min[a]);
        }
      }
      return near;
    }

    // Whether terrain, a building, a fixture or a vehicle stands between two points (SimContainer::findLOS). Not the
    // fixtures in skip (the one looked at, the turret looked from), nor the vehicles told apart by own.
    // ponytail: shapes are tested as they stand at rest, not with a turret's barrel turned or a station at work.
    sightBlocked(scene, ms, a, b, own = () => false, skip = []) {
      const d = sub(b, a), g = this._terrainGpu?.ground;
      if (g) {
        const [ox, oy] = this._terrainGpu.cells[0], tile = this._terrainGpu.tile;
        const steps = Math.ceil(hypot3(d[0], d[1], d[2]) / (g.step / 4));
        for (let i = 1; i < steps; i++) {
          const f = i / steps;
          const x = (a[0] + d[0] * f - ox - g.minX) / g.step, y = (a[1] + d[1] * f - oy - g.minY) / g.step;
          let gx = Math.floor(x), gy = Math.floor(y);
          const u = x - gx, v = y - gy;
          if (tile) { gx = ((gx % g.nx) + g.nx) % g.nx; gy = ((gy % g.ny) + g.ny) % g.ny; }
          else if (gx < 0 || gy < 0 || gx >= g.nx || gy >= g.ny) continue;
          const h = (gy * g.nx + gx) * 4, H = g.heights;
          if (a[2] + d[2] * f < (H[h] * (1 - u) + H[h + 1] * u) * (1 - v) + (H[h + 3] * (1 - u) + H[h + 2] * u) * v) return true;
        }
      }
      const shapeOf = name => { const k = (name || '').toLowerCase(); return this._shapes.get(k) || this._shapes.get(k + '.dts'); };
      for (const s of scene.statics || []) {
        if (skip.includes(s) || s.solid === false || ms < s.startMs || ms > s.endMs) continue;
        if (s.kind === 'Interior') {
          const faces = this._interiors.get((s.shape || '').toLowerCase())?.faces;
          if (faces && meetsFaces(faces, [s.x, s.y, s.z], [s.rotX || 0, s.rotY || 0, s.rotZ || 0], a, d)) return true;
          continue;
        }
        const mesh = shapeOf(s.shape);
        if (!mesh?.faces) continue;
        // A destroyed one stops nothing, unless its shape has a wreck to show (StaticBase::onSimCollisionImageQuery).
        if (s.damage?.length && s.damage[Math.max(0, sampleIndexAt(s.damage, ms))][2] === 2 && !mesh.anim?.sequences.has('visibility')) continue;
        const { pos, rot } = staticPlace(s, ms);
        if (s.kind === 'Item' ? meetsFaces(mesh.box, pos, rot, a, d, 'box') : meetsFaces(mesh.faces, pos, rot, a, d, 'front')) return true;
      }
      for (const v of this.lastVehicles || []) {
        const faces = !own(v) && shapeOf(v.shape)?.faces;
        if (faces && meetsFaces(faces, [v.x, v.y, v.z], [v.rotX || 0, v.rotY || 0, v.rotZ || 0], a, d, 'front')) return true;
      }
      return false;
    }

    // The markers the game's crosshair draws (Crosshair::AcquireClosestTarget), and the one thing whose name it shows: a
    // player it marks, or a fixture of the viewer's own team.
    // Only in a player's or pilot's first person view, never an observer's. A player gets a marker while the team's
    // sensors see them and nothing stands between the eye and the top of their box, at any distance. S = HUD scale.
    _gameTags(demo, ms, cam, players, project, sx, cssW, cssH, S) {
      const scene = demo.scene, out = { tags: [], target: null };
      if (!cam.firstPerson || cam.observer) return out;
      const recorder = (demo.info?.recorder || '').trim();
      const recTeam = players.find(p => p.ghost === cam.hideGhost && cam.isRecorderPov)?.team
        ?? players.find(p => recorder && (p.name || '').trim() === recorder)?.team ?? -1;
      const team = cam.vehicleGhost < 0 && cam.focus ? cam.focus.team : recTeam;
      const teams = (scene.teamNames || []).length > 1;
      // The recording holds the recorder's sensor list alone: it serves the whole team, not the other side's views.
      const sensed = cam.isRecorderPov || (teams && team === recTeam) ? scene.sensed : null;
      const now = sensed?.length ? sensed[sampleIndexAt(sensed, ms)] : null;
      let nearest = Infinity;
      // Whether something w wide and h high with its top at scr is under the crosshair and nearer than the last.
      const aimedAt = (scr, w, h, x, y, z) => {
        const px = sx * cssW * 0.5 / scr[2] / S, half = w * px / 2;
        const dx = Math.abs(scr[0] - cssW * 0.5) / S, dy = (cssH * 0.5 - scr[1]) / S;
        const dist = hypot3(x - cam.pos[0], y - cam.pos[1], z - cam.pos[2]);
        if (dx > Math.max(half, 8) || dy < -4 || dy > Math.max(h * px, 12) || dist >= nearest) return null;
        nearest = dist;
        return { scr, bar: half >= 1 };
      };
      for (const p of players) {
        if (p.ghost === cam.hideGhost || (p.mounted && cam.vehicleGhost >= 0)) continue;
        const bit = p.clientId - 2048;
        if (sensed && !(now && bit >= 0 && bit < 128 && (now[1 + (bit >> 5)] >>> (bit & 31)) & 1)) continue;
        const mesh = this._armorMesh(p.shape), back = mesh?.anim && nodeMatrix(mesh.anim, p.actor?._seqBlend?.out, 'dummy midback');
        const on = back ? add([p.x, p.y, p.z], mat3Apply(tribesEulerMat3(0, 0, p.yaw), [back[3], back[7], back[11]])) : [p.x, p.y, p.z + 1.7];
        const scr = project([on[0], on[1], on[2] + 0.65]);
        if (!scr || scr[0] < 0 || scr[0] > cssW || scr[1] < 0 || scr[1] > cssH) continue;
        // ponytail: the stock armors' collision boxes, by armor size; a mod's own sizes are not in the scene.
        const [w, h] = /^h/i.test(p.shape) ? [1.6, 2.6] : /^m/i.test(p.shape) ? [1.4, 2.4] : [1, 2.3];
        // ponytail: the viewer has a rider at the middle of the vehicle, not in the seat, so that vehicle never hides them.
        const own = v => v.ghost === cam.vehicleGhost || (p.mounted && hypot3(v.x - p.x, v.y - p.y, v.z - p.z) < 1);
        if (this.sightBlocked(scene, ms, cam.pos, [p.x, p.y, p.z + h], own, [cam.turret])) continue;
        out.tags.push({ p, scr, friend: teams && p.team === team });
        const aim = aimedAt(scr, w, h, p.x, p.y, p.z);
        if (aim) out.target = { name: p.name, damage: aim.bar ? p.damage : -1 };
      }
      if (out.target?.damage >= 1) out.target = null;
      let fixture = null;
      for (const s of scene.statics || []) {
        if (!s.targets || s === cam.turret || ms < s.startMs || ms > s.endMs) continue;
        const is = s.targets.filter(t => t.ms <= ms).pop();
        if (!is || is.team !== team) continue;
        const box = (this._shapes.get((s.shape || '').toLowerCase()) || this._shapes.get((s.shape || '').toLowerCase() + '.dts'))?.box;
        if (!box) continue;
        // Its box as the game keeps it: along the world's axes, round the turned one.
        const m = tribesEulerMat3(s.rotX || 0, s.rotY || 0, s.rotZ || 0), at = [s.x, s.y, s.z];
        const corners = Array.from({ length: 8 }, (_, i) => mat3Apply(m, [0, 1, 2].map(k => (i >> k & 1 ? box.max : box.min)[k])));
        const low = [0, 1, 2].map(k => Math.min(...corners.map(c => c[k]))), high = [0, 1, 2].map(k => Math.max(...corners.map(c => c[k])));
        const mid = at.map((v, k) => v + (low[k] + high[k]) / 2);
        const scr = project([mid[0], mid[1], s.z + high[2]]);
        if (!scr || scr[0] < 0 || scr[0] > cssW || scr[1] < 0 || scr[1] > cssH) continue;
        const aim = aimedAt(scr, Math.max(high[0] - low[0], high[1] - low[1]), high[2] - low[2], s.x, s.y, s.z);
        if (aim) fixture = { s, mid, name: is.name, scr, icon: s.icon, damage: aim.bar && s.damage?.length ? s.damage[Math.max(0, sampleIndexAt(s.damage, ms))][1] : -1 };
      }
      // Only the nearest is tested for something in the way; then the player behind it, if any, stays named.
      if (fixture && !this.sightBlocked(scene, ms, cam.pos, fixture.mid, v => v.ghost === cam.vehicleGhost, [cam.turret, fixture.s])) out.target = fixture;
      return out;
    }

    // Surface type (ts_material.h) of the floor or ground right under a foot at (x, y, z); 0 (soft) when unknown.
    surfaceAt(scene, ms, x, y, z) {
      let best = 0.6, type = -1; // a floor up to 0.6 m off the foot: positions are rounded and interpolated
      for (const { tris, p } of this._buildingsAt(scene, ms, x, y, z)) for (const t of tris) {
        const off = t[10] ? Math.abs(p[2] - faceOnAxis(t, 2, p)) : NaN;
        if (off < best) { best = off; type = t[9]; }
      }
      if (type >= 0) return type;
      const g = this._terrainGpu?.ground;
      if (!g) return 0;
      const [ox, oy] = this._terrainGpu.cells[0], tile = this._terrainGpu.tile;
      let gx = Math.floor((x - ox - g.minX) / g.step), gy = Math.floor((y - oy - g.minY) / g.step);
      if (tile) { gx = ((gx % g.nx) + g.nx) % g.nx; gy = ((gy % g.ny) + g.ny) % g.ny; }
      return gx >= 0 && gy >= 0 && gx < g.nx && gy < g.ny ? g.types[gy * g.nx + gx] : 0;
    }

    _armorMesh(shape) {
      const k = (shape || 'larmor.dts').toLowerCase();
      return this._shapes.get(k) || this._shapes.get(k + '.dts') || this._shapes.get('larmor') || this._shapes.get('larmor.dts');
    }

    _weaponHudKey(shapeName) {
      const s = (shapeName || '').toLowerCase();
      if (s.includes('disc')) return 'w_disc';
      if (s.includes('chain')) return 'w_chain';
      if (s.includes('grenade')) return 'w_grenade';
      if (s.includes('mortar')) return 'w_mortar';
      if (s.includes('plasma')) return 'w_plasma';
      if (s.includes('blaster') || s.includes('energy')) return 'w_blaster';
      if (s.includes('sniper') || s.includes('laser')) return 'w_sniper';
      if (s.includes('elf') || s.includes('lightning')) return 'w_elf';
      if (s.includes('paint') || s.includes('target')) return 'w_laser';
      if (s.includes('repair')) return 'w_repair';
      return 'w_disc';
    }

    _packHudKey(packName) {
      const s = (packName || '').toLowerCase();
      if (s.includes('energy')) return 'p_energy';
      if (s.includes('ammo')) return 'p_ammo';
      if (s.includes('shield')) return 'p_shield';
      if (s.includes('repair')) return 'p_repair';
      if (s.includes('jam')) return 'p_jammer';
      return 'p_pack';
    }

    // Integer scale of the 640x480 stock HUD layout: floor on both axes so virtual W >= 640 and H >= 480
    // (prevents chat/sensor overlap and bottom-right scoreboard overflow on 720p-1080p viewports).
    _hudScale(cssW, cssH) { return Math.max(1, Math.min(Math.floor(cssW / 640), Math.floor(cssH / 480))); }

    // Stock PFT text: glyph width + font spacing per character; a glyph's top sits at baseline + glyph baseline - height + 2.
    // Stock PFON metrics: lower-caps fonts draw a-z as A-Z; fixed-width fonts advance the cell width; a missing
    // character advances max(cell width, 5).
    _pftGlyph(f, ch) {
      let c = ch.charCodeAt(0);
      if ((f.flags & 0x400) && c >= 97 && c <= 122) c -= 32;
      return f.glyphs[c] || null;
    }

    _pftAdvance(f, g) {
      if (f.flags & 2) return f.cellWidth;
      return g ? g[2] : Math.max(f.cellWidth || 0, 5);
    }

    _pftMeasure(fontName, text) {
      const f = this._hudFonts.get(fontName);
      if (!f) return text.length * 6;
      let w = 0;
      for (let i = 0; i < text.length; i++) w += this._pftAdvance(f, this._pftGlyph(f, text[i])) + (i + 1 < text.length ? f.spacing : 0);
      return w;
    }

    _pftText(ctx, fontName, text, x, rowTop, fallbackCss) {
      const f = this._hudFonts.get(fontName);
      if (!f) {
        ctx.font = 'bold 10px Tahoma, "Segoe UI", sans-serif';
        ctx.textAlign = 'left';
        ctx.textBaseline = 'top';
        ctx.fillStyle = 'rgba(0, 0, 0, 0.85)';
        ctx.fillText(text, x + 1, rowTop + 2);
        ctx.fillStyle = fallbackCss || '#00ff00';
        ctx.fillText(text, x, rowTop + 1);
        ctx.textBaseline = 'alphabetic';
        return;
      }
      let cx = x;
      // GfxText.Draw: glyph top = y + baseline + glyph baseline - height + 1
      for (let i = 0; i < text.length; i++) {
        const g = this._pftGlyph(f, text[i]);
        if (g && g[2] && g[3]) ctx.drawImage(f.img, g[0], g[1], g[2], g[3], cx, rowTop + f.baseline + g[4] - g[3] + 1, g[2], g[3]);
        cx += this._pftAdvance(f, g) + f.spacing;
      }
    }

    // Word wrap at spaces to a pixel width with the font's metrics (FearGuiChatDisplay).
    // Stock chat wrap (GuiTextWrap.Wrap): words joined by single spaces until the next would pass the width.
    _pftWrap(fontName, text, width) {
      const out = [];
      for (const para of text.replace(/\r/g, '').split('\n')) {
        let cur = '';
        for (const w of para.split(' ')) {
          const t = cur.length ? cur + ' ' + w : w;
          if (cur.length && this._pftMeasure(fontName, t) > width) { out.push(cur); cur = w; } else cur = t;
        }
        out.push(cur);
      }
      return out;
    }

    // HudFrame.Bracket: an edge rule (palette 0xf8), a face rule beside it (0xfc) and a 4 px stub at each end.
    _hudBracket(ctx, x, top, dir, bottom) {
      const step = dir < 0 ? -1 : 1, face = this._guiColor(0xfc), edge = this._guiColor(0xf8);
      ctx.fillStyle = edge; ctx.fillRect(x, top, 1, bottom - top + 1);
      ctx.fillStyle = face; ctx.fillRect(x + step, top, 1, bottom - top + 1);
      const sx = Math.min(x + step, x + step + dir);
      ctx.fillRect(sx, top, Math.abs(dir) + 1, 1);
      ctx.fillRect(sx, bottom, Math.abs(dir) + 1, 1);
    }

    _guiColor(index) {
      const c = this._guiPalette && this._guiPalette[index];
      return c || ({ 0xf3: '#ff0000', 0xf8: '#008000', 0xfb: '#04c5fc', 0xfc: '#00ff00' }[index] || '#00ff00');
    }

    _drawHudOverlay(hctx, cssW, cssH, demo, timeSec, ms, cam, basis, sx, sy, hud, livePlayers, scene, isExport) {
      this._timelineRect = null;
      this._scopeJumpRect = null;
      this._scopeJumpMs = -1;
      const project = pt => {
        const d = sub(pt, cam.pos);
        const z = dot(d, basis.forward);
        if (z < 0.35) return null;
        return [cssW * 0.5 + (dot(d, basis.right) * sx / z) * cssW * 0.5, cssH * 0.5 - (dot(d, basis.up) * sy / z) * cssH * 0.5, z];
      };
      const spr = k => this._hudImages.get(k) || null;
      const prevSmooth = hctx.imageSmoothingEnabled;

      // Red damage flash vignette when hit (recorder POV only)
      if (this.showHud && hud && hud.damageFlash > 0.03 && cam.firstPerson && cam.isRecorderPov) {
        const a = clamp(hud.damageFlash * 0.40, 0, 0.42);
        const grad = hctx.createRadialGradient(cssW * 0.5, cssH * 0.5, cssH * 0.22, cssW * 0.5, cssH * 0.5, cssW * 0.65);
        grad.addColorStop(0, 'rgba(220, 28, 18, 0)');
        grad.addColorStop(1, `rgba(220, 28, 18, ${a.toFixed(3)})`);
        hctx.fillStyle = grad;
        hctx.fillRect(0, 0, cssW, cssH);
      }

      // IFF markers (H_Friend.bmp green / H_Foe.bmp red) and names as the game draws them: the marker's foot on its spot,
      // and beside the crosshair the name of the player under it over a damage bar.
      if (this.showLabels === 'game' || this.showNames === 'game') {
        const S = this._hudScale(cssW, cssH);
        const { tags, target } = this._gameTags(demo, ms, cam, livePlayers, project, sx, cssW, cssH, S);
        hctx.save();
        hctx.imageSmoothingEnabled = false;
        hctx.scale(S, S);
        if (this.showLabels === 'game') for (const { scr, friend } of tags) {
          const mark = spr(friend ? 'friend' : 'foe');
          if (mark) hctx.drawImage(mark, Math.trunc(scr[0] / S) - (mark.width >> 1), Math.trunc(scr[1] / S) - mark.height);
        }
        if (this.showNames === 'game' && target) {
          const icon = spr('map:' + target.icon); // of a fixture alone, on its own spot
          if (icon) hctx.drawImage(icon, Math.trunc(target.scr[0] / S) - (icon.width >> 1), Math.trunc(target.scr[1] / S) - icon.height);
          const x = Math.trunc(cssW / S / 2) + 16;
          let y = Math.trunc(cssH / S / 2) + 16;
          if (target.name) this._pftText(hctx, 'sf_white_7.pft', target.name, x, y, '#ffffff');
          if (target.name) y += ((this._hudFonts.get('sf_white_7.pft') || {}).height || 10) + 4;
          if (target.damage >= 0) {
            const fill = target.damage < 1 ? Math.max(Math.trunc((1 - target.damage) * 25), 1) : -1;
            hctx.strokeStyle = this._guiColor(0xfb);
            hctx.lineWidth = 1;
            hctx.strokeRect(x + 0.5, y + 0.5, 27, 6);
            hctx.fillStyle = this._guiColor(fill >= 8 ? 0xfc : 0xf3);
            hctx.fillRect(x + 1, y + 1, fill + 1, 5);
          }
        }
        hctx.restore();
      }
      // Always on, for every player in any view, through walls: markers and names over their heads.
      if (this.showLabels === 'always' || this.showNames === 'always') {
        const viewerTeam = (cam.focus && cam.focus.team >= 0) ? cam.focus.team : -1;
        const imgFriend = spr('friend');
        const imgFoe = spr('foe');
        hctx.font = 'bold 11px "Segoe UI", Tahoma, sans-serif';
        hctx.textAlign = 'center';
        hctx.imageSmoothingEnabled = false;
        for (const p of livePlayers) {
          if (p.ghost === cam.hideGhost || p.mounted) continue;
          const scr = project([p.x, p.y, p.z + 2.35]);
          if (!scr || scr[0] < 0 || scr[0] > cssW || scr[1] < 0 || scr[1] > cssH || scr[2] > 650) continue;
          const isFriendly = viewerTeam >= 0 ? (p.team === viewerTeam) : (p.team === 0);
          const cx = Math.round(scr[0]), cy = Math.round(scr[1]);
          if (this.showLabels === 'always') {
            const chevron = isFriendly ? imgFriend : imgFoe;
            if (chevron) {
              hctx.drawImage(chevron, cx - Math.floor(chevron.width / 2), cy - chevron.height - 2);
            } else {
              hctx.fillStyle = isFriendly ? '#28f030' : '#f03028';
              hctx.beginPath();
              hctx.moveTo(cx - 5, cy - 11); hctx.lineTo(cx + 5, cy - 11); hctx.lineTo(cx, cy - 3);
              hctx.closePath(); hctx.fill();
            }
          }
          if (this.showNames === 'always') {
            const label = p.hasFlag ? '⚑ ' + p.name : p.name;
            const ty = this.showLabels !== 'off' ? cy - 16 : cy - 6;
            hctx.fillStyle = 'rgba(0, 0, 0, 0.82)';
            hctx.fillText(label, cx + 1, ty + 1);
            hctx.fillStyle = p.hasFlag ? '#ffe45e' : (isFriendly ? '#38f444' : '#ff4838');
            hctx.fillText(label, cx, ty);
          }
        }
      }

      // Stock Tribes 1 Center Reticle (H_Reticle.bmp) in 1st Person / Recorded modes
      const editMode = !!(this.editHud && !isExport);
      const reticleCfg = this.hudLayout.reticle || { dx: 0, dy: 0, hidden: false };
      if (cam.firstPerson && (!reticleCfg.hidden || editMode)) {
        const rs = this._hudScale(cssW, cssH);
        const mx = Math.round(cssW * 0.5 + (reticleCfg.dx || 0) * rs);
        const my = Math.round(cssH * 0.5 + (reticleCfg.dy || 0) * rs);
        hctx.save();
        if (reticleCfg.hidden && editMode) hctx.globalAlpha = 0.25;
        const ret = spr('reticle');
        if (ret) {
          hctx.imageSmoothingEnabled = false;
          const rw = ret.width * rs, rh = ret.height * rs;
          hctx.drawImage(ret, mx - Math.floor(rw / 2), my - Math.floor(rh / 2), rw, rh);
        } else {
          hctx.strokeStyle = 'rgba(56, 245, 76, 0.9)';
          hctx.lineWidth = 1.5;
          hctx.beginPath();
          hctx.moveTo(mx - 8, my); hctx.lineTo(mx - 3, my);
          hctx.moveTo(mx + 3, my); hctx.lineTo(mx + 8, my);
          hctx.moveTo(mx, my - 8); hctx.lineTo(mx, my - 3);
          hctx.moveTo(mx, my + 3); hctx.lineTo(mx, my + 8);
          hctx.stroke();
        }
        hctx.restore();
      }

      this._hudHandles = [];
      if (!this.showHud && !editMode) {
        hctx.imageSmoothingEnabled = prevSmooth;
        return;
      }

      hctx.imageSmoothingEnabled = false;
      // Stock Tribes 1 HUD (play.gui / FearGui controls) laid out in its native 640x480 units at an integer scale.
      const S = this._hudScale(cssW, cssH);
      const W = cssW / S, H = cssH / S;
      const hudBox = (id, label, defX, defY, w, h, drawFn, hasContent = true) => {
        const cfg = this.hudLayout[id] || { dx: 0, dy: 0, hidden: false };
        const hidden = !!cfg.hidden;
        if (!editMode && (hidden || !hasContent)) return;
        const x = Math.round(clamp(defX + (cfg.dx || 0), 0, Math.max(0, W - w)));
        const y = Math.round(clamp(defY + (cfg.dy || 0), 0, Math.max(0, H - h)));
        hctx.save();
        hctx.translate(x - defX, y - defY);
        if (hidden && editMode) hctx.globalAlpha = 0.28;
        if (hasContent) drawFn();
        hctx.restore();
        if (editMode) {
          const bw = Math.max(w * S, 68), bh = Math.max(h * S, 24);
          const bx = clamp(x * S, 2, Math.max(2, cssW - bw - 2));
          const by = clamp(y * S, 2, Math.max(2, cssH - bh - 2));
          this._hudHandles.push({ id, label, defX, defY, w, h, bx, by, bw, bh, hidden, scale: S, W, H });
        }
      };

      hctx.save();
      hctx.scale(S, S);
      const pft = (name, text, x, y, fallbackCss) => this._pftText(hctx, name, text, x, y, fallbackCss);

      // 1. healthHud (0,0) and jetPackHud (0,35): hudtrans bezel, HH/HJ icon, 85 px clipped fill between end caps.
      // Only show the recorder's own health/energy bars when viewing the recorder (or overview/free cam).
      const showRecHud = !!(hud && (cam.isRecorderPov || (!cam.focus && !cam.outOfScope)));
      {
        const border = spr('hudtrans');
        const bar = (oy, flip, icon, iconY, clipY, frac, endImg, fillCss) => {
          if (border) {
            if (flip) { hctx.save(); hctx.translate(0, oy + 33); hctx.scale(1, -1); hctx.drawImage(border, 1, 0, 128, 32); hctx.restore(); }
            else hctx.drawImage(border, 1, oy + 1, 128, 32);
          } else { hctx.fillStyle = 'rgba(0, 0, 0, 0.45)'; hctx.fillRect(1, oy + 1, 128, 32); }
          if (icon) hctx.drawImage(icon, 5, oy + iconY);
          const width = frac > 0 ? clamp(Math.floor(frac * 85), 1, 85) : 0;
          if (!width) return;
          hctx.save();
          hctx.beginPath(); hctx.rect(37, oy + clipY, width, 13); hctx.clip();
          hctx.fillStyle = fillCss;
          hctx.fillRect(37 + 6, oy + clipY, 72, 13);
          if (endImg) {
            hctx.drawImage(endImg, 37, oy + clipY, 6, 13);
            hctx.save(); hctx.translate(37 + 84, oy + clipY); hctx.scale(-1, 1); hctx.drawImage(endImg, 0, 0, 6, 13); hctx.restore();
          }
          hctx.restore();
        };
        hudBox('health', 'Health', 0, 0, 130, 33, () => {
          const frac = showRecHud ? hud.health : 1.0;
          const hw = frac > 0 ? clamp(Math.floor(frac * 85), 1, 85) : 0;
          if (hw >= 1 && hw <= 27) { if (this._lowHealthSince == null) this._lowHealthSince = timeSec; } else this._lowHealthSince = null;
          const red = this._lowHealthSince != null ? ((Math.floor((timeSec - this._lowHealthSince) * 1000) >> 9) & 1) === 0 : hw < 28;
          const level = hw >= 57 ? 'Green' : hw >= 28 ? 'Yellow' : 'Red';
          bar(0, false, spr(red ? 'hhIconRed' : 'hhIconGreen'), 3, 10, frac, spr('hhEnd' + level),
            level === 'Green' ? '#00ff00' : level === 'Yellow' ? '#ffff00' : '#ff0000');
        }, showRecHud);
        hudBox('energy', 'Energy', 0, 35, 130, 33, () => {
          bar(35, true, spr('hjIconGreen'), 8, 11, showRecHud ? hud.energy : 1.0, spr('hjEndGreen'), 'rgb(4, 197, 252)');
        }, showRecHud);
      }

      // 2. chatDisplayHud (195,11), FearGuiChatDisplay: 370 wide, lines * font height + 6 high, half shade, a bracket
      // each side, text wrapped to the width - 8 and drawn at x + 10, the last line 6 above the bottom.
      {
        const fontOf = t => t === 0 ? 'if_w_10b.pft' : (t === 1 || t === 4) ? 'sf_red_10b.pft' : t === 3 ? 'if_g_10b.pft' : 'sf_yellow_10b.pft';
        const cssOf = t => t === 0 ? '#ffffff' : (t === 1 || t === 4) ? '#ff2020' : t === 3 ? '#00ff00' : '#ffff00';
        const fh = name => (this._hudFonts.get(name) || {}).height || 13;
        const lines = 5, lh = fh('if_w_10b.pft');
        // Narrow views keep it clear of the health/energy bezels (130 wide) and the sensor (W - 144): shift left,
        // then narrow; narrower still, drop under the energy bar. The stock spot is unchanged from W = 715 up.
        const sensorLeft = W - 150;
        let chatX = Math.max(134, Math.min(195, sensorLeft - 370)), chatY = 11;
        let chatW = Math.min(370, sensorLeft - chatX);
        if (chatW < 180) { chatX = 0; chatY = 70; chatW = Math.min(370, W - 68); }
        const chatH = lines * lh + 6;
        const rows = [];
        if (demo.marks && demo.marks.length) {
          for (let i = demo.marks.length - 1; i >= 0 && rows.length < lines; i--) {
            const m = demo.marks[i];
            if (m.ms > ms) continue;
            if (ms - m.ms > 12000) break;
            if (m.msgType === undefined || m.msgType < 0) continue; // synthetic studio Kill/Death/Capture/Trigger marks
            const clean = stripWaveTag(m.text);
            if (!clean) continue;
            const wrapped = this._pftWrap(fontOf(m.msgType), clean, chatW - 8);
            for (let r = wrapped.length - 1; r >= 0 && rows.length < lines; r--) rows.push({ text: wrapped[r], type: m.msgType });
          }
        }
        hudBox('chat', 'Chat', chatX, chatY, chatW, chatH, () => {
          hctx.fillStyle = 'rgba(0, 0, 0, 0.5)';
          hctx.fillRect(chatX, chatY, chatW, chatH);
          this._hudBracket(hctx, chatX, chatY, 4, chatY + chatH - 1);
          this._hudBracket(hctx, chatX + chatW - 1, chatY, -4, chatY + chatH - 1);
          hctx.save();
          hctx.beginPath(); hctx.rect(chatX, chatY, chatW, chatH); hctx.clip();
          let y = chatY + chatH - 6;
          for (const row of rows) y -= fh(fontOf(row.type));
          for (let r = rows.length - 1; r >= 0; r--) {
            pft(fontOf(rows[r].type), rows[r].text, chatX + 10, y, cssOf(rows[r].type));
            y += fh(fontOf(rows[r].type));
          }
          hctx.restore();
        }, rows.length > 0);
      }

      // 3. sensorHUD (496,0 -> right-anchored): ping.bmp base clipped to 32x23; compassHud (576,168): Compass.bmp,
      // rotating N/E/S/W, fixed red heading line and the 000 waypoint distance.
      {
        const sensorX = W - 144;
        hudBox('sensor', 'Sensor', sensorX, 0, 32, 23, () => {
          const sensor = spr('sensorBase');
          if (sensor) hctx.drawImage(sensor, 0, 0, 32, 23, sensorX, 0, 32, 23);
          // FGHSensorPing: jammed shows HP_Supressed; pinged cycles Lo, Med, Hi, Hi, Hi, Hi at 10 Hz, centred on the control.
          if (hud && hud.sensor) {
            const step = Math.floor(hud.sensorSec * 10) % 6;
            const ov = spr(hud.sensor === 2 ? 'pingJammed' : step === 0 ? 'pingLo' : step === 1 ? 'pingMed' : 'pingHi');
            if (ov) hctx.drawImage(ov, sensorX + ((32 - ov.width) >> 1), (23 - ov.height) >> 1);
          }
        }, true);

        // FearGui::CompassHud: the letters and ticks are polylines (palette 0xfc) turned by the yaw about the bitmap
        // centre (31.5, 31.5), a fixed red needle (0xf3) and "000" at (trunc(cx + 1 - w/2), trunc(cy - fontHeight + 3)).
        const x0 = W - 64, y0 = 168;
        hudBox('compass', 'Compass', x0, y0, 64, 64, () => {
          const comp = spr('compass');
          const cx = x0 + 31.5, cy = y0 + 31.5;
          if (comp) hctx.drawImage(comp, x0, y0, 64, 64);
          const sn = Math.sin(cam.yaw), cs = Math.cos(cam.yaw);
          hctx.fillStyle = this._guiColor(0xfc);
          for (const line of COMPASS_GLYPHS) {
            for (let i = 0; i + 3 < line.length; i += 2) {
              hudLine(hctx, Math.trunc(cx + line[i] * cs - line[i + 1] * sn), Math.trunc(cy + line[i + 1] * cs + line[i] * sn),
                Math.trunc(cx + line[i + 2] * cs - line[i + 3] * sn), Math.trunc(cy + line[i + 3] * cs + line[i + 2] * sn));
            }
          }
          hctx.fillStyle = this._guiColor(0xf3);
          hudLine(hctx, Math.trunc(cx), Math.trunc(cy) - 28, Math.trunc(cx), Math.trunc(cy) - 13);
          const dw = this._pftMeasure('if_g_8.pft', '000');
          pft('if_g_8.pft', '000', Math.trunc(cx + 1 - (dw >> 1)), Math.trunc(cy - ((this._hudFonts.get('if_g_8.pft') || {}).height || 8) + 3), '#00ff00');
        }, true);

        // Team scores with the stock objective flag icons (flag_atbase / flag_notatbase) under the compass.
        // Skip in non-team modes (DM / Duel / Practice) and hide unused placeholder teams (e.g. Generic 1-4).
        const missions = demo.info?.missions || [];
        const curMission = missions.filter(m => m.ms <= ms).pop() || missions[0];
        const isNonTeamMode = /^(dm|deathmatch|duel|duelmod|practice|training)$/i.test((curMission?.type || '').trim());
        if (scene._hasFlagCarry === undefined)
          scene._hasFlagCarry = scene.actors.some(a => a.kind === 'Player' && a.samples.some(s => (s[6] | 0) & 64));
        if (scene._activeTeams === undefined) {
          const active = new Set();
          let anyNonZero = false;
          for (const p of scene.players || []) if (p.team >= 0) active.add(p.team);
          for (const a of scene.actors || []) if (a.kind === 'Player' && a.team >= 0) active.add(a.team);
          for (const s of scene.teamScores || []) if ((s[2] | 0) !== 0) { active.add(s[1] | 0); anyNonZero = true; }
          scene._activeTeams = active;
          scene._anyTeamScore = anyNonZero;
        }
        const rawScores = sampleTeamScores(scene.teamNames, scene.teamScores, ms);
        const scores = isNonTeamMode ? [] : rawScores.filter(sc => {
          const isGeneric = /^generic\s*\d*$/i.test((sc.name || '').trim()) || /^team\s*\d+$/i.test((sc.name || '').trim());
          if (sc.score !== 0) return true;
          if (isGeneric && !scene._activeTeams.has(sc.team)) return false;
          return scene._activeTeams.size === 0 || scene._activeTeams.has(sc.team);
        });
        const hideAllZeroFlood = !scene._hasFlagCarry && !scene._anyTeamScore && rawScores.length > 4;
        const showScores = scores.length >= 2 && !hideAllZeroFlood;
        if (showScores || editMode) {
          const rowH = scene._hasFlagCarry ? 40 : 16, pw = scene._hasFlagCarry ? 96 : 64;
          const boxH = rowH * Math.max(2, scores.length) + 4;
          // Under the compass where it fits; on a short view, beside it (clamped up, it would cover the compass).
          const compY = Math.min(y0, Math.max(0, H - 64));
          const below = compY + 68 + boxH + 4 <= H;
          const px0 = below ? W - pw : W - 68 - pw;
          const py0 = below ? compY + 68 : Math.max(4, Math.min(compY, H - boxH - 4));
          hudBox('scores', 'Scores', px0, py0, pw, boxH, () => {
            const carriers = new Set(livePlayers.filter(p => p.hasFlag).map(p => p.team));
            hctx.fillStyle = 'rgba(0, 0, 0, 0.45)';
            hctx.fillRect(px0, py0, pw, boxH);
            for (let i = 0; i < scores.length; i++) {
              const sc = scores[i];
              const ry = py0 + 2 + i * rowH;
              let tx = px0 + 4;
              if (scene._hasFlagCarry) {
                // A flag is out when someone on another team carries one; with more than two teams the carrier's target is unknown.
                const taken = scores.length === 2 && [...carriers].some(t => t !== sc.team);
                const icon = spr(taken ? 'flagTaken' : 'flagBase');
                if (icon) hctx.drawImage(icon, px0 + 2, ry);
                tx = px0 + 44;
              }
              const ty = ry + (rowH - 12) / 2;
              pft('if_w_10b.pft', sc.abbr, tx, ty, teamCss(sc.team));
              const s2 = String(sc.score), sw2 = this._pftMeasure('if_g_10b.pft', s2);
              pft('if_g_10b.pft', s2, px0 + pw - 4 - sw2, ty, '#00ff00');
            }
          }, showScores);
        }
      }

      // 4. weaponHud (0,404 -> bottom-anchored): CurrentWeaponHud wedge frame, 22 px rows of icon + ammoSh count plate.
      {
        const hasWeaponHud = showRecHud || (cam.focus && (cam.focus.weaponId >= 0 || cam.focus.packId >= 0));
        const wShapes = scene.weaponShapes || [];
        const pNames = scene.packNames || [];
        const wId = showRecHud
          ? ((hud.weaponId >= 0) ? hud.weaponId : (cam.focus && cam.focus.weaponId >= 0 ? cam.focus.weaponId : -1))
          : (cam.focus && cam.focus.weaponId >= 0 ? cam.focus.weaponId : -1);
        const pId = showRecHud ? hud.packId : (cam.focus && cam.focus.packId >= 0 ? cam.focus.packId : -1);
        const wShape = (wId >= 0 && wId < wShapes.length) ? wShapes[wId] : '';
        const pName = (pId >= 0 && pId < pNames.length) ? pNames[pId] : '';
        const rows = [];
        if (hasWeaponHud) {
          if (wId >= 0) rows.push({ icon: spr(this._weaponHudKey(wShape)), count: showRecHud ? (hud.ammo < 0 ? -1 : hud.ammo) : null, on: true });
          if (pId >= 0) rows.push({ icon: spr(this._packHudKey(pName)), count: null, on: true });
          if (showRecHud) {
            // Grenades, mines and repair kits share the frame (the released HUD shows them only in the inventory screen)
            rows.push({ icon: spr('i_grenade'), count: hud.grenades, on: hud.grenades > 0 });
            rows.push({ icon: spr('i_mine'), count: hud.mines, on: hud.mines > 0 });
            rows.push({ icon: spr('i_kit'), count: hud.kit, on: hud.kit > 0 });
          }
        }
        const h = Math.max(2, rows.length) * 22 + 10, oy = H - h;
        const ww = rows.some(r => r.count !== null) ? 62 : 34;
        hudBox('weapon', 'Weapons', 0, oy, ww, h, () => {
          const off = [2, 8, 8, 2, 24, 2, 30, 8];
          hctx.fillStyle = 'rgba(1, 1, 1, 0.59)';
          hctx.beginPath();
          for (let i = 0; i < 4; i++) hctx[i ? 'lineTo' : 'moveTo'](off[i * 2], oy + off[i * 2 + 1]);
          for (let i = 3; i >= 0; i--) hctx.lineTo(off[i * 2], oy + h - off[i * 2 + 1]);
          hctx.closePath(); hctx.fill();
          hctx.strokeStyle = '#00ff00'; hctx.lineWidth = 1;
          hctx.beginPath();
          for (const d of [7, 8, 9]) { hctx.moveTo(0, oy + d + 0.5); hctx.lineTo(d, oy + 0.5); hctx.moveTo(0, oy + h - 1 - d + 0.5); hctx.lineTo(d, oy + h - 0.5); }
          hctx.stroke();
          hctx.fillStyle = '#00ff00';
          hctx.fillRect(7, oy, 10, 2); hctx.fillRect(7, oy + h - 2, 10, 2); hctx.fillRect(0, oy + 7, 2, h - 14);
          const plate = spr('ammoSh');
          for (let i = 0; i < rows.length; i++) {
            const r = rows[i], y = oy + 7 + i * 22;
            if (r.icon) { hctx.globalAlpha = r.on ? 1 : 0.5; hctx.drawImage(r.icon, 4, y); hctx.globalAlpha = 1; }
            if (r.count === null) continue;
            if (plate) hctx.drawImage(plate, 32, y);
            if (r.count < 0) {
              const inf = spr(r.on ? 'infinity' : 'infinityOff') || spr('infinity');
              if (inf) hctx.drawImage(inf, 36, y + 5);
            } else {
              const f = r.on ? 'if_g_8.pft' : 'if_dg_8.pft';
              const txt = String(Math.min(999, r.count)), box = this._pftMeasure(f, '888');
              pft(f, txt, 34 + Math.floor((box - this._pftMeasure(f, txt)) / 2), y - 1, r.on ? '#00ff00' : '#006400');
            }
          }
        }, rows.length > 0);
      }

      // 5. Server prints (the kill popup's remoteCP), drawn as FearGuiCenterPrint: one buffer, a newer print replaces
      // the last and a print clears after its timeout; W - 70 wide at x 35, text + 8 high, 35 from the bottom (BP),
      // centred (CP) or 35 from the top (TP); half shade, a bracket each side, text at +2,+2 in fonts F0-F2.
      {
        const prints = this.prints ? this.prints(demo) : null;
        let cur = null;
        if (prints) for (const p of prints) { if (p.ms > ms) break; cur = p; }
        if (cur && ms >= cur.ms + cur.timeout * 1000) cur = null;
        if (prints || editMode) {
          const lowRes = W < 512 || H < 384, off = lowRes ? 15 : 35;
          const fonts = lowRes ? ['sf_orange_6.pft', 'sf_yellow_6.pft', 'sf_white_6.pft'] : ['sf_orange214_10.pft', 'sf_orange255_10.pft', 'sf_white_9b.pft'];
          const css = ['#d68a2a', '#ff9c00', '#ffffff'];
          const fh = f => (this._hudFonts.get(fonts[f]) || {}).height || 12;
          // TextFormat tags: <f0>-<f2> font, <jl>/<jc>/<jr> justify, \n a new line; other tags are not drawn.
          // ponytail: no word wrap (TextFormat wraps at the box width); add it if long prints get drawn here.
          const lines = [{ j: 'l', runs: [] }];
          let font = 0, just = 'l';
          for (const tok of (cur ? cur.text : '').split(/(<[^>]*>|\n)/)) {
            if (!tok) continue;
            if (tok === '\n') { lines.push({ j: just, runs: [] }); continue; }
            const tag = /^<(f[0-2]|j[lcr])>$/i.exec(tok);
            if (tag) { const t = tag[1].toLowerCase(); if (t[0] === 'f') font = +t[1]; else lines[lines.length - 1].j = just = t[1]; continue; }
            if (tok[0] !== '<') lines[lines.length - 1].runs.push({ f: font, text: tok });
          }
          for (const l of lines) l.h = Math.max(fh(0), ...l.runs.map(r => fh(r.f)));
          const bw = W - 2 * off, bh = (cur ? lines.reduce((s, l) => s + l.h, 0) : 2 * fh(0)) + 8;
          const pos = !cur || cur.kind === 'CP' ? 0 : cur.kind === 'BP' ? 1 : 2;
          const bx = off, by = pos === 1 ? H - bh - off : pos === 0 ? (H - bh) >> 1 : off;
          hudBox('kills', 'Prints', bx, by, bw, bh, () => {
            hctx.fillStyle = 'rgba(0, 0, 0, 0.5)';
            hctx.fillRect(bx, by, bw, bh);
            this._hudBracket(hctx, bx, by, 4, by + bh - 1);
            this._hudBracket(hctx, bx + bw - 1, by, -4, by + bh - 1);
            let y = by + 2;
            for (const l of lines) {
              const lw = l.runs.reduce((s, r) => s + this._pftMeasure(fonts[r.f], r.text), 0), room = bw - 4;
              let x = bx + 2 + (l.j === 'c' ? (room - lw) >> 1 : l.j === 'r' ? room - lw : 0);
              for (const r of l.runs) { pft(fonts[r.f], r.text, x, y + l.h - fh(r.f), css[r.f]); x += this._pftMeasure(fonts[r.f], r.text); }
              y += l.h;
            }
          }, !!cur);
        }
      }
      if (editMode && cam.firstPerson) {
        // Expose center reticle as a hideable/movable handle in Edit HUD mode too
        const rx = Math.round(W * 0.5 - 16), ry = Math.round(H * 0.5 - 16);
        hudBox('reticle', 'Reticle', rx, ry, 32, 32, () => {}, false);
      }
      hctx.restore();

      // Razor-sharp CSS-pixel Edit HUD overlays (dashed borders, panel titles, and Hide/Show pills)
      if (editMode && this._hudHandles.length) {
        hctx.save();
        for (const hd of this._hudHandles) {
          hctx.fillStyle = hd.hidden ? 'rgba(18, 22, 24, 0.55)' : 'rgba(20, 42, 34, 0.22)';
          hctx.fillRect(hd.bx, hd.by, hd.bw, hd.bh);
          hctx.strokeStyle = hd.hidden ? 'rgba(190, 140, 120, 0.85)' : 'rgba(116, 232, 184, 0.92)';
          hctx.lineWidth = 1.5;
          hctx.setLineDash([4, 3]);
          hctx.strokeRect(hd.bx + 0.75, hd.by + 0.75, hd.bw - 1.5, hd.bh - 1.5);
          hctx.setLineDash([]);

          // Top bar inside/above box: label + Hide/Show pill
          const pillText = hd.hidden ? 'Show' : 'Hide';
          hctx.font = 'bold 11px "Segoe UI", sans-serif';
          const pillW = Math.ceil(hctx.measureText(pillText).width) + 12;
          const pillH = 17;
          // Panels whose text starts at the top (chat lines, score rows) carry the bar just outside: below, else above.
          let barY = hd.by + 2;
          if (hd.id === 'chat' || hd.id === 'scores') {
            if (hd.by + hd.bh + 2 + pillH <= cssH) barY = hd.by + hd.bh + 2;
            else if (hd.by - pillH - 2 >= 0) barY = hd.by - pillH - 2;
          }
          const pillX = Math.round(hd.bx + hd.bw - pillW - 2);
          const pillY = Math.round(barY);
          hd.toggleRect = { x: pillX, y: pillY, w: pillW, h: pillH };

          // Label badge on top-left
          const lblW = Math.min(hd.bw - pillW - 6, Math.ceil(hctx.measureText(hd.label).width) + 8);
          if (lblW >= 24) {
            hctx.fillStyle = 'rgba(10, 16, 18, 0.82)';
            hctx.fillRect(hd.bx + 2, pillY, lblW, pillH);
            hctx.fillStyle = hd.hidden ? '#d8b0a0' : '#b7f5dc';
            hctx.textAlign = 'left';
            hctx.textBaseline = 'middle';
            hctx.fillText(hd.label, hd.bx + 6, pillY + pillH * 0.5, lblW - 8);
          }
          // Toggle button pill
          hctx.fillStyle = hd.hidden ? 'rgba(84, 46, 38, 0.92)' : 'rgba(24, 58, 46, 0.92)';
          hctx.strokeStyle = hd.hidden ? 'rgba(240, 160, 130, 0.8)' : 'rgba(130, 224, 188, 0.8)';
          hctx.lineWidth = 1;
          hctx.fillRect(pillX, pillY, pillW, pillH);
          hctx.strokeRect(pillX + 0.5, pillY + 0.5, pillW - 1, pillH - 1);
          hctx.fillStyle = '#f2faf6';
          hctx.textAlign = 'center';
          hctx.textBaseline = 'middle';
          hctx.fillText(pillText, pillX + pillW * 0.5, pillY + pillH * 0.5);
        }
        hctx.restore();
      }

      // Out-of-scope notice when focusing a player currently outside the recorder's network visibility radius
      if (cam.outOfScope && !isExport) {
        const os = cam.outOfScope;
        const jumpMs = os.nextMs >= 0 ? os.nextMs : os.prevMs;
        const fmtT = t => {
          const s = Math.max(0, t / 1000);
          return `${Math.floor(s / 60)}:${(s % 60).toFixed(1).padStart(4, '0')}`;
        };
        const line1 = `${os.name} is out of recorder's network scope here`;
        const line2 = jumpMs >= 0
          ? `Click here or press J to jump to ${os.nextMs >= 0 ? 'next in view' : 'last seen'} (${fmtT(jumpMs)})`
          : 'Not recorded at any other timestamp in this demo';
        hctx.save();
        hctx.font = 'bold 13px "Segoe UI", sans-serif';
        const w1 = hctx.measureText(line1).width;
        hctx.font = '12px "Segoe UI", sans-serif';
        const w2 = hctx.measureText(line2).width;
        const bw = Math.min(cssW - 24, Math.max(w1, w2) + 28);
        const bh = 46;
        const bx = Math.round((cssW - bw) * 0.5);
        const by = Math.max(12, cssH - bh - 16);
        hctx.fillStyle = 'rgba(12, 18, 20, 0.86)';
        hctx.strokeStyle = 'rgba(131, 200, 175, 0.72)';
        hctx.lineWidth = 1;
        hctx.beginPath();
        hctx.roundRect ? hctx.roundRect(bx, by, bw, bh, 6) : hctx.rect(bx, by, bw, bh);
        hctx.fill();
        hctx.stroke();
        hctx.textAlign = 'center';
        hctx.textBaseline = 'top';
        hctx.font = 'bold 13px "Segoe UI", sans-serif';
        hctx.fillStyle = '#f0f8f4';
        hctx.fillText(line1, bx + bw * 0.5, by + 7);
        hctx.font = '12px "Segoe UI", sans-serif';
        hctx.fillStyle = jumpMs >= 0 ? '#92e8c8' : '#b7c9c3';
        hctx.fillText(line2, bx + bw * 0.5, by + 25);
        hctx.restore();
        if (jumpMs >= 0) {
          this._scopeJumpRect = { x: bx, y: by, w: bw, h: bh };
          this._scopeJumpMs = jumpMs;
        }
      }

      // Subtle loading indicator only while initial Tribes archives are still streaming in
      if (this.assetStats.loading && !isExport) {
        hctx.font = '11px Consolas, monospace';
        hctx.textAlign = 'right';
        hctx.fillStyle = 'rgba(136, 240, 150, 0.85)';
        hctx.fillText('Loading Tribes files…', cssW - 10, cssH - 10);
      }

      hctx.imageSmoothingEnabled = prevSmooth;
    }

    _flushTranslucent() {
      if (!this._translucentDraws.length) return;
      const { gl, texU } = this.gpu;
      gl.enable(gl.BLEND);
      gl.depthMask(false);
      for (const item of this._translucentDraws) {
        if (item.b.flags & 2) gl.blendFunc(gl.ONE, gl.ONE);
        else if (item.fade < 1) { gl.blendColor(0, 0, 0, item.fade); gl.blendFunc(gl.CONSTANT_ALPHA, gl.ONE_MINUS_CONSTANT_ALPHA); }
        else gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
        gl.uniform3fv(texU.uModelPos, item.pos);
        gl.uniformMatrix3fv(texU.uModelRot, false, item.rotMat3);
        gl.uniform3fv(texU.uTint, item.b.flags & 2 && item.fade < 1 ? mul(item.tint, item.fade) : item.tint);
        this._setPose(item.pose, item.parts);
        this._bindAndDrawBatch(item.b, item.normSkin, item.frame ?? -1);
      }
      gl.depthMask(true);
      gl.disable(gl.BLEND);
      this._translucentDraws.length = 0;
    }

    render(demo, timeSec, sizeOverride = null) {
      const glCanvas = this.glCanvas, hudCanvas = this.hudCanvas;
      const cssW = sizeOverride ? sizeOverride.w : Math.max(320, hudCanvas.clientWidth || 960);
      const cssH = sizeOverride ? sizeOverride.h : Math.max(200, hudCanvas.clientHeight || 540);
      const dpr = sizeOverride ? 1 : Math.min(window.devicePixelRatio || 1, document.fullscreenElement ? 2 : 1.5);
      const cw = Math.round(cssW * dpr), ch = Math.round(cssH * dpr);
      if (glCanvas.width !== cw || glCanvas.height !== ch) { glCanvas.width = cw; glCanvas.height = ch; }
      if (hudCanvas.width !== cw || hudCanvas.height !== ch) { hudCanvas.width = cw; hudCanvas.height = ch; }

      const hctx = this.hudCtx;
      hctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      hctx.clearRect(0, 0, cssW, cssH);

      if (!demo || !demo.scene) {
        if (this.gpu) {
          const gl = this.gpu.gl;
          gl.viewport(0, 0, cw, ch);
          gl.clearColor(0.06, 0.09, 0.10, 1);
          gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
        }
        hctx.fillStyle = '#94aaa4';
        hctx.font = '18px Segoe UI, sans-serif';
        hctx.textAlign = 'center';
        hctx.fillText('Drop a .rec file to open the 3D replay viewer', cssW / 2, cssH / 2);
        return;
      }

      this._lastDemo = demo;
      this._lastTimeSec = timeSec;
      this._ensureFallbackBuffers(demo);
      const ms = timeSec * 1000;
      const scene = demo.scene;
      // Sky, sun and fog of the map whose assets are loaded (a recording that changes map loads one at a time).
      const look = (demo === this._assetDemo && this._assetScene) || scene;
      const hud = sampleHud(scene.hudSamples, ms);
      const players = [];
      const vehicles = [];
      const projectiles = [];
      for (const actor of scene.actors) {
        if (actor.kind === 'Player') {
          const p = samplePlayer(actor, ms);
          if (p) { p.actor = actor; players.push(p); }
        } else if (actor.kind === 'Vehicle') {
          const v = sampleVehicle(actor, ms);
          if (v) vehicles.push(v);
        } else if (actor.kind === 'Projectile' && this.showProjectiles) {
          const pr = sampleProjectile(actor, ms, scene.gravity || -20.0);
          if (pr) projectiles.push(pr);
        }
      }
      this.lastPlayers = players;
      this.lastVehicles = vehicles;
      this.lastMovers = [...players, ...vehicles, ...projectiles]; // what a looping sound can follow
      const ctrl = sampleControl(scene.controls, ms);
      const cam = this._resolveCamera(demo, ms, players, vehicles, ctrl);
      const basis = cameraBasis(cam.yaw, cam.pitch);
      // Stock $pref::PlayerFov is horizontal (default 90); the vertical extent follows the aspect.
      const sx = 1 / Math.tan((this.fov * Math.PI) / 360);
      const sy = sx * (cssW / cssH);

      // Sun & sky colors from the demo (keep legible fallback if sky/haze is zeroed)
      const rawSky = look.skyColor;
      const rawHaze = look.hazeColor;
      const brightEnough = c => c && (c[0] + c[1] + c[2]) > 0.15;
      // Zeroed colours on a night or dusk mission (palette alien.night.ppl, sky nightsky.dml) get a dark fallback.
      const timeOfDay = `${look.palette || ''} ${look.skyDml || ''}`.toLowerCase();
      const night = timeOfDay.includes('night'), dusk = !night && timeOfDay.includes('dusk');
      const skyCol = brightEnough(rawSky) ? rawSky : night ? [0.03, 0.04, 0.09] : dusk ? [0.24, 0.20, 0.32] : [0.28, 0.46, 0.68];
      const hazeCol = brightEnough(rawHaze) ? rawHaze : night ? [0.07, 0.08, 0.13] : dusk ? [0.46, 0.34, 0.34] : [0.58, 0.67, 0.72];
      const az = look.sun?.azimuth ?? 0.8;
      const inc = look.sun?.incidence ?? 0.75;
      const sunDir = [Math.cos(inc) * Math.sin(az), Math.cos(inc) * Math.cos(az), Math.max(0.32, Math.sin(inc))];
      const sunLen = hypot3(sunDir[0], sunDir[1], sunDir[2]) || 1;
      sunDir[0] /= sunLen; sunDir[1] /= sunLen; sunDir[2] /= sunLen;
      const sunCol = look.sun?.intensity || [0.92, 0.90, 0.84];
      const rawAmb = look.sun?.ambient || [0.48, 0.50, 0.54];
      const ambCol = [Math.max(0.42, rawAmb[0]), Math.max(0.44, rawAmb[1]), Math.max(0.46, rawAmb[2])];
      const wideCam = this.mode === 'overview' || this.mode === 'free';
      const terVis = look.terrain?.visibleDistance || 1400;
      const terHaze = look.terrain?.hazeDistance || 0;
      const fogEnd = wideCam ? Math.max(2600, terVis) : Math.max(280, terVis);
      // At least a short fade: haze 290 against visibility 300 (StoneDust) would be a 10 m wall.
      const fogStart = Math.min(fogEnd - Math.max(40, fogEnd * 0.18), wideCam
        ? Math.min(fogEnd - 300, Math.max(650, terHaze))
        : (terHaze > 0 && terHaze < fogEnd ? terHaze : Math.max(120, fogEnd * 0.55)));

      const dynTris = [];
      const dynLines = [];

      if (this.gpu) {
        const { gl, skyProg, skyBuf, skyAttr, skyU, texProg, texU, colProg, colAttr, colU } = this.gpu;
        gl.viewport(0, 0, cw, ch);
        gl.clearColor(hazeCol[0], hazeCol[1], hazeCol[2], 1);
        gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);

        // 1. Sky dome gradient
        gl.disable(gl.DEPTH_TEST);
        gl.depthMask(false);
        this._disableVertexAttribs();
        gl.useProgram(skyProg);
        gl.uniform3fv(skyU.uForward, basis.forward);
        gl.uniform3fv(skyU.uRight, basis.right);
        gl.uniform3fv(skyU.uUp, basis.up);
        gl.uniform3fv(skyU.uSkyColor, skyCol);
        gl.uniform3fv(skyU.uHazeColor, hazeCol);
        gl.uniform3fv(skyU.uSunDir, sunDir);
        gl.uniform2f(skyU.uInvScale, 1 / sx, 1 / sy);
        gl.bindBuffer(gl.ARRAY_BUFFER, skyBuf);
        gl.enableVertexAttribArray(skyAttr);
        gl.vertexAttribPointer(skyAttr, 2, gl.FLOAT, false, 0, 0);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        gl.depthMask(true);
        gl.enable(gl.DEPTH_TEST);

        // 2. Textured Tribes World (Terrain + Interiors + DTS shapes)
        gl.useProgram(texProg);
        gl.activeTexture(gl.TEXTURE0);
        gl.uniform1i(texU.uTex, 0);
        gl.uniform3fv(texU.uEye, cam.pos);
        gl.uniform3fv(texU.uRight, basis.right);
        gl.uniform3fv(texU.uUp, basis.up);
        gl.uniform3fv(texU.uForward, basis.forward);
        gl.uniform2f(texU.uScale, sx, sy);
        gl.uniform2f(texU.uClip, 0.25, 6000);
        gl.uniform3fv(texU.uSunDir, sunDir);
        gl.uniform3fv(texU.uSunCol, sunCol);
        gl.uniform3fv(texU.uAmbCol, ambCol);
        gl.uniform3fv(texU.uFogColor, hazeCol);
        gl.uniform1f(texU.uFogStart, fogStart);
        gl.uniform1f(texU.uFogEnd, fogEnd);

        // Terrain cells (single-block repeating terrain tiles infinitely around the camera, matching Tribes 1 GridFile)
        if (this._terrainGpu) {
          gl.uniform1f(texU.uLightMap, this.terrainLightMap === false ? 2 : 1); // false: debug view, light map off (sun shading)
          const tile = this._terrainGpu.tile;
          if (tile) {
            const cx0 = tile.baseX + Math.floor((cam.pos[0] - tile.baseX) / tile.stepX) * tile.stepX;
            const cy0 = tile.baseY + Math.floor((cam.pos[1] - tile.baseY) / tile.stepY) * tile.stepY;
            for (let ty = -1; ty <= 1; ty++) {
              for (let tx = -1; tx <= 1; tx++) {
                this._drawTexturedMesh(this._terrainGpu.batches, [cx0 + tx * tile.stepX, cy0 + ty * tile.stepY, 0], IDENTITY_MAT3);
              }
            }
          } else {
            for (const cell of this._terrainGpu.cells) {
              this._drawTexturedMesh(this._terrainGpu.batches, [cell[0], cell[1], 0], IDENTITY_MAT3);
            }
          }
          gl.uniform1f(texU.uLightMap, 0);
        }

        // Static interiors and DTS shapes active at current timestamp
        if (this.showStatics && scene.statics) {
          for (const s of scene.statics) {
            if (s.startMs !== undefined && (ms < s.startMs || ms > s.endMs)) continue;
            const dist = hypot3(s.x - cam.pos[0], s.y - cam.pos[1], s.z - cam.pos[2]);
            if (dist > fogEnd + 300) continue;
            const key = (s.shape || '').toLowerCase();
            if (s.kind === 'Interior') {
              const mesh = this._interiors.get(key);
              if (mesh) {
                this._drawTexturedMesh(mesh.batches, [s.x, s.y, s.z], tribesEulerMat3(s.rotX || 0, s.rotY || 0, s.rotZ || 0));
              } else if (!this.assetStats.active) {
                pushBox(dynTris, s.x, s.y, s.z + 5.5, 14, 14, 11, s.rotZ || 0, [0.28, 0.36, 0.42]);
              }
            } else {
              const mesh = this._shapes.get(key) || this._shapes.get(key + '.dts');
              if (mesh) {
                const { pos, rot, fade } = staticPlace(s, ms);
                if (fade > 0) this._drawTexturedMesh(mesh.batches, pos, tribesEulerMat3(...rot), '', [1, 1, 1],
                  s.turret?.length && mesh.anim?.turret ? turretPose(mesh.anim, s.turret, ms) : staticPose(mesh.anim, key, timeSec), fade);
              } else if (!this.assetStats.active) {
                const col = s.team >= 0 ? teamRgb(s.team).map(v => v * 0.8) : [0.5, 0.6, 0.58];
                pushBox(dynTris, s.x, s.y, s.z + 1.2, 2.2, 2.2, 2.4, s.rotZ || 0, col);
              }
            }
          }
        }

        // Players (real DTS armor + skin + held weapon + backpack + carried flag + real jet flame!)
        const wShapes = scene.weaponShapes || [];
        const pShapes = scene.packShapes || [];
        for (const p of players) {
          if (this.showTrails && p.ghost !== cam.hideGhost) {
            const col = teamRgb(p.team);
            const list = p.actor.samples;
            const tMin = ms - 2600;
            let prev = null;
            for (let k = p.sampleIndex; k >= 0; k--) {
              const s = list[k];
              if (s[0] < tMin || ((s[6] | 0) & 16)) break;
              const pt = [s[1], s[2], s[3] + 0.9];
              if (prev && hypot3(pt[0] - prev[0], pt[1] - prev[1], pt[2] - prev[2]) < 35) {
                const fade = clamp(1 - (ms - s[0]) / 2600, 0.15, 0.95);
                pushLine(dynLines, prev, pt, [col[0] * fade, col[1] * fade, col[2] * fade]);
              }
              prev = pt;
            }
          }
          if (p.ghost === cam.hideGhost) continue;
          if (p.mounted && cam.firstPerson && cam.vehicleGhost >= 0) continue;
          const shapeKey = (p.shape || 'larmor.dts').toLowerCase();
          const mesh = this._shapes.get(shapeKey) || this._shapes.get(shapeKey + '.dts') || this._shapes.get('larmor') || this._shapes.get('larmor.dts');
          const cy = Math.cos(p.yaw), sy2 = Math.sin(p.yaw);
          const pRight = [cy, sy2, 0];
          const pFwd = [-sy2, cy, 0];
          let flameXf = [[p.x, p.y, p.z], tribesEulerMat3(0, 0, p.yaw)];
          if (mesh) {
            // Real DTS armor animation (run/runback/side/jet/fall/crouch/die*/pilot); without sequences fall back to a tipped corpse
            const [seqName, seqTime] = mesh.anim ? playerSequence(mesh.anim, p, timeSec) : [null, 0];
            const pose = mesh.anim ? blendTransition(p.actor, seqName, samplePose(mesh.anim, seqName, seqTime), ms) : null;
            const animatedDeath = p.dead && seqName;
            const rot = (p.dead && !animatedDeath) ? tribesEulerMat3(-Math.PI * 0.48, 0, p.yaw) : tribesEulerMat3(0, 0, p.yaw);
            const zOff = (p.dead && !animatedDeath) ? 0.25 : p.mounted ? 0.45 : 0;
            this._drawTexturedMesh(mesh.batches, [p.x, p.y, p.z + zOff], rot, p.skin, p.dead ? [0.65, 0.65, 0.65] : [1, 1, 1], pose);
            flameXf = this._mountNode(mesh.anim, pose, p, rot, [0, 0, 0], [0, 0, 0], 'dummy lowback');
            // Held weapon (slot 0)
            if (!p.dead && !p.mounted && p.weaponId >= 0 && p.weaponId < wShapes.length) {
              const wk = wShapes[p.weaponId].toLowerCase();
              const wm = this._shapes.get(wk) || this._shapes.get(wk + '.dts');
              if (wm) {
                // Mount point 0: the armor's animated "dummy hand" position with a pitch-only rotation, then the image's node-0 default.
                const hand = nodeMatrix(mesh.anim, pose, 'dummy hand');
                const hp = hand ? mat3Apply(rot, [hand[3], hand[7], hand[11]])
                  : add(add(mul(pRight, 0.30), mul(pFwd, 0.34)), [0, 0, p.crouching ? 0.95 : 1.32]);
                const [lPos, lRot] = imageLocal((scene.weaponMounts || [])[p.weaponId], [p.x + hp[0], p.y + hp[1], p.z + hp[2]], tribesEulerMat3(p.pitch, 0, p.yaw));
                const [wPos, wRot] = this._imageXf(wm.anim, lPos, lRot);
                const [wx, wy, wz] = wPos;
                const wImage = (scene.weaponMounts || [])[p.weaponId];
                const wPose = weaponPose(wm.anim, p.fireAgeSec, p.switchAgeSec ?? 99, timeSec, wImage ? wImage[7] | 0 : 0);
                this._drawTexturedMesh(wm.batches, wPos, wRot, '', [1, 1, 1], wPose);
                if (p.fireAgeSec < 0.08 && !isBeamWeapon(wk)) {
                  const mf = (1 - p.fireAgeSec / 0.08) * 0.85;
                  const mz = nodeMatrix(wm.anim, wPose, 'dummy muzzle');
                  const tip = mz ? add([wx, wy, wz], mat3Apply(wRot, [mz[3], mz[7], mz[11]]))
                    : [wx + pFwd[0] * 0.55, wy + pFwd[1] * 0.55, wz + 0.12 + Math.sin(p.pitch) * 0.45];
                  this._pushBillboard(true, this._effectTex('flashExp', p.fireAgeSec / 0.08), tip, 0.55, basis, [1.0, 0.88, 0.55, mf], ms * 0.02);
                }
              }
            }
            // Mounted backpack (slot 1)
            if (!p.dead && !p.mounted && p.packId >= 0 && p.packId < pShapes.length) {
              const pk = pShapes[p.packId].toLowerCase();
              const pm = this._shapes.get(pk) || this._shapes.get(pk + '.dts');
              if (pm) {
                // Packs: the image's mount node (normally 2, "dummy midback", full node rotation), then its datablock mountOffset/mountRotation
                const pMount = (scene.packMounts || [])[p.packId];
                const nodeKey = ['dummy hand', 'dummy unused', 'dummy midback', 'dummy lowback'][pMount ? pMount[0] : 2] || 'dummy midback';
                const [bPos, bRot] = this._mountNode(mesh.anim, pose, p, rot, [0, 0, 0], add(mul(pFwd, -0.30), [0, 0, p.crouching ? 0.72 : 1.15]), nodeKey);
                const [lPos, lRot] = imageLocal(pMount || [2, 0, -0.05, 0, 0, 0, 0], bPos, bRot);
                const [ipPos, ipRot] = this._imageXf(pm.anim, lPos, lRot);
                this._drawTexturedMesh(pm.batches, ipPos, ipRot, '', [1, 1, 1],
                  pm.anim ? samplePose(pm.anim, 'activation', 99) : null);
              }
            }
            // Carried flag: stock flag image is mount point 2 with mountOffset { 0, 0, -0.35 }
            if (!p.dead && p.hasFlag) {
              const fm = this._shapes.get('flag') || this._shapes.get('flag.dts');
              if (fm) {
                const [fPos, fRot] = this._mountNode(mesh.anim, pose, p, rot, [0, 0, -0.35], add(mul(pFwd, -0.38), [0, 0, p.crouching ? 0.8 : 1.2]));
                const [ifPos, ifRot] = this._imageXf(fm.anim, fPos, fRot);
                this._drawTexturedMesh(fm.batches, ifPos, ifRot, '', [1, 1, 1], staticPose(fm.anim, 'flag', timeSec));
              }
            }
          } else {
            const col = teamRgb(p.team);
            const bodyCol = p.dead ? col.map(v => v * 0.45) : col;
            if (p.dead) pushBox(dynTris, p.x, p.y, p.z + 0.25, 0.7, 1.7, 0.42, p.yaw, bodyCol);
            else {
              const h = p.crouching ? 0.85 : 1.25;
              pushBox(dynTris, p.x, p.y, p.z + h * 0.5, 0.75, 0.5, h, p.yaw, bodyCol);
              pushBox(dynTris, p.x, p.y, p.z + h + 0.25, 0.42, 0.42, 0.42, p.yaw, bodyCol.map(v => Math.min(1, v + 0.18)));
            }
          }
          // Stock armor flameShape (lflame / mflame / hflame), mounted on the armor's "dummy lowback" node.
          // Its cel sequence is the ignition; once lit, alternate the last two cels for the flicker.
          if (!p.dead && !p.mounted && p.jetting) {
            const flameName = shapeKey.startsWith('h') ? 'hflame' : shapeKey.startsWith('m') ? 'mflame' : 'lflame';
            const fm = this._shapes.get(flameName) || this._shapes.get(flameName + '.dts') || this._shapes.get('lflame') || this._shapes.get('lflame.dts');
            if (fm) {
              let frame = -1;
              if (fm.morph) {
                const fc = fm.morph.frameCount;
                frame = p.jetSec < fm.morph.duration ? morphFrame(fm.morph, p.jetSec)
                  : fc - 1 - (Math.floor(timeSec * 30 + p.ghost) & 1);
              }
              const glow = 0.85 + 0.15 * Math.sin(timeSec * 47 + p.ghost * 3.1);
              this._drawTexturedMesh(fm.batches, flameXf[0], flameXf[1], '', [glow, glow, glow], frame);
            }
          }
          // Exhaust smoke puffs (stock smoke bitmaps) left along the recent jetting path
          if (!p.dead && !p.mounted && p.ghost !== cam.hideGhost) {
            const list = p.actor.samples;
            const heavy = shapeKey.startsWith('h');
            for (let k = p.sampleIndex, n = 0; k >= 0 && n < 10; k--, n++) {
              const s = list[k];
              const age = (ms - s[0]) / 1000;
              if (age > 0.9 || ((s[6] | 0) & 16)) break;
              if (!((s[6] | 0) & 2) || age < 0.05) continue;
              const f = age / 0.9;
              const pz = s[3] + (heavy ? 0.55 : 1.2) - f * 0.6; // below the flame: heavy hip thrusters, light/medium lowback
              this._pushBillboard(false, this._effectTex('rsmoke', f), [s[1], s[2], pz], (heavy ? 0.45 : 0.3) + f * 0.9, basis,
                [0.78, 0.78, 0.76, 0.32 * (1 - f)], (s[0] * 0.013) % 6.28);
            }
          }
        }

        // Vehicles (full 3D pitch/roll/yaw rotation!)
        for (const v of vehicles) {
          const vk = (v.shape || '').toLowerCase();
          const vm = this._shapes.get(vk) || this._shapes.get(vk + '.dts');
          if (vm) this._drawTexturedMesh(vm.batches, [v.x, v.y, v.z], tribesEulerMat3(v.rotX || 0, v.rotY || 0, v.rotZ || 0));
          else pushBox(dynTris, v.x, v.y, v.z + 1.0, 3.6, 5.2, 1.5, v.rotZ || 0, teamRgb(v.team));
        }

        // Projectiles (real DTS models oriented in 3D + glowing Tribes trails, smoke puffs, and volumetric beams)
        for (const pr of projectiles) {
          if (pr.exploded) continue; // rendered via scene.explosions below with real animated Tribes flipbooks
          if (pr.beam) {
            const pA = [pr.x, pr.y, pr.z], pB = [pr.ex, pr.ey, pr.ez];
            if (pr.cls === 'Lightning') {
              // Animated jagged ELF lightning arc using real Tribes zap01..06 bitmaps
              const zTex = this._effectTex('zap', (timeSec * 14) % 1);
              const segs = 6;
              let prevPt = pA;
              for (let s = 1; s <= segs; s++) {
                const t = s / segs;
                let nx = lerp(pA[0], pB[0], t), ny = lerp(pA[1], pB[1], t), nz = lerp(pA[2], pB[2], t);
                if (s < segs) {
                  const j = 0.65 * Math.sin(t * Math.PI);
                  nx += Math.sin(timeSec * 41 + s * 7.3) * j;
                  ny += Math.cos(timeSec * 37 + s * 5.1) * j;
                  nz += Math.sin(timeSec * 47 + s * 9.7) * j;
                }
                const nextPt = [nx, ny, nz];
                this._pushBeam(true, zTex, prevPt, nextPt, 0.34, cam.pos, [0.55, 0.85, 1.0, 0.95]);
                this._pushBeam(true, this.gpu.radialTex, prevPt, nextPt, 0.14, cam.pos, [0.95, 0.98, 1.0, 0.95]);
                prevPt = nextPt;
              }
            } else {
              const isRep = pr.cls === 'RepairEffect';
              const colOuter = isRep ? [0.25, 1.0, 0.60, 0.85] : [1.0, 0.22, 0.15, 0.90];
              const colCore = isRep ? [0.85, 1.0, 0.90, 0.95] : [1.0, 0.85, 0.72, 0.95];
              const bTex = this._effectTex('laserBeam', 0);
              this._pushBeam(true, bTex, pA, pB, isRep ? 0.26 : 0.22, cam.pos, colOuter);
              this._pushBeam(true, this.gpu.radialTex, pA, pB, 0.08, cam.pos, colCore);
            }
          } else {
            const pk = (pr.shape || '').toLowerCase();
            const pm = pk ? (this._shapes.get(pk) || this._shapes.get(pk + '.dts')) : null;
            const isDisc = pr.cls === 'RocketDumb' || pr.cls === 'SeekingMissile';
            const isMortar = pk.includes('mortar');
            const isGrenadeShape = pk.includes('grenade');
            const isLobbed = pr.cls === 'Grenade' || pr.cls === 'Mine';
            const isPlasma = pk.includes('plasma');
            const isFusion = pk.includes('fusion');
            const isBlaster = pk.includes('enbolt') || pk.includes('blaster');
            const vlen = hypot3(pr.vx, pr.vy, pr.vz);
            const horiz = Math.hypot(pr.vx, pr.vy);
            const yaw = horiz > 0.1 ? Math.atan2(-pr.vx, pr.vy) : 0;
            const pitch = vlen > 0.1 ? Math.atan2(pr.vz, horiz) : 0;
            const flightAge = pr.totalAge ?? pr.age;
            const grav = scene.gravity || -20.0;
            if (pm) {
              const tumble = isLobbed && !isMortar && !pr.resting && vlen > 0.5;
              const rot = tumble
                ? tribesEulerMat3(flightAge * 7.5, flightAge * 5.2, yaw)
                : (isLobbed && pr.resting) ? tribesEulerMat3(0, 0, yaw) : tribesEulerMat3(pitch, 0, yaw);
              this._drawTexturedMesh(pm.batches, [pr.x, pr.y, pr.z], rot, '', [1, 1, 1],
                pm.anim ? samplePose(pm.anim, 'ambient', flightAge) : null);
            } else {
              const glowCol = isDisc ? [0.42, 0.92, 1.0, 0.95] : isMortar ? [0.52, 1.0, 0.34, 0.95] : isPlasma ? [1.0, 0.62, 0.22, 0.95] : isBlaster ? [0.42, 0.80, 1.0, 0.95] : [1.0, 0.90, 0.55, 0.92];
              this._pushBillboard(true, this._effectTex('discGlow', 0), [pr.x, pr.y, pr.z], isDisc ? 0.52 : 0.32, basis, glowCol);
            }
            if (isDisc) {
              this._pushBillboard(true, this._effectTex('discGlow', 0), [pr.x, pr.y, pr.z], 0.44, basis, [0.45, 0.92, 1.0, 0.70], timeSec * 9);
              if (vlen > 1) {
                const maxDist = vlen * flightAge;
                const tailLen = Math.min(5.0, vlen * 0.08, maxDist);
                const dir = mul([pr.vx, pr.vy, pr.vz], -1 / vlen);
                if (tailLen > 0.2) {
                  const tailEnd = add([pr.x, pr.y, pr.z], mul(dir, tailLen));
                  this._pushBeam(true, this.gpu.radialTex, [pr.x, pr.y, pr.z], tailEnd, 0.12, cam.pos, [0.42, 0.92, 1.0, 0.68]);
                }
                for (let k = 1; k <= 3; k++) {
                  if (k * 1.4 > maxDist) break;
                  const pt = add([pr.x, pr.y, pr.z], mul(dir, k * 1.4));
                  this._pushBillboard(false, this._effectTex('rsmoke', k / 4), pt, 0.30 + k * 0.12, basis, [0.78, 0.86, 0.92, 0.28 - k * 0.06], k * 1.3);
                }
              }
            } else if (isMortar) {
              // Iconic Tribes 1 green mortar glow + glowing mtrl00..07 parabolic trail
              const pulse = 0.72 + 0.28 * Math.sin(timeSec * 22);
              const coreRad = pr.resting ? 0.46 : 0.58;
              this._pushBillboard(true, this._effectTex('mortarTrail', 0), [pr.x, pr.y, pr.z], coreRad, basis, [0.58, 1.0, 0.36, 0.88 * pulse], timeSec * 7);
              if (vlen > 0.8 && !pr.resting) {
                const steps = 9;
                const spanSec = Math.min(0.42, flightAge);
                for (let k = 1; k <= steps; k++) {
                  const f = k / (steps + 1);
                  const dt = f * spanSec;
                  if (dt < 0.01) continue;
                  // Backtrack along the actual parabolic arc: p(t - dt) = p - v*dt + 0.5*g*dt^2
                  const pt = [pr.x - pr.vx * dt, pr.y - pr.vy * dt, pr.z - pr.vz * dt + 0.5 * grav * dt * dt];
                  const sz = 0.44 + f * 0.78;
                  this._pushBillboard(true, this._effectTex('mortarTrail', f), pt, sz, basis, [0.52, 1.0, 0.34, 0.78 * (1 - f)], k * 1.4 + flightAge * 3);
                  if ((k & 1) === 0) {
                    this._pushBillboard(false, this._effectTex('rsmoke', f), pt, sz * 0.95, basis, [0.68, 0.92, 0.58, 0.26 * (1 - f)], k * 1.9);
                  }
                }
              }
            } else if (isLobbed) {
              // Hand grenades (Mine) and launcher grenades (Grenade): soft pulsing orange beacon glow
              if (isGrenadeShape) {
                const blink = 0.60 + 0.40 * Math.sin(timeSec * 20 + pr.x);
                this._pushBillboard(true, this.gpu.radialTex, [pr.x, pr.y, pr.z + 0.08], pr.resting ? 0.30 : 0.34, basis, [1.0, 0.60, 0.14, 0.85 * blink], 0);
              }
              if (vlen > 0.8 && !pr.resting && pr.cls === 'Grenade') {
                // Launcher grenades leave light smoke along their parabolic arc; hand grenades do not
                const steps = 5;
                const spanSec = Math.min(0.28, flightAge);
                for (let k = 1; k <= steps; k++) {
                  const f = k / (steps + 1);
                  const dt = f * spanSec;
                  if (dt < 0.01) continue;
                  const pt = [pr.x - pr.vx * dt, pr.y - pr.vy * dt, pr.z - pr.vz * dt + 0.5 * grav * dt * dt];
                  const sz = 0.24 + f * 0.50;
                  this._pushBillboard(false, this._effectTex('rsmoke', f), pt, sz, basis, [0.85, 0.85, 0.82, 0.36 * (1 - f)], k * 1.7 + flightAge * 2);
                }
              }
            } else if (vlen > 1) {
              const dir = mul([pr.vx, pr.vy, pr.vz], -1 / vlen);
              const maxDist = vlen * flightAge;
              const maxLen = isPlasma ? 3.6 : isFusion ? 3.8 : isBlaster ? 3.2 : 4.5;
              const dtFactor = isPlasma ? 0.05 : isFusion ? 0.05 : isBlaster ? 0.04 : 0.018;
              const tailLen = Math.min(maxLen, vlen * dtFactor, maxDist);
              const bCol = isPlasma ? [1.0, 0.60, 0.18, 0.92]
                : isFusion ? [0.55, 1.0, 0.42, 0.92]
                : isBlaster ? [0.42, 0.80, 1.0, 0.95]
                : [1.0, 0.94, 0.65, 0.85];
              const hw = isPlasma ? 0.15 : isFusion ? 0.14 : isBlaster ? 0.10 : 0.045;
              if (tailLen > 0.15) {
                const tailEnd = add([pr.x, pr.y, pr.z], mul(dir, tailLen));
                this._pushBeam(true, this.gpu.radialTex, [pr.x, pr.y, pr.z], tailEnd, hw, cam.pos, bCol);
              }
              if (isPlasma) this._pushBillboard(true, this.gpu.radialTex, [pr.x, pr.y, pr.z], 0.36, basis, [1.0, 0.68, 0.24, 0.72]);
              else if (isBlaster) this._pushBillboard(true, this.gpu.radialTex, [pr.x, pr.y, pr.z], 0.28, basis, [0.55, 0.88, 1.0, 0.80]);
            }
          }
        }

        // Real animated Tribes Explosions (flipbook bitmaps + expanding shockwave ring + flash core + rising smoke)
        if (this.showProjectiles && scene.explosions && scene.explosions.length) {
          const exps = scene.explosions;
          // Binary search first explosion within 1.25s behind ms
          let lo = 0, hi = exps.length;
          const minMs = ms - 1250;
          while (lo < hi) {
            const mid = (lo + hi) >>> 1;
            if (exps[mid][0] < minMs) lo = mid + 1; else hi = mid;
          }
          const expConfigs = [
            { seq: 'discExp',   dur: 0.62, rad: 6.2,  ring: true,  smoke: true,  col: [0.88, 0.96, 1.0], ringCol: [0.55, 0.90, 1.0] }, // 0 disc
            { seq: 'mortarExp', dur: 1.05, rad: 12.5, ring: true,  smoke: true,  col: [0.95, 1.0, 0.82], ringCol: [0.65, 1.0, 0.52] }, // 1 mortar
            { seq: 'fieryExp',  dur: 0.72, rad: 6.8,  ring: true,  smoke: true,  col: [1.0, 0.92, 0.75], ringCol: [1.0, 0.72, 0.35] }, // 2 grenade/fiery
            { seq: 'blueExp',   dur: 0.60, rad: 5.8,  ring: true,  smoke: false, col: [0.75, 0.92, 1.0], ringCol: [0.45, 0.82, 1.0] }, // 3 blue
            { seq: 'fusionExp', dur: 0.65, rad: 5.5,  ring: true,  smoke: false, col: [0.78, 1.0, 0.65], ringCol: [0.55, 1.0, 0.45] }, // 4 fusion
            { seq: 'plasmaExp', dur: 0.55, rad: 5.2,  ring: false, smoke: true,  col: [1.0, 0.82, 0.52], ringCol: [1.0, 0.68, 0.25] }, // 5 plasma
            { seq: 'energyExp', dur: 0.38, rad: 3.0,  ring: false, smoke: false, col: [0.85, 0.94, 1.0], ringCol: [0.6, 0.85, 1.0] },  // 6 energy/blaster
            { seq: 'laserHit',  dur: 0.32, rad: 2.6,  ring: false, smoke: false, col: [1.0, 0.48, 0.35], ringCol: [1.0, 0.3, 0.2] },   // 7 laser hit
            { seq: 'flashExp',  dur: 0.22, rad: 1.5,  ring: false, smoke: false, col: [1.0, 0.92, 0.65], ringCol: [1.0, 0.85, 0.5] }   // 8 bullet spark
          ];
          for (let i = lo; i < exps.length; i++) {
            const ex = exps[i];
            if (ex[0] > ms) break;
            const kind = clamp(ex[4] | 0, 0, expConfigs.length - 1);
            const cfg = expConfigs[kind];
            const age = (ms - ex[0]) / 1000;
            if (age < 0 || age > cfg.dur * 1.35) continue;
            const ground = [ex[1], ex[2], ex[3]];
            // An impact on a slope facing the camera buries a flat sprite centred there (izzamap1part2.rec plasma on a
            // hillside): draw it pulled toward the camera along the view ray, scaled down by the same ratio, so it
            // keeps its place and size on screen. The ground ring stays at the impact point.
            const toCam = [cam.pos[0] - ground[0], cam.pos[1] - ground[1], cam.pos[2] - ground[2]];
            const camDist = hypot3(toCam[0], toCam[1], toCam[2]);
            const pull = camDist > 0.5 ? Math.min(cfg.rad * (ex[5] || 1.0), camDist * 0.5) : 0;
            const pos = pull > 0 ? add(ground, mul(toCam, pull / camDist)) : ground;
            const scale = (ex[5] || 1.0) * (pull > 0 ? (camDist - pull) / camDist : 1);
            const spin = ((i * 1.618) % 1) * Math.PI * 2;
            // 1. Rising soft Tribes smoke plume
            if (cfg.smoke && age > 0.05) {
              const st = clamp((age - 0.05) / (cfg.dur * 1.25), 0, 1);
              const sRad = cfg.rad * scale * (0.35 + st * 0.95);
              const sAlpha = Math.sin(st * Math.PI) * 0.45;
              const sPos = [pos[0], pos[1], pos[2] + st * cfg.rad * 0.45];
              this._pushBillboard(false, this._effectTex('smoke', st), sPos, sRad, basis, [0.72, 0.74, 0.76, sAlpha], spin + st * 0.6);
            }
            if (age <= cfg.dur) {
              const t = age / cfg.dur;
              const grow = 0.32 + Math.pow(t, 0.55) * 0.92;
              const fade = t < 0.72 ? 1.0 : (1 - t) / 0.28;
              // 2. Main Tribes animated flipbook fireball/shockwave billboard
              const mainTex = this._effectTex(cfg.seq, t);
              this._pushBillboard(true, mainTex, [pos[0], pos[1], pos[2] + cfg.rad * 0.12 * t], cfg.rad * scale * grow, basis, [cfg.col[0], cfg.col[1], cfg.col[2], fade], spin);
              // 3. Expanding horizontal Tribes shockwave ring (shock.bmp)
              if (cfg.ring && t < 0.75) {
                const rt = t / 0.75;
                const rRad = cfg.rad * (ex[5] || 1.0) * (0.35 + rt * 1.45);
                this._pushHorizontalQuad(true, this._effectTex('shock', 0), [ground[0], ground[1], ground[2] + 0.25], rRad, [cfg.ringCol[0], cfg.ringCol[1], cfg.ringCol[2], (1 - rt) * 0.75], spin);
              }
              // 4. Hot white-gold flash core at detonation start
              if (t < 0.28) {
                const ft = t / 0.28;
                this._pushBillboard(true, this._effectTex('flashExp', ft), pos, cfg.rad * scale * (0.45 + ft * 0.45), basis, [1.0, 0.96, 0.85, (1 - ft) * 0.95], -spin);
              }
            }
          }
        }

        // Flush translucent glass canopies and additive thruster flames after all opaque geometry
        this._flushTranslucent();

        // Flush Tribes billboards, explosions, shockwaves, smoke puffs, and volumetric beams
        this._flushFx(cam, basis, sx, sy, fogStart, fogEnd);
        const falling = (scene.weather || []).find(w => w[0] <= ms && ms < w[1]);
        const near = falling ? this._weatherNear(scene, ms, cam.pos) : Infinity;
        if (near < 200) {
          this._fxAlpha.set(this.gpu.whiteTex, weatherVerts(falling, ms, cam, basis, near));
          this._flushFx(cam, basis, sx, sy, 1e6, 2e6); // no haze on it
        }

        // 3. Untextured effects / fallback ground grid (only when no real terrain loaded)
        const needFallbackGround = !this._terrainGpu;
        if (needFallbackGround || dynTris.length || dynLines.length) {
          this._disableVertexAttribs();
          gl.useProgram(colProg);
          gl.uniform3fv(colU.uEye, cam.pos);
          gl.uniform3fv(colU.uRight, basis.right);
          gl.uniform3fv(colU.uUp, basis.up);
          gl.uniform3fv(colU.uForward, basis.forward);
          gl.uniform2f(colU.uScale, sx, sy);
          gl.uniform1f(colU.uPointSize, 4 * dpr);
          gl.uniform3fv(colU.uFogColor, hazeCol);
          gl.uniform1f(colU.uFogStart, fogStart);
          gl.uniform1f(colU.uFogEnd, fogEnd);
          const bindCol = buf => {
            gl.bindBuffer(gl.ARRAY_BUFFER, buf);
            gl.enableVertexAttribArray(colAttr[0]);
            gl.vertexAttribPointer(colAttr[0], 3, gl.FLOAT, false, 24, 0);
            gl.enableVertexAttribArray(colAttr[1]);
            gl.vertexAttribPointer(colAttr[1], 3, gl.FLOAT, false, 24, 12);
          };
          if (needFallbackGround) {
            if (this.gpu.fallbackTriCount) { bindCol(this.gpu.fallbackTriBuf); gl.drawArrays(gl.TRIANGLES, 0, this.gpu.fallbackTriCount); }
            if (this.gpu.fallbackLineCount) { bindCol(this.gpu.fallbackLineBuf); gl.drawArrays(gl.LINES, 0, this.gpu.fallbackLineCount); }
          }
          if (dynTris.length) {
            bindCol(this.gpu.dynTriBuf);
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(dynTris), gl.DYNAMIC_DRAW);
            gl.drawArrays(gl.TRIANGLES, 0, dynTris.length / 6);
          }
          if (dynLines.length) {
            bindCol(this.gpu.dynLineBuf);
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(dynLines), gl.DYNAMIC_DRAW);
            gl.drawArrays(gl.LINES, 0, dynLines.length / 6);
          }
        }

        // 4. First-person Tribes weapon viewmodel pass (depth-cleared so weapon never clips walls)
        this._drawFirstPersonWeapon(cam, basis, sx, sy, sunDir, sunCol, ambCol, hazeCol, fogStart, fogEnd, hud, scene, timeSec);
      }

      // 5. 2D Tribes + OpenTribes HUD Overlay
      const livePlayers = players.filter(p => !p.dead);
      this._drawHudOverlay(hctx, cssW, cssH, demo, timeSec, ms, cam, basis, sx, sy, hud, livePlayers, scene, !!sizeOverride);
    }

    compositeTo(targetCanvas) {
      const ctx = targetCanvas.getContext('2d');
      ctx.clearRect(0, 0, targetCanvas.width, targetCanvas.height);
      if (this.gpu) ctx.drawImage(this.glCanvas, 0, 0, targetCanvas.width, targetCanvas.height);
      ctx.drawImage(this.hudCanvas, 0, 0, targetCanvas.width, targetCanvas.height);
    }
  }

  global.ReplayRenderer3D = ReplayRenderer3D;
  // Diagnostics (console / capture traces): the pose path the player draw uses.
  ReplayRenderer3D.stripWaveTag = stripWaveTag;
  ReplayRenderer3D.debug = { samplePlayer, playerSequence, samplePose, nodeMatrix, blendTransition, terrainGround, interiorFaces, weatherVerts, turretThreads, turretPose, staticPlace };
})(globalThis);
