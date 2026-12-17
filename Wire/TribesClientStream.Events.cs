// Read server events in transmission order.
using System;

namespace ArenaPrototype.MapCompatibility.Tribes.Wire
{
    public sealed partial class TribesClientStream
    {
        void Event(int tag, string name, EventReader read) => events.Add(tag, (name, read));

        void RegisterEvents()
        {
            Event(1025, "SimMessage", r =>
            {
                ReadEventTarget(r);
                if (r.Flag()) r.Int(1);
                else if (r.Flag()) r.Int(4);
                else if (r.Flag()) r.Int(8);
                else if (r.Flag()) r.Int(16);
                else r.UInt(32);
            });
            Event(1032, "RemoteCall", r =>
            {
                int argc = r.Int(5);
                var call = new string[argc];
                for (int i = 0; i < argc; i++) call[i] = r.String();
                Trace?.Invoke($"    call {string.Join(" | ", call)}");
                RemoteCallReceived?.Invoke(call);
            });
            Event(1035, "SimAction", r => ReadEventTarget(r));
            Event(1039, "SfxSound", r =>
            {
                ReadEventTarget(r);
                r.Int(2);
                string wav = r.String();
                r.UInt(32);
                if (r.Flag()) { r.UInt(24); r.UInt(24); r.UInt(24); }
                if (!string.IsNullOrWhiteSpace(wav))
                {
                    var s = Sound("SfxSound", -1);
                    s.Name = wav;
                    SoundReceived?.Invoke(s);
                }
            });
            Event(1059, "SoundSequence", r =>
            {
                ReadEventTarget(r);
                r.UInt(32);
                r.Int(6);
                if (r.Flag()) for (int i = 0; i < 52; i++) r.Int(8);
            });
            Event(1061, "SimPath", r =>
            {
                ReadEventTarget(r);
                int id = (int)r.UInt(32);
                if (!r.Flag()) { paths.Remove(id); return; }
                r.Flag();
                int count = (int)r.UInt(32);
                if (count < 0 || count > 256) throw new TribesDecodeException("path waypoint count " + count, r.Position);
                var path = new float[count * 12];
                for (int i = 0; i < path.Length; i++) path[i] = r.F32Raw();
                paths[id] = path;
                foreach (var g in Ghosts) if (g?.Class == "Moveable" && g.Path == id) PlaceMoveable(g);
            });
            Event(1104, "MissionReset", r => { MissionResets++; GhostAlwaysDone = false; Objectives.Clear(); ObjectivesVersion++; Array.Clear(CommandTargets, 0, CommandTargets.Length); CommandTargetsVersion++; foreach (var t in Teams.Values) { t.Score = 0; t.ScoreText = ""; } });
            Event(1099, "PlayerAdd", r =>
            {
                uint id = r.UInt(32);
                if (!IsPlayerId(id)) throw new TribesDecodeException($"player id {id} outside roster", r.Position);
                r.Flag();
                var p = new TribesPlayerInfo { Name = r.String(), Skin = r.String(), Voice = r.String() };
                r.Int(1);
                r.UInt(32);
                if (r.Flag()) p.Team = r.Int(TeamIdSize);
                p.Connection = Players.TryGetValue((int)id, out var was) ? was.Connection : ++connections;
                Players[(int)id] = p;
                RosterVersion++;
            });
            Event(1100, "PlayerRemove", r => { Players.Remove(PlayerSlot(r)); RosterVersion++; });
            // A team's score is its text's column under the heading's "Score": Team::setScore's number is only the
            // sort key (LT servers send a fixed 9 and 8). Without such a column, the number.
            int? ScoreColumn(string text)
            {
                int col = Array.FindIndex(TeamScoreHeading.Split('\t'), h => h.Contains("Score", StringComparison.OrdinalIgnoreCase));
                var cols = text.Split('\t');
                return col > 0 && col < cols.Length && int.TryParse(cols[col], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int v) ? v : null;
            }
            Event(1101, "DeltaScore", r =>
            {
                bool team = r.Flag();
                int id = team ? r.Int(TeamIdSize + 1) - 1 : PlayerSlot(r);
                int score = (int)r.UInt(32);
                string text = r.String();
                Trace?.Invoke($"    team={team} id={id} value={score} text={text.Replace("\t", "\\t")}");
                // Team -1 is setTeamScoreHeading's column heading, not a team.
                if (team && id < 0) TeamScoreHeading = text;
                else if (team && Teams.TryGetValue(id, out var t)) { t.Score = ScoreColumn(text) ?? score; t.ScoreText = text; }
                else if (Players.TryGetValue(id, out var p)) { p.Score = score; p.ScoreText = text; }
                else if (id == FirstPlayerId) ClientScoreHeading = text;
                RosterVersion++;
            });
            Event(1103, "TeamAdd", r =>
            {
                int energy = (int)r.UInt(32), id = (int)r.UInt(32);
                var t = Team(id);
                t.Energy = energy; t.Name = r.String(); t.Skin = r.String();
                RosterVersion++;
            });
            Event(1106, "PlayerTeamChange", r =>
            {
                int id = PlayerSlot(r), team = r.Int(4) - 1;
                if (Players.TryGetValue(id, out var p)) p.Team = team;
                RosterVersion++;
            });
            Event(1107, "PlayerSay", r =>
            {
                int from = r.Int(12), type = r.Int(5);
                string text = r.String();
                MessageReceived?.Invoke($"{from}/{type}: {text}");
            });
            Event(1109, "PlayerCommand", r =>
            {
                r.Int(10); r.Int(2);
                if (!r.Flag() && r.Flag())
                {
                    r.Int(10); r.Int(6);
                    if (r.Flag()) r.Int(8);
                    r.Int(10); r.Int(10);
                }
                if (r.Flag() && r.Flag()) r.String();
            });
            Event(1110, "SelectCommander", r =>
            {
                PlayerSlot(r);
                if (r.Flag()) PlayerSlot(r);
            });
            Event(1112, "DataBlock", r =>
            {
                int group = r.Int(6);
                int bits = WideDataBlockHeader ? 32 : 8;
                uint size = r.UInt(bits), block = r.UInt(bits);
                if (!IsSupportedDataBlockHeader(size, block))
                    throw new TribesDecodeException($"datablock {group}/{block} outside supported group size {size}", r.Position);
                Trace?.Invoke($"DBH group={group} size={size} block={block}");
                if (!IsDataBlockMarker(block))
                {
                    ReadDataBlock(r, group, (int)block);
                    DataBlocks++;
                }
                GroupCounts[group] = (int)size;
                bool lastBlock = size == 0 ? block == uint.MaxValue : block == size - 1;
                if (group == LastDataGroup && (lastBlock || block == byte.MaxValue)) DataBlocksFinished = true;
            });
            Event(1113, "TeamObjective", r =>
            {
                uint line = r.UInt(32);
                if (!Objectives.ContainsKey(line) && Objectives.Count >= MaxObjectiveLines)
                    throw new TribesDecodeException("too many objective lines " + Objectives.Count, r.Position);
                Objectives[line] = r.String(); ObjectivesVersion++;
            });
            Event(1116, "LocSound", r =>
            {
                var s = Sound("LocSound", BlockId(r, SoundGroup));
                if (r.Flag())
                {
                    s.DX = r.SignedUnitFloat(8); s.DY = r.SignedUnitFloat(8);
                    s.DZ = (float)Math.Sqrt(Math.Max(0.0, 1.0 - s.DX * s.DX - s.DY * s.DY));
                    if (r.Flag()) s.DZ = -s.DZ;
                    s.DistanceFraction = r.UnitFloat(9);
                }
                SoundReceived?.Invoke(s);
            });
            Event(1117, "TargetName", r => { int key = r.Int(7); targetNames[key] = r.String(); });
            Event(1119, "Voice", r =>
            {
                var s = Sound("Voice", -1);
                s.Player = PlayerSlot(r); s.Name = r.String();
                SoundReceived?.Invoke(s);
            });
            Event(1120, "Sound", r =>
            {
                int ghost = r.Int(10), channel = r.Int(2);
                var s = Sound("Sound", BlockId(r, SoundGroup));
                s.Ghost = ghost; s.Channel = channel;
                SoundReceived?.Invoke(s);
            });
            Event(1121, "PingPL", r =>
            {
                int count = r.Int(7);
                while (count-- > 0)
                {
                    int id = PlayerSlot(r), ping = r.Int(8) << 2;
                    float loss = r.UnitFloat(6);
                    if (Players.TryGetValue(id, out var p)) { p.PingMs = ping; p.PacketLoss = loss; }
                }
                RosterVersion++;
            });
            Event(1122, "PlayerSkin", r =>
            {
                int id = PlayerSlot(r);
                string skin = r.String();
                if (Players.TryGetValue(id, out var p)) p.Skin = skin;
                RosterVersion++;
            });
        }

