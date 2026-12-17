// Split a recording that changes map into one standalone recording per mission, or cut one time range out of it.
// A later mission still needs what the server sent only once: the datablocks, the connect-time remote calls, the
// roster, and the ghosts that outlive a mission reset (the recorder's camera, each mission's leaked volume). Its
// file starts with those events and ghost updates, copied bit for bit from the earlier packets, then the mission's
// own records. The guaranteed event sequence and the move acks are renumbered to match what was dropped.
// A clip from the middle of a mission also gets, at time 0, what that mission had sent by then: its events that
// aren't over at once, every update of the ghosts still there, and the inventory.
using System;
using System.Collections.Generic;
using System.IO;
using Layout = ArenaPrototype.MapCompatibility.Tribes.Wire.TribesClientStream.PacketLayout;

namespace ArenaPrototype.MapCompatibility.Tribes.Wire
{
    public static class TribesRecordingCut
    {
        // Events whose state lasts past a mission reset. DataBlock, TeamAdd, PlayerAdd, PlayerRemove, DeltaScore,
        // PlayerTeamChange, SelectCommander, TargetName, PlayerSkin.
        static readonly HashSet<int> Lasting = new HashSet<int> { 1112, 1103, 1099, 1100, 1101, 1106, 1110, 1117, 1122 };
        const int RemoteCall = 1032;

        // Over as soon as they arrive, so a clip leaves out the ones before it: SimMessage, SimAction, SfxSound,
        // SoundSequence, PlayerSay, PlayerCommand, LocSound, Voice, Sound, PingPL; prints and kill reports.
        static readonly HashSet<int> Passing = new HashSet<int> { 1025, 1035, 1039, 1059, 1107, 1109, 1116, 1119, 1120, 1121 };
        static readonly HashSet<string> PassingCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "bp", "cp", "tp", "BottomPrint", "CenterPrint", "TopPrint", "KillTrak", "KillUpdate", "MidAirDisc", "MidAirNade", "FlagCaptured" };

        // missionMs: when each mission the studio lists begins (info.missions). A file starts at the last reset at or
        // before each one after the first; a reset in between (a restart, or a recording that ends before the next
        // world arrives) stays inside the file before it. Null cuts at every reset.
        public static List<(uint StartMs, byte[] Bytes)> ByMission(byte[] bytes, IReadOnlyList<uint> missionMs = null)
        {
            var rec = TribesRecording.Parse(bytes);
            var stream = new TribesClientStream((int)rec.VersionMinor);
            int n = rec.Packets.Count;
            var layouts = new Layout[n];
            var starts = new List<int> { 0 };
            var created = new Dictionary<TribesGhost, int>();
            var deleted = new Dictionary<TribesGhost, int>();
            int connectEnd = -1;
            for (int i = 0; i < n; i++)
            {
                stream.Layout = layouts[i] = new Layout();
                int resets = stream.MissionResets;
                try { stream.ReadPacket(rec.Packets[i].Data); }
                catch (TribesDecodeException e)
                {
                    throw new InvalidDataException($"Can't cut by map: decoding stopped at {rec.Packets[i].TimeMs / 1000.0:0.00}s: {e.Message}");
                }
                if (stream.MissionResets != resets) starts.Add(i);
                if (connectEnd < 0 && stream.DataBlocksFinished) connectEnd = i;
                foreach (var g in layouts[i].GhostList)
                    if (g.Create) created[g.Ghost] = i;
                    else if (stream.Ghosts[g.Ghost.Index] != g.Ghost) deleted[g.Ghost] = i;
            }
            stream.Layout = null;
            if (missionMs != null)
            {
                var wanted = new HashSet<int> { 0 };
                for (int m = 1; m < missionMs.Count; m++)
                    wanted.Add(starts.FindLast(i => rec.Packets[i].TimeMs <= missionMs[m]));
                starts = starts.FindAll(wanted.Contains);
            }

            var maps = new List<(uint, byte[])>();
            for (int k = 0; k < starts.Count; k++)
            {
                int s = starts[k], e = k + 1 < starts.Count ? starts[k + 1] : n;
                int from = rec.Packets[s].Offset, to = e < n ? rec.Packets[e].Offset : int.MaxValue;
                if (k == 0) { maps.Add((0, Slice(bytes, rec, to))); continue; }

                // Ghosts made before the reset that the reset doesn't delete: the first ghost-always packet starts the
                // new mission's ghosts, so every older ghost still there by then stays.
                int ga = s;
                while (ga < e && !layouts[ga].GhostAlways) ga++;
                var kept = new HashSet<TribesGhost>();
                foreach (var (g, at) in created)
                    if (at < s && (!deleted.TryGetValue(g, out int gone) || gone >= ga)) kept.Add(g);
                bool Keep(TribesGhost g) => kept.Contains(g) || created.TryGetValue(g, out int at) && at >= s;

                maps.Add((rec.Packets[s].TimeMs, Mission(bytes, rec, layouts, s, e, from, to, connectEnd, kept, Keep)));
            }
            return maps;
        }

