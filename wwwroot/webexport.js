'use strict';
// Zero-dependency client-side MP4 & MKV exporter for T1 Demo Studio (WebCodecs + pure-JS ISO BMFF / Matroska muxers,
// with OfflineAudioContext 3D audio mixing and MediaRecorder fallback for browsers without WebCodecs).
(function (global) {
  function u16be(v) { return [(v >>> 8) & 255, v & 255]; }
  function u32be(v) { return [(v >>> 24) & 255, (v >>> 16) & 255, (v >>> 8) & 255, v & 255]; }
  function ascii(s) { const a = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) a[i] = s.charCodeAt(i); return a; }
  function concatBytes(parts) {
    let total = 0;
    for (const p of parts) total += p.length;
    const out = new Uint8Array(total);
    let o = 0;
    for (const p of parts) { out.set(p, o); o += p.length; }
    return out;
  }

  // ==================== Pure-JS ISO BMFF (MP4) Fast-Start Muxer ====================
  function mp4Box(type, ...parts) {
    let size = 8;
    for (const p of parts) size += p.length;
    const out = new Uint8Array(size);
    const dv = new DataView(out.buffer);
    dv.setUint32(0, size);
    for (let i = 0; i < 4; i++) out[4 + i] = type.charCodeAt(i);
    let o = 8;
    for (const p of parts) { out.set(p, o); o += p.length; }
    return out;
  }
  function mp4FullBox(type, version, flags, ...parts) {
    const hdr = new Uint8Array([version & 255, (flags >>> 16) & 255, (flags >>> 8) & 255, flags & 255]);
    return mp4Box(type, hdr, ...parts);
  }
  function mp4U32Array(arr) {
    const out = new Uint8Array(arr.length * 4);
    const dv = new DataView(out.buffer);
    for (let i = 0; i < arr.length; i++) dv.setUint32(i * 4, arr[i] >>> 0);
    return out;
  }
  function makeEsds(asc) {
    const cfg = asc && asc.length ? asc : new Uint8Array([0x11, 0x90]); // 48kHz stereo AAC-LC
    const decSpecific = concatBytes([new Uint8Array([0x05, cfg.length]), cfg]);
    const decConfig = concatBytes([
      new Uint8Array([0x04, 13 + decSpecific.length, 0x40, 0x15, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x01, 0xf4, 0x00]),
      decSpecific
    ]);
    const slConfig = new Uint8Array([0x06, 0x01, 0x02]);
    const esDesc = concatBytes([new Uint8Array([0x03, 3 + decConfig.length + slConfig.length, 0x00, 0x02, 0x00]), decConfig, slConfig]);
    return mp4FullBox('esds', 0, 0, esDesc);
  }
  function makeDops(opusHead, channels, sampleRate) {
    // ISO/IEC Opus-in-MP4 dOps box (version 0): 11 bytes payload
    let preSkip = 312, sr = sampleRate || 48000, ch = channels || 2, gain = 0;
    if (opusHead && opusHead.length >= 18 && opusHead[0] === 0x4f && opusHead[1] === 0x70) {
      const dv = new DataView(opusHead.buffer, opusHead.byteOffset, opusHead.byteLength);
      ch = opusHead[9] || ch;
      preSkip = dv.getUint16(10, true);
      sr = dv.getUint32(12, true) || sr;
      gain = dv.getInt16(16, true);
    }
    const payload = new Uint8Array(11);
    const dv = new DataView(payload.buffer);
    payload[0] = 0; // Version
    payload[1] = ch;
    dv.setUint16(2, preSkip, false);
    dv.setUint32(4, sr, false);
    dv.setInt16(8, gain, false);
    payload[10] = 0; // ChannelMappingFamily
    return mp4Box('dOps', payload);
  }
  function normalizeAvcC(desc) {
    const src = desc instanceof Uint8Array ? desc : new Uint8Array(desc);
    if (src.length < 7 || src[0] !== 1) return src;
    try {
      const profile = src[1];
      let o = 5;
      const numSps = src[o++] & 0x1f;
      const spsList = [];
      for (let i = 0; i < numSps; i++) {
        if (o + 2 > src.length) return src;
        const len = (src[o] << 8) | src[o + 1]; o += 2;
        if (o + len > src.length) return src;
        let sps = src.subarray(o, o + len); o += len;
        // Firefox Windows Media Foundation can prepend a duplicate 0x67 NAL header byte on SPS
        if (sps.length > 4 && (sps[0] & 0x1f) === 7 && sps[1] === sps[0] && (sps[2] === profile || sps[2] === 0x42 || sps[2] === 0x4d || sps[2] === 0x64)) {
          sps = sps.subarray(1);
        }
        spsList.push(sps);
      }
      if (o >= src.length) return src;
      const numPps = src[o++];
      const ppsList = [];
      for (let i = 0; i < numPps; i++) {
        if (o + 2 > src.length) return src;
        const len = (src[o] << 8) | src[o + 1]; o += 2;
        if (o + len > src.length) return src;
        let pps = src.subarray(o, o + len); o += len;
        // Same WMF quirk can duplicate the leading 0x68 NAL header byte on PPS
        if (pps.length > 2 && (pps[0] & 0x1f) === 8 && pps[1] === pps[0]) {
          pps = pps.subarray(1);
        }
        ppsList.push(pps);
      }
      const tail = src.subarray(o);
      const parts = [new Uint8Array([1, src[1], src[2], src[3], src[4] | 0xfc, 0xe0 | numSps])];
      for (const sps of spsList) { parts.push(new Uint8Array(u16be(sps.length)), sps); }
      parts.push(new Uint8Array([numPps]));
      for (const pps of ppsList) { parts.push(new Uint8Array(u16be(pps.length)), pps); }
      if (tail.length) parts.push(tail);
      return concatBytes(parts);
    } catch {
      const out = new Uint8Array(src);
      if (out.length >= 6) { out[4] |= 0xfc; out[5] |= 0xe0; }
      return out;
    }
  }
  function buildStts(deltas) {
    const entries = [];
    for (let i = 0; i < deltas.length; i++) {
      const d = Math.max(1, deltas[i] | 0);
      if (entries.length && entries[entries.length - 1][1] === d) entries[entries.length - 1][0]++;
      else entries.push([1, d]);
    }
    const buf = new Uint8Array(4 + entries.length * 8);
    const dv = new DataView(buf.buffer);
    dv.setUint32(0, entries.length);
    for (let i = 0; i < entries.length; i++) {
      dv.setUint32(4 + i * 8, entries[i][0]);
      dv.setUint32(8 + i * 8, entries[i][1]);
    }
    return mp4FullBox('stts', 0, 0, buf);
  }

  function muxMp4({ width, height, vChunks, avcC, aChunks, audioCodec, audioDesc, sampleRate = 48000, channels = 2 }) {
    const vScale = 90000;
    const aScale = sampleRate;
    const mvhdScale = 1000;

    const vDeltas = vChunks.map((c, i) => {
      if (i + 1 < vChunks.length) return Math.max(1, Math.round((vChunks[i + 1].ts - c.ts) * vScale / 1e6));
      return Math.max(1, Math.round((c.dur || 33333) * vScale / 1e6));
    });
    const vDurTicks = vDeltas.reduce((s, d) => s + d, 0);
    const vDurMs = Math.max(1, Math.round(vDurTicks * 1000 / vScale));

    const hasAudio = aChunks && aChunks.length > 0;
    let aDeltas = [], aDurTicks = 0, aDurMs = 0;
    if (hasAudio) {
      const defDur = audioCodec === 'opus' ? 960 : 1024;
      aDeltas = aChunks.map((c, i) => {
        if (i + 1 < aChunks.length) {
          const dt = Math.round((aChunks[i + 1].ts - c.ts) * aScale / 1e6);
          if (dt > 0) return dt;
        }
        return c.dur ? Math.max(1, Math.round(c.dur * aScale / 1e6)) : defDur;
      });
      aDurTicks = aDeltas.reduce((s, d) => s + d, 0);
      aDurMs = Math.max(1, Math.round(aDurTicks * 1000 / aScale));
    }
    const totalDurMs = Math.max(vDurMs, aDurMs);

    // Lay out mdat sample order (video samples then audio samples, computing relative offsets)
    const mdatParts = [];
    const vRelOff = new Uint32Array(vChunks.length);
    const aRelOff = new Uint32Array(hasAudio ? aChunks.length : 0);
    let mdatBytes = 0;
    for (let i = 0; i < vChunks.length; i++) {
      vRelOff[i] = mdatBytes;
      mdatParts.push(vChunks[i].data);
      mdatBytes += vChunks[i].data.length;
    }
    if (hasAudio) {
      for (let i = 0; i < aChunks.length; i++) {
        aRelOff[i] = mdatBytes;
        mdatParts.push(aChunks[i].data);
        mdatBytes += aChunks[i].data.length;
      }
    }

    const ftyp = mp4Box('ftyp', ascii('isom'), new Uint8Array([0, 0, 2, 0]), ascii('isom'), ascii('iso2'), ascii('avc1'), ascii('mp41'));
    const unityMatrix = new Uint8Array([
      0,1,0,0, 0,0,0,0, 0,0,0,0,
      0,0,0,0, 0,1,0,0, 0,0,0,0,
      0,0,0,0, 0,0,0,0, 64,0,0,0
    ]);

    function buildMoov(mdatDataOffset) {
      // mvhd (version 0)
      const mvhdBody = new Uint8Array(96);
      const mdv = new DataView(mvhdBody.buffer);
      mdv.setUint32(8, mvhdScale);
      mdv.setUint32(12, totalDurMs);
      mdv.setUint32(16, 0x00010000); // rate 1.0
      mdv.setUint16(20, 0x0100);     // volume 1.0
      mvhdBody.set(unityMatrix, 32);
      mdv.setUint32(92, hasAudio ? 3 : 2); // next_track_ID
      const mvhd = mp4FullBox('mvhd', 0, 0, mvhdBody);

      const dref = mp4FullBox('dref', 0, 0, new Uint8Array([0, 0, 0, 1]), mp4FullBox('url ', 0, 1));
      const dinf = mp4Box('dinf', dref);

      // ---- Video track ----
      const vTkhd = new Uint8Array(80);
      const vtdv = new DataView(vTkhd.buffer);
      vtdv.setUint32(8, 1); // track_ID
      vtdv.setUint32(16, vDurMs);
      vTkhd.set(unityMatrix, 36);
      vtdv.setUint32(72, width << 16);
      vtdv.setUint32(76, height << 16);
      const tkhdV = mp4FullBox('tkhd', 0, 3, vTkhd);

      const vMdhd = new Uint8Array(20);
      const vmdv = new DataView(vMdhd.buffer);
      vmdv.setUint32(8, vScale);
      vmdv.setUint32(12, vDurTicks);
      vmdv.setUint16(16, 0x55c4); // und
      const mdhdV = mp4FullBox('mdhd', 0, 0, vMdhd);
      const hdlrV = mp4FullBox('hdlr', 0, 0, new Uint8Array(4), ascii('vide'), new Uint8Array(12), ascii('VideoHandler\0'));
      const vmhd = mp4FullBox('vmhd', 0, 1, new Uint8Array(8));

      const avc1Head = new Uint8Array(78);
      const adv = new DataView(avc1Head.buffer);
      adv.setUint16(6, 1); // data_reference_index
      adv.setUint16(24, width);
      adv.setUint16(26, height);
      adv.setUint32(28, 0x00480000);
      adv.setUint32(32, 0x00480000);
      adv.setUint16(40, 1); // frame_count
      adv.setUint16(74, 0x0018); // depth 24
      adv.setInt16(76, -1);
      const avcCBox = mp4Box('avcC', normalizeAvcC(avcC));
      const stsdV = mp4FullBox('stsd', 0, 0, new Uint8Array([0, 0, 0, 1]), mp4Box('avc1', avc1Head, avcCBox));
      const sttsV = buildStts(vDeltas);
      const keyIndices = [];
      for (let i = 0; i < vChunks.length; i++) if (vChunks[i].key) keyIndices.push(i + 1);
      const stssV = mp4FullBox('stss', 0, 0, mp4U32Array([keyIndices.length, ...keyIndices]));
      const stscV = mp4FullBox('stsc', 0, 0, mp4U32Array([1, 1, 1, 1]));
      const vSizes = new Uint32Array(2 + vChunks.length);
      vSizes[0] = 0; vSizes[1] = vChunks.length;
      for (let i = 0; i < vChunks.length; i++) vSizes[2 + i] = vChunks[i].data.length;
      const stszV = mp4FullBox('stsz', 0, 0, mp4U32Array(vSizes));
      const vCo = new Uint32Array(1 + vChunks.length);
      vCo[0] = vChunks.length;
      for (let i = 0; i < vChunks.length; i++) vCo[1 + i] = mdatDataOffset + vRelOff[i];
      const stcoV = mp4FullBox('stco', 0, 0, mp4U32Array(vCo));

      const stblV = mp4Box('stbl', stsdV, sttsV, stssV, stscV, stszV, stcoV);
      const trakV = mp4Box('trak', tkhdV, mp4Box('mdia', mdhdV, hdlrV, mp4Box('minf', vmhd, dinf, stblV)));

      const tracks = [trakV];

      // ---- Audio track ----
      if (hasAudio) {
        const aTkhd = new Uint8Array(80);
        const atdv = new DataView(aTkhd.buffer);
        atdv.setUint32(8, 2); // track_ID
        atdv.setUint32(16, aDurMs);
        atdv.setUint16(32, 0x0100); // volume 1.0
        aTkhd.set(unityMatrix, 36);
        const tkhdA = mp4FullBox('tkhd', 0, 3, aTkhd);

        const aMdhd = new Uint8Array(20);
        const amdv = new DataView(aMdhd.buffer);
        amdv.setUint32(8, aScale);
        amdv.setUint32(12, aDurTicks);
        amdv.setUint16(16, 0x55c4);
        const mdhdA = mp4FullBox('mdhd', 0, 0, aMdhd);
        const hdlrA = mp4FullBox('hdlr', 0, 0, new Uint8Array(4), ascii('soun'), new Uint8Array(12), ascii('SoundHandler\0'));
        const smhd = mp4FullBox('smhd', 0, 0, new Uint8Array(4));

        const sndHead = new Uint8Array(28);
        const sdv = new DataView(sndHead.buffer);
        sdv.setUint16(6, 1); // data_reference_index
        sdv.setUint16(16, channels);
        sdv.setUint16(18, 16); // sampleSize
        sdv.setUint32(24, (sampleRate << 16) >>> 0);
        const entryBox = audioCodec === 'opus'
          ? mp4Box('Opus', sndHead, makeDops(audioDesc, channels, sampleRate))
          : mp4Box('mp4a', sndHead, makeEsds(audioDesc));
        const stsdA = mp4FullBox('stsd', 0, 0, new Uint8Array([0, 0, 0, 1]), entryBox);
        const sttsA = buildStts(aDeltas);
        const stscA = mp4FullBox('stsc', 0, 0, mp4U32Array([1, 1, 1, 1]));
        const aSizes = new Uint32Array(2 + aChunks.length);
        aSizes[0] = 0; aSizes[1] = aChunks.length;
        for (let i = 0; i < aChunks.length; i++) aSizes[2 + i] = aChunks[i].data.length;
        const stszA = mp4FullBox('stsz', 0, 0, mp4U32Array(aSizes));
        const aCo = new Uint32Array(1 + aChunks.length);
        aCo[0] = aChunks.length;
        for (let i = 0; i < aChunks.length; i++) aCo[1 + i] = mdatDataOffset + aRelOff[i];
        const stcoA = mp4FullBox('stco', 0, 0, mp4U32Array(aCo));

        const stblA = mp4Box('stbl', stsdA, sttsA, stscA, stszA, stcoA);
        const trakA = mp4Box('trak', tkhdA, mp4Box('mdia', mdhdA, hdlrA, mp4Box('minf', smhd, dinf, stblA)));
        tracks.push(trakA);
      }

      return mp4Box('moov', mvhd, ...tracks);
    }

    // Two-pass faststart: compute exact moov size, then patch stco with final mdat payload offset
    const dummyMoov = buildMoov(0);
    const mdatDataOffset = ftyp.length + dummyMoov.length + 8;
    const moov = buildMoov(mdatDataOffset);
    const mdatHdr = new Uint8Array(8);
    new DataView(mdatHdr.buffer).setUint32(0, 8 + mdatBytes);
    mdatHdr.set(ascii('mdat'), 4);

    return new Blob([ftyp, moov, mdatHdr, ...mdatParts], { type: 'video/mp4' });
  }

  // ==================== Pure-JS Matroska (MKV) Muxer ====================
  function ebmlVint(val) {
    if (val < 0x7f) return new Uint8Array([0x80 | val]);
    if (val < 0x3fff) return new Uint8Array([0x40 | (val >>> 8), val & 255]);
    if (val < 0x1fffff) return new Uint8Array([0x20 | (val >>> 16), (val >>> 8) & 255, val & 255]);
    if (val < 0x0fffffff) return new Uint8Array([0x10 | (val >>> 24), (val >>> 16) & 255, (val >>> 8) & 255, val & 255]);
    const hi = Math.floor(val / 0x100000000);
    const lo = val >>> 0;
    return new Uint8Array([0x08 | (hi & 7), (lo >>> 24) & 255, (lo >>> 16) & 255, (lo >>> 8) & 255, lo & 255]);
  }
  function ebmlUintBytes(val) {
    if (val === 0) return new Uint8Array([0]);
    const bytes = [];
    let v = Math.floor(val);
    while (v > 0) { bytes.unshift(v & 255); v = Math.floor(v / 256); }
    return new Uint8Array(bytes);
  }
  function ebmlFloat64(val) {
    const b = new Uint8Array(8);
    new DataView(b.buffer).setFloat64(0, val, false);
    return b;
  }
  function ebmlId(id) {
    if (id <= 0xff) return new Uint8Array([id]);
    if (id <= 0xffff) return new Uint8Array([(id >>> 8) & 255, id & 255]);
    if (id <= 0xffffff) return new Uint8Array([(id >>> 16) & 255, (id >>> 8) & 255, id & 255]);
    return new Uint8Array([(id >>> 24) & 255, (id >>> 16) & 255, (id >>> 8) & 255, id & 255]);
  }
  function ebmlEl(id, ...parts) {
    let len = 0;
    for (const p of parts) len += p.length;
    return concatBytes([ebmlId(id), ebmlVint(len), ...parts]);
  }
  function ebmlUint(id, val) { return ebmlEl(id, ebmlUintBytes(val)); }
  function ebmlStr(id, s) { return ebmlEl(id, ascii(s)); }
  function makeOpusHead(channels = 2, sampleRate = 48000, preSkip = 312) {
    const b = new Uint8Array(19);
    b.set(ascii('OpusHead'), 0);
    b[8] = 1;
    b[9] = channels;
    const dv = new DataView(b.buffer);
    dv.setUint16(10, preSkip, true);
    dv.setUint32(12, sampleRate, true);
    dv.setInt16(16, 0, true);
    b[18] = 0;
    return b;
  }

  function muxMkv({ width, height, vChunks, vCodecId, vCodecPrivate, aChunks, audioCodec, audioDesc, sampleRate = 48000, channels = 2 }) {
    const ebmlHeader = ebmlEl(0x1a45dfa3,
      ebmlUint(0x4286, 1), // EBMLVersion
      ebmlUint(0x42f7, 1), // EBMLReadVersion
      ebmlUint(0x42f2, 4), // EBMLMaxIDLength
      ebmlUint(0x42f3, 8), // EBMLMaxSizeLength
      ebmlStr(0x4282, 'matroska'),
      ebmlUint(0x4287, 4), // DocTypeVersion
      ebmlUint(0x4285, 2)  // DocTypeReadVersion
    );

    const lastV = vChunks[vChunks.length - 1];
    const durMs = Math.max(1, Math.round(((lastV?.ts || 0) + (lastV?.dur || 33333)) / 1000));
    const info = ebmlEl(0x1549a966,
      ebmlUint(0x2ad7b1, 1000000), // TimestampScale = 1ms
      ebmlEl(0x4489, ebmlFloat64(durMs)),
      ebmlStr(0x4d80, 'T1DemoStudio'),
      ebmlStr(0x5741, 'T1DemoStudio Web')
    );

    const vTrackParts = [
      ebmlUint(0xd7, 1), // TrackNumber
      ebmlUint(0x73c5, 1), // TrackUID
      ebmlUint(0x83, 1), // TrackType: video
      ebmlUint(0x9c, 0), // FlagLacing = 0
      ebmlStr(0x86, vCodecId || 'V_MPEG4/ISO/AVC'),
      ebmlEl(0xe0, ebmlUint(0xb0, width), ebmlUint(0xba, height))
    ];
    if (vCodecPrivate && vCodecPrivate.length) vTrackParts.push(ebmlEl(0x63a2, vCodecId === 'V_MPEG4/ISO/AVC' ? normalizeAvcC(vCodecPrivate) : vCodecPrivate));
    const trackEntries = [ebmlEl(0xae, ...vTrackParts)];

    const hasAudio = aChunks && aChunks.length > 0;
    if (hasAudio) {
      const isOpus = audioCodec === 'opus';
      const priv = isOpus
        ? (audioDesc && audioDesc.length >= 19 ? audioDesc : makeOpusHead(channels, sampleRate))
        : (audioDesc && audioDesc.length ? audioDesc : new Uint8Array([0x11, 0x90]));
      const aParts = [
        ebmlUint(0xd7, 2),
        ebmlUint(0x73c5, 2),
        ebmlUint(0x83, 2), // audio
        ebmlUint(0x9c, 0),
        ebmlStr(0x86, isOpus ? 'A_OPUS' : 'A_AAC'),
        ebmlEl(0x63a2, priv),
        ebmlEl(0xe1, ebmlEl(0xb5, ebmlFloat64(sampleRate)), ebmlUint(0x9f, channels))
      ];
      if (isOpus) {
        const preSkip = new DataView(priv.buffer, priv.byteOffset, priv.byteLength).getUint16(10, true) || 312;
        aParts.push(ebmlUint(0x56aa, Math.round(preSkip * 1e9 / 48000))); // CodecDelay (ns)
        aParts.push(ebmlUint(0x56bb, 80000000)); // SeekPreRoll (80ms)
      }
      trackEntries.push(ebmlEl(0xae, ...aParts));
    }
    const tracks = ebmlEl(0x1654ae6b, ...trackEntries);

    // Interleave video & audio packets by timestamp (ms)
    const all = [];
    for (const c of vChunks) all.push({ track: 1, ms: Math.max(0, Math.round(c.ts / 1000)), key: !!c.key, data: c.data });
    if (hasAudio) {
      for (const c of aChunks) all.push({ track: 2, ms: Math.max(0, Math.round(c.ts / 1000)), key: true, data: c.data });
    }
    all.sort((a, b) => a.ms - b.ms || a.track - b.track);

    // Group into clusters (split on video keyframes or > 5s)
    const clusters = [];
    const cueInfo = [];
    let curClusterBlocks = [];
    let clusterTime = 0;
    let segBodyOffset = info.length + tracks.length;

    const flushCluster = () => {
      if (!curClusterBlocks.length) return;
      const cl = ebmlEl(0x1f43b675, ebmlUint(0xe7, clusterTime), ...curClusterBlocks);
      cueInfo.push({ time: clusterTime, pos: segBodyOffset });
      segBodyOffset += cl.length;
      clusters.push(cl);
      curClusterBlocks = [];
    };

    for (const pkt of all) {
      const startNew = curClusterBlocks.length > 0 && ((pkt.track === 1 && pkt.key && pkt.ms - clusterTime >= 1500) || (pkt.ms - clusterTime > 25000));
      if (startNew) flushCluster();
      if (!curClusterBlocks.length) clusterTime = pkt.ms;
      const rel = Math.max(-32768, Math.min(32767, pkt.ms - clusterTime));
      const hdr = new Uint8Array([0x80 | pkt.track, (rel >> 8) & 255, rel & 255, pkt.key ? 0x80 : 0x00]);
      curClusterBlocks.push(ebmlEl(0xa3, hdr, pkt.data));
    }
    flushCluster();

    const cues = ebmlEl(0x1c53bb6b, ...cueInfo.map(ci =>
      ebmlEl(0xbb, ebmlUint(0xb3, ci.time), ebmlEl(0xb7, ebmlUint(0xf7, 1), ebmlUint(0xf1, ci.pos)))
    ));

    const segPayloadLen = info.length + tracks.length + clusters.reduce((s, c) => s + c.length, 0) + cues.length;
    const segHdr = concatBytes([ebmlId(0x18538067), ebmlVint(segPayloadLen)]);
    return new Blob([ebmlHeader, segHdr, info, tracks, ...clusters, cues], { type: 'video/x-matroska' });
  }

  // ==================== Offline 3D Audio Mixer ====================
  async function renderMixedAudioBuffer(segments, audioEngine, camFor, sampleRate = 48000, onStatus) {
    const totalDur = segments.reduce((s, seg) => s + Math.max(0, seg.end - seg.start), 0);
    if (!audioEngine || audioEngine.muted || totalDur <= 0.02) return null;
    const OfflineCtx = global.OfflineAudioContext || global.webkitOfflineAudioContext;
    if (!OfflineCtx) return null;

    if (onStatus) onStatus('Mixing 3D audio…');
    const payload = audioEngine.collectExportCues(segments, camFor);
    const cues = payload.audioCues || [];
    if (!cues.length) return null;

    const totalFrames = Math.max(1, Math.ceil(totalDur * sampleRate));
    const octx = new OfflineCtx(2, totalFrames, sampleRate);

    // Fetch & decode unique referenced sound files into the OfflineAudioContext
    const uniqueNames = [...new Set(cues.map(c => c.file))];
    const decoded = new Map();
    const batchSize = 8;
    for (let i = 0; i < uniqueNames.length; i += batchSize) {
      const slice = uniqueNames.slice(i, i + batchSize);
      await Promise.all(slice.map(async name => {
        try {
          const raw = global.StudioBackend
            ? await global.StudioBackend.loadAudio(name)
            : null;
          if (!raw) return;
          const ab = await octx.decodeAudioData(raw.slice(0));
          decoded.set(name, ab);
        } catch {}
      }));
    }
    if (!decoded.size) return null;

    const master = octx.createGain();
    master.gain.value = Math.min(1, Math.max(0.1, audioEngine.volume || 0.8));
    master.connect(octx.destination);

    for (const c of cues) {
      const buf = decoded.get(c.file);
      if (!buf || c.t < 0 || c.t >= totalDur) continue;
      const src = octx.createBufferSource();
      src.buffer = buf;
      const g = octx.createGain();
      g.gain.value = Math.max(0, Math.min(1.2, c.gain || 0.7));
      if (typeof octx.createStereoPanner === 'function') {
        const p = octx.createStereoPanner();
        p.pan.value = Math.max(-0.95, Math.min(0.95, c.pan || 0));
        src.connect(g); g.connect(p); p.connect(master);
      } else {
        src.connect(g); g.connect(master);
      }
      if (c.gain2 !== undefined) {
        g.gain.setValueAtTime(Math.max(0, Math.min(1.2, c.gain)), c.t);
        g.gain.linearRampToValueAtTime(Math.max(0, Math.min(1.2, c.gain2)), c.t + c.dur);
      }
      if (c.dur > 0) { src.loop = true; src.start(c.t, (c.off || 0) % buf.duration); src.stop(c.t + c.dur); }
      else src.start(c.t);
    }

    return await octx.startRendering();
  }

  // ==================== Codec Selection ====================
  async function pickVideoConfig(format, width, height, fps) {
    const bitrate = Math.round(width * height * fps * 0.14); // ~4 Mbps 720p30, ~17 Mbps 1080p60
    // Prefer Constrained Baseline + realtime latencyMode so H.264 encoders never emit out-of-order B-frames
    const avcCandidates = [
      'avc1.42E02A', 'avc1.42E028', 'avc1.42E01F', 'avc1.42001E',
      'avc1.4D402A', 'avc1.4D4028', 'avc1.64002A', 'avc1.640028'
    ];
    for (const codec of avcCandidates) {
      try {
        const cfg = { codec, width, height, bitrate, framerate: fps, latencyMode: 'realtime', avc: { format: 'avc' } };
        const sup = await VideoEncoder.isConfigSupported(cfg);
        if (sup?.supported) return { cfg, mkvId: 'V_MPEG4/ISO/AVC', isAvc: true };
      } catch {}
    }
    if (format === 'mkv') {
      for (const [codec, mkvId] of [['vp09.00.31.08', 'V_VP9'], ['vp09.00.10.08', 'V_VP9'], ['vp8', 'V_VP8']]) {
        try {
          const cfg = { codec, width, height, bitrate, framerate: fps, latencyMode: 'realtime' };
          const sup = await VideoEncoder.isConfigSupported(cfg);
          if (sup?.supported) return { cfg, mkvId, isAvc: false };
        } catch {}
      }
    }
    return null;
  }

  async function pickAudioConfig(format, sampleRate = 48000, channels = 2) {
    if (typeof AudioEncoder === 'undefined' || typeof AudioData === 'undefined') return null;
    // Prefer AAC for MP4 (universal incl. QuickTime/iOS) and Opus for MKV, falling back to whichever the browser supports
    const order = format === 'mp4' ? ['mp4a.40.2', 'opus'] : ['opus', 'mp4a.40.2'];
    for (const codec of order) {
      try {
        const cfg = { codec, sampleRate, numberOfChannels: channels, bitrate: 128000 };
        const sup = await AudioEncoder.isConfigSupported(cfg);
        if (sup?.supported) return { cfg, kind: codec === 'opus' ? 'opus' : 'aac' };
      } catch {}
    }
    return null;
  }

  // ==================== MediaRecorder Real-Time Fallback ====================
  async function fallbackMediaRecorder({ segments, width, height, fps, format, renderFrame, frameReady, isAborted, onStatus }) {
    if (typeof MediaRecorder === 'undefined')
      throw Error('This browser does not support client-side video export. Try Firefox, Chrome, or Edge.');
    const mimeCandidates = format === 'mp4'
      ? ['video/mp4;codecs=avc1.42E01E,mp4a.40.2', 'video/mp4;codecs=avc1,opus', 'video/mp4', 'video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm']
      : ['video/webm;codecs=vp9,opus', 'video/webm;codecs=vp8,opus', 'video/webm'];
    const mime = mimeCandidates.find(m => MediaRecorder.isTypeSupported(m));
    if (!mime) throw Error('No supported video recording format found in this browser.');

    const canvas = document.createElement('canvas');
    canvas.width = width; canvas.height = height;
    const ctx = canvas.getContext('2d');
    const stream = canvas.captureStream(fps);
    const chunks = [];
    const rec = new MediaRecorder(stream, { mimeType: mime, videoBitsPerSecond: Math.round(width * height * fps * 0.14) });
    rec.ondataavailable = e => { if (e.data.size) chunks.push(e.data); };
    const stopped = new Promise(resolve => { rec.onstop = resolve; });
    rec.start(250);

    let totalFrames = 0;
    for (const seg of segments) totalFrames += Math.max(1, Math.round((seg.end - seg.start) * fps));
    let done = 0;
    const frameMs = 1000 / fps;
    try {
      for (const seg of segments) {
        const count = Math.max(1, Math.round((seg.end - seg.start) * fps));
        for (let i = 0; i < count; i++) {
          if (isAborted()) throw Error('Export cancelled.');
          if (frameReady) await frameReady(seg.item, Math.min(seg.end, seg.start + i / fps));
          const t0 = performance.now();
          renderFrame(canvas, ctx, seg.item, Math.min(seg.end, seg.start + i / fps));
          done++;
          if (done % 10 === 0 && onStatus) onStatus(`Recording (${Math.round(done * 100 / totalFrames)}%, ${done}/${totalFrames} frames)…`);
          const wait = Math.max(1, frameMs - (performance.now() - t0));
          await new Promise(r => setTimeout(r, wait));
        }
      }
    } finally {
      if (rec.state !== 'inactive') rec.stop();
      stream.getTracks().forEach(t => t.stop());
    }
    await stopped;
    const ext = mime.startsWith('video/mp4') ? 'mp4' : 'webm';
    return { blob: new Blob(chunks, { type: mime }), actualExt: ext, frames: done };
  }

  // ==================== Public Web Exporter ====================
  // frameReady(item, t), optional: awaited before each frame (a recording that changes map loads that frame's map).
  async function exportSegments({ segments, width, height, fps, format, renderFrame, frameReady, audioEngine, camFor, isAborted, onStatus }) {
    const fmt = (format || 'mp4').toLowerCase() === 'mkv' ? 'mkv' : 'mp4';
    const w = (width | 0) & ~1;
    const h = (height | 0) & ~1;

    if (typeof VideoEncoder === 'undefined' || typeof VideoFrame === 'undefined') {
      return await fallbackMediaRecorder({ segments, width: w, height: h, fps, format: fmt, renderFrame, frameReady, isAborted, onStatus });
    }

    const vPick = await pickVideoConfig(fmt, w, h, fps);
    if (!vPick) {
      return await fallbackMediaRecorder({ segments, width: w, height: h, fps, format: fmt, renderFrame, frameReady, isAborted, onStatus });
    }

    const canvas = document.createElement('canvas');
    canvas.width = w; canvas.height = h;
    const ctx = canvas.getContext('2d');

    const vChunks = [];
    let vMetaDesc = null;
    let vErr = null;
    const vEncoder = new VideoEncoder({
      output(chunk, meta) {
        if (meta?.decoderConfig?.description && !vMetaDesc) {
          const d = meta.decoderConfig.description;
          vMetaDesc = d instanceof ArrayBuffer ? new Uint8Array(d.slice(0)) : new Uint8Array(d.buffer.slice(d.byteOffset, d.byteOffset + d.byteLength));
        }
        const data = new Uint8Array(chunk.byteLength);
        chunk.copyTo(data);
        vChunks.push({ data, ts: chunk.timestamp, dur: chunk.duration, key: chunk.type === 'key' });
      },
      error(e) { vErr = e; }
    });
    vEncoder.configure(vPick.cfg);

    let totalFrames = 0;
    for (const seg of segments) totalFrames += Math.max(1, Math.round((seg.end - seg.start) * fps));
    let doneFrames = 0;
    const frameDurUs = Math.round(1e6 / fps);
    const keyInterval = Math.max(15, fps * 2);

    try {
      for (const seg of segments) {
        const count = Math.max(1, Math.round((seg.end - seg.start) * fps));
        for (let i = 0; i < count; i++) {
          if (isAborted()) throw Error('Export cancelled.');
          if (vErr) throw Error('Video encode error: ' + vErr.message);
          const t = Math.min(seg.end, seg.start + i / fps);
          if (frameReady) await frameReady(seg.item, t);
          renderFrame(canvas, ctx, seg.item, t);
          const tsUs = Math.round(doneFrames * 1e6 / fps);
          const vf = new VideoFrame(canvas, { timestamp: tsUs, duration: frameDurUs });
          vEncoder.encode(vf, { keyFrame: doneFrames % keyInterval === 0 });
          vf.close();
          doneFrames++;
          // Backpressure so we don't blow memory on long 1080p60 exports
          if (vEncoder.encodeQueueSize > 8) {
            await new Promise(r => setTimeout(r, 0));
            while (vEncoder.encodeQueueSize > 4 && !vErr && !isAborted()) await new Promise(r => setTimeout(r, 4));
          }
          if (doneFrames % 10 === 0 || doneFrames === totalFrames) {
            if (onStatus) onStatus(`Encoding ${fmt.toUpperCase()} (${Math.round(doneFrames * 100 / totalFrames)}%, ${doneFrames}/${totalFrames} frames)…`);
            await new Promise(r => setTimeout(r, 0));
          }
        }
      }
      if (isAborted()) throw Error('Export cancelled.');
      await vEncoder.flush();
      if (vErr) throw Error('Video encode error: ' + vErr.message);
    } finally {
      try { vEncoder.close(); } catch {}
    }

    if (!vChunks.length) throw Error('Video encoder produced no frames.');
    if (vPick.isAvc && !vMetaDesc) throw Error('Video encoder did not provide H.264 decoder config.');

    // Encode 3D spatialized audio (best-effort; never fail video export if audio cannot be encoded)
    let aChunks = [];
    let aMetaDesc = null;
    let aKind = null;
    const sampleRate = 48000;
    const channels = 2;
    try {
      if (!isAborted()) {
        const aPick = await pickAudioConfig(fmt, sampleRate, channels);
        if (aPick) {
          const rendered = await renderMixedAudioBuffer(segments, audioEngine, camFor, sampleRate, onStatus);
          if (rendered && !isAborted()) {
            aKind = aPick.kind;
            let aErr = null;
            const aEncoder = new AudioEncoder({
              output(chunk, meta) {
                if (meta?.decoderConfig?.description && !aMetaDesc) {
                  const d = meta.decoderConfig.description;
                  aMetaDesc = d instanceof ArrayBuffer ? new Uint8Array(d.slice(0)) : new Uint8Array(d.buffer.slice(d.byteOffset, d.byteOffset + d.byteLength));
                }
                const data = new Uint8Array(chunk.byteLength);
                chunk.copyTo(data);
                aChunks.push({ data, ts: chunk.timestamp, dur: chunk.duration });
              },
              error(e) { aErr = e; }
            });
            aEncoder.configure(aPick.cfg);
            const ch0 = rendered.getChannelData(0);
            const ch1 = rendered.numberOfChannels > 1 ? rendered.getChannelData(1) : ch0;
            const block = aKind === 'opus' ? 960 : 1024;
            for (let off = 0; off < rendered.length; off += block) {
              if (isAborted() || aErr) break;
              const n = Math.min(block, rendered.length - off);
              const planar = new Float32Array(n * 2);
              planar.set(ch0.subarray(off, off + n), 0);
              planar.set(ch1.subarray(off, off + n), n);
              const ad = new AudioData({
                format: 'f32-planar',
                sampleRate,
                numberOfFrames: n,
                numberOfChannels: 2,
                timestamp: Math.round(off * 1e6 / sampleRate),
                data: planar
              });
              aEncoder.encode(ad);
              ad.close();
            }
            if (!aErr && !isAborted()) await aEncoder.flush();
            try { aEncoder.close(); } catch {}
            if (aErr) aChunks = [];
          }
        }
      }
    } catch {
      aChunks = [];
    }

    if (isAborted()) throw Error('Export cancelled.');
    if (onStatus) onStatus(`Packaging ${fmt.toUpperCase()}…`);

    const blob = fmt === 'mkv'
      ? muxMkv({
          width: w, height: h, vChunks,
          vCodecId: vPick.mkvId, vCodecPrivate: vMetaDesc,
          aChunks, audioCodec: aKind, audioDesc: aMetaDesc,
          sampleRate, channels
        })
      : muxMp4({
          width: w, height: h, vChunks, avcC: vMetaDesc,
          aChunks, audioCodec: aKind, audioDesc: aMetaDesc,
          sampleRate, channels
        });

    return { blob, actualExt: fmt, frames: doneFrames, hasAudio: aChunks.length > 0 };
  }

  global.WebVideoExporter = { exportSegments };
})(window);