        static void ReadEventTarget(TribesBitReader r)
        {
            if (r.Flag() || r.Flag()) r.Int(10); else r.UInt(32);
        }

        static int PlayerSlot(TribesBitReader r) => r.Int(PlayerSlotBits) + FirstPlayerId;

        TribesTeamInfo Team(int id)
        {
            if (Teams.TryGetValue(id, out var t)) return t;
            if (Teams.Count >= MaxTeams) throw new TribesDecodeException("too many teams " + Teams.Count, 0);
            return Teams[id] = new TribesTeamInfo();
        }

        TribesSound Sound(string kind, int block) => new TribesSound
        {
            Kind = kind, Block = block, Name = block >= 0 && SoundNames.TryGetValue(block, out var n) ? n : null,
            Ghost = -1, Channel = -1, Player = -1,
        };

        public readonly System.Collections.Generic.Dictionary<int, string> SoundNames = new System.Collections.Generic.Dictionary<int, string>();

        const int TeamIdSize = 3, SoundGroup = 1, LastDataGroup = 30;
        const int MaxTeams = 64, MaxObjectiveLines = 64;
        const int FirstPlayerId = 2048, PlayerSlotBits = 7;

        public static bool IsPlayerId(uint id) => id >= FirstPlayerId && id < FirstPlayerId + (1 << PlayerSlotBits);

        static bool IsDataBlockMarker(uint block) => block == byte.MaxValue || block == uint.MaxValue;

        public static bool IsSupportedDataBlockHeader(uint size, uint block) =>
            size < int.MaxValue && (IsDataBlockMarker(block) || block < size);
    }
}