        // fromMs to toMs as a recording of its own, starting at 0 ms.
        public static byte[] Clip(byte[] bytes, uint fromMs, uint toMs)
        {
            var rec = TribesRecording.Parse(bytes);
            int n = rec.Packets.Count, s = rec.Packets.FindIndex(p => p.TimeMs >= fromMs);
            if (toMs <= fromMs || s < 0) throw new InvalidDataException("That range holds no part of the recording.");
            int e = rec.Packets.FindIndex(s, p => p.TimeMs > toMs);
            if (e < 0) e = n;
            if (e == s) throw new InvalidDataException("That range holds no part of the recording.");

            var stream = new TribesClientStream((int)rec.VersionMinor);
            var layouts = new Layout[n];
            var created = new Dictionary<TribesGhost, int>();
            var uses = new List<(TribesGhost Ghost, TribesGhost Other)>();
            var passing = new HashSet<(int, int)>();
            int mission = 0, connectEnd = -1, control = -1, at = 0;
            TribesGhost controlled = null;
            stream.RemoteCallReceived += call => { if (call.Length > 0 && PassingCalls.Contains(call[0])) passing.Add((at, layouts[at].Events.Count)); };
            var alive = new HashSet<TribesGhost>();
            var fixtures = new HashSet<TribesGhost>();
            TribesBitWriter inventory = null;
            for (int i = 0; i < e; i++)
            {
                if (i == s)
                {
                    foreach (var g in stream.Ghosts) if (g != null) alive.Add(g);
                    // The map's own objects stay known when they go out of range: the viewer goes on showing them.
                    foreach (var (g, born) in created)
                        if (born >= mission && g.Class is "StaticShape" or "Turret" or "Sensor" or "InteriorShape" or "FearInteriorShape") fixtures.Add(g);
                    if (control >= 0 && alive.Contains(controlled)) inventory = ControlNow(rec.Packets[control].Data, layouts[control], stream);
                }
                at = i;
                stream.Layout = layouts[i] = new Layout();
                int resets = stream.MissionResets;
                try { stream.ReadPacket(rec.Packets[i].Data); }
                catch (TribesDecodeException x)
                {
                    throw new InvalidDataException($"Can't cut this range: decoding stopped at {rec.Packets[i].TimeMs / 1000.0:0.00}s: {x.Message}");
                }
                if (i < s && stream.MissionResets != resets) mission = i;
                if (connectEnd < 0 && stream.DataBlocksFinished) connectEnd = i;
                if (layouts[i].ControlObject >= 0) (control, controlled) = stream.ControlGhost < stream.Ghosts.Length - 1 ? (i, stream.Ghosts[stream.ControlGhost]) : (-1, null);
                foreach (var g in layouts[i].GhostList)
                {
                    if (g.Create) created[g.Ghost] = i;
                    if (i >= s) continue;
                    void Use(int other) { if (other >= 0 && other < stream.Ghosts.Length && stream.Ghosts[other] is { } o) uses.Add((g.Ghost, o)); }
                    if (g.Ghost.Player != null) Use(g.Ghost.Player.MountGhost);
                    if (g.Ghost.Projectile != null) { Use(g.Ghost.Projectile.Shooter); Use(g.Ghost.Projectile.Target); }
                }
            }

            // The ghosts there at the start, and any that one of them rode or was fired by: their updates name it.
            var kept = new HashSet<TribesGhost>(alive);
            kept.UnionWith(fixtures);
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (g, other) in uses) if (kept.Contains(g) && kept.Add(other)) more = true;
            }
            bool Keep(TribesGhost g) => kept.Contains(g) || created.TryGetValue(g, out int born) && born >= s;
            return Mission(bytes, rec, layouts, s, e, rec.Packets[s].Offset, e < n ? rec.Packets[e].Offset : int.MaxValue,
                connectEnd, kept, Keep, mission, fromMs, passing, inventory?.ToArray());
        }

        // A packet with only the stream's present control state: the last control sent, with the whole inventory (and
        // station list) instead of the change since the one before. No move is acknowledged yet.
        // ponytail: the commander map's target list is left out; the server refreshes it while that screen is open.
        static TribesBitWriter ControlNow(byte[] src, Layout L, TribesClientStream stream)
        {
            var b = new TribesBitWriter();
            b.Flag(false); b.Flag(false); b.Flag(false); // no rate updates, no events
            Copy(b, src, L.Control, L.Ack);
            b.UInt(0xffffffff, 32);
            Copy(b, src, L.Ack + 32, L.ControlObject);
            if (stream.GuiMode == TribesClientStream.InventoryGuiMode)
            {
                for (int i = 0; i < 16; i++)
                {
                    b.Flag(true); b.Int(i, 4);
                    b.Flag(true); b.UInt(stream.Shopping[i], 32);
                    b.Flag(true); b.UInt(stream.Buying[i], 32);
                }
                b.Flag(false);
            }
            b.Flag(true); // clear
            for (int type = 0; type < stream.Inventory.Length; type++)
                for (int left = stream.Inventory[type]; left != 0;)
                {
                    int step = Math.Clamp(left, -511, 511);
                    b.Flag(true); b.Int(type, 8); b.SignedInt(step, 10);
                    left -= step;
                }
            b.Flag(false);
            if (stream.GuiMode == TribesClientStream.CommandGuiMode) { b.Int(0, 8); b.Flag(false); }
            else if (stream.GuiMode == TribesClientStream.PlayGuiMode) { b.Flag(false); b.Flag(false); }
            b.Flag(false); // no ghosts
            return b;
        }

        // Packed for the browser: u32 count, then per mission u32 start ms, u32 length, the recording.
        public static byte[] Pack(byte[] bytes, IReadOnlyList<uint> missionMs)
        {
            var o = new MemoryStream();
            var w = new BinaryWriter(o);
            var maps = ByMission(bytes, missionMs);
            w.Write(maps.Count);
            foreach (var (start, data) in maps) { w.Write(start); w.Write(data.Length); w.Write(data); }
            return o.ToArray();
        }

        static byte[] Mission(byte[] bytes, TribesRecording rec, Layout[] layouts, int s, int e, int from, int to,
            int connectEnd, HashSet<TribesGhost> kept, Func<TribesGhost, bool> keep,
            int mission = -1, uint startMs = 0, HashSet<(int, int)> passing = null, byte[] control = null)
        {
            // A clip (passing set) starts inside the mission that began with packet `mission`; a map's file at its start.
            bool clip = passing != null;
            if (!clip) { mission = s; startMs = rec.Packets[s].TimeMs; }
            var o = new MemoryStream();
            var w = new BinaryWriter(o);
            w.Write(bytes, 0, rec.HeaderLength);

            // Player events of a connection that left before the mission are dropped, so the roster starts as it was.
            // A PlayerAdd for a present id is a rename and keeps its connection. Events for an absent id (the score
            // heading) stay.
            var connection = new Dictionary<int, (int, int)>();
            var connectionOf = new Dictionary<(int, int), (int, int)>();
            for (int i = 0; i < s; i++)
                for (int j = 0; j < layouts[i].Events.Count; j++)
                {
                    var ev = layouts[i].Events[j];
                    int id = PlayerOf(rec.Packets[i].Data, ev);
                    if (id < 0) continue;
                    if (ev.Tag == 1099 && !connection.ContainsKey(id)) connection[id] = (i, j);
                    if (connection.TryGetValue(id, out var c)) connectionOf[(i, j)] = c;
                    if (ev.Tag == 1100) connection.Remove(id);
                }
            var present = new HashSet<(int, int)>(connection.Values);

            bool Wanted(Item it) => it.I >= mission
                ? !Passing.Contains(it.Ev.Tag) && !passing.Contains((it.I, it.J)) && (!connectionOf.TryGetValue((it.I, it.J), out var now) || present.Contains(now))
                : Lasting.Contains(it.Ev.Tag) && (!connectionOf.TryGetValue((it.I, it.J), out var c) || present.Contains(c))
                || it.Ev.Tag == RemoteCall && it.I <= connectEnd;

            // The earlier packets, cut down to the lasting events and ghosts, at time 0. Ordered events are
            // delivered as the client does: in sequence, holding one that arrives early until the gap fills, a resent
            // one ignored. The kept ones get consecutive numbers. One still held at the map change stays where it
            // arrived, numbered to keep its gap, since the mission's own packets fill that gap.
            int origNext = -1, newNext = -1;
            var pending = new Dictionary<int, Item>();
            var prefix = new List<List<Item>>();
            for (int i = 0; i < s; i++)
            {
                var items = new List<Item>();
                prefix.Add(items);
                for (int j = 0; j < layouts[i].Events.Count; j++)
                {
                    var it = new Item { Src = rec.Packets[i].Data, Ev = layouts[i].Events[j], I = i, J = j };
                    if (!it.Ev.Ordered) { if (Wanted(it)) items.Add(it); continue; }
                    if (origNext < 0) origNext = newNext = it.Ev.Seq;
                    // The server sends up to 126 events past the next one due (a lost packet can hold 64 and more); only
                    // the one just delivered is a resent one.
                    if (((it.Ev.Seq - origNext) & 0x7f) == 127 || pending.ContainsKey(it.Ev.Seq)) continue;
                    it.Seq = -2;
                    items.Add(it);
                    pending[it.Ev.Seq] = it;
                    while (pending.Remove(origNext, out var d))
                    {
                        origNext = (origNext + 1) & 0x7f;
                        d.Drop = true;
                        if (!Wanted(d)) continue;
                        if (d.I == i) d.Drop = false;
                        else items.Add(d = new Item { Src = d.Src, Ev = d.Ev, I = d.I, J = d.J });
                        d.Seq = newNext;
                        newNext = (newNext + 1) & 0x7f;
                    }
                }
            }
            int shift = origNext < 0 ? 0 : (origNext - newNext) & 0x7f;
            foreach (var it in pending.Values) it.Seq = (it.Ev.Seq - shift) & 0x7f;

            for (int i = 0; i < s; i++)
            {
                var L = layouts[i];
                byte[] src = rec.Packets[i].Data;
                var events = prefix[i].FindAll(it => !it.Drop);
                var ghosts = L.GhostList.FindAll(g => kept.Contains(g.Ghost));
                // No ghost-always done here: the client would finish loading a mission whose world was left out.
                // The mission's own one comes after its reset.
                bool done = i >= mission && L.DoneFlag >= 0 && Bit(src, L.DoneFlag);
                if (events.Count == 0 && ghosts.Count == 0 && !done) continue;

                var b = new TribesBitWriter();
                Copy(b, src, 0, L.EventsFlag); // rate updates
                b.Flag(events.Count > 0);
                if (events.Count > 0)
                {
                    foreach (var it in events)
                    {
                        b.Flag(true);
                        if (it.Seq >= 0) { b.Flag(true); b.Flag(false); b.Flag(true); b.Int(it.Seq, 7); }
                        else Copy(b, it.Src, it.Ev.Header, it.Ev.Body);
                        Copy(b, it.Src, it.Ev.Body, it.Ev.End);
                    }
                    b.Flag(false);
                }
                b.Flag(false); // no control
                WriteGhosts(b, src, L, ghosts, done);
                Record(w, 0, b.ToArray());
            }

            if (control != null) Record(w, 0, control);

            // Moves are numbered from the recording's start and the server acks that number: shift every ack by the
            // moves dropped. One still acking a dropped move reads as none acked yet (-1).
            int dropMoves = 0;
            foreach (var r in rec.Records)
                if (r.Offset < from && bytes[r.Offset + 4] == 1 && bytes[r.Offset + 5] == 1) dropMoves++;

            int p = s;
            bool sensed = false;
            foreach (var r in rec.Records)
            {
                if (r.Offset < from || r.Offset >= to) continue;
                uint time = BitConverter.ToUInt32(bytes, r.Offset);
                time = time > startMs ? time - startMs : 0;
                if (bytes[r.Offset + 4] != 0xff)
                {
                    Record(w, time, bytes.AsSpan(r.Offset + 4, r.End - r.Offset - 4).ToArray(), raw: true);
                    continue;
                }
                while (rec.Packets[p].Offset != r.Offset) p++;
                var L = layouts[p];
                byte[] src = (byte[])rec.Packets[p].Data.Clone();
                foreach (var ev in L.Events)
                    if (ev.SeqAt >= 0) SetBits(src, ev.SeqAt, (uint)((ev.Seq - shift) & 0x7f), 7);
                if (L.Ack >= 0)
                {
                    int ack = (int)Bits(src, L.Ack, 32);
                    if (ack >= 0) SetBits(src, L.Ack, (uint)Math.Max(ack - dropMoves, -1), 32);
                }
                var ghosts = L.GhostList.FindAll(g => keep(g.Ghost));
                // Whom the team's sensors see comes as changes, from none seen: the first to come brings the whole list.
                bool list = !sensed && L.Sensed >= 0;
                if (list || ghosts.Count < L.GhostList.Count)
                {
                    var b = new TribesBitWriter();
                    if (list)
                    {
                        sensed = true;
                        Copy(b, src, 0, L.Sensed);
                        for (int i = 0; i < L.SensedNow.Length; i++)
                            if (L.SensedNow[i] != 0) { b.Flag(true); b.Int(i, 3); b.UInt(L.SensedNow[i], 32); }
                        b.Flag(false);
                        Copy(b, src, L.SensedEnd, L.Ghosts);
                    }
                    else Copy(b, src, 0, L.Ghosts);
                    WriteGhosts(b, src, L, ghosts, L.DoneFlag >= 0 && Bit(src, L.DoneFlag));
                    src = b.ToArray();
                }
                Record(w, time, src);
            }
            w.Write(0xffffffffu);
            return o.ToArray();
        }

        // An event to copy. Seq: -1 keeps its own header, -2 is held for an earlier event, else its new number.
        sealed class Item { public byte[] Src; public Layout.EventSpan Ev; public int I, J, Seq = -1; public bool Drop; }

        static void WriteGhosts(TribesBitWriter b, byte[] src, Layout L, List<Layout.GhostSpan> ghosts, bool done)
        {
            if (ghosts.Count == 0 && !done) { b.Flag(false); return; }
            b.Flag(true);
            b.Flag(L.GhostAlways);
            b.Int(L.IdBits - 3, 3);
            foreach (var g in ghosts) { b.Flag(true); Copy(b, src, g.Start, g.End); }
            b.Flag(false);
            if (L.GhostAlways) b.Flag(done);
        }

        // The first mission: the recording up to the next map's reset. Stock playback stops at the end.
        static byte[] Slice(byte[] bytes, TribesRecording rec, int to)
        {
            int end = rec.HeaderLength;
            foreach (var r in rec.Records) if (r.Offset < to) end = r.End;
            var o = new byte[end + 4];
            Array.Copy(bytes, o, end);
            BitConverter.GetBytes(0xffffffffu).CopyTo(o, end);
            return o;
        }

        static void Record(BinaryWriter w, uint time, byte[] data, bool raw = false)
        {
            w.Write(time);
            if (raw) { w.Write(data); return; }
            w.Write((byte)0xff);
            w.Write((ushort)data.Length);
            w.Write(data);
        }

        // The client id a roster event is about, or -1: PlayerAdd's u32 id, else a 7-bit slot after 2048.
        static int PlayerOf(byte[] d, Layout.EventSpan ev)
        {
            int body = ev.Body + 7;
            switch (ev.Tag)
            {
                case 1099: return (int)Bits(d, body, 32);
                case 1100: case 1106: case 1110: case 1122: return 2048 + (int)Bits(d, body, 7);
                case 1101: return Bit(d, body) ? -1 : 2048 + (int)Bits(d, body + 1, 7);
                default: return -1;
            }
        }

        static bool Bit(byte[] d, int at) => (d[at >> 3] & (1 << (at & 7))) != 0;

        static uint Bits(byte[] d, int at, int count)
        {
            uint v = 0;
            for (int i = 0; i < count; i++) if (Bit(d, at + i)) v |= 1u << i;
            return v;
        }

        static void SetBits(byte[] d, int at, uint value, int count)
        {
            for (int i = 0; i < count; i++)
            {
                int p = at + i;
                if (((value >> i) & 1) != 0) d[p >> 3] |= (byte)(1 << (p & 7));
                else d[p >> 3] &= (byte)~(1 << (p & 7));
            }
        }

        static void Copy(TribesBitWriter b, byte[] src, int from, int to)
        {
            for (int i = from; i < to; i++) b.Flag(Bit(src, i));
        }
    }
}
