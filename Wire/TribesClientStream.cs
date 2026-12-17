// Keep the last known state of each object that the server sent to the client.
using System;
using System.Collections.Generic;

namespace ArenaPrototype.MapCompatibility.Tribes.Wire
{
    public sealed class TribesGhost
    {
        public int Index, Tag, Updates;
        public string Class;
        public int Team = -1, DataGroup = -1, DataBlock = -1, SensorKey = -1;
        public int ControlClient = -1, OwnerClient = -1;
        public int LightCount = -1;
        public bool HasPosition;
        public float X, Y, Z;
        public float RotX, RotY, RotZ;
        public float VX, VY, VZ;   // Item/Mine velocity (zero at rest)
        public bool AtRest, Collides; // Item: stops what hits it
        public string Name;

        public TribesSkyData Sky;
        public TribesPlanetData Planet;

        public readonly TribesThread[] Threads = new TribesThread[3];
        public int DamageState;
        public float DamageLevel;
        public int PoseVersion;
        // Turret: fire count, state, fire-sound flag. Moveable (door, elevator): state, blocked.
        public int FireCount = -1, MachineState = -1, CrashCount;
        public bool FireSound, Blocked;
        // Turret: where it points (0 to 1 of its turn), and whether its last update moved it.
        public float TurretRot, TurretElev;
        public bool TurretSteered; // TurretElev is in radians, up from level
        public bool Turning;
        public int TurretUpdates;
        // Moveable: its path, the waypoint it left and for how many seconds it has been under way. Fade: 1 out, 2 in.
        public int Path = -1, Waypoint, Fade;
        public float PathTime;
        // Snowfall: 1 snow, 2 rain; share of the engine's drop count, wind (its z is the fall), drawing switched off.
        public int Precipitation;
        public float Intensity;
        public (float X, float Y, float Z) Wind;
        public bool WeatherOff;

        public TribesPlayerState Player;
        public TribesProjectileState Projectile;

        public void SetPosition(float x, float y, float z) { X = x; Y = y; Z = z; HasPosition = true; }
        public void SetRotation(float x, float y, float z) { RotX = x; RotY = y; RotZ = z; }
    }

    public sealed class TribesCommandTarget
    {
        public int X, Y, Team, Kind, Extra, DataGroup, DataBlock;

        public (float X, float Y) Position(float areaX, float areaY, float width, float height) =>
            (areaX + width * (.5f + (X - 1022.5f) / 1024f), areaY + height * (.5f + (Y - 1022.5f) / 1024f));
    }

    public sealed class TribesProjectileState
    {
        public float VX, VY, VZ;
        public int ElapsedMs;
        public bool Exploded, ExplodedHere, HasExplodePosition;
        public float EX, EY, EZ, NX, NY = 0, NZ = 1;
        public int ExplodeMs = -1, ExplosionBlock = -1;
        public bool HasEnd, Hit;
        public float EndX, EndY, EndZ;
        public int Shooter = -1, Target = -1;
        public float OX, OY, OZ;
        public int Version;
    }

    public struct TribesThread
    {
        public bool Active;
        public int Sequence, State;
        public bool Forward, AtEnd;
        public override string ToString() => Active ? $"seq{Sequence}/st{State}{(Forward ? "/fwd" : "")}{(AtEnd ? "/end" : "")}" : "-";
    }

    public sealed class TribesPlayerState
    {
        public float Pitch;
        public float Speed, VX, VY, VZ;
        public float EnergyFraction;
        public float Damage;
        public float RechargeRate;
        public bool Contact, Crouching, Pda, Dead, BlownUp;
        public bool Jetting;
        public int DeathAnimation = -1, Animation = -1;
        public int AnimationVersion;
        public int MountGhost = -1, MountPoint = -1;
        public readonly TribesItemImage[] Images = new TribesItemImage[8];
        public int Version, ImageVersion;
        public int MoveVersion;         // position updates received
        public bool NoInterp;           // the last one asked not to be interpolated to (a teleport)

        public TribesPlayerState()
        {
            for (int i = 0; i < Images.Length; i++) Images[i] = new TribesItemImage { Type = -1, Team = -1 };
        }
    }

