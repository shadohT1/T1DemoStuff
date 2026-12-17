using ArenaPrototype.MapCompatibility.Tribes.Wire;
using System.Text.RegularExpressions;

// Who: the players in a kill, death or midair; the one who killed, died or shot comes first.
record Mark(uint Ms, string Kind, string Text, int MsgType = -1, int Team = -1, bool Pov = false, string[] Who = null);
record Point(uint Ms, float X, float Y, float Z, int Ghost);
record ScenePlayer(int Id, string Name, int Team, string Skin);
record SceneStatic(int Ghost, string Kind, string Name, string Shape, int Team, float X, float Y, float Z, float RotX, float RotY, float RotZ, uint StartMs, uint EndMs,
    // A turret's aim on each change: ms, rotation 0-1 of a turn, elevation 0-1, state (0 closed, 1 closing, 2 opening,
    // 3 open), when it began to open or (with its rotation back at 0) close, when it last fired; then 1 if the elevation
    // is in radians (the recorder steers it, or let go of it and it hasn't aimed since).
    List<double[]> Turret = null,
    // A door's or elevator's place on each change: ms, x, y, z, rotation x, y, z, fade (0 none, 1 out, 2 in), fade start.
    List<double[]> Moves = null,
    // ms, 0 (whole) to 1, 0 enabled, 1 disabled or 2 destroyed: on each change.
    List<double[]> Damage = null,
    bool Solid = true, // false: its datablock or item lets everything through
    string Icon = null, List<SceneTarget> Targets = null); // for the crosshair: its map icon, and what it is, on each change
record SceneTarget(uint Ms, int Team, string Name);
record SceneActor(int Ghost, string Kind, string Class, string Shape, string Skin, int ClientId, int Team, string Name, List<double[]> Samples,
    List<double[]> Damage = null); // a player's: ms, then 0 (whole) to 1 (dead), on each change
record SceneTerrain(string Ted, float OriginX, float OriginY, float VisibleDistance, float HazeDistance);
record SceneSun(float Azimuth, float Incidence, float[] Intensity, float[] Ambient);
// One per mission of a recording that changes map: the scene's terrain, palette, volumes and sky from StartMs on.
record SceneMission(uint StartMs, SceneTerrain Terrain, string Palette, List<string> Volumes, string SkyDml, float[] SkyColor, float[] HazeColor, SceneSun Sun);
record DemoScene(
    List<ScenePlayer> Players,
    List<SceneStatic> Statics,
    List<SceneActor> Actors,
    List<double[]> Controls,
    float[] SkyColor,
    float[] HazeColor,
    float[] Bounds,
    List<string> Volumes,
    string Palette,
    SceneTerrain Terrain,
    string SkyDml,
    SceneSun Sun,
    List<string> WeaponShapes,
    List<string> SoundFiles,
    List<double[]> Sounds,
    List<string> WeaponNames,
    List<float[]> WeaponMounts,
    List<string> PackShapes,
    List<string> PackNames,
    List<float[]> PackMounts,
    List<string> EffectShapes,
    List<double[]> HudSamples,
    List<string> TeamNames,
    List<double[]> TeamScores,
    List<double[]> Explosions,
    float Gravity,
    List<SceneMission> Missions,
    List<double[]> SoundLoops,
    List<double[]> ShapeSounds,
    List<SceneShapeSoundSet> ShapeSoundSets,
    List<double[]> SoundRanges,
    List<int[]> FootSounds,
    List<double[]> Weather, // rain and snow: start ms, end ms, 1 snow or 2 rain, intensity 0-1, wind x, y, z
    List<double[]> Sensed); // ms, then 4 words with a bit per client id from 2048 up: whom the recorder's sensors see
// A shape datablock's named sequence sounds: Files[i] (a SoundFiles index) plays while sequence Sequences[i] runs.
record SceneShapeSoundSet(string Shape, List<string> Sequences, List<int> Files, List<bool> Loops);

record DemoIndex(uint Duration, string Version, int Packets, int Decoded, string Warning, List<Mark> Marks, List<Point> Route, DemoScene Scene, DemoInfo Info)
{
    sealed class MissionScan
    {
        public SceneTerrain Terrain;
        public string Palette, SkyDml;
        public readonly List<string> Volumes = new();
        public float[] Sky, Haze;
        public SceneSun Sun;
    }