    public struct TribesItemImage
    {
        public int Type, Team, FireCount;
        public bool Trigger, Ammo, Firing;
        public override string ToString() => Type < 0 ? "-" : $"item{Type}{(Team >= 0 ? "/t" + Team : "")}{(Trigger ? "/trig" : "")}{(Ammo ? "/ammo" : "")}/f{FireCount}{(Firing ? "/firing" : "")}";
    }

    public sealed class TribesItemData
    {
        public string Description, Kind;
        public int Image = -1;
    }

    public sealed class TribesPlayerInfo
    {
        public string Name, Skin, Voice, ScoreText = "";
        public int Team = -1, Score, PingMs;
        public float PacketLoss;
        // Numbers each PlayerAdd for an id not already in the roster: a new connection, even when a PlayerRemove and
        // a PlayerAdd for the same id arrive in one packet. A PlayerAdd for a present id (a rename) keeps it.
        public int Connection;
    }

    public sealed class TribesTeamInfo
    {
        public string Name, Skin, ScoreText = "";
        public int Energy, Score;
    }

    public struct TribesSound
    {
        public string Kind;
        public int Block;
        public string Name;
        public int Ghost, Channel, Player;
        public float DX, DY, DZ, DistanceFraction;
    }

    public sealed class TribesSkyData
    {
        public string Dml;
        public float[] SkyColor = new float[3], HazeColor = new float[3];
        public float Feature, Size;
        public readonly int[] Textures = new int[16];
    }

    public sealed class TribesPlanetData
    {
        public string File;
        public float Azimuth, Incidence, Size, Distance;
        public bool Shadows, Flare;
        public float[] Intensity = new float[3], Ambient = new float[3];
    }

    public sealed class TribesArmorData
    {
        public string Shape;
        public float MaxEnergy, MinDamageSpeed, JetEnergyDrain, MaxForwardSpeed, MaxBackwardSpeed, MaxSideSpeed,
            JetSideForceFactor, GroundForce, GroundTraction, MaxJetForwardVelocity, JumpSurfaceMinDot,
            JumpImpulse, Mass, Drag, JetForce, BoxWidth, BoxDepth, BoxNormalHeight, BoxCrouchHeight;
        public bool CanCrouch;
        public int Explosion = -1;   // ShapeBase explosion, used when the player is blown up
        public int JetSound = -1;    // jetpack thrust loop sound block
        public readonly int[] FootSoundsL = new int[15], FootSoundsR = new int[15]; // footstep sound blocks by surface type
        public readonly int[] AnimSounds = new int[51];   // animData sound block per animation (-1 none); die anims carry the death cry

        public static float Recover(float unit, int bits, float scale = 1f)
        {
            double max = (1L << bits) - 1, u = Math.Round(unit * max);
            double lo = u / max * scale, hi = (u + 1) / max * scale;
            for (int places = 0; places <= 6; places++)
            {
                double step = Math.Pow(10, -places), candidate = Math.Ceiling(lo / step - 1e-9) * step;
                if (candidate <= hi + 1e-9) return (float)candidate;
            }
            return (float)lo;
        }
    }

    public sealed class TribesPlayerControl
    {
        public float Yaw, Pitch, Energy, Traction;
        public bool HasPosition, Contact, Jetting, Crouching;
        public float X, Y, Z, VX, VY, VZ;
        public int JumpAge, Sensor; // Sensor: control state bits, 1 pinged, 2 jammed
    }

    public sealed class TribesObserverControl
    {
        public int Mode = -1, OrbitGhost = -1, Version;
        public float X, Y, Z, RotX, RotY, RotZ, MinDistance, MaxDistance, Distance;
        public bool HasPosition;
    }

    public sealed class TribesVehicleControl
    {
        public float X, Y, Z, RotX, RotY, RotZ;
        public float Speed, Energy, Damage, Lift, Lateral;
        public bool HasPosition, Landed;
        public int Version, Sensor;
    }

    public sealed partial class TribesClientStream
    {
        public const int MaxGhosts = 1024;

        public readonly TribesGhost[] Ghosts = new TribesGhost[MaxGhosts];
        public readonly int[] GroupCounts = new int[64];
        public readonly Dictionary<string, int> EventCounts = new Dictionary<string, int>();
        public readonly Dictionary<string, int> GhostCounts = new Dictionary<string, int>();
        public event Action<string[]> RemoteCallReceived;
        public event Action<string> MessageReceived;
        public readonly Dictionary<int, TribesPlayerInfo> Players = new Dictionary<int, TribesPlayerInfo>();
        public readonly Dictionary<int, TribesTeamInfo> Teams = new Dictionary<int, TribesTeamInfo>();
        public string ClientScoreHeading = "", TeamScoreHeading = "";
        public int RosterVersion;
        int connections;
        public event Action<TribesSound> SoundReceived;

        public readonly int[] Inventory = new int[256];
        public int InventoryVersion;
        public readonly uint[] Shopping = new uint[16], Buying = new uint[16];
        public int ShopVersion;
        public bool Shops(int type) => type is >= 0 and < 512 && (Shopping[type >> 5] & (1u << (type & 31))) != 0;
        public bool MayBuy(int type) => type is >= 0 and < 512 && (Buying[type >> 5] & (1u << (type & 31))) != 0;

        public int GuiMode, ControlGhost = -1, LastMoveAck = -1;
        public float DamageFlash;
        public bool ScoresVisible;
        public readonly TribesCommandTarget[] CommandTargets = new TribesCommandTarget[256];
        public int CommandTargetsVersion;
        public TribesPlayerControl PlayerControl;
        public TribesObserverControl ObserverControl;
        public TribesVehicleControl VehicleControl;
        public readonly Dictionary<int, TribesArmorData> Armors = new Dictionary<int, TribesArmorData>();
        public int Packets, DataBlocks;
        public bool DataBlocksFinished, GhostAlwaysDone;
        public readonly SortedDictionary<uint, string> Objectives = new SortedDictionary<uint, string>();
        public int ObjectivesVersion;
        public int MissionResets;
        // What the recorder's team sees on its sensors or by eye, as the server last said: words 0-3 a bit per client id
        // from 2048 up, words 4-7 one per sensor target. Never cleared, only changed bit by bit, also when the map
        // changes (in recordings of several maps teammates are nearly always seen that way, and seldom from a fresh start).
        public readonly uint[] VisibleList = new uint[8];
        public int UpdateDelay = 100, PacketSize = 200, MaxUpdateDelay = -1, MaxPacketSize = -1;

        delegate void EventReader(TribesBitReader r);
        delegate void GhostReader(Fields f, TribesGhost g);
        readonly Dictionary<int, (string Name, EventReader Read)> events = new Dictionary<int, (string, EventReader)>();
        readonly Dictionary<int, (string Name, GhostReader Read)> ghostClasses = new Dictionary<int, (string, GhostReader)>();
        readonly Dictionary<int, Action<Fields>> controlReaders = new Dictionary<int, Action<Fields>>();

        public readonly bool WideDataBlockHeader;
        public readonly int VersionMinor;

        public TribesClientStream(bool wideDataBlockHeader = false) : this(wideDataBlockHeader ? 1 : 0) { }

        public TribesClientStream(int versionMinor)
        {
            VersionMinor = versionMinor;
            WideDataBlockHeader = versionMinor > 0;
            RegisterEvents();
            RegisterGhosts();
        }