    static double R2(double v) => double.IsFinite(v) ? Math.Round(v, 2) : 0;
    static double R3(double v) => double.IsFinite(v) ? Math.Round(v, 3) : 0;
    // Not trimmed at the end: a message may end in a player name with a trailing space ("Sorry Friend ").
    static string StripWave(string text) => Regex.Replace(text, @"\s*~w[A-Za-z0-9_.\-/]+", "").TrimStart();
    static bool Sane(float x, float y, float z) =>
        float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) &&
        Math.Abs(x) < 1e6f && Math.Abs(y) < 1e6f && Math.Abs(z) < 1e6f;
    static float[] ValidColor(float[] c) =>
        c != null && c.Length == 3 && c.All(v => float.IsFinite(v) && v >= 0f && v <= 1f) ? c : null;

    sealed class ActorTrack
    {
        public SceneActor Actor;
        public float LastX, LastY, LastZ, LastYaw, LastPitch;
        public float LastVX, LastVY, LastVZ;
        public float RecvVX, RecvVY, RecvVZ;   // Mine: last velocity the server sent, and when
        public uint RecvMs;
        public long RestSeenMs = -1;            // Mine: when "at rest" arrived ahead of its position
        public uint LastMs;
        public int LastFlags = -1;
        public int LastWeapon = -2;
        public int LastPack = -2;
        public int LastVersion = -1;
        public bool HasSample;
        public bool Carrying;
        public int MoveVersion;                 // Player: the last position update, when it came and its velocity
        public uint MoveMs;
        public float MoveVX, MoveVY, MoveVZ;
    }

    // The recorder's own player while it has control: the positions the server acknowledged, each at the end of the
    // move it acknowledged. The client showed that position then, not when the acknowledgement came back one round
    // trip later (speed between samples against the server's own velocity: 33% median error by arrival, 0.1% by move).
    sealed class OwnRun
    {
        public int Ghost;
        public TribesGhost Player;
        public uint Start, End;
        public int DeadVersion;                 // the last position update seen while it lived
        public bool Closed;
        public readonly HashSet<List<double[]>> Samples = new();    // its scene actors' samples
        public readonly List<(double T, float X, float Y, float Z, float VX, float VY, float VZ)> Path = new();

        public (double X, double Y, double Z) At(double t)
        {
            int lo = 0, hi = Path.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (Path[mid].T <= t) lo = mid + 1; else hi = mid; }
            if (lo == 0 || lo == Path.Count) { var p = Path[lo == 0 ? 0 : lo - 1]; return (p.X, p.Y, p.Z); }
            var a = Path[lo - 1]; var b = Path[lo];
            double s = (b.T - a.T) / 1000, u = (t - a.T) / (b.T - a.T);
            // Further than it could have flown: moved there by the server (a teleporter), all at once.
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            if (Math.Sqrt(dx * dx + dy * dy + dz * dz) > 10 + 120 * s) return (a.X, a.Y, a.Z);
            return (Hermite(a.X, b.X, a.VX, b.VX, s, u), Hermite(a.Y, b.Y, a.VY, b.VY, s, u), Hermite(a.Z, b.Z, a.VZ, b.VZ, s, u));
        }
    }

    // From a to b in s seconds, leaving at va and arriving at vb (m/s); u runs 0 to 1.
    static double Hermite(double a, double b, double va, double vb, double s, double u)
    {
        double u2 = u * u, u3 = u2 * u;
        return (2 * u3 - 3 * u2 + 1) * a + (u3 - 2 * u2 + u) * s * va + (3 * u2 - 2 * u3) * b + (u3 - u2) * s * vb;
    }

    sealed class PlayerAudioTrack
    {
        public readonly int[] FireCounts = new int[8], ImageTypes = new int[8];
        public int WeaponItem = -2;
        public int PrevWeaponImage = -1;
        public bool Trigger;
        public int AnimVersion = -1;
        public bool HasPos, PrevContact;
        public float PrevX, PrevY, PrevZ, PrevVZ;
        public uint PrevMs, LastLandMs, LastStepMs;
        public float StepDist;
        public bool RightFoot;
        public uint ReadyAt;        // when the weapon in hand is drawn or reloaded
        public int LoopItem = -1;   // weapon whose looping fire sound (chaingun, ELF) is playing
        public uint CreatedMs;
        public bool SpawnChecked;
    }

    sealed class TurretTrack
    {
        public TribesGhost Ghost;
        public int FireCount;
        public readonly List<double[]> Samples = new();

        public void Add(TribesGhost g, uint ms)
        {
            // Back in view (another ghost): what happened meanwhile wasn't sent, so it neither fires nor moves now. A
            // turret that is just opening does open, as the game plays it.
            const double long_ago = -1e6;
            bool first = Ghost != g;
            double[] last = first ? null : Samples[^1];
            double since = last?[4] ?? long_ago, shot = last?[5] ?? long_ago;
            int state = g.MachineState;
            if (first) { if (state == 2) since = ms; }
            else
            {
                int was = (int)last[3];
                bool closes = state is 0 or 1 && g.TurretRot == 0, closed = was is 0 or 1 && last[1] == 0;
                if ((state == 2 && was != 2) || (closes && !closed)) since = ms;
                if (g.FireCount != FireCount) shot = ms;
            }
            Ghost = g; FireCount = g.FireCount;
            var now = new List<double> { ms, Math.Round(g.TurretRot, 4), Math.Round(g.TurretElev, 4), state, since, shot };
            if (g.TurretSteered) now.Add(1);
            if (last == null || !now.Skip(1).SequenceEqual(last.Skip(1))) Samples.Add(now.ToArray());
        }
    }

    static void AddDamage(List<double[]> damage, TribesGhost g, uint ms)
    {
        var now = new[] { ms, R3(g.DamageLevel), g.DamageState };
        if (damage.Count == 0 || !now.Skip(1).SequenceEqual(damage[^1].Skip(1))) damage.Add(now);
    }

    static void AddMove(List<double[]> moves, TribesGhost g, uint ms)
    {
        var last = moves.Count > 0 ? moves[^1] : null;
        // Fades take 2.5 s. One that turns round goes on from how far it had come (ShapeBase::startFadeIn, startFadeOut).
        // One already under way at first sight counts as done.
        double was = last?[7] ?? 0, start = g.Fade == 0 ? 0 : last == null ? ms - 2500.0 : was == g.Fade ? last[8] : was == 0 ? ms : ms - Math.Max(0, 2500 - (ms - last[8]));
        var now = new[] { ms, R2(g.X), R2(g.Y), R2(g.Z), R3(g.RotX), R3(g.RotY), R3(g.RotZ), g.Fade, start };
        if (last == null || !now.Skip(1).SequenceEqual(last.Skip(1))) moves.Add(now);
    }

    sealed class ShapeAudioTrack
    {
        public int MachineState, FireCount, TurretUpdates;
        public uint TurnMs;
        public bool Blocked;
        public readonly double[][] Runs = new double[3][];
        public readonly bool[] RunForward = new bool[3];
    }

    public static DemoIndex Read(byte[] bytes)
    {
        var rec = TribesRecording.Parse(bytes);
        if (rec.Packets.Count == 0 && rec.Moves.Count == 0)
            throw new InvalidDataException("This recording contains no packets or moves.");
        var stream = new TribesClientStream((int)rec.VersionMinor);
        // Hand grenades, launcher grenades and mortars fall at the mission's gravity (the terrain container's),
        // 20 m/s² by default: measured from each launch against the server's later position corrections
        // (medians 20.0-20.4 over three demos).
        float Gravity = -20f;
        var marks = new List<Mark>();
        var route = new List<Point>();
        var actors = new List<SceneActor>();
        var activeActors = new Dictionary<TribesGhost, ActorTrack>();
        var activeStatics = new Dictionary<TribesGhost, SceneStatic>();
        var persistedStatics = new Dictionary<(string Kind, string Shape, int X2, int Y2, int Z2), SceneStatic>();
        var turrets = new Dictionary<(string Kind, string Shape, int X2, int Y2, int Z2), TurretTrack>();
        var allStatics = new List<SceneStatic>();
        var controls = new List<double[]>();
        var volumes = new List<string>();
        var volumeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var weaponShapes = new List<string>();
        var weaponNames = new List<string>();
        var weaponMounts = new List<float[]>();
        var weaponIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var packShapes = new List<string>();
        var packNames = new List<string>();
        var packMounts = new List<float[]>();
        var packIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hudSamples = new List<double[]>();
        var teamScores = new List<double[]>();
        uint time = 0;
        var lastTeamScores = new Dictionary<int, int>();
        var lastServerScores = new Dictionary<int, int>();
        var serverRiseMs = new Dictionary<int, uint>();
        int lastMissionResets = 0;
        uint missionStartMs = 0;
        var missionStarts = new List<(uint Ms, int Mission)> { (0, 0) };
        var missionScans = new Dictionary<int, MissionScan>();
        var ghostMission = new Dictionary<TribesGhost, int>();
        // The mission that created a ghost: one left over from the previous mission for a few packets after the reset
        // keeps that mission (its scene and its buildings are not the new one's).
        int GhostMission(TribesGhost g)
        {
            if (!ghostMission.TryGetValue(g, out int gm)) ghostMission[g] = gm = stream.MissionResets;
            return gm;
        }
        void SyncMissionReset()
        {
            if (stream.MissionResets == lastMissionResets) return;
            lastMissionResets = stream.MissionResets;
            missionStarts.Add((time, stream.MissionResets));
            foreach (var ps in persistedStatics.Values) allStatics.Add(ps with { EndMs = time });
            persistedStatics.Clear();
            turrets.Clear();
            missionStartMs = time;
            lastTeamScores.Clear();
            lastServerScores.Clear();
            serverRiseMs.Clear();
        }
        static bool IsDeployableShape(string shape) =>
            !string.IsNullOrEmpty(shape) &&
            (shape.Contains("remote", StringComparison.OrdinalIgnoreCase) ||
             shape.Contains("camera", StringComparison.OrdinalIgnoreCase) ||
             shape.Contains("sensor_small", StringComparison.OrdinalIgnoreCase) ||
             shape.Contains("sensor_pulse", StringComparison.OrdinalIgnoreCase) ||
             shape.Contains("jammer", StringComparison.OrdinalIgnoreCase) ||
             shape.Contains("deploy", StringComparison.OrdinalIgnoreCase));
        var lastCapMs = -10000L;
        var recentDeaths = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        // Each victim's latest Kill mark: a stock death message and a stats mod's KillTrak name the same kill.
        var killMarks = new Dictionary<string, (uint Ms, int Index, bool Stock)>(StringComparer.OrdinalIgnoreCase);
        // A packet that fails to decode takes back its marks, and the kill marks that pointed at them.
        void DropMarksFrom(int start)
        {
            marks.RemoveRange(start, marks.Count - start);
            foreach (var k in killMarks.Where(kv => kv.Value.Index >= start).Select(kv => kv.Key).ToList()) killMarks.Remove(k);
        }
        // The recording client's own slot (the file header's manager id, OpenTribes Demo.ClientId).
        int povId = (int)rec.ManagerId;
        // The header holds the netcode version the server reported when the recorder connected, not the client's version.
        string netcode = (rec.VersionMajor, rec.VersionMinor) switch
        {
            (1, 0) => "server before 1.40, such as 1.11",
            (1, 1) => "1.40/1.41 server",
            (1, 2) => "server running Tribes XT",
            (1, 50) => "1.50 Modern Client",
            _ => "unknown netcode",
        };
        var info = new DemoInfoBuilder(stream, povId, $"{rec.VersionMajor}.{rec.VersionMinor} ({netcode})");
        void RecordTeamScore(int teamId, int score, bool fromServer = false)
        {
            if (teamId < 0 || teamId > 7) return;
            if (!lastTeamScores.TryGetValue(teamId, out int prev) || prev != score)
            {
                lastTeamScores[teamId] = score;
                teamScores.Add(new[] { (double)time, teamId, score });
                info.OnTeamScore(time, teamId, score, fromServer);
            }
            else if (fromServer && score != 0) info.OnTeamScore(time, teamId, score, true);
        }
        int FindTeamByName(string name)
        {
            foreach (var kv in stream.Teams)
                if (!string.IsNullOrWhiteSpace(kv.Value.Name) &&
                    kv.Value.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
            return -1;
        }
        string PovName() => stream.Players.TryGetValue(povId, out var me) && !string.IsNullOrWhiteSpace(me.Name) ? me.Name : null;
        int PovTeam() => stream.Players.TryGetValue(povId, out var me) ? me.Team : -1;
        bool IsPovName(string name) => name.Equals("You", StringComparison.OrdinalIgnoreCase) ||
            (PovName() is { } pn && pn.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        var deathMarks = new List<(int Index, string Victim)>();
        int pairedDeaths = 0;
        long lastRoundMs = -10000;
        // Arena and other round games announce "Intensive has won the game" (as chat or a centre print).
        void RoundWin(string plain)
        {
            var win = Regex.Match(plain, @"^(.+?) (?:has won|wins) the (?:game|round|match)\b");
            if (!win.Success || (long)time - lastRoundMs < 3000) return;
            lastRoundMs = time;
            int wt = info.OnRoundWin(time, win.Groups[1].Value);
            marks.Add(new(time, "Round", plain, -1, wt, wt >= 0 && wt == PovTeam()));
        }
        // A death no stock death message explains: a mod's own wording. Pair it with the message near it
        // that names the victim and one other player. Run 600 ms after the death, so both sides have arrived.
        void PairDeath((int Index, string Victim) d)
        {
            var (di, victim) = d;
            var death = marks[di];
            int lo = Math.Max(0, di - 200), hi = Math.Min(marks.Count, di + 200); // ponytail: marks follow packet order, ±200 covers ±600 ms
            for (int j = lo; j < hi; j++)
                if (Math.Abs((long)marks[j].Ms - death.Ms) <= 600 && marks[j].MsgType == 0 && info.IsDeathText(marks[j].Ms, StripWave(marks[j].Text), victim))
                {
                    // A stock message for this victim explains the death; one for someone else does not.
                    if (death.Pov) marks[di] = death with { Text = StripWave(marks[j].Text) };
                    return;
                }
            var names = stream.Players.Values.Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n) && n.Length > 1 && n != victim)
                .Distinct().OrderByDescending(n => n.Length).ToList();
            for (int j = lo; j < hi; j++)
            {
                var m = marks[j];
                if (Math.Abs((long)m.Ms - death.Ms) > 600 || m.MsgType != 0 || m.Kind != "Message" || !m.Text.Contains(victim, StringComparison.Ordinal)) continue;
                string text = StripWave(m.Text);
                if (info.IsDeathText(m.Ms, text, null)) continue; // someone else's stock death message, not mod wording
                // Skip non-kill admin, duel, team, and objective notices that happen to mention two players near a death
                if (Regex.IsMatch(text, @"\b(?:about to duel|challenged|accepted|declined|teamchanged|forced into observer|observer mode|was kicked|was banned|made admin|team captain|joined the|switched to|took the|dropped the|returned the|captured the|claimed|conveyed)\b", RegexOptions.IgnoreCase))
                    continue;
                string rest = m.Text.Replace(victim, "\u0001", StringComparison.Ordinal);
                string killer = names.FirstOrDefault(n => rest.Contains(n, StringComparison.Ordinal));
                if (killer == null) continue;
                marks.Add(new(m.Ms, "Kill", text, -1, FindPlayerTeamByName(killer), IsPovName(killer), [killer, victim]));
                info.OnOtherKill(m.Ms, killer, victim);
                if (death.Pov) marks[di] = death with { Text = text };
                return;
            }
        }
        int FindPlayerTeamByName(string name)
        {
            if (name.Equals("You", StringComparison.OrdinalIgnoreCase)) return PovTeam();
            foreach (var kv in stream.Players)
                if (!string.IsNullOrWhiteSpace(kv.Value.Name) &&
                    kv.Value.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                    return kv.Value.Team;
            return -1;
        }
        void IncrementTeamCap(int teamId)
        {
            if (teamId < 0 || teamId > 7) return;
            SyncMissionReset();
            if (serverRiseMs.Remove(teamId, out uint riseMs) && time - riseMs <= 600) return;
            int next = (lastTeamScores.TryGetValue(teamId, out int cur) ? cur : 0) + 1;
            RecordTeamScore(teamId, next);
        }
        var explosions = new List<double[]>();
        double[] lastHud = null;
        int localFireSeq = 0;
        var soundFiles = new List<string>();
        // [min, max] per sound file: full loudness up to min, gone at max; [0, 0] is not placed in the world. A file
        // that sounds under two profiles (machinegun.wav) is listed once for each.
        var soundRanges = new List<double[]>();
        // One foot's sounds by the surface type under it, as sound file ids; a footstep cue's 8th value is its row here.
        var footSounds = new List<int[]>();
        var footSoundIds = new Dictionary<(int, bool), int>();
        var soundFileIndex = new Dictionary<(string, float, float), int>();
        var sounds = new List<double[]>();
        var playerAudio = new Dictionary<TribesGhost, PlayerAudioTrack>();
        var shapeAudio = new Dictionary<TribesGhost, ShapeAudioTrack>();
        bool seenControlPlayer = false;
        // Looping sounds as [startMs, endMs, fileId, followGhost (-1 fixed), x, y, z, gain]: state, not events, so a
        // seek into the middle of one still hears it.
        var soundLoops = new List<double[]>();
        var openLoops = new Dictionary<(TribesGhost G, int Key), double[]>();
        var weather = new List<double[]>();
        var sensed = new List<double[]>();
        var openWeather = new Dictionary<TribesGhost, double[]>();
        // Shape thread runs as [startMs, endMs, ghost, thread, dtsSequence, soundSet, x, y, z, fresh]; the viewer
        // names the DTS sequence from the loaded shape and looks it up in ShapeSoundSets (fresh: started in view).
        var shapeSounds = new List<double[]>();
        var shapeSoundSets = new List<SceneShapeSoundSet>();
        var shapeSoundSetIds = new Dictionary<((int, int), string), int>();
        var explodedProjectiles = new HashSet<TribesGhost>();
        string palette = null;
        string skyDml = null;
        SceneTerrain terrain = null;
        int terrainMission = 0;
        SceneSun sun = null;
        float[] skyColor = null, hazeColor = null;
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

        void ExpandBounds(float x, float y, float z)
        {
            if (!Sane(x, y, z)) return;
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }
        int WeaponShapeId(TribesGhost g)
        {
            if (g?.Player == null) return -1;
            int itemType = g.Player.Images[0].Type;
            if (itemType < 0 || !stream.Items.TryGetValue(itemType, out var item) || item.Image < 0) return -1;
            if (!stream.DataShapes.TryGetValue((6, item.Image), out var shape) || string.IsNullOrWhiteSpace(shape)) return -1;
            if (!weaponIndex.TryGetValue(shape, out int id))
            {
                id = weaponShapes.Count;
                weaponShapes.Add(shape);
                string label = !string.IsNullOrWhiteSpace(item.Description) ? item.Description : shape;
                weaponNames.Add(label);
                weaponMounts.Add(stream.ImageMounts.TryGetValue(item.Image, out var mount) ? mount : null);
                weaponIndex[shape] = id;
            }
            return id;
        }
        int PackShapeId(TribesGhost g)
        {
            if (g?.Player == null) return -1;
            int itemType = g.Player.Images[1].Type;
            if (itemType < 0 || !stream.Items.TryGetValue(itemType, out var item) || item.Image < 0) return -1;
            if (!stream.DataShapes.TryGetValue((6, item.Image), out var shape) || string.IsNullOrWhiteSpace(shape)) return -1;
            if (!packIndex.TryGetValue(shape, out int id))
            {
                id = packShapes.Count;
                packShapes.Add(shape);
                string label = !string.IsNullOrWhiteSpace(item.Description) ? item.Description : shape;
                packNames.Add(label);
                packMounts.Add(stream.ImageMounts.TryGetValue(item.Image, out var mount) ? mount : null);
                packIndex[shape] = id;
            }
            return id;
        }
        int ResolveExplosionKind(TribesGhost g, int explicitExpBlock, out float scale)
        {
            scale = 1.0f;
            int expBlock = explicitExpBlock;
            if (expBlock < 0 && g.DataGroup >= 0 && g.DataBlock >= 0 &&
                stream.ProjectileExplosions.TryGetValue((g.DataGroup, g.DataBlock), out int defExp))
                expBlock = defExp;
            string expShape = (expBlock >= 0 && stream.ExplosionShapes.TryGetValue(expBlock, out var es) ? es : "") ?? "";
            string prShape = (stream.ShapeOf(g) ?? "").ToLowerInvariant();
            string low = expShape.ToLowerInvariant();
            if (low.Contains("mortar") || prShape.Contains("mortar")) { scale = 1.85f; return 1; }
            if (low.Contains("shockwave") || prShape.Contains("discb")) { scale = 1.25f; return 0; }
            if (low.Contains("fiery") || prShape.Contains("grenade") || g.Class == "Grenade") { scale = 1.15f; return 2; }
            if (low.Contains("blue")) { scale = 1.10f; return 3; }
            if (low.Contains("fusion") || prShape.Contains("fusion")) { scale = 1.05f; return 4; }
            if (low.Contains("plasma") || prShape.Contains("plasma")) { scale = 1.0f; return 5; }
            if (low.Contains("enex") || prShape.Contains("enbolt")) { scale = 0.75f; return 6; }
            if (low.Contains("laser") || g.Class == "LaserProjectile") { scale = 0.85f; return 7; }
            if (g.Class is "RocketDumb" or "SeekingMissile") { scale = 1.25f; return 0; }
            scale = 0.55f;
            return 8; // bullet/chaingun spark
        }
        string ExplosionWav(TribesGhost g, int explicitExpBlock, out int sound)
        {
            int eb = explicitExpBlock >= 0 ? explicitExpBlock
                : (g.DataGroup >= 0 && g.DataBlock >= 0 && stream.ProjectileExplosions.TryGetValue((g.DataGroup, g.DataBlock), out int de) ? de : -1);
            string wav = null;
            sound = eb >= 0 && stream.ExplosionSounds.TryGetValue(eb, out int sb) ? sb : -1;
            if (sound >= 0) stream.SoundNames.TryGetValue(sound, out wav);
            return wav ?? (g.Class is "RocketDumb" or "Grenade" or "SeekingMissile" ? "exp3.wav" : null);
        }
        int CountInventoryByName(string needle)
        {
            int total = 0;
            foreach (var kv in stream.Items)
            {
                if (kv.Key >= 0 && kv.Key < stream.Inventory.Length && stream.Inventory[kv.Key] > 0)
                {
                    string desc = kv.Value.Description ?? "";
                    if (desc.Equals(needle, StringComparison.OrdinalIgnoreCase) ||
                        (desc.Contains(needle, StringComparison.OrdinalIgnoreCase) &&
                         !desc.Contains("Ammo", StringComparison.OrdinalIgnoreCase) &&
                         !desc.Contains("Launcher", StringComparison.OrdinalIgnoreCase) &&
                         !desc.Contains("Pack", StringComparison.OrdinalIgnoreCase)))
                        total += stream.Inventory[kv.Key];
                }
            }
            return total;
        }

        const int VoiceBlock = -2; // a spoken voice: the engine plays it with sound profile 0
        const int FlatBlock = -3;  // not placed in the world
        // block: the sound's datablock (its range); -1 looks it up by file name.
        int SoundFileId(string wav, int block = -1)
        {
            if (string.IsNullOrWhiteSpace(wav)) return -1;
            string clean = wav.Trim().Replace('\\', '/');
            if (clean.StartsWith('"') && clean.EndsWith('"') && clean.Length >= 2) clean = clean[1..^1];
            // "~w.wav" (a script's empty sound variable) names no file.
            if (Path.GetFileNameWithoutExtension(clean).Trim('.').Trim().Length == 0) return -1;
            var (min, max) = block == VoiceBlock ? stream.SoundProfileRanges.GetValueOrDefault(0, (10f, 70f))
                : block == FlatBlock ? (0f, 0f)
                : stream.SoundRange(block >= 0 ? block : stream.SoundBlock(clean));
            if (!soundFileIndex.TryGetValue((clean.ToLowerInvariant(), min, max), out int id))
            {
                id = soundFiles.Count;
                soundFiles.Add(clean);
                soundRanges.Add(new[] { R2(min), R2(max) });
                soundFileIndex[(clean.ToLowerInvariant(), min, max)] = id;
            }
            return id;
        }
        bool TryListenerPos(out float lx, out float ly, out float lz)
        {
            if (stream.ControlGhost >= 0 && stream.ControlGhost < stream.Ghosts.Length)
            {
                var cg = stream.Ghosts[stream.ControlGhost];
                if (cg?.Player != null && stream.PlayerControl is { HasPosition: true } pc && Sane(pc.X, pc.Y, pc.Z))
                { lx = pc.X; ly = pc.Y; lz = pc.Z; return true; }
                if (cg?.Class is "Flier" or "Vehicle" && stream.VehicleControl is { HasPosition: true } vc && Sane(vc.X, vc.Y, vc.Z))
                { lx = vc.X; ly = vc.Y; lz = vc.Z; return true; }
                if (cg?.Class == "ObserverCamera" && stream.ObserverControl is { HasPosition: true } oc && Sane(oc.X, oc.Y, oc.Z))
                { lx = oc.X; ly = oc.Y; lz = oc.Z; return true; }
            }
            lx = ly = lz = 0;
            return false;
        }
        // While set, new cues sound from the recorder's player (or around it): they move with it when its path is retimed.
        (OwnRun Run, float X, float Y, float Z)? ownCue = null;
        var ownCues = new List<(double[] Cue, OwnRun Run, float X, float Y, float Z)>();
        OwnRun own = null;
        var ownRuns = new List<OwnRun>();
        double ownLag = 0;
        bool ownLagKnown = false;
        var vehicleAudio = new Dictionary<TribesGhost, (int Fire, int Crash)>();
        var lastCueMs = new Dictionary<int, (uint Ms, float X, float Y, float Z)>();
        void AddSoundCue(uint ms, string wav, int kind, float x, float y, float z, double gain, int block = -1, int foot = -1)
        {
            int sid = SoundFileId(wav, block);
            // At 0 ms a clip (TribesRecordingCut) catches up on what happened before it: nobody hears that.
            if (sid < 0 || time == 0) return;
            // The same file fired again within 38 ms at the same place (inventory buy bursts, ricochet stacks) is one
            // cue: stacked copies only clip. One from elsewhere is its own: it must not silence a nearer shot.
            if (lastCueMs.TryGetValue(sid, out var last) && ms >= last.Ms && ms - last.Ms < 38 &&
                Math.Abs(x - last.X) + Math.Abs(y - last.Y) + Math.Abs(z - last.Z) < 5f) return;
            lastCueMs[sid] = (ms, x, y, z);
            var cue = foot < 0 ? new[] { (double)ms, sid, kind, R2(x), R2(y), R2(z), R2(gain) }
                : new[] { (double)ms, sid, kind, R2(x), R2(y), R2(z), R2(gain), foot };
            sounds.Add(cue);
            if (ownCue is { } oc && kind == 1) ownCues.Add((cue, oc.Run, oc.X, oc.Y, oc.Z));
        }
        // Loop keys: 0 weapon fire, 1 ambient, 2 mover, 3 turret fire, 4 weapon ready, 5 pack, 6 projectile, 7 vehicle engine, 8 vehicle idle,
        // 9 turret turning, 10 rain or snow.
        void StartLoop(TribesGhost g, int key, uint ms, int soundBlock, float x, float y, float z, double gain, bool follow)
        {
            if (openLoops.ContainsKey((g, key)) || !stream.SoundNames.TryGetValue(soundBlock, out var wav)) return;
            int sid = SoundFileId(wav, soundBlock);
            if (sid >= 0) openLoops[(g, key)] = new double[] { ms, 0, sid, follow ? g.Index : -1, R2(x), R2(y), R2(z), R2(gain) };
        }
        void EndWeather(TribesGhost g, uint ms)
        {
            if (!openWeather.Remove(g, out var w)) return;
            w[1] = ms;
            if (w[1] > w[0]) weather.Add(w);
        }
        void StartWeather(TribesGhost g, uint ms)
        {
            var now = new double[] { ms, 0, g.Precipitation, Math.Clamp(g.Intensity, 0f, 1f), R2(g.Wind.X), R2(g.Wind.Y), R2(g.Wind.Z) };
            bool falls = !g.WeatherOff && now[3] > 0;
            if (!openWeather.TryGetValue(g, out var was) || !falls || !was.AsSpan(2).SequenceEqual(now.AsSpan(2)))
            {
                EndWeather(g, ms);
                if (falls) openWeather[g] = now;
            }
            if (openLoops.ContainsKey((g, 10))) return;
            string wav = g.Precipitation == 2 ? "rain.wav" : "Snow.wav"; // sound.cs: the engine's own 2D loops
            openLoops[(g, 10)] = new double[] { ms, 0, SoundFileId(wav, FlatBlock), -1, 0, 0, 0, 0.5 };
        }
        void EndLoop(TribesGhost g, int key, uint ms)
        {
            if (!openLoops.Remove((g, key), out var l)) return;
            if (ms >= l[0] + 32) { l[1] = ms; soundLoops.Add(l); }
        }
        void ShapeCue(uint ms, int soundBlock, TribesGhost g, double gain)
        {
            if (soundBlock >= 0 && stream.SoundNames.TryGetValue(soundBlock, out var wav)) AddSoundCue(ms, wav, 1, g.X, g.Y, g.Z, gain, soundBlock);
        }
        void CloseShapeRun(ShapeAudioTrack sa, int thread, uint ms)
        {
            if (sa.Runs[thread] is { } run) { run[1] = ms; shapeSounds.Add(run); sa.Runs[thread] = null; }
        }
        // Doors, turrets, ambient hums and sequence sounds of a non-player shape. Nothing one-shot fires on the update
        // that brings a shape into view: shapes scope in and out all the time.
        void ShapeAudio(TribesGhost g, uint ms)
        {
            bool first = !shapeAudio.TryGetValue(g, out var sa);
            if (first) shapeAudio[g] = sa = new ShapeAudioTrack { TurretUpdates = g.TurretUpdates, MachineState = g.MachineState, FireCount = g.FireCount, Blocked = g.Blocked };
            var key = (g.DataGroup, g.DataBlock);
            if (stream.ShapeAmbientSounds.TryGetValue(key, out int amb) && stream.SoundLoops(amb))
            {
                if (g.DamageState == 0) StartLoop(g, 1, ms, amb, g.X, g.Y, g.Z + 1f, 0.6, false);
                else EndLoop(g, 1, ms);
            }
            if (g.DataGroup == 7 && stream.MoverSounds.TryGetValue(g.DataBlock, out var mv))
            {
                // Doors, elevators, force fields: state 3 is at rest, 1 and 2 move one way or the other.
                int st = g.MachineState;
                if (!first && st != sa.MachineState) ShapeCue(ms, st == 3 ? mv[1] : mv[0], g, 0.8);
                if (!first && g.Blocked && !sa.Blocked) ShapeCue(ms, mv[3], g, 0.8);
                if (st is 1 or 2 && mv[2] >= 0 && stream.SoundLoops(mv[2])) StartLoop(g, 2, ms, mv[2], g.X, g.Y, g.Z, 0.6, false);
                else EndLoop(g, 2, ms);
                sa.MachineState = st; sa.Blocked = g.Blocked;
            }
            else if (g.DataGroup == 19 && stream.TurretSounds.TryGetValue(g.DataBlock, out var tu))
            {
                // Turret states: 0 off, 2 activating, 3 active, 1 deactivating.
                int st = g.MachineState, was = sa.MachineState;
                if (!first && st != was)
                {
                    if (st == 2 || (st == 3 && was is 0 or 1)) ShapeCue(ms, tu[1], g, 0.8);
                    else if (st == 1 || (st == 0 && was is 2 or 3)) ShapeCue(ms, tu[2], g, 0.8);
                }
                bool loopFire = tu[0] >= 0 && stream.SoundLoops(tu[0]);
                if (!first && !loopFire && g.FireCount != sa.FireCount) ShapeCue(ms, tu[0], g, 0.85);
                // The turn sound starts with an update that moves the turret, repeats while they keep coming and stops at
                // one that does not. Without another update it plays out: about a second (stock turretturn*.wav).
                if (g.TurretUpdates != sa.TurretUpdates)
                {
                    sa.TurretUpdates = g.TurretUpdates;
                    if (g.Turning && !first && tu[3] >= 0) { StartLoop(g, 9, ms, tu[3], g.X, g.Y, g.Z, 0.6, false); sa.TurnMs = ms; }
                    else EndLoop(g, 9, ms);
                }
                else if (ms > sa.TurnMs + 1000) EndLoop(g, 9, sa.TurnMs + 1000);
                if (loopFire && g.FireSound) StartLoop(g, 3, ms, tu[0], g.X, g.Y, g.Z, 0.85, false);
                else EndLoop(g, 3, ms);
                sa.MachineState = st; sa.FireCount = g.FireCount;
            }
            if (stream.ShapeSequenceSounds.TryGetValue(key, out var seqs) && stream.ShapeOf(g) is string shape)
            {
                if (!shapeSoundSetIds.TryGetValue((key, shape), out int setId))
                {
                    shapeSoundSetIds[(key, shape)] = setId = shapeSoundSets.Count;
                    shapeSoundSets.Add(new SceneShapeSoundSet(shape, seqs.Select(s => s.Sequence).ToList(),
                        seqs.Select(s => stream.SoundNames.TryGetValue(s.Sound, out var w) ? SoundFileId(w, s.Sound) : -1).ToList(),
                        seqs.Select(s => stream.SoundLoops(s.Sound)).ToList()));
                }
                for (int i = 0; i < 3; i++)
                {
                    var th = g.Threads[i];
                    bool playing = th.Active && th.State == 0 && !th.AtEnd;
                    if (sa.Runs[i] is { } run && (!playing || (int)run[4] != th.Sequence || sa.RunForward[i] != th.Forward)) CloseShapeRun(sa, i, ms);
                    if (playing && sa.Runs[i] == null)
                    {
                        sa.Runs[i] = new double[] { ms, 0, g.Index, i, th.Sequence, setId, R2(g.X), R2(g.Y), R2(g.Z + 1f), first ? 0 : 1 };
                        sa.RunForward[i] = th.Forward;
                    }
                }
            }
        }
        void EndGhostSounds(TribesGhost g, uint ms)
        {
            for (int key = 0; key < 11; key++) EndLoop(g, key, ms);
            EndWeather(g, ms);
            if (shapeAudio.Remove(g, out var sa)) for (int i = 0; i < 3; i++) CloseShapeRun(sa, i, ms);
        }
        void EndAllGhostSounds(uint ms)
        {
            foreach (var sg in shapeAudio.Keys.Concat(openLoops.Keys.Select(k => k.G)).Distinct().ToList()) EndGhostSounds(sg, ms);
        }

        string warning = null;
        string PlayerName(string id) =>
            warning == null && int.TryParse(id, out int slot) && stream.Players.TryGetValue(slot, out var player)
            && !string.IsNullOrWhiteSpace(player.Name) ? player.Name : id;
        int GhostClientId(TribesGhost g)
        {
            int slot = g.OwnerClient >= 0 ? g.OwnerClient : g.ControlClient;
            return slot >= 0 ? 2048 + slot : -1;
        }
        string GhostPlayerName(TribesGhost g)
        {
            int cid = GhostClientId(g);
            if (cid >= 0 && stream.Players.TryGetValue(cid, out var pl) && !string.IsNullOrWhiteSpace(pl.Name))
                return pl.Name;
            return string.IsNullOrWhiteSpace(g.Name) ? $"Player {g.Index}" : g.Name;
        }
        int GhostPlayerTeam(TribesGhost g)
        {
            int cid = GhostClientId(g);
            if (cid >= 0 && stream.Players.TryGetValue(cid, out var pl) && pl.Team >= 0)
                return pl.Team;
            return g.Team;
        }
        string GhostPlayerSkin(TribesGhost g)
        {
            int cid = GhostClientId(g);
            if (cid >= 0 && stream.Players.TryGetValue(cid, out var pl) && !string.IsNullOrWhiteSpace(pl.Skin))
                return pl.Skin;
            return "base";
        }
        // view: the angles to store when they differ from the server's (the recorder's own view); the server's decide
        // when a sample is due.
        void RecordPlayerSample(TribesGhost g, float x, float y, float z, float yaw, float pitch, int flags, (float, float)? view = null)
        {
            if (!Sane(x, y, z)) return;
            ExpandBounds(x, y, z);
            int cid = GhostClientId(g);
            int team = GhostPlayerTeam(g);
            string name = GhostPlayerName(g);
            string skin = GhostPlayerSkin(g);
            string shape = stream.ShapeOf(g) ?? "larmor.dts";
            if (!activeActors.TryGetValue(g, out var tr))
            {
                var actor = new SceneActor(g.Index, "Player", g.Class, shape, skin, cid, team, name, new List<double[]>(), new List<double[]>());
                tr = new ActorTrack { Actor = actor };
                activeActors[g] = tr;
                actors.Add(actor);
            }
            else if (tr.HasSample &&
                     !string.Equals(tr.Actor.Shape, shape, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(tr.Actor.Shape, "larmor.dts", StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(shape, "larmor.dts", StringComparison.OrdinalIgnoreCase))
            {
                // Armor changed on the same ghost (e.g. inventory station): end the prior actor at this timestamp
                // and start a fresh actor with the new armor shape instead of overwriting earlier history.
                tr.Actor.Samples.Add(new[] { (double)time, R2(tr.LastX), R2(tr.LastY), R2(tr.LastZ), R3(tr.LastYaw), R3(tr.LastPitch), 16.0, -1.0, -1.0 });
                var actor = new SceneActor(g.Index, "Player", g.Class, shape,
                    skin != "base" ? skin : tr.Actor.Skin,
                    cid >= 0 ? cid : tr.Actor.ClientId,
                    team >= 0 ? team : tr.Actor.Team,
                    !name.StartsWith("Player ") ? name : tr.Actor.Name,
                    new List<double[]>(), new List<double[]>());
                tr = new ActorTrack { Actor = actor };
                activeActors[g] = tr;
                actors.Add(actor);
            }
            else if ((cid >= 0 && (tr.Actor.ClientId < 0 || tr.Actor.Name.StartsWith("Player ") || tr.Actor.Team < 0 || (tr.Actor.Skin == "base" && skin != "base"))) ||
                     (tr.Actor.Shape == "larmor.dts" && shape != "larmor.dts"))
            {
                int idx = actors.IndexOf(tr.Actor);
                string keepShape = tr.Actor.Shape == "larmor.dts" ? shape : tr.Actor.Shape;
                tr.Actor = tr.Actor with { ClientId = cid >= 0 ? cid : tr.Actor.ClientId, Team = team >= 0 ? team : tr.Actor.Team, Name = name, Skin = skin, Shape = keepShape };
                if (idx >= 0) actors[idx] = tr.Actor;
            }
            int weapon = WeaponShapeId(g);
            int pack = PackShapeId(g);
            if (g.Player.Images[2].Type >= 0) flags |= 64; // bit 6 = carrying flag
            if (tr.Carrying != ((flags & 64) != 0))
            {
                tr.Carrying = !tr.Carrying;
                if (!tr.Actor.Name.StartsWith("Player ")) info.OnCarry(time, tr.Actor.Name, tr.Carrying);
            }
            // Apart from the samples: one added by a hit would stand the player still between two moves.
            double damage = R2(g.Player.Damage);
            if ((tr.Actor.Damage.Count == 0 ? 0 : tr.Actor.Damage[^1][1]) != damage) tr.Actor.Damage.Add(new[] { time, damage });
            bool changed = !tr.HasSample || flags != tr.LastFlags || weapon != tr.LastWeapon || pack != tr.LastPack ||
                Math.Abs(x - tr.LastX) + Math.Abs(y - tr.LastY) + Math.Abs(z - tr.LastZ) > 0.05f ||
                Math.Abs(yaw - tr.LastYaw) > 0.015f || Math.Abs(pitch - tr.LastPitch) > 0.015f;
            if (g.Player.MoveVersion != tr.MoveVersion)
            {
                // Updates for a player the recorder isn't looking at come up to 2 s apart. Follow the curve through both
                // positions and velocities (median error in a 0.75 s gap: 0.8 m, against 6 m for standing still).
                double gap = time - tr.MoveMs;
                double moved = Math.Sqrt((x - tr.LastX) * (x - tr.LastX) + (y - tr.LastY) * (y - tr.LastY) + (z - tr.LastZ) * (z - tr.LastZ));
                if (changed && tr.HasSample && tr.MoveVersion > 0 && g.Index != stream.ControlGhost && !g.Player.NoInterp &&
                    ((flags | tr.LastFlags) & (16 | 32)) == 0 && gap is > 300 and <= 3000 && moved > 0.5 && moved / gap < 0.12)
                {
                    double turn = Math.IEEERemainder(yaw - tr.LastYaw, 2 * Math.PI);
                    for (double at = tr.MoveMs; at < time - 50; at += 100)
                    {
                        if (at <= tr.LastMs) continue; // the last sample itself, unless it stood still since
                        double u = (at - tr.MoveMs) / gap;
                        tr.Actor.Samples.Add(new[] { at,
                            R2(Hermite(tr.LastX, x, tr.MoveVX, g.Player.VX, gap / 1000, u)),
                            R2(Hermite(tr.LastY, y, tr.MoveVY, g.Player.VY, gap / 1000, u)),
                            R2(Hermite(tr.LastZ, z, tr.MoveVZ, g.Player.VZ, gap / 1000, u)),
                            R3(tr.LastYaw + turn * u), R3(tr.LastPitch + (pitch - tr.LastPitch) * u), tr.LastFlags, tr.LastWeapon, tr.LastPack });
                    }
                }
                tr.MoveVersion = g.Player.MoveVersion; tr.MoveMs = time;
                tr.MoveVX = g.Player.VX; tr.MoveVY = g.Player.VY; tr.MoveVZ = g.Player.VZ;
            }
            if (changed)
            {
                var (sy, sp) = view ?? (yaw, pitch);
                tr.Actor.Samples.Add(new[] { (double)time, R2(x), R2(y), R2(z), R3(sy), R3(sp), (double)flags, (double)weapon, (double)pack });
                tr.LastX = x; tr.LastY = y; tr.LastZ = z; tr.LastYaw = yaw; tr.LastPitch = pitch;
                tr.LastFlags = flags; tr.LastWeapon = weapon; tr.LastPack = pack; tr.LastMs = time; tr.HasSample = true;
            }
        }

        stream.MessageReceived += line => {
            int split = line.IndexOf(": ", StringComparison.Ordinal);
            string source = split < 0 ? "" : line[..split];
            string text = split < 0 ? line : line[(split + 2)..];
            int msgType = 1;
            string[] srcParts = source.Split('/');
            if (srcParts.Length >= 2 && int.TryParse(srcParts[1], out int parsedType)) msgType = parsedType;
            string kind = msgType is 2 or 3 ? "Chat" : "Message";
            string senderVoice = null;
            if (int.TryParse(srcParts[0], out int senderSlot) && stream.Players.TryGetValue(senderSlot, out var sp))
                senderVoice = sp.Voice;
            var wavMatch = Regex.Match(text, @"~w([A-Za-z0-9_.\-/]+)");
            if (wavMatch.Success)
            {
                string w = wavMatch.Groups[1].Value;
                // Chat sounds are the sender's voice pack; a sender lost from the roster (damaged recording) gets
                // male1, as voice events do. Type 4 (team voice) clips from a known sender are that pack too.
                string cueName = w.Contains('/') ? w
                    : kind == "Chat" ? $"{(string.IsNullOrWhiteSpace(senderVoice) ? "male1" : senderVoice)}/{w}"
                    : msgType == 4 && !string.IsNullOrWhiteSpace(senderVoice) ? $"{senderVoice}/{w}" : w;
                AddSoundCue(time, cueName, 0, 0, 0, 0, kind == "Chat" ? 0.85 : 0.80);
            }
            string rawText = StripWave(text);
            // Detect stock Tribes 1 CTF flag captures from game messages (stock 1.11 doesn't push DeltaScore until Tab is pressed)
            if (msgType <= 1)
            {
                info.OnRawMessage(time, int.TryParse(srcParts[0], out int fromSlot) ? fromSlot : -1, msgType, text);
                // Stock death messages: the one kill source for marks, the bar and the stat sheet.
                var death = info.OnMessage(time, rawText, msgType);
                if (death is { Kind: "Kill" or "TeamKill" })
                {
                    var km = new Mark(time, death.Kind, rawText, -1, FindPlayerTeamByName(death.Killer), IsPovName(death.Killer), [death.Killer, death.Victim]);
                    // A stats mod's KillTrak for the same kill came first: this message replaces its mark.
                    int ki = marks.Count;
                    if (killMarks.TryGetValue(death.Victim ?? "", out var prevK) && !prevK.Stock && time - prevK.Ms <= 600) marks[ki = prevK.Index] = km;
                    else marks.Add(km);
                    killMarks[death.Victim ?? ""] = (time, ki, true);
                }
                RoundWin(rawText);
                // Capture and Hold (towerswitch.cs): "Diamondback captured the Southwest Tower from the Starwolf team!",
                // or "... claimed <tower> for the <team> team!" for a neutral one; the actor reads "You ...".
                var tower = Regex.Match(rawText, @"^(.+?) (?:captured .+? from|claimed .+? for) the .+? team!$");
                if (tower.Success)
                {
                    string who = tower.Groups[1].Value;
                    int tt = who == "You" ? PovTeam() : FindPlayerTeamByName(who);
                    info.OnObjective(time, tt, who, rawText);
                    marks.Add(new(time, "Capture", rawText, msgType, tt, IsPovName(who)));
                    return;
                }
                // Find and Retrieve: "Macros conveyed the East Flag to base." (the stat sheet counts it in OnMessage).
                // Defend and Destroy (staticshapes.cs): "X destroyed an objective!"; a friendly one scores for the others.
                var objective = Regex.Match(rawText, @"^(.+?) (?:conveyed .+ to base\.|destroyed an objective!)");
                if (objective.Success)
                {
                    string who = objective.Groups[1].Value;
                    int ot = who == "You" ? PovTeam() : FindPlayerTeamByName(who);
                    if (rawText.EndsWith("destroyed an objective!", StringComparison.Ordinal)) info.OnObjective(time, ot, who, rawText);
                    marks.Add(new(time, "Capture", rawText, msgType, ot, IsPovName(who)));
                    return;
                }
                var capMatch = Regex.Match(rawText, @"^(.+?)\s+captured the (.+?)\s+flag!", RegexOptions.IgnoreCase);
                if (capMatch.Success && (long)time - lastCapMs > 600)
                {
                    lastCapMs = time;
                    string capper = capMatch.Groups[1].Value.Trim();
                    string flagTeamName = capMatch.Groups[2].Value.Trim();
                    int capTeam = FindPlayerTeamByName(capper);
                    if (capTeam < 0)
                    {
                        // Capper unknown: only with exactly two teams is it the flag team's opponent.
                        int flagTeam = FindTeamByName(flagTeamName);
                        var realTeams = stream.Teams.Keys.Where(k => k >= 0).ToList();
                        if (flagTeam >= 0 && realTeams.Count == 2) capTeam = realTeams.First(k => k != flagTeam);
                    }
                    if (capTeam >= 0) IncrementTeamCap(capTeam);
                    marks.Add(new(time, "Capture", rawText, msgType, capTeam, IsPovName(capper)));
                    return;
                }
            }
            if (kind == "Chat") text = PlayerName(srcParts[0]) + ": " + text;
            if (kind != "Chat" && Regex.IsMatch(text, @"\bmid[ -]?air\b", RegexOptions.IgnoreCase))
            {
                // A mod's midair message ("X lands [ 23 meter ] mid-air on Y!"): its players, in the order it names them.
                // ponytail: whole-name match, so a player named like a common word ("if") can be picked up by mistake.
                var who = stream.Players.Values.Select(p => p.Name?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct()
                    .Select(n => (n, at: Regex.Match(text, $@"(?<!\w){Regex.Escape(n)}(?!\w)")))
                    .Where(x => x.at.Success).OrderBy(x => x.at.Index).ThenByDescending(x => x.n.Length).Select(x => x.n).ToArray();
                marks.Add(new(time, "Midair", text, msgType, -1, who.Any(IsPovName), who));
                return;
            }
            marks.Add(new(time, kind, text, msgType));
        };
        stream.SoundReceived += s => {
            if (string.IsNullOrWhiteSpace(s.Name)) return;
            if (s.Kind == "Voice")
            {
                string voice = s.Player >= 0 && stream.Players.TryGetValue(s.Player, out var vp) && !string.IsNullOrWhiteSpace(vp.Voice)
                    ? vp.Voice : "male1";
                string vname = s.Name.Contains('/') ? s.Name : $"{voice}/{s.Name}";
                // The client plays it from the speaker's body, and not at all when it has none (PlayerManager, VoiceEvent).
                var speaker = stream.Ghosts.FirstOrDefault(g => g?.Player != null && GhostClientId(g) == s.Player && g.HasPosition);
                if (speaker == null) return;
                bool self = speaker.Index == stream.ControlGhost && stream.PlayerControl is { HasPosition: true };
                var (sx, sy, sz) = self ? (stream.PlayerControl.X, stream.PlayerControl.Y, stream.PlayerControl.Z) : (speaker.X, speaker.Y, speaker.Z);
                if (own is { Closed: false } && own.Player == speaker) ownCue = (own, sx, sy, sz);
                if (Sane(sx, sy, sz)) AddSoundCue(time, vname, 1, sx, sy, sz, 0.90, VoiceBlock);
                ownCue = null;
            }
            // A sound of an object the client does not have goes nowhere (SoundEvent resolves its ghost first).
            else if (s.Kind == "Sound" && s.Ghost >= 0 && s.Ghost < stream.Ghosts.Length && stream.Ghosts[s.Ghost] == null) return;
            else if (s.Kind == "Sound" && s.Ghost >= 0 && s.Ghost < stream.Ghosts.Length && stream.Ghosts[s.Ghost] is { } sg)
            {
                float gx = sg.X, gy = sg.Y, gz = sg.Z;
                bool hasPos = sg.HasPosition;
                if (sg.Index == stream.ControlGhost && sg.Player != null && stream.PlayerControl is { HasPosition: true } spc)
                { gx = spc.X; gy = spc.Y; gz = spc.Z; hasPos = true; }
                else if (sg.Index == stream.ControlGhost && sg.Class is "Flier" or "Vehicle" && stream.VehicleControl is { HasPosition: true } svc)
                { gx = svc.X; gy = svc.Y; gz = svc.Z; hasPos = true; }
                if (sg.Player != null && own is { Closed: false } && own.Player == sg) ownCue = (own, gx, gy, gz);
                if (hasPos && Sane(gx, gy, gz)) AddSoundCue(time, s.Name, 1, gx, gy, gz, 0.85, s.Block);
                else AddSoundCue(time, s.Name, 0, 0, 0, 0, 0.75);
                ownCue = null;
            }
            else if (s.Kind == "LocSound" && s.DistanceFraction > 0f && TryListenerPos(out float lx, out float ly, out float lz))
            {
                // Sent as a direction and a fraction of the sound's own range (LocSoundEvent).
                float dist = s.DistanceFraction * stream.SoundRange(s.Block).Max;
                if (own is { Closed: false } && own.Ghost == stream.ControlGhost) ownCue = (own, lx, ly, lz);
                AddSoundCue(time, s.Name, 1, lx + s.DX * dist, ly + s.DY * dist, lz + s.DZ * dist, 0.85, s.Block);
                ownCue = null;
            }
            else
            {
                AddSoundCue(time, s.Name, 0, 0, 0, 0, 0.75);
            }
        };
        stream.RemoteCallReceived += call => {
            if (call.Length < 2) return;
            info.OnRemoteCall(time, call);
            string from = PlayerName(call[1]);
            string to = call.Length > 2 ? PlayerName(call[2]) : "";
            switch (call[0].ToLowerInvariant())
            {
                case "minfo": case "missionname": marks.Add(new(time, "Mission", call[1])); break;
                case "bp": case "cp":
                    marks.Add(new(time, "Notice", call[1])); info.OnNotice(time, call[0].ToLowerInvariant(), call[1]);
                    RoundWin(Regex.Replace(call[1], "<[^>]*>", "").Trim());
                    break;
                case "midairdisc" when call.Length >= 3: marks.Add(new(time, "Midair", $"Disc: {from} → {to}", -1, -1, IsPovName(from) || IsPovName(to), [from, to])); break;
                case "midairnade" when call.Length >= 3: marks.Add(new(time, "Midair", $"Grenade: {from} → {to}", -1, -1, IsPovName(from) || IsPovName(to), [from, to])); break;
                case "flagcaptured" when call.Length >= 3:
                    if ((long)time - lastCapMs > 600)
                    {
                        lastCapMs = time;
                        int capTeam = int.TryParse(call[2], out int capSlot) && stream.Players.TryGetValue(capSlot, out var capper) ? capper.Team : -1;
                        if (capTeam < 0 && int.TryParse(call[1], out int argTeam)) capTeam = argTeam;
                        IncrementTeamCap(capTeam);
                        marks.Add(new(time, "Capture", $"{to} captured a flag", -1, capTeam, IsPovName(to)));
                    }
                    break;
                case "killtrak" when call.Length >= 4: AddKill(call[1], call[2], call[3]); break;
                case "killupdate" when call.Length >= 4: AddKill(call[2], call[1], call[3]); break;
            }
        };
        void AddKill(string killer, string victim, string weapon)
        {
            string name = PlayerName(victim);
            if (recentDeaths.TryGetValue(name, out uint prevMs) && time - prevMs < 600) return;
            recentDeaths[name] = time;
            if (killer == "0" || killer == victim) marks.Add(new(time, "Death", $"{name} died ({weapon})", -1, -1, IsPovName(name), [name]));
            else
            {
                string kName = PlayerName(killer);
                // Its stock death message came first: that mark stands for the kill.
                if (!(killMarks.TryGetValue(name, out var prevK) && prevK.Stock && time - prevK.Ms <= 600))
                {
                    killMarks[name] = (time, marks.Count, false);
                    marks.Add(new(time, "Kill", $"{kName} → {name} ({weapon})", -1, -1, IsPovName(kName), [kName, name]));
                }
                if (IsPovName(name)) marks.Add(new(time, "Death", $"{name} killed by {kName} ({weapon})", -1, -1, true, [name, kName]));
            }
        }

        int count = 0, recovered = 0;
        var lives = new Dictionary<int, (TribesGhost Ghost, bool Dead)>();
        var currentGhosts = new HashSet<TribesGhost>();
        var removedActors = new List<TribesGhost>();
        double[] lastControl = null;

        // The recorder saw its own view ahead of the server: the client adds the recorded moves the server has not
        // acknowledged yet (rot.z += turnRot; viewPitch += pitch, clamped to ±88°). The server's acknowledged yaw is
        // the moves' running sum (measured to 1e-6 rad on Format 1.0, 1.1 and 1.2 recordings), so without them the
        // camera turns one round trip late. Each move covers the 32 ms tick from its time and turns across it.
        // The acknowledgement counts moves from 1 in Format 1.0/1.1 and from 0 in Format 1.2 (measured).
        int moveSeqBase = rec.VersionMinor >= 2 ? 0 : 1;
        var anchors = new List<(uint T, int Ghost, int FirstMove, float Yaw, float Pitch)>();
        var anchorTimes = new List<uint>();
        var moveTimes = rec.Moves.ConvertAll(m => m.TimeMs);
        const float MaxViewPitch = (float)(88 * Math.PI / 180);
        (float Yaw, float Pitch) PredictView((uint T, int Ghost, int FirstMove, float Yaw, float Pitch) a, double t)
        {
            float yaw = a.Yaw, pitch = a.Pitch;
            // At most one second of unacknowledged moves: more means the acknowledgement is not for these moves.
            for (int i = Math.Max(0, a.FirstMove); a.FirstMove >= 0 && i < rec.Moves.Count && i - a.FirstMove < 32; i++)
            {
                var m = rec.Moves[i];
                if (m.TimeMs > t) break;
                float f = (float)Math.Min(1.0, (t - m.TimeMs) / 32.0);
                yaw += m.Turn * f;
                pitch = Math.Clamp(pitch + m.Pitch * f, -MaxViewPitch, MaxViewPitch);
            }
            return (yaw, pitch);
        }

        foreach (var packet in rec.Packets)
        {
            // Never backwards: a resync after damage may land up to 5 s back, and every elapsed time here is unsigned.
            time = Math.Max(time, packet.TimeMs);
            if (stream.TerrainGravity is >= -100f and <= -1f) Gravity = stream.TerrainGravity;
            int before = marks.Count;
            if (warning != null)
            {
                try
                {
                    stream.ReadMessagePrefix(packet.Data);
                    recovered += marks.Count - before;
                }
                catch (TribesDecodeException) { DropMarksFrom(before); }
                continue;
            }
            try { stream.ReadPacket(packet.Data); }
            catch (TribesDecodeException e)
            {
                DropMarksFrom(before);
                warning = $"World decoding stopped at {time / 1000.0:F2}s: {e.Message}.";
                EndAllGhostSounds(time);   // the world stops here: no loop runs on to the end
                continue;
            }
            count++;
            {
                var pcs = stream.PlayerControl;
                bool player = stream.ControlGhost >= 0 && stream.ControlGhost < stream.Ghosts.Length &&
                              stream.Ghosts[stream.ControlGhost]?.Player != null && pcs is { HasPosition: true };
                var an = player
                    ? (time, stream.ControlGhost, stream.LastMoveAck >= 0 ? stream.LastMoveAck + 1 - moveSeqBase : -1, pcs.Yaw, pcs.Pitch)
                    : (time, -1, -1, 0f, 0f);
                if (anchors.Count == 0 || anchors[^1] with { T = time } != an) { anchors.Add(an); anchorTimes.Add(time); }
            }
            if (!sensed.Any() || !stream.VisibleList.Take(4).Select(w => (double)w).SequenceEqual(sensed[^1].Skip(1)))
                sensed.Add(stream.VisibleList.Take(4).Select(w => (double)w).Prepend(time).ToArray());
            info.Sync(time);
            SyncMissionReset();
            while (pairedDeaths < deathMarks.Count && marks[deathMarks[pairedDeaths].Index].Ms + 600 < time) PairDeath(deathMarks[pairedDeaths++]);
            currentGhosts.Clear();
            foreach (var g in stream.Ghosts)
            {
                if (g == null) continue;
                currentGhosts.Add(g);
                ownCue = null;
                if (g.Player == null && g.DataGroup >= 0 && g.HasPosition && Sane(g.X, g.Y, g.Z)) ShapeAudio(g, time);
                // Rain and snow sound as long as the weather is there (Snowfall::Image::render), not placed in the world.
                if (g.Precipitation > 0) StartWeather(g, time);
                // The scene draws the first mission's terrain: its palette and volumes come from the same mission
                // (a later mission's palette or .vol set on that terrain renders it as rainbow static).
                bool sceneMission = terrain == null || stream.MissionResets == terrainMission;
                // Each mission's own scene comes from the ghosts it created.
                MissionScan ms = null;
                if (g.Class is "SimVolume" or "SimPalette" or "SimTerrain" || g.Sky != null || g.Planet != null)
                {
                    int gm = GhostMission(g);
                    if (!missionScans.TryGetValue(gm, out ms)) missionScans[gm] = ms = new MissionScan();
                }
                if (g.Class == "SimVolume" && !string.IsNullOrWhiteSpace(g.Name))
                {
                    if (sceneMission && volumeSet.Add(g.Name)) volumes.Add(g.Name);
                    if (!ms.Volumes.Contains(g.Name, StringComparer.OrdinalIgnoreCase)) ms.Volumes.Add(g.Name);
                }
                else if (g.Class == "SimPalette" && !string.IsNullOrWhiteSpace(g.Name))
                {
                    if (sceneMission || palette == null) palette = g.Name;
                    ms.Palette = g.Name;
                }
                else if (g.Class == "SimTerrain" && !string.IsNullOrWhiteSpace(g.Name))
                {
                    ms.Terrain ??= new SceneTerrain(g.Name, g.X, g.Y, stream.TerrainVisibleDistance, stream.TerrainHazeDistance);
                    if (terrain == null)
                    {
                        terrain = ms.Terrain;
                        terrainMission = stream.MissionResets;
                    }
                }
                else if (g.Sky != null)
                {
                    if (skyDml == null && !string.IsNullOrWhiteSpace(g.Sky.Dml)) skyDml = g.Sky.Dml;
                    skyColor ??= ValidColor(g.Sky.SkyColor);
                    hazeColor ??= ValidColor(g.Sky.HazeColor);
                    if (ms.SkyDml == null && !string.IsNullOrWhiteSpace(g.Sky.Dml)) ms.SkyDml = g.Sky.Dml;
                    ms.Sky ??= ValidColor(g.Sky.SkyColor);
                    ms.Haze ??= ValidColor(g.Sky.HazeColor);
                }
                else if (g.Planet != null && (sun == null || ms.Sun == null))
                {
                    var planetSun = new SceneSun(g.Planet.Azimuth, g.Planet.Incidence,
                        ValidColor(g.Planet.Intensity) ?? new[] { 0.85f, 0.83f, 0.78f },
                        ValidColor(g.Planet.Ambient) ?? new[] { 0.35f, 0.38f, 0.42f });
                    sun ??= planetSun;
                    ms.Sun ??= planetSun;
                }

                if (g.Player != null)
                {
                    if (g.Index == stream.ControlGhost && !g.Player.Dead && stream.PlayerControl is { HasPosition: true } opc)
                    {
                        if (own == null || own.Player != g || own.Closed) ownRuns.Add(own = new OwnRun { Ghost = g.Index, Player = g, Start = time });
                        int acked = anchors[^1].FirstMove - 1;
                        if (acked >= 0 && acked < moveTimes.Count && time + 100.0 - moveTimes[acked] is >= 0 and < 2000)
                        {
                            ownLag = time - (moveTimes[acked] + 32.0);
                            // Positions from before the first acknowledgement came as late as this one.
                            if (!ownLagKnown) for (int i = 0; i < own.Path.Count; i++) own.Path[i] = own.Path[i] with { T = own.Path[i].T - ownLag };
                            ownLagKnown = true;
                        }
                        double at = time - ownLag;
                        if (own.Path.Count == 0 || at > own.Path[^1].T) own.Path.Add((at, opc.X, opc.Y, opc.Z, opc.VX, opc.VY, opc.VZ));
                        own.End = time; own.DeadVersion = g.Player.MoveVersion;
                        // The server sends its controlled player's position only here. Without this, its body jumps back to
                        // where it spawned when it dies, until the server's next update for it.
                        g.SetPosition(opc.X, opc.Y, opc.Z);
                    }
                    else if (own is { Closed: false } && own.Player == g)
                    {
                        // Dead: the server's first position for the body ends the path.
                        if (!g.Player.Dead || time - own.End > 1000) own.Closed = true;
                        else if (g.Player.MoveVersion != own.DeadVersion)
                        {
                            var l = own.Path[^1];
                            own.Closed = true;
                            if (Math.Abs(g.X - l.X) + Math.Abs(g.Y - l.Y) + Math.Abs(g.Z - l.Z) < 60)
                            { own.Path.Add((time, g.X, g.Y, g.Z, g.Player.VX, g.Player.VY, g.Player.VZ)); own.End = time; }
                        }
                    }
                    if (own is { Closed: false } && own.Player == g) ownCue = (own, g.X, g.Y, g.Z);
                    if (lives.TryGetValue(g.Index, out var last) && last.Ghost == g && !last.Dead && g.Player.Dead)
                    {
                        // The armor's die animations carry the death cry (animData SoundPlayerDeath); blown up plays its explosion.
                        if (g.DataBlock >= 0 && stream.Armors.TryGetValue(g.DataBlock, out var dArm))
                        {
                            int da = g.Player.DeathAnimation, snd = -1;
                            if (da >= 0 && da < dArm.AnimSounds.Length) snd = dArm.AnimSounds[da];
                            else if (g.Player.BlownUp && dArm.Explosion >= 0 && stream.ExplosionSounds.TryGetValue(dArm.Explosion, out int es)) snd = es;
                            if (snd >= 0 && stream.SoundNames.TryGetValue(snd, out var dWav) && !string.IsNullOrEmpty(dWav))
                            {
                                // From the body, the recorder's own too (as in the game: the death camera stays near it).
                                if (!g.HasPosition) AddSoundCue(time, dWav, 0, 0, 0, 0, 0.90, snd);
                                else AddSoundCue(time, dWav, 1, g.X, g.Y, g.Z + 1.0f, 0.90, snd);
                            }
                        }
                        string name = GhostPlayerName(g);
                        if (time > 0 && (!recentDeaths.TryGetValue(name, out uint prevD) || time - prevD >= 1000)) // not in a clip's catch-up
                        {
                            recentDeaths[name] = time;
                            deathMarks.Add((marks.Count, name));
                            marks.Add(new(time, "Death", name + " died", -1, -1, IsPovName(name), [name]));
                        }
                    }
                    lives[g.Index] = (g, g.Player.Dead);

                    // Locally controlled player's position/orientation arrives via PlayerControl (PSC),
                    // not Player::packUpdate. Mounted pilots follow their vehicle's live position.
                    float px = g.X, py = g.Y, pz = g.Z;
                    bool hasPlayerPos = g.HasPosition;
                    bool curContact = g.Player.Contact;
                    bool curJetting = g.Player.Jetting;
                    bool curMounted = false;
                    bool hasLocalVel = false;
                    float localVz = 0f;
                    if (g.Index == stream.ControlGhost && stream.PlayerControl is { HasPosition: true } lpc && !g.Player.Dead)
                    {
                        px = lpc.X; py = lpc.Y; pz = lpc.Z; hasPlayerPos = true;
                        curContact = lpc.Contact; curJetting = lpc.Jetting;
                        hasLocalVel = true; localVz = lpc.VZ;
                        int flags = (g.Player.Dead ? 1 : 0) | (lpc.Jetting ? 2 : 0) | (lpc.Crouching ? 4 : 0) | (lpc.Contact ? 8 : 0);
                        RecordPlayerSample(g, lpc.X, lpc.Y, lpc.Z, lpc.Yaw, lpc.Pitch, flags, PredictView(anchors[^1], time));
                    }
                    else if (g.Player.MountGhost >= 0 && g.Player.MountGhost < stream.Ghosts.Length &&
                             stream.Ghosts[g.Player.MountGhost] is { } mount)
                    {
                        float mx = mount.X, my = mount.Y, mz = mount.Z, myaw = mount.RotZ, mpitch = mount.RotX;
                        bool hasMountPos = mount.HasPosition;
                        if (mount.Index == stream.ControlGhost && stream.VehicleControl is { HasPosition: true } mvc)
                        {
                            mx = mvc.X; my = mvc.Y; mz = mvc.Z; myaw = mvc.RotZ; mpitch = mvc.RotX;
                            hasMountPos = true;
                        }
                        if (hasMountPos)
                        {
                            px = mx; py = my; pz = mz; hasPlayerPos = true;
                            curContact = false; curJetting = false; curMounted = true;
                            int flags = (g.Player.Dead ? 1 : 0) | 32; // bit 5 = mounted in vehicle
                            RecordPlayerSample(g, mx, my, mz, myaw, mpitch, flags);
                        }
                    }
                    else if (g.HasPosition)
                    {
                        int flags = (g.Player.Dead ? 1 : 0) | (g.Player.Jetting ? 2 : 0) | (g.Player.Crouching ? 4 : 0) | (g.Player.Contact ? 8 : 0);
                        RecordPlayerSample(g, g.X, g.Y, g.Z, g.RotZ, g.Player.Pitch, flags);
                    }

                    if (own?.Player == g && activeActors.TryGetValue(g, out var ownTrack)) own.Samples.Add(ownTrack.Actor.Samples);

                    // Released, dead, switched away, or out of ammo (an empty weapon held down fires nothing).
                    if (playerAudio.TryGetValue(g, out var loopPat) && loopPat.LoopItem >= 0 &&
                        (g.Player.Dead || !g.Player.Images[0].Trigger || !g.Player.Images[0].Ammo || g.Player.Images[0].Type != loopPat.LoopItem))
                    {
                        EndLoop(g, 0, time);
                        loopPat.LoopItem = -1;
                    }
                    if (g.Player.Dead || !g.Player.Images[1].Trigger) EndLoop(g, 5, time);
                    // Detect weapon firing, weapon switching, reload, spinup/spindown, hard landings, and footsteps
                    bool firedNow = false;
                    if (!playerAudio.TryGetValue(g, out var pat))
                    {
                        pat = new PlayerAudioTrack
                        {
                            WeaponItem = g.Player.Images[0].Type,
                            Trigger = g.Player.Images[0].Trigger && !g.Player.Dead,
                            AnimVersion = g.Player.AnimationVersion,
                            PrevContact = curContact,
                            PrevX = px, PrevY = py, PrevZ = pz,
                            PrevVZ = hasLocalVel ? localVz : 0f,
                            PrevMs = time,
                            CreatedMs = time,
                            HasPos = hasPlayerPos && Sane(px, py, pz)
                        };
                        if (pat.WeaponItem >= 0 && stream.Items.TryGetValue(pat.WeaponItem, out var initW))
                            pat.PrevWeaponImage = initW.Image;
                        for (int slot = 0; slot < 8; slot++)
                        {
                            pat.FireCounts[slot] = g.Player.Images[slot].FireCount;
                            pat.ImageTypes[slot] = g.Player.Images[slot].Type;
                        }
                        playerAudio[g] = pat;
                    }
                    else if (hasPlayerPos && Sane(px, py, pz))
                    {
                        var w0Img = g.Player.Images[0];
                        int curImgBlock = (w0Img.Type >= 0 && stream.Items.TryGetValue(w0Img.Type, out var curWItem)) ? curWItem.Image : -1;

                        // Weapon switch sound (sfxActivate = Pku_weap.wav)
                        if (w0Img.Type != pat.WeaponItem)
                        {
                            if (pat.Trigger && pat.PrevWeaponImage >= 0 &&
                                stream.ImageSpinDownSounds.TryGetValue(pat.PrevWeaponImage, out int sdSnd0) &&
                                stream.SoundNames.TryGetValue(sdSnd0, out var sdWav0))
                            {
                                AddSoundCue(time, sdWav0, 1, px, py, pz + 1.4f, 0.72, sdSnd0);
                                pat.Trigger = false;
                            }
                            if (w0Img.Type >= 0 && !g.Player.Dead && curImgBlock >= 0 &&
                                stream.ImageActivateSounds.TryGetValue(curImgBlock, out int actSnd) &&
                                stream.SoundNames.TryGetValue(actSnd, out var actWav))
                            {
                                AddSoundCue(time, actWav, 1, px, py, pz + 1.4f, 0.72, actSnd);
                            }
                            pat.WeaponItem = w0Img.Type;
                            pat.PrevWeaponImage = curImgBlock;
                            EndLoop(g, 4, time);
                            pat.ReadyAt = time + (uint)(1000 * Math.Clamp(stream.ImageActivateTimes.GetValueOrDefault(curImgBlock), 0f, 5f));
                        }

                        // Chaingun spin-up / spin-down (sfxSpinUp / sfxSpinDown)
                        bool curTrig = w0Img.Trigger && !g.Player.Dead && curImgBlock >= 0;
                        if (curTrig != pat.Trigger)
                        {
                            if (curTrig && stream.ImageSpinUpSounds.TryGetValue(curImgBlock, out int suSnd) &&
                                stream.SoundNames.TryGetValue(suSnd, out var suWav))
                            {
                                AddSoundCue(time, suWav, 1, px, py, pz + 1.4f, 0.75, suSnd);
                            }
                            else if (!curTrig && pat.PrevWeaponImage >= 0 &&
                                     stream.ImageSpinDownSounds.TryGetValue(pat.PrevWeaponImage, out int sdSnd) &&
                                     stream.SoundNames.TryGetValue(sdSnd, out var sdWav))
                            {
                                AddSoundCue(time, sdWav, 1, px, py, pz + 1.4f, 0.72, sdSnd);
                            }
                            pat.Trigger = curTrig;
                            pat.PrevWeaponImage = curImgBlock;
                        }

                        // Weapon fire + reload cues (sfxFire + sfxReload)
                        for (int slot = 0; slot < 8; slot++)
                        {
                            var img = g.Player.Images[slot];
                            // A newly mounted image brings its own fire count: the change on a switch is no shot
                            // (izzamap1part2.rec: 745 of 2,407 switches played the new weapon's fire sound).
                            if (img.Type != pat.ImageTypes[slot])
                            {
                                pat.ImageTypes[slot] = img.Type;
                                pat.FireCounts[slot] = img.FireCount;
                                if (slot == 1) EndLoop(g, 5, time);
                                continue;
                            }
                            if (img.Type >= 0 && img.FireCount != pat.FireCounts[slot])
                            {
                                pat.FireCounts[slot] = img.FireCount;
                                if (slot == 0)
                                {
                                    firedNow = true;
                                    EndLoop(g, 4, time);
                                    pat.ReadyAt = time + (uint)(1000 * Math.Clamp(stream.ImageFireTimes.GetValueOrDefault(curImgBlock) +
                                        stream.ImageReloadTimes.GetValueOrDefault(curImgBlock), 0f, 10f));
                                    if (g.Index == stream.ControlGhost) localFireSeq++;
                                }
                                if (stream.Items.TryGetValue(img.Type, out var item) && item.Image >= 0)
                                {
                                    if (stream.ImageFireSounds.TryGetValue(item.Image, out int sndBlock) &&
                                        stream.SoundNames.TryGetValue(sndBlock, out var wav))
                                    {
                                        // A spinning or sustained weapon's looping fire sound (chaingun, ELF) plays
                                        // while the trigger stays down. Its fire count changes on the press and again
                                        // on the release (trigger up): that second change is no shot.
                                        if (slot == 0 && stream.SoundLoops(sndBlock) &&
                                            stream.ImageMounts.TryGetValue(item.Image, out var mnt) && mnt[7] is 1 or 2)
                                        {
                                            if (img.Trigger && !g.Player.Dead)
                                            {
                                                StartLoop(g, 0, time, sndBlock, px, py, pz + 1.4f, 0.85, true);
                                                pat.LoopItem = img.Type;
                                            }
                                        }
                                        // A pack in use (shield, jammer) hums while it is on; switching it off is no sound.
                                        else if (slot == 1 && stream.SoundLoops(sndBlock))
                                        {
                                            if (img.Trigger && !g.Player.Dead) StartLoop(g, 5, time, sndBlock, px, py, pz + 1.4f, 0.5, true);
                                        }
                                        else AddSoundCue(time, wav, 1, px, py, pz + 1.4f, 0.85, sndBlock);
                                    }
                                    if (slot == 0 && stream.ImageReloadSounds.TryGetValue(item.Image, out int rSnd) &&
                                        stream.SoundNames.TryGetValue(rSnd, out var rWav) && !string.IsNullOrEmpty(rWav) &&
                                        !rWav.Contains("dryfire", StringComparison.OrdinalIgnoreCase))
                                    {
                                        float fireSec = stream.ImageFireTimes.TryGetValue(item.Image, out float ft) && ft > 0f ? ft : 0.25f;
                                        uint delayMs = (uint)Math.Clamp(fireSec * 1000f, 120f, 1500f);
                                        AddSoundCue(time + delayMs, rWav, 1, px, py, pz + 1.4f, 0.70, rSnd);
                                    }
                                }
                            }
                        }

                        // Hard landing clunk (animData SoundLandOnGround + local/velocity fallback) and footsteps
                        stream.Armors.TryGetValue(g.DataBlock, out var pArm);
                        if (g.Player.AnimationVersion != pat.AnimVersion)
                        {
                            pat.AnimVersion = g.Player.AnimationVersion;
                            int anim = g.Player.Animation;
                            if (!g.Player.Dead && pArm != null && anim is >= 0 and < 25 && anim < pArm.AnimSounds.Length &&
                                pArm.AnimSounds[anim] >= 0 && stream.SoundNames.TryGetValue(pArm.AnimSounds[anim], out var aWav) &&
                                !string.IsNullOrEmpty(aWav) && time - pat.LastLandMs >= 350)
                            {
                                AddSoundCue(time, aWav, 1, px, py, pz, 0.80, pArm.AnimSounds[anim]);
                                pat.LastLandMs = time;
                            }
                        }

                        float dt = time > pat.PrevMs ? (time - pat.PrevMs) / 1000f : 0f;
                        float estVz = hasLocalVel ? localVz : (pat.HasPos && dt > 0.015f && dt < 0.4f ? (pz - pat.PrevZ) / dt : pat.PrevVZ);
                        // Remote players already send authoritative landing animations (anim 15/16) above; only synthesize
                        // the local player's hard-landing clunk when vertical velocity genuinely slams to a stop on contact
                        // (not during normal hops or downhill skiing where VZ stays strongly negative along the slope).
                        if (g.Index == stream.ControlGhost && hasLocalVel && !pat.PrevContact && curContact &&
                            !g.Player.Dead && !curMounted && time - pat.LastLandMs >= 500)
                        {
                            float impactDvz = localVz - pat.PrevVZ;
                            if (pat.PrevVZ <= -16.5f && impactDvz >= 13.0f && localVz > pat.PrevVZ * 0.45f)
                            {
                                string landWav = null;
                                if (pArm != null)
                                {
                                    int ls = pArm.AnimSounds[16] >= 0 ? pArm.AnimSounds[16] : pArm.AnimSounds[15];
                                    if (ls >= 0) stream.SoundNames.TryGetValue(ls, out landWav);
                                }
                                landWav ??= "Land_On_Ground.wav";
                                double gain = Math.Clamp((impactDvz - 10f) / 22f, 0.45f, 0.85f);
                                AddSoundCue(time, landWav, 1, px, py, pz, gain);
                                pat.LastLandMs = time;
                            }
                        }

                        if (curContact && !curJetting && !g.Player.Dead && !curMounted && pat.HasPos && dt > 0.005f && dt < 0.5f)
                        {
                            float hd = MathF.Sqrt((px - pat.PrevX) * (px - pat.PrevX) + (py - pat.PrevY) * (py - pat.PrevY));
                            float hspeed = hd / dt;
                            if (hspeed is >= 2.8f and <= 15.0f)
                            {
                                pat.StepDist += hd;
                                if (pat.StepDist >= 3.0f && time - pat.LastStepMs >= 260)
                                {
                                    pat.StepDist = 0f;
                                    pat.LastStepMs = time;
                                    pat.RightFoot = !pat.RightFoot;
                                    if (pArm != null)
                                    {
                                        var feet = pat.RightFoot ? pArm.FootSoundsR : pArm.FootSoundsL;
                                        int fSnd = feet[0];
                                        if (fSnd >= 0 && stream.SoundNames.TryGetValue(fSnd, out var fWav) && !string.IsNullOrEmpty(fWav))
                                        {
                                            if (!footSoundIds.TryGetValue((g.DataBlock, pat.RightFoot), out int foot))
                                            {
                                                footSoundIds[(g.DataBlock, pat.RightFoot)] = foot = footSounds.Count;
                                                footSounds.Add(feet.Select(b => stream.SoundNames.TryGetValue(b, out var w) ? SoundFileId(w, b) : -1).ToArray());
                                            }
                                            AddSoundCue(time, fWav, 1, px, py, pz, 0.34, fSnd, foot);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                pat.StepDist = 0f;
                            }
                        }
                        else if (!curContact || curJetting)
                        {
                            pat.StepDist = 0f;
                        }

                        pat.PrevContact = curContact;
                        pat.PrevX = px; pat.PrevY = py; pat.PrevZ = pz;
                        if (!curContact || hasLocalVel) pat.PrevVZ = estVz;
                        else pat.PrevVZ = 0f;
                        pat.PrevMs = time;
                        pat.HasPos = true;
                    }
                    // The disc launcher's and the mortar's hum: loaded and ready in hand.
                    if (!g.Player.Dead && g.Player.Images[0] is { Type: >= 0, Ammo: true } hand && hasPlayerPos && Sane(px, py, pz) &&
                        stream.Items.TryGetValue(hand.Type, out var handItem) && stream.ImageReadySounds.TryGetValue(handItem.Image, out int humSnd) &&
                        stream.SoundLoops(humSnd))
                        StartLoop(g, 4, Math.Max(time, pat.ReadyAt), humSnd, px, py, pz + 1.4f, 0.45, true);
                    else EndLoop(g, 4, time);
                    // The recorder respawns as a new player ghost with its weapon already mounted: the mount plays the
                    // weapon's activate sound as a switch does, when control (and the Recorded camera) passes to it.
                    // The ghost arrives about 5 s before control. Not for the recording's first player ghost.
                    if (!pat.SpawnChecked && g.Index == stream.ControlGhost)
                    {
                        pat.SpawnChecked = true;
                        if (seenControlPlayer && time - pat.CreatedMs <= 10000 && !g.Player.Dead && hasPlayerPos && Sane(px, py, pz) &&
                            pat.PrevWeaponImage >= 0 && stream.ImageActivateSounds.TryGetValue(pat.PrevWeaponImage, out int spawnSnd) &&
                            stream.SoundNames.TryGetValue(spawnSnd, out var spawnWav))
                            AddSoundCue(time, spawnWav, 1, px, py, pz + 1.4f, 0.72, spawnSnd);
                        seenControlPlayer = true;
                    }
                    if (firedNow && activeActors.TryGetValue(g, out var ftr) && ftr.Actor.Samples.Count > 0)
                    {
                        var lastS = ftr.Actor.Samples[^1];
                        lastS[6] = (int)lastS[6] | 128; // bit 7 = fired muzzle flash
                    }
                    continue;
                }
                if (g.Projectile != null)
                {
                    var pr = g.Projectile;
                    float sx = g.X, sy = g.Y, sz = g.Z;
                    bool hasStart = g.HasPosition && Sane(sx, sy, sz);
                    if (!hasStart && pr.Shooter >= 0 && pr.Shooter < stream.Ghosts.Length &&
                        stream.Ghosts[pr.Shooter] is { HasPosition: true } shooter && Sane(shooter.X, shooter.Y, shooter.Z))
                    {
                        sx = shooter.X; sy = shooter.Y; sz = shooter.Z + 1.5f;
                        hasStart = true;
                    }
                    if (!hasStart && pr.HasExplodePosition && Sane(pr.EX, pr.EY, pr.EZ))
                    {
                        sx = pr.EX; sy = pr.EY; sz = pr.EZ;
                        hasStart = true;
                    }
                    if (hasStart)
                    {
                        ExpandBounds(sx, sy, sz);
                        if (!activeActors.TryGetValue(g, out var tr))
                        {
                            string shape = stream.ShapeOf(g) ?? "";
                            var actor = new SceneActor(g.Index, "Projectile", g.Class, shape, "", pr.Shooter, g.Team, g.Class, new List<double[]>());
                            tr = new ActorTrack { Actor = actor };
                            activeActors[g] = tr;
                            actors.Add(actor);
                        }
                        bool isBeam = pr.HasEnd && Sane(pr.EndX, pr.EndY, pr.EndZ);
                        float ax = isBeam ? pr.EndX : pr.VX, ay = isBeam ? pr.EndY : pr.VY, az = isBeam ? pr.EndZ : pr.VZ;
                        if (!Sane(ax, ay, az)) { ax = ay = az = 0; isBeam = false; }
                        int rest = 0;
                        if (g.Class == "Grenade" && !isBeam)
                        {
                            // Launcher grenades and mortars: the full velocity comes only at launch, bounces and rest
                            // (zero), in flight just its direction; carry it under gravity in between.
                            if (!tr.HasSample || pr.VX != tr.RecvVX || pr.VY != tr.RecvVY || pr.VZ != tr.RecvVZ)
                            {
                                tr.RecvVX = pr.VX; tr.RecvVY = pr.VY; tr.RecvVZ = pr.VZ; tr.RecvMs = time;
                            }
                            // At rest the server sends a near-zero velocity, not an exact zero; a full velocity comes
                            // only at launch, bounces and rest, so a bounce this slow is rest too.
                            if (Math.Abs(pr.VX) + Math.Abs(pr.VY) + Math.Abs(pr.VZ) < 0.5f) { ax = ay = az = 0; rest = 4; }
                            else az = tr.RecvVZ + Gravity * (time - tr.RecvMs) / 1000f;
                        }
                        // A bullet (plasma, blaster, chaingun) sends its launch point and how long it had flown when it
                        // came into scope; it explodes ExplodeMs after launch, with no position.
                        bool bullet = g.Class == "Bullet" && !isBeam && g.HasPosition;
                        if (bullet && pr.ElapsedMs > 0) { float e = pr.ElapsedMs / 1000f; sx += ax * e; sy += ay * e; sz += az * e; }
                        float px = pr.Exploded && pr.HasExplodePosition && Sane(pr.EX, pr.EY, pr.EZ) ? pr.EX : sx;
                        float py = pr.Exploded && pr.HasExplodePosition && Sane(pr.EX, pr.EY, pr.EZ) ? pr.EY : sy;
                        float pz = pr.Exploded && pr.HasExplodePosition && Sane(pr.EX, pr.EY, pr.EZ) ? pr.EZ : sz;
                        // Exploded with no impact position: a bullet at ExplodeMs after launch; a disc that exploded
                        // "here" carried along its velocity from the last sample, as on ghost deletion below.
                        if (pr.Exploded && !(pr.HasExplodePosition && Sane(pr.EX, pr.EY, pr.EZ)) && tr.HasSample && !isBeam)
                        {
                            if ((tr.LastFlags & 1) != 0) { px = tr.LastX; py = tr.LastY; pz = tr.LastZ; }  // already placed
                            else if (bullet && pr.ExplodeMs >= 0)
                            {
                                // The server notices the hit at the end of a 32 ms tick: one tick back is before the
                                // surface, not up to 1.8 m (a plasma bolt's tick) inside it.
                                float t = Math.Max(0, pr.ExplodeMs - 32) / 1000f;
                                if (Sane(g.X + ax * t, g.Y + ay * t, g.Z + az * t)) { px = g.X + ax * t; py = g.Y + ay * t; pz = g.Z + az * t; }
                            }
                            else
                            {
                                float dt = Math.Clamp((time - tr.LastMs) / 1000f, 0f, 3.0f);
                                float gAcc = g.Class == "Grenade" && (tr.LastFlags & 4) == 0 ? Gravity : 0f;
                                float ex = tr.LastX + tr.LastVX * dt, ey = tr.LastY + tr.LastVY * dt, ez = tr.LastZ + tr.LastVZ * dt + 0.5f * gAcc * dt * dt;
                                if (Sane(ex, ey, ez)) { px = ex; py = ey; pz = ez; }
                            }
                        }
                        int flags = (pr.Exploded ? 1 : 0) | (isBeam ? 2 : 0) | rest;
                        // Discs, plasma, rockets and missiles sound while they fly.
                        if (flags == 0 && !explodedProjectiles.Contains(g) &&
                            stream.ProjectileSounds.TryGetValue((g.DataGroup, g.DataBlock), out int flySnd) && stream.SoundLoops(flySnd))
                            StartLoop(g, 6, time, flySnd, px, py, pz, 0.7, true);
                        else EndLoop(g, 6, time);
                        bool changed = !tr.HasSample || pr.Version != tr.LastVersion || flags != tr.LastFlags ||
                            Math.Abs(px - tr.LastX) + Math.Abs(py - tr.LastY) + Math.Abs(pz - tr.LastZ) > 0.1f;
                        if (changed)
                        {
                            tr.Actor.Samples.Add(new[] { (double)time, R2(px), R2(py), R2(pz), R2(ax), R2(ay), R2(az), (double)flags });
                            tr.LastX = px; tr.LastY = py; tr.LastZ = pz;
                            tr.LastVX = isBeam ? 0 : ax; tr.LastVY = isBeam ? 0 : ay; tr.LastVZ = isBeam ? 0 : az;
                            tr.LastMs = time; tr.LastFlags = flags; tr.LastVersion = pr.Version; tr.HasSample = true;
                        }
                        if (pr.Exploded && explodedProjectiles.Add(g))
                        {
                            int ekind = ResolveExplosionKind(g, pr.ExplosionBlock, out float escale);
                            explosions.Add(new[] { (double)time, R2(px), R2(py), R2(pz), ekind, R2(escale) });
                            string expWav = ExplosionWav(g, pr.ExplosionBlock, out int expSnd);
                            if (expWav != null) AddSoundCue(time, expWav, 1, px, py, pz, 0.90, expSnd);
                        }
                        else if (g.Class == "LaserProjectile" && pr.Hit && isBeam && explodedProjectiles.Add(g))
                        {
                            explosions.Add(new[] { (double)time, R2(pr.EndX), R2(pr.EndY), R2(pr.EndZ), 7, 0.85 });
                            AddSoundCue(time, "laserhit.wav", 1, pr.EndX, pr.EndY, pr.EndZ, 0.78);
                        }
                    }
                    continue;
                }
                if (g.Class == "Mine")
                {
                    // Hand grenades and mines are MineData items (stock grenade.cs throws one per grenade):
                    // track their flight like a projectile; flag 4 = at rest (no gravity, no timeout).
                    if (g.HasPosition && Sane(g.X, g.Y, g.Z))
                    {
                        ExpandBounds(g.X, g.Y, g.Z);
                        if (!activeActors.TryGetValue(g, out var tr))
                        {
                            var actor = new SceneActor(g.Index, "Projectile", "Mine", stream.ShapeOf(g) ?? "", "", -1, g.Team, "Mine", new List<double[]>());
                            tr = new ActorTrack { Actor = actor };
                            activeActors[g] = tr;
                            actors.Add(actor);
                            if (!g.AtRest && MathF.Sqrt(g.VX * g.VX + g.VY * g.VY + g.VZ * g.VZ) > 2.5f)
                                AddSoundCue(time, "throwitem.wav", 1, g.X, g.Y, g.Z, 0.72);
                        }
                        // The server resends the position about once a second but not the velocity: carry it under
                        // gravity (20 m/s², measured from the throw and the next correction).
                        bool moved = Math.Abs(g.X - tr.LastX) + Math.Abs(g.Y - tr.LastY) + Math.Abs(g.Z - tr.LastZ) > 0.05f;
                        if (!tr.HasSample || g.VX != tr.RecvVX || g.VY != tr.RecvVY || g.VZ != tr.RecvVZ)
                        {
                            tr.RecvVX = g.VX; tr.RecvVY = g.VY; tr.RecvVZ = g.VZ; tr.RecvMs = time;
                        }
                        float fall = Gravity * (time - tr.RecvMs) / 1000f;
                        float mvx = g.AtRest ? 0 : tr.RecvVX, mvy = g.AtRest ? 0 : tr.RecvVY, mvz = g.AtRest ? 0 : tr.RecvVZ + fall;
                        int flags = g.AtRest ? 4 : 0;
                        // "At rest" arrives a few ms before its position: wait for the position instead of snapping
                        // back, but not past 250 ms (the position may already have come).
                        if (!g.AtRest || tr.LastFlags != 0) tr.RestSeenMs = -1;
                        else if (tr.RestSeenMs < 0) tr.RestSeenMs = time;
                        bool restBeforePos = g.AtRest && tr.LastFlags == 0 && !moved && time - tr.RestSeenMs < 250;
                        if (!restBeforePos && !explodedProjectiles.Contains(g) && (!tr.HasSample || flags != tr.LastFlags || moved))
                        {
                            tr.Actor.Samples.Add(new[] { (double)time, R2(g.X), R2(g.Y), R2(g.Z), R2(mvx), R2(mvy), R2(mvz), (double)flags });
                            tr.LastX = g.X; tr.LastY = g.Y; tr.LastZ = g.Z;
                            tr.LastVX = mvx; tr.LastVY = mvy; tr.LastVZ = mvz;
                            tr.LastMs = time; tr.LastFlags = flags; tr.HasSample = true;
                        }
                        // Mine::Detonate destroys it (damage state 2) about half a second before the ghost goes away.
                        if (g.DamageState == 2 && tr.HasSample && explodedProjectiles.Add(g))
                        {
                            // At rest (its rest sample may still be held back): where it lies. In flight: carried on.
                            float dt = g.AtRest ? 0f : Math.Clamp((time - tr.LastMs) / 1000f, 0f, 3.0f);
                            float ga = (tr.LastFlags & 4) == 0 ? Gravity : 0f;
                            float ex = g.AtRest ? g.X : tr.LastX + tr.LastVX * dt, ey = g.AtRest ? g.Y : tr.LastY + tr.LastVY * dt;
                            float ez = g.AtRest ? g.Z : tr.LastZ + tr.LastVZ * dt + 0.5f * ga * dt * dt;
                            int ekind = ResolveExplosionKind(g, -1, out float escale);
                            explosions.Add(new[] { (double)time, R2(ex), R2(ey), R2(ez), ekind, R2(escale) });
                            if (ExplosionWav(g, -1, out int mineSnd) is string mwav) AddSoundCue(time, mwav, 1, ex, ey, ez, 0.90, mineSnd);
                            tr.Actor.Samples.Add(new[] { (double)time, R2(ex), R2(ey), R2(ez), 0, 0, 0, 16.0 });
                            tr.HasSample = false; // hidden already: the ghost's deletion adds nothing
                        }
                    }
                    continue;
                }
                if (g.Class is "Flier" or "Vehicle")
                {
                    float vx = g.X, vy = g.Y, vz = g.Z, vrx = g.RotX, vry = g.RotY, vrz = g.RotZ;
                    bool hasVehPos = g.HasPosition;
                    if (g.Index == stream.ControlGhost && stream.VehicleControl is { HasPosition: true } vc)
                    {
                        vx = vc.X; vy = vc.Y; vz = vc.Z; vrx = vc.RotX; vry = vc.RotY; vrz = vc.RotZ;
                        hasVehPos = true;
                    }
                    if (hasVehPos && Sane(vx, vy, vz))
                    {
                        if (stream.VehicleSounds.TryGetValue((g.DataGroup, g.DataBlock), out var vs))
                        {
                            if (!vehicleAudio.TryGetValue(g, out var va)) va = (g.FireCount, g.CrashCount);
                            // As the game's client: the idle sound runs as long as the vehicle is there, and state 2 (under
                            // power) adds the engine. Mount and dismount come as the server's sound events.
                            if (g.DamageState == 2) EndLoop(g, 8, time);
                            else if (vs[4] >= 0 && stream.SoundLoops(vs[4])) StartLoop(g, 8, time, vs[4], vx, vy, vz, 0.5, true);
                            if (g.MachineState != 2) EndLoop(g, 7, time);
                            else if (vs[5] >= 0 && stream.SoundLoops(vs[5])) StartLoop(g, 7, time, vs[5], vx, vy, vz, 0.7, true);
                            if (g.FireCount != va.Fire && vs[0] >= 0 && stream.SoundNames.TryGetValue(vs[0], out var shotWav))
                                AddSoundCue(time, shotWav, 1, vx, vy, vz, 0.85, vs[0]);
                            if (g.CrashCount != va.Crash && vs[1] >= 0 && stream.SoundNames.TryGetValue(vs[1], out var crashWav))
                                AddSoundCue(time, crashWav, 1, vx, vy, vz, 0.85, vs[1]);
                            vehicleAudio[g] = (g.FireCount, g.CrashCount);
                        }
                        ExpandBounds(vx, vy, vz);
                        if (!activeActors.TryGetValue(g, out var tr))
                        {
                            string shape = stream.ShapeOf(g) ?? "";
                            var actor = new SceneActor(g.Index, "Vehicle", g.Class, shape, "", -1, g.Team, string.IsNullOrEmpty(shape) ? g.Class : shape, new List<double[]>());
                            tr = new ActorTrack { Actor = actor };
                            activeActors[g] = tr;
                            actors.Add(actor);
                        }
                        bool changed = !tr.HasSample ||
                            Math.Abs(vx - tr.LastX) + Math.Abs(vy - tr.LastY) + Math.Abs(vz - tr.LastZ) > 0.08f ||
                            Math.Abs(vrz - tr.LastYaw) > 0.015f || Math.Abs(vrx - tr.LastPitch) > 0.015f;
                        if (changed)
                        {
                            tr.Actor.Samples.Add(new[] { (double)time, R2(vx), R2(vy), R2(vz), R3(vrz), R3(vrx), R3(vry), 0.0 });
                            tr.LastX = vx; tr.LastY = vy; tr.LastZ = vz; tr.LastYaw = vrz; tr.LastPitch = vrx; tr.HasSample = true;
                        }
                    }
                    continue;
                }
                if (g.HasPosition && Sane(g.X, g.Y, g.Z) &&
                    g.Class is "InteriorShape" or "FearInteriorShape" or "StaticShape" or "Turret" or "Sensor" or "Moveable" or "Item" &&
                    GhostMission(g) == stream.MissionResets)
                {
                    ExpandBounds(g.X, g.Y, g.Z);
                    bool isInterior = g.Class is "InteriorShape" or "FearInteriorShape";
                    string kind = isInterior ? "Interior"
                        : g.Class is "Turret" or "Sensor" ? g.Class
                        : g.Class == "Item" ? "Item" : "Static";
                    string shape = isInterior ? (g.Name ?? "") : (stream.ShapeOf(g) ?? "");
                    string name = g.Name ?? (string.IsNullOrEmpty(shape) ? g.Class : shape);
                    bool solid = g.Class == "Item" ? g.Collides : !stream.NoCollision.Contains((g.DataGroup, g.DataBlock));
                    if (g.Class == "Moveable")
                    {
                        // Doors and elevators stay too, where last seen. Each has a path of its own.
                        var mkey = ("Moveable", shape, g.Path, g.DataBlock, 0);
                        if (!persistedStatics.TryGetValue(mkey, out var mover))
                            persistedStatics[mkey] = mover = new SceneStatic(g.Index, kind, name, shape, g.Team,
                                (float)R2(g.X), (float)R2(g.Y), (float)R2(g.Z),
                                (float)R3(g.RotX), (float)R3(g.RotY), (float)R3(g.RotZ), missionStartMs, uint.MaxValue, null, new(), new(), solid);
                        AddMove(mover.Moves, g, time);
                        AddDamage(mover.Damage, g, time);
                    }
                    else if (g.Class == "Item")
                    {
                        uint startMs = activeStatics.TryGetValue(g, out var prevS) ? prevS.StartMs : time;
                        activeStatics[g] = new SceneStatic(g.Index, kind, name, shape, g.Team,
                            (float)R2(g.X), (float)R2(g.Y), (float)R2(g.Z),
                            (float)R3(g.RotX), (float)R3(g.RotY), (float)R3(g.RotZ), startMs, uint.MaxValue, Solid: solid);
                    }
                    else
                    {
                        // Map fixtures (buildings, stations, generators, forcefields, base turrets/sensors) are
                        // permanent for the mission even when they leave the recording player's network scope.
                        // Deployables persist from first sight until destroyed (DamageState == 2) or mission reset.
                        var skey = (kind, shape.ToLowerInvariant(), (int)MathF.Round(g.X * 2f), (int)MathF.Round(g.Y * 2f), (int)MathF.Round(g.Z * 2f));
                        TurretTrack turret = null;
                        if (g.Class == "Turret")
                        {
                            if (!turrets.TryGetValue(skey, out turret)) turrets[skey] = turret = new TurretTrack();
                            turret.Add(g, time);
                        }
                        persistedStatics.TryGetValue(skey, out var prev);
                        var damage = isInterior ? null : prev?.Damage ?? new();
                        if (damage != null) AddDamage(damage, g, time);
                        var targets = prev?.Targets;
                        if (stream.TargetName(g) is string target && (targets == null || targets[^1].Team != g.Team || targets[^1].Name != target))
                            (targets ??= new()).Add(new SceneTarget(time, g.Team, target));
                        string icon = targets != null && stream.Fixtures.TryGetValue((g.DataGroup, g.DataBlock), out var fixture) ? fixture.Icon : null;
                        if (!isInterior && IsDeployableShape(shape))
                        {
                            if (g.DamageState == 2)
                            {
                                turrets.Remove(skey);
                                if (persistedStatics.Remove(skey)) allStatics.Add(prev with { EndMs = time });
                            }
                            else
                            {
                                persistedStatics[skey] = new SceneStatic(g.Index, kind, name, shape, g.Team,
                                    (float)R2(g.X), (float)R2(g.Y), (float)R2(g.Z),
                                    (float)R3(g.RotX), (float)R3(g.RotY), (float)R3(g.RotZ), prev?.StartMs ?? time, uint.MaxValue, turret?.Samples, null, damage, solid, icon, targets);
                            }
                        }
                        else
                        {
                            persistedStatics[skey] = new SceneStatic(g.Index, kind, name, shape, g.Team,
                                (float)R2(g.X), (float)R2(g.Y), (float)R2(g.Z),
                                (float)R3(g.RotX), (float)R3(g.RotY), (float)R3(g.RotZ), missionStartMs, uint.MaxValue, turret?.Samples, null, damage, solid, icon, targets);
                        }
                    }
                }
            }
            ownCue = null;
            var removedStatics = new List<TribesGhost>();
            foreach (var kv in activeStatics)
                if (!currentGhosts.Contains(kv.Key)) removedStatics.Add(kv.Key);
            foreach (var oldS in removedStatics)
            {
                allStatics.Add(activeStatics[oldS] with { EndMs = time });
                activeStatics.Remove(oldS);
            }
            foreach (var gone in shapeAudio.Keys.Concat(openLoops.Keys.Select(k => k.G)).Where(sg => !currentGhosts.Contains(sg)).Distinct().ToList())
                EndGhostSounds(gone, time);
            removedActors.Clear();
            foreach (var kv in activeActors)
                if (!currentGhosts.Contains(kv.Key)) removedActors.Add(kv.Key);
            foreach (var deadGhost in removedActors)
            {
                var tr = activeActors[deadGhost];
                if (tr.HasSample)
                {
                    if (tr.Actor.Kind == "Projectile")
                    {
                        // Grenades, mortars, and some discs detonate on ghost deletion without a separate Exploded update.
                        // Not mines and hand grenades: they detonate by damage state 2, and are deleted unexploded
                        // when they leave the recorder's scope.
                        if (explodedProjectiles.Add(deadGhost) &&
                            (deadGhost.Class is "RocketDumb" or "Grenade" or "SeekingMissile" ||
                             (deadGhost.Class == "Bullet" && (tr.Actor.Shape.Contains("plasma", StringComparison.OrdinalIgnoreCase) || tr.Actor.Shape.Contains("fusion", StringComparison.OrdinalIgnoreCase)))))
                        {
                            float dt = Math.Clamp((time - tr.LastMs) / 1000f, 0f, 3.0f);
                            float gAcc = deadGhost.Class == "Grenade" && (tr.LastFlags & 4) == 0 ? Gravity : 0f;
                            float ex = tr.LastX + tr.LastVX * dt;
                            float ey = tr.LastY + tr.LastVY * dt;
                            float ez = tr.LastZ + tr.LastVZ * dt + 0.5f * gAcc * dt * dt;
                            if (Sane(ex, ey, ez))
                            {
                                int ekind = ResolveExplosionKind(deadGhost, -1, out float escale);
                                explosions.Add(new[] { (double)time, R2(ex), R2(ey), R2(ez), ekind, R2(escale) });
                                if (ExplosionWav(deadGhost, -1, out int deadSnd) is string dwav) AddSoundCue(time, dwav, 1, ex, ey, ez, 0.90, deadSnd);
                            }
                        }
                        tr.Actor.Samples.Add(new[] { (double)time, R2(tr.LastX), R2(tr.LastY), R2(tr.LastZ), 0, 0, 0, 16.0 });
                    }
                    else if (tr.Actor.Kind == "Player")
                        tr.Actor.Samples.Add(new[] { (double)time, R2(tr.LastX), R2(tr.LastY), R2(tr.LastZ), R3(tr.LastYaw), R3(tr.LastPitch), 16.0, -1.0, -1.0 });
                    else
                        tr.Actor.Samples.Add(new[] { (double)time, R2(tr.LastX), R2(tr.LastY), R2(tr.LastZ), R3(tr.LastYaw), R3(tr.LastPitch), 0.0, 16.0 });
                }
                activeActors.Remove(deadGhost);
                playerAudio.Remove(deadGhost);
            }

            foreach (var tkv in stream.Teams)
            {
                if (tkv.Key < 0 || tkv.Key > 7) continue;
                // Each new server score stands, falls included (deathmatch and C&H scores go down). Captures counted
                // from messages run ahead of a stale 1.11 score (sent when Tab is pressed) until it changes.
                int srv = tkv.Value.Score;
                if (!lastServerScores.TryGetValue(tkv.Key, out int prevSrv) || prevSrv != srv)
                {
                    // A rise just ahead of its capture message: that message adds nothing more.
                    if (lastServerScores.ContainsKey(tkv.Key) && srv > prevSrv && srv > lastTeamScores.GetValueOrDefault(tkv.Key))
                        serverRiseMs[tkv.Key] = time;
                    lastServerScores[tkv.Key] = srv;
                    RecordTeamScore(tkv.Key, srv, fromServer: true);
                }
            }

            if (stream.ControlGhost >= 0 && stream.ControlGhost < stream.Ghosts.Length)
            {
                var cg = stream.Ghosts[stream.ControlGhost];
                double[] ctrlSample = null;
                double[] hudSample = null;
                (float Yaw, float Pitch)? view = null;
                if (cg?.Player != null && stream.PlayerControl is { HasPosition: true } pc && Sane(pc.X, pc.Y, pc.Z))
                {
                    ExpandBounds(pc.X, pc.Y, pc.Z);
                    view = PredictView(anchors[^1], time);
                    ctrlSample = new[] { (double)time, 0.0, stream.ControlGhost, R2(pc.X), R2(pc.Y), R2(pc.Z), R3(pc.Yaw), R3(pc.Pitch), -1.0, 0.0 };
                    float maxE = cg.DataBlock >= 0 && stream.Armors.TryGetValue(cg.DataBlock, out var arm) && arm.MaxEnergy > 1f ? arm.MaxEnergy : 60f;
                    double health = Math.Clamp(1.0 - cg.Player.Damage, 0.0, 1.0);
                    double energy = Math.Clamp(pc.Energy / maxE, 0.0, 1.0);
                    int wId = WeaponShapeId(cg);
                    int pId = PackShapeId(cg);
                    int ammo = -1;
                    int wItem = cg.Player.Images[0].Type;
                    if (wItem >= 0 && stream.Items.TryGetValue(wItem, out var wi) && wi.Image >= 0 &&
                        stream.ImageAmmoTypes.TryGetValue(wi.Image, out int ammoItem) &&
                        ammoItem >= 0 && ammoItem < stream.Inventory.Length)
                        ammo = stream.Inventory[ammoItem];
                    int grenades = CountInventoryByName("Grenade");
                    int mines = CountInventoryByName("Mine");
                    int kit = CountInventoryByName("Repair Kit");
                    hudSample = new[] { (double)time, R3(health), R3(energy), R2(stream.DamageFlash), wId, ammo, pId, grenades, mines, kit, localFireSeq, pc.Sensor };
                }
                else if (cg?.Class is "Flier" or "Vehicle" && stream.VehicleControl is { HasPosition: true } vc && Sane(vc.X, vc.Y, vc.Z))
                {
                    ExpandBounds(vc.X, vc.Y, vc.Z);
                    ctrlSample = new[] { (double)time, 2.0, stream.ControlGhost, R2(vc.X), R2(vc.Y), R2(vc.Z), R3(vc.RotZ), R3(vc.RotX), -1.0, R3(vc.RotY) };
                    hudSample = new[] { (double)time, R3(Math.Clamp(1.0 - vc.Damage, 0.0, 1.0)), R3(Math.Clamp(vc.Energy, 0.0, 1.0)), R2(stream.DamageFlash), -1, -1, -1, 0, 0, 0, localFireSeq, vc.Sensor };
                }
                else if (cg?.Class == "Turret" && cg.TurretSteered && cg.HasPosition)
                {
                    // ponytail: the turret's foot and an upright turn; the page adds the height of its eye.
                    ctrlSample = new[] { (double)time, 3.0, stream.ControlGhost, R2(cg.X), R2(cg.Y), R2(cg.Z), R3(cg.RotZ + cg.TurretRot * 2 * Math.PI), R3(cg.TurretElev), -1.0, 0.0 };
                }
                else if (cg?.Class == "ObserverCamera" && stream.ObserverControl is { Mode: >= 0 } oc)
                {
                    float ox = oc.HasPosition && Sane(oc.X, oc.Y, oc.Z) ? oc.X : 0f;
                    float oy = oc.HasPosition && Sane(oc.X, oc.Y, oc.Z) ? oc.Y : 0f;
                    float oz = oc.HasPosition && Sane(oc.X, oc.Y, oc.Z) ? oc.Z : 0f;
                    if (oc.HasPosition && Sane(ox, oy, oz)) ExpandBounds(ox, oy, oz);
                    ctrlSample = new[] { (double)time, 10.0 + oc.Mode, stream.ControlGhost, R2(ox), R2(oy), R2(oz), R3(oc.RotZ), R3(oc.RotX), (double)oc.OrbitGhost, R2(oc.Distance) };
                }
                if (ctrlSample != null)
                {
                    bool diff = lastControl == null ||
                        ctrlSample[1] != lastControl[1] || ctrlSample[2] != lastControl[2] || ctrlSample[8] != lastControl[8] ||
                        Math.Abs(ctrlSample[3] - lastControl[3]) + Math.Abs(ctrlSample[4] - lastControl[4]) + Math.Abs(ctrlSample[5] - lastControl[5]) > 0.05 ||
                        Math.Abs(ctrlSample[6] - lastControl[6]) > 0.015 || Math.Abs(ctrlSample[7] - lastControl[7]) > 0.015 ||
                        Math.Abs(ctrlSample[9] - lastControl[9]) > 0.1;
                    if (diff)
                    {
                        // The server's angles decide when a sample is due (the moves between packets are added
                        // after this loop); the sample shows the recorder's view.
                        lastControl = ctrlSample;
                        if (view is { } v)
                        {
                            ctrlSample = (double[])ctrlSample.Clone();
                            ctrlSample[6] = R3(v.Yaw); ctrlSample[7] = R3(v.Pitch);
                        }
                        controls.Add(ctrlSample);
                    }
                }
                if (hudSample != null)
                {
                    bool hdiff = lastHud == null ||
                        Math.Abs(hudSample[1] - lastHud[1]) > 0.01 ||
                        Math.Abs(hudSample[2] - lastHud[2]) > 0.015 ||
                        Math.Abs(hudSample[3] - lastHud[3]) > 0.02 ||
                        hudSample[4] != lastHud[4] || hudSample[5] != lastHud[5] || hudSample[6] != lastHud[6] ||
                        hudSample[7] != lastHud[7] || hudSample[8] != lastHud[8] || hudSample[9] != lastHud[9] ||
                        hudSample[10] != lastHud[10] || hudSample[11] != lastHud[11];
                    if (hdiff) { hudSamples.Add(hudSample); lastHud = hudSample; }
                }
            }

            if (route.Count > 0 && (long)time - route[^1].Ms < 200) continue;
            var c = stream.PlayerControl;
            var cgRoute = stream.ControlGhost >= 0 && stream.ControlGhost < stream.Ghosts.Length ? stream.Ghosts[stream.ControlGhost] : null;
            if (cgRoute?.Player != null && c?.HasPosition == true)
                route.Add(new(time, c.X, c.Y, c.Z, stream.ControlGhost));
            else if (cgRoute?.Class is "Flier" or "Vehicle" && stream.VehicleControl is { HasPosition: true } rvc)
                route.Add(new(time, rvc.X, rvc.Y, rvc.Z, stream.ControlGhost));
        }
        while (pairedDeaths < deathMarks.Count) PairDeath(deathMarks[pairedDeaths++]);

        // Put the recorder's player where its client showed it at each time (see OwnRun): its samples, its camera and its
        // sounds. Where its path moved but no packet had come yet, add samples.
        void Retime(List<double[]> list, OwnRun run, int xi, Func<double[], bool> mine)
        {
            int lo = list.FindIndex(s => s[0] >= run.Start);
            if (lo < 0) return;
            int hi = lo;
            while (hi < list.Count && list[hi][0] <= run.End) hi++;
            var res = new List<double[]>();
            double[] prev = null;
            int pi = 0;
            for (int i = lo; i < hi; i++)
            {
                var s = list[i];
                if (!mine(s)) { res.Add(s); prev = null; continue; }
                for (; pi < run.Path.Count && run.Path[pi].T < s[0] - 40; pi++)
                {
                    var p = run.Path[pi];
                    if (prev == null || p.T < prev[0] + 40 ||
                        Math.Abs(p.X - prev[xi]) + Math.Abs(p.Y - prev[xi + 1]) + Math.Abs(p.Z - prev[xi + 2]) <= 0.05) continue;
                    prev = (double[])prev.Clone();
                    prev[0] = Math.Round(p.T); prev[xi] = R2(p.X); prev[xi + 1] = R2(p.Y); prev[xi + 2] = R2(p.Z);
                    int ai = anchorTimes.BinarySearch((uint)p.T);
                    if (ai < 0) ai = ~ai - 1;
                    if (ai >= 0 && anchors[ai].Ghost == run.Ghost)
                    {
                        var view = PredictView(anchors[ai], p.T);
                        prev[xi + 3] = R3(view.Yaw); prev[xi + 4] = R3(view.Pitch);
                    }
                    if (xi == 1) prev[6] = (int)prev[6] & ~128; // one muzzle flash per shot
                    res.Add(prev);
                }
                var (x, y, z) = run.At(s[0]);
                s[xi] = R2(x); s[xi + 1] = R2(y); s[xi + 2] = R2(z);
                res.Add(prev = s);
            }
            list.RemoveRange(lo, hi - lo);
            list.InsertRange(lo, res);
        }
        foreach (var run in ownRuns)
        {
            Retime(controls, run, 3, s => s[1] == 0 && s[2] == run.Ghost);
            foreach (var list in run.Samples) Retime(list, run, 1, s => ((int)s[6] & (16 | 32)) == 0);
        }
        foreach (var (cue, run, x, y, z) in ownCues)
        {
            var now = run.At(cue[0]);
            cue[3] = R2(cue[3] + now.X - x); cue[4] = R2(cue[4] + now.Y - y); cue[5] = R2(cue[5] + now.Z - z);
        }

        // The recorder's camera turns on every tick, not only when a packet arrives: between two player control
        // samples, add one at each tick end where a recorded move turns the view. Position moves between them only
        // where the viewer would move it (sampleControl in renderer3d.js); otherwise it holds.
        if (moveTimes.Count > 0 && controls.Count > 1)
        {
            var dense = new List<double[]>(controls.Count);
            for (int i = 0; i < controls.Count; i++)
            {
                var a = controls[i];
                dense.Add(a);
                if (a[1] != 0 || i + 1 == controls.Count) continue;
                var b = controls[i + 1];
                bool glide = b[1] == a[1] && b[2] == a[2] && b[8] == a[8] && b[0] - a[0] <= 250 &&
                    Math.Sqrt((b[3] - a[3]) * (b[3] - a[3]) + (b[4] - a[4]) * (b[4] - a[4]) + (b[5] - a[5]) * (b[5] - a[5])) < 25;
                int k = moveTimes.BinarySearch((uint)Math.Max(0, a[0] - 31));
                if (k < 0) k = ~k;
                while (k > 0 && moveTimes[k - 1] + 32 > a[0]) k--;
                for (; k < moveTimes.Count && moveTimes[k] + 32 < b[0]; k++)
                {
                    var m = rec.Moves[k];
                    bool turning = m.Turn != 0 || m.Pitch != 0 ||
                        (k + 1 < rec.Moves.Count && (rec.Moves[k + 1].Turn != 0 || rec.Moves[k + 1].Pitch != 0));
                    if (!turning) continue;
                    double te = moveTimes[k] + 32.0;
                    int ai = anchorTimes.BinarySearch((uint)te);
                    if (ai < 0) ai = ~ai - 1;
                    if (ai < 0 || anchors[ai].Ghost != (int)a[2]) continue;
                    var view = PredictView(anchors[ai], te);
                    double f = glide ? (te - a[0]) / (b[0] - a[0]) : 0;
                    var s = (double[])a.Clone();
                    s[0] = te;
                    s[3] = R2(a[3] + (b[3] - a[3]) * f); s[4] = R2(a[4] + (b[4] - a[4]) * f); s[5] = R2(a[5] + (b[5] - a[5]) * f);
                    s[6] = R3(view.Yaw); s[7] = R3(view.Pitch);
                    dense.Add(s);
                }
            }
            controls.Clear();
            controls.AddRange(dense);
        }

        bool firing = false;
        foreach (var move in rec.Moves)
        {
            if (!firing && move.Trigger != 0) marks.Add(new(move.TimeMs, "Trigger", "Fire button pressed"));
            firing = move.Trigger != 0;
        }
        uint end = Math.Max(rec.Packets.Count == 0 ? 0 : rec.Packets.Max(p => p.TimeMs),
                            rec.Moves.Count == 0 ? 0 : rec.Moves.Max(m => m.TimeMs));
        if (warning != null) warning += $" Recovered {recovered} later messages. The event list is partial.";
        if (rec.Damage.Count > 0)
            warning = (warning == null ? "" : warning + " ") + $"The file is damaged: skipped {rec.Damage.Sum(d => d.Length)} unreadable bytes in {rec.Damage.Count} place(s).";
        if (rec.Truncated)
            warning = (warning == null ? "" : warning + " ") + "The file is cut off: it plays up to where it ends.";
        var players = stream.Players
            .OrderBy(kv => kv.Key)
            .Select(kv => new ScenePlayer(kv.Key, string.IsNullOrWhiteSpace(kv.Value.Name) ? $"Client {kv.Key}" : kv.Value.Name, kv.Value.Team, kv.Value.Skin ?? "base"))
            .ToList();
        float[] bounds = float.IsFinite(minX)
            ? new[] { (float)R2(minX), (float)R2(minY), (float)R2(minZ), (float)R2(maxX), (float)R2(maxY), (float)R2(maxZ) }
            : new[] { -100f, -100f, 0f, 100f, 100f, 50f };
        foreach (var s in activeStatics.Values) allStatics.Add(s with { EndMs = end });
        foreach (var s in persistedStatics.Values) allStatics.Add(s with { EndMs = end });
        // A recording that changes map gets each mission's scene (the viewer switches terrain with it); the
        // top-level terrain, palette, volumes and sky stay the first map's. Statics already end with their mission.
        var missions = missionStarts
            .Where(m => missionScans.TryGetValue(m.Mission, out var scan) && scan.Terrain != null)
            .Select(m => { var scan = missionScans[m.Mission]; return new SceneMission(m.Ms, scan.Terrain, scan.Palette, scan.Volumes, scan.SkyDml, scan.Sky, scan.Haze, scan.Sun); })
            .ToList();
        if (missions.Select(m => m.Terrain.Ted.ToLowerInvariant()).Distinct().Count() < 2) missions.Clear();
        foreach (var arm in stream.Armors.Values)
            if (arm.JetSound >= 0 && stream.SoundNames.TryGetValue(arm.JetSound, out var jWav))
                SoundFileId(jWav);
        EndAllGhostSounds(end);
        sounds.Sort((a, b) => a[0].CompareTo(b[0]));
        soundLoops.Sort((a, b) => a[0].CompareTo(b[0]));
        shapeSounds.Sort((a, b) => a[0].CompareTo(b[0]));
        var effectShapeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "lflame", "mflame", "hflame", "flag", "laserhit" };
        foreach (var fs in stream.ArmorFlameShapes.Values) if (!string.IsNullOrWhiteSpace(fs)) effectShapeSet.Add(fs);
        var teamNames = new List<string>();
        int maxTeam = stream.Teams.Count > 0 ? Math.Min(7, stream.Teams.Keys.Max()) : -1;
        for (int ti = 0; ti <= maxTeam; ti++)
            teamNames.Add(stream.Teams.TryGetValue(ti, out var tinfo) && !string.IsNullOrWhiteSpace(tinfo.Name) ? tinfo.Name : $"Team {ti}");
        var scene = new DemoScene(players, allStatics, actors, controls, skyColor, hazeColor, bounds,
            volumes, palette, terrain, skyDml, sun, weaponShapes, soundFiles, sounds,
            weaponNames, weaponMounts, packShapes, packNames, packMounts, effectShapeSet.ToList(), hudSamples, teamNames, teamScores, explosions, Gravity, missions,
            soundLoops, shapeSounds, shapeSoundSets, soundRanges, footSounds, weather, sensed);
        return new(end, $"{rec.VersionMajor}.{rec.VersionMinor}", rec.Packets.Count, count, warning,
            marks.OrderBy(m => m.Ms).ToList(), route, scene, info.Finish(end));
    }
}