        public static bool IsBareFileName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 255 || name.Contains("..") || name.Trim() != name) return false;
            foreach (char c in name)
                if (c < 32 || c > 126 || "\\/:*?\"<>|".IndexOf(c) >= 0) return false;
            return true;
        }

        public int LiveGhosts
        {
            get { int n = 0; foreach (var g in Ghosts) if (g != null) n++; return n; }
        }

        static void Count(Dictionary<string, int> counts, string key)
        {
            counts.TryGetValue(key, out int n);
            counts[key] = n + 1;
        }

        // Where the parts of the next packet sit, for rewriting it (RecordingCut). Filled only when set.
        public sealed class PacketLayout
        {
            public struct EventSpan { public int Header, Body, End, Tag, Seq, SeqAt; public bool Ordered; }
            public struct GhostSpan { public int Start, End; public bool Create; public TribesGhost Ghost; }
            public int EventsFlag, Control, ControlObject = -1, Ack = -1, Ghosts, End, IdBits, DoneFlag = -1, Sensed = -1, SensedEnd;
            public uint[] SensedNow; // VisibleList after the packet
            public bool GhostAlways;
            public readonly List<EventSpan> Events = new List<EventSpan>();
            public readonly List<GhostSpan> GhostList = new List<GhostSpan>();
        }
        public PacketLayout Layout;

        public void ReadPacket(byte[] data, int offset = 0, int length = -1)
        {
            var r = new TribesBitReader(data, offset, length);
            ReadPacketEvents(r, false);
            if (Layout != null) Layout.Control = r.Position;
            if (r.Flag()) ReadControl(r);
            if (Layout != null) Layout.Ghosts = r.Position;
            if (r.Flag()) ReadGhosts(r);
            if (Layout != null) Layout.End = r.Position;
            if (r.Remaining >= 8) throw new TribesDecodeException($"{r.Remaining} bits left after the last stream client", r.Position);
            Packets++;
        }

        // Read independent messages at the start of this packet. Stop at the first event that needs world state.
        public void ReadMessagePrefix(byte[] data) => ReadPacketEvents(new TribesBitReader(data), true);

        void ReadPacketEvents(TribesBitReader r, bool messagesOnly)
        {
            if (r.Flag()) { UpdateDelay = r.Int(10); PacketSize = r.Int(10); }
            if (r.Flag()) { MaxUpdateDelay = r.Int(10); MaxPacketSize = r.Int(10); }
            if (Layout != null) Layout.EventsFlag = r.Position;
            if (!r.Flag()) return;
            int prevSeq = -4;
            while (r.Flag())
            {
                int header = r.Position, seqAt = -1;
                bool ordered = false;
                if (r.Flag())
                {
                    if (r.Flag()) { prevSeq = (prevSeq + 1) & 0x7f; ordered = true; }
                    else if (r.Flag()) { seqAt = r.Position; prevSeq = r.Int(7); ordered = true; }
                    else prevSeq = -2;
                }
                int at = r.Position;
                int tag = r.Int(7) + 1024;
                if (messagesOnly && tag != 1032 && tag != 1107) return;
                if (!events.TryGetValue(tag, out var ev)) throw new TribesDecodeException("unknown event class " + tag, at);
                Trace?.Invoke($"EV {ev.Name} seq={prevSeq} @{at}");
                ev.Read(r);
                Layout?.Events.Add(new PacketLayout.EventSpan { Header = header, Body = at, End = r.Position, Tag = tag, Seq = prevSeq, SeqAt = seqAt, Ordered = ordered });
                Count(EventCounts, ev.Name);
            }
        }

        void ReadGhosts(TribesBitReader r)
        {
            bool ghostAlways = r.Flag();
            int idBits = r.Int(3) + 3;
            Trace?.Invoke($"GHOSTS always={ghostAlways} idBits={idBits} @{r.Position}");
            if (Layout != null) { Layout.GhostAlways = ghostAlways; Layout.IdBits = idBits; }
            while (r.Flag())
            {
                int entry = r.Position;
                int index = r.Int(idBits);
                if (r.Flag())
                {
                    if (Ghosts[index] == null) throw new TribesDecodeException("delete of unknown ghost " + index, r.Position);
                    Layout?.GhostList.Add(new PacketLayout.GhostSpan { Start = entry, End = r.Position, Ghost = Ghosts[index] });
                    Ghosts[index] = null;
                    continue;
                }
                var g = Ghosts[index];
                bool create = g == null;
                if (create)
                {
                    if (ghostAlways) r.UInt(32);
                    int at = r.Position;
                    int tag = r.Int(10);
                    if (!ghostClasses.TryGetValue(tag, out var created)) throw new TribesDecodeException("unknown ghost class " + tag, at);
                    g = new TribesGhost { Index = index, Tag = tag, Class = created.Name };
                    Ghosts[index] = g;
                }
                int start = r.Position;
                var f = new Fields(r, this, Trace != null);
                try { ghostClasses[g.Tag].Read(f, g); }
                catch (TribesDecodeException)
                {
                    Trace?.Invoke($"GH {index} {g.Class} @{start} PARTIAL{f}");
                    throw;
                }
                Trace?.Invoke($"GH {index} {g.Class} @{start} bits={r.Position - start}{f}");
                g.Updates++;
                Layout?.GhostList.Add(new PacketLayout.GhostSpan { Start = entry, End = r.Position, Create = create, Ghost = g });
                Count(GhostCounts, g.Class);
            }
            if (ghostAlways && Layout != null) Layout.DoneFlag = r.Position;
            if (ghostAlways && r.Flag()) GhostAlwaysDone = true;
        }

        void ReadControl(TribesBitReader r)
        {
            if (VersionMinor >= 2) r.UInt(27);
            GuiMode = r.Int(3);
            ScoresVisible = r.Flag();
            if (Layout != null) Layout.Ack = r.Position;
            LastMoveAck = (int)r.UInt(32);
            Trace?.Invoke($"PSC mode={GuiMode} ack={LastMoveAck} @{r.Position}");
            if (!r.Flag()) { ControlGhost = -1; return; }
            DamageFlash = r.Int(8) / 255f;
            ControlGhost = r.Int(10);
            if (ControlGhost != 1023)
            {
                var g = Ghosts[ControlGhost];
                if (g == null) throw new TribesDecodeException("control object is unknown ghost " + ControlGhost, r.Position);
                if (controlReaders.TryGetValue(g.Tag, out var read))
                {
                    var f = new Fields(r, this, Trace != null);
                    read(f);
                    Trace?.Invoke($"CONTROL {ControlGhost} {g.Class}{f}");
                }
            }
            if (Layout != null) Layout.ControlObject = r.Position;
            if (GuiMode == InventoryGuiMode)
            {
                while (r.Flag())
                {
                    int word = r.Int(4);
                    if (r.Flag()) Shopping[word] = r.UInt(32);
                    if (r.Flag()) Buying[word] = r.UInt(32);
                    ShopVersion++;
                }
            }
            if (r.Flag()) { Array.Clear(Inventory, 0, Inventory.Length); InventoryVersion++; }
            while (r.Flag()) { int type = r.Int(ItemTypeBits); Inventory[type] += r.SignedInt(10); InventoryVersion++; }
            if (GuiMode == CommandGuiMode)
            {
                int block = r.Int(8);
                while (r.Flag())
                {
                    for (int i = 0; i < 8; i++)
                    {
                        if (r.Flag())
                        {
                            var t = CommandTargets[block] ??= new TribesCommandTarget();
                            t.X = r.Int(11); t.Y = r.Int(11); t.Team = r.Int(3); t.Kind = r.Int(2);
                            if (block < 128) t.Extra = r.Int(3);
                            else t.Extra = (r.Flag() ? 1 : 0) | (r.Flag() ? 2 : 0);
                            t.DataGroup = r.Int(6);
                            t.DataBlock = r.Int(GroupBits(t.DataGroup));
                            CommandTargetsVersion++;
                        }
                        else if (CommandTargets[block] != null)
                        {
                            CommandTargets[block] = null;
                            CommandTargetsVersion++;
                        }
                        block = (block + 1) & 0xff;
                    }
                }
            }
            else if (GuiMode == PlayGuiMode)
            {
                if (r.Flag()) { r.Int(10); r.Int(10); }
                if (Layout != null) Layout.Sensed = r.Position;
                while (r.Flag()) VisibleList[r.Int(3)] ^= r.UInt(32);
                if (Layout != null) { Layout.SensedEnd = r.Position; Layout.SensedNow = (uint[])VisibleList.Clone(); }
            }
        }

        public const int PlayGuiMode = 1, CommandGuiMode = 2, InventoryGuiMode = 4;
        const int ItemTypeBits = 8;

        public int GroupBits(int group)
        {
            uint v = (uint)GroupCounts[group] + 1u;
            int bits = 0;
            while (v != 0) { bits++; v >>= 1; }
            return bits;
        }

        int BlockId(TribesBitReader r, int group)
        {
            int id = r.Int(8) - 1;
            if (id >= GroupCounts[group] && GroupCounts[group] > 0)
                throw new TribesDecodeException($"reference {id} outside datablock group {group} size {GroupCounts[group]}", r.Position);
            return id;
        }
    }
}
