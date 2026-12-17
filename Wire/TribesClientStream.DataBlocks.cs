// Read the data blocks that describe game objects.
using System.Text;

namespace ArenaPrototype.MapCompatibility.Tribes.Wire
{
    public sealed partial class TribesClientStream
    {
        public System.Action<string> Trace;

        public static readonly string[] GroupNames =
        {
            "SoundProfile", "Sound", "DamageSkin", "Armor", "StaticShape", "Item", "ItemImage", "Moveable",
            "Sensor", "Vehicle", "Flier", "Tank", "Hover", "Projectile", "Bullet", "Grenade", "Rocket", "Laser",
            "InteriorShape", "Turret", "Explosion", "Marker", "Debris", "Mine", "TargetLaser", "SeekingMissile",
            "Trigger", "Car", "Lightning", "RepairEffect",
        };

        sealed class Fields
        {
            readonly TribesBitReader r;
            readonly TribesClientStream s;
            readonly StringBuilder line;
            readonly bool allowNonFinite;
            public Fields(TribesBitReader r, TribesClientStream s, bool trace, bool allowNonFinite = false)
            { this.r = r; this.s = s; this.allowNonFinite = allowNonFinite; line = trace ? new StringBuilder() : null; }
            public TribesBitReader R => r;
            public string Shape;
            public string Description;
            T Note<T>(string name, T v) { line?.Append(' ').Append(name).Append('=').Append(v); return v; }
            public float F(string n) => Note(n, allowNonFinite ? r.F32Raw() : r.F32());
            public int I(string n) => Note(n, (int)r.UInt(32));
            public int B(string n) => Note(n, r.Int(8));
            public bool Flag(string n) => Note(n, r.Flag());
            public int U(string n, int bits) => Note(n, r.Int(bits));
            public int SI(string n, int bits) => Note(n, r.SignedInt(bits));
            public float UF(string n, int bits) => Note(n, r.UnitFloat(bits));
            public float SignedUF(string n, int bits) => Note(n, r.SignedUnitFloat(bits));
            public string S(string n)
            {
                string v = r.String(allowCrcTag: true);
                if (Shape == null && (n == "shape" || n == "fileName")) Shape = v;
                if (Description == null && n == "description") Description = v;
                return Note(n, "\"" + v + "\"");
            }
            public int Block(string n, int group) => Note(n, s.BlockId(r, group));
            public (float X, float Y, float Z) Vec(string n) => (F(n + ".x"), F(n + ".y"), F(n + ".z"));
            public void Raw(string n, int bits) { var sb = new StringBuilder(); for (int i = 0; i < bits; i++) sb.Append(r.Flag() ? '1' : '0'); Note(n, sb.ToString()); }
            public override string ToString() => line?.ToString();
        }

        const int GSoundProfile = 0, GSound = 1, GDamageSkin = 2, GExplosion = 20;

        void ReadDataBlock(TribesBitReader r, int group, int block)
        {
            int start = r.Position;
            var f = new Fields(r, this, Trace != null, allowNonFinite: true);
            _seqSounds = null; _ambientSound = -1;
            try { ReadDataBlockFields(r, f, group, block); }
            catch (TribesDecodeException)
            {
                Trace?.Invoke($"DB {group} @{start} PARTIAL{f}");
                throw;
            }
            if (f.Shape != null) DataShapes[(group, block)] = f.Shape;
            // A block id resent without the sound (a new mission's datablocks) must not keep the old one.
            if (_seqSounds != null) ShapeSequenceSounds[(group, block)] = _seqSounds;
            else ShapeSequenceSounds.Remove((group, block));
            if (_ambientSound >= 0) ShapeAmbientSounds[(group, block)] = _ambientSound;
            else ShapeAmbientSounds.Remove((group, block));
            Trace?.Invoke($"DB {group}:{(group < GroupNames.Length ? GroupNames[group] : "?")}#{block} @{start} bits={r.Position - start}{f}");
        }

        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), string> DataShapes =
            new System.Collections.Generic.Dictionary<(int, int), string>();

        public string ShapeOf(TribesGhost g) =>
            g.DataGroup >= 0 && DataShapes.TryGetValue((g.DataGroup, g.DataBlock), out var s) ? s : null;

        void ReadDataBlockFields(TribesBitReader r, Fields f, int group, int block)
        {
            switch (group)
            {
                case GSoundProfile:
                    SoundProfileFlags[block] = f.U("flags", 6); f.UF("volume", 10);
                    if (f.Flag("cone.in")) f.UF("in", 10);
                    if (f.Flag("cone.out")) f.UF("out", 10);
                    if (f.Flag("cone.vec")) { f.SignedUF("x", 10); f.SignedUF("y", 10); f.Flag("zneg"); }
                    if (f.Flag("cone.outvol")) f.F("outvol");
                    // A distance left out is the engine's default (SoundProfileData's constructor), not "none".
                    float min = f.Flag("min") ? f.F("min") : 30f, max = f.Flag("max") ? f.F("max") : 300f;
                    SoundProfileRanges[block] = (SoundProfileFlags[block] & 0x30) != 0 ? (min, max) : (0f, 0f);
                    break;
                case GSound:
                    SoundNames[block] = Str(f, "wav"); f.UF("priority", 6); SoundProfiles[block] = f.Block("profile", GSoundProfile);
                    break;
                case GDamageSkin:
                    for (int i = 0; i < 10; i++) f.S("bmp" + i);
                    break;
                case 3:
                {
                    var a = new TribesArmorData { MaxEnergy = ShapeBaseData(f) };
                    a.Shape = f.Shape; a.Explosion = _shapeExplosion;
                    string flame = Str(f, "flameShape");
                    if (!string.IsNullOrWhiteSpace(flame)) ArmorFlameShapes[block] = flame;
                    for (int i = 0; i < AnimCount; i++)
                    {
                        f.S("anim" + i);
                        a.AnimSounds[i] = f.Flag("snd") ? f.Block("sound", GSound) : -1;
                        f.Flag("dir"); f.U("view", 4); f.U("prio", 4);
                    }
                    a.MinDamageSpeed = f.F("minDamageSpeed"); a.JetEnergyDrain = f.F("jetEnergyDrain");
                    a.MaxForwardSpeed = TribesArmorData.Recover(f.UF("maxFwd", 10), 10, 64f);
                    a.MaxBackwardSpeed = TribesArmorData.Recover(f.UF("maxBack", 10), 10, 64f);
                    a.MaxSideSpeed = TribesArmorData.Recover(f.UF("maxSide", 10), 10, 64f);
                    a.CanCrouch = f.Flag("canCrouch");
                    a.JetSideForceFactor = TribesArmorData.Recover(f.UF("jetSideForce", 8), 8);
                    a.GroundForce = f.F("groundForce"); a.GroundTraction = f.F("groundTraction");
                    a.MaxJetForwardVelocity = f.F("maxJetFwdVel");
                    a.JumpSurfaceMinDot = TribesArmorData.Recover(f.UF("jumpMinDot", 8), 8);
                    a.JumpImpulse = f.F("jumpImpulse"); a.Mass = f.F("mass"); a.Drag = f.F("drag");
                    f.Raw("density?", 32);
                    a.JetForce = f.F("jetForce");
                    a.JetSound = f.Block("jetSound", GSound);
                    for (int i = 0; i < FootSoundCount; i++)
                    {
                        a.FootSoundsR[i] = f.Block("rFoot", GSound);
                        a.FootSoundsL[i] = f.Block("lFoot", GSound);
                    }
                    f.I("footPrint0"); f.I("footPrint1");
                    a.BoxWidth = f.F("boxWidth"); a.BoxDepth = f.F("boxDepth");
                    a.BoxNormalHeight = f.F("boxNormalHeight"); a.BoxCrouchHeight = f.F("boxCrouchHeight");
                    Armors[block] = a;
                    break;
                }
                case 4:
                    StaticBaseData(f, group, block);
                    break;
                case 5:
                    Items[block] = ItemData(f);
                    break;
                case 6:
                    GameBaseData(f);
                    f.S("shape"); f.I("projType"); f.I("projData");
                    {
                        int mountPoint = f.I("mountPoint"); var mo = f.Vec("mountOffset"); var mr = f.Vec("mountRotation");
                        f.Flag("firstPerson"); int weaponType = f.I("weaponType");
                        ImageMounts[block] = new[] { mountPoint, mo.X, mo.Y, mo.Z, mr.X, mr.Y, mr.Z, weaponType };
                    }
                    ImageAmmoTypes[block] = f.I("ammoType");
                    ImageActivateTimes[block] = f.F("activateTime");
                    ImageFireTimes[block] = f.F("fireTime");
                    ImageReloadTimes[block] = f.F("reloadTime"); f.F("spinUpTime"); f.F("spinDownTime"); f.F("mass");
                    for (int i = 0; i < 6; i++)
                    {
                        int sfx = f.Block("sfx" + i, GSound);
                        if (sfx < 0) continue;
                        if (i == 0) ImageActivateSounds[block] = sfx;
                        else if (i == 1) ImageFireSounds[block] = sfx;
                        else if (i == 2) ImageReadySounds[block] = sfx;
                        else if (i == 3) ImageReloadSounds[block] = sfx;
                        else if (i == 4) ImageSpinUpSounds[block] = sfx;
                        else if (i == 5) ImageSpinDownSounds[block] = sfx;
                    }
                    f.I("lightType"); f.F("lightRadius"); f.F("lightTime"); f.Vec("lightColor");
                    f.F("minEnergy"); f.F("maxEnergy");
                    if (VersionMinor >= 2) f.U("v12", 8);
                    break;
                case 7:
                    StaticBaseData(f, group, block);
                    f.Flag("displace"); f.Flag("blockFwd"); f.Flag("blockBack");
                    // Stock slots: start, stop, run (a loop), blocked (door1/door2, elevator1/elevator2 + generator hum).
                    MoverSounds[block] = new[] { f.Block("sfx0", GSound), f.Block("sfx1", GSound), f.Block("sfx2", GSound), f.Block("sfx3", GSound) };
                    MoverSpeeds[block] = f.F("speed");
                    break;
                case 8:
                    SensorData(f, group, block);
                    break;
                case 9:
                    VehicleData(f, group, block);
                    break;
                case 10:
                    VehicleData(f, group, block);
                    f.F("maxBank"); f.F("maxPitch"); f.F("lift"); f.F("maxAlt"); f.F("maxVertical"); f.F("accel"); f.F("groundDamageScale");
                    break;
                case 13:
                    ProjectileData(f, group, block);
                    break;
                case 14:
                    ProjectileData(f, group, block); f.F("rotationPeriod"); f.I("bulletHole"); f.F("tracerLength");
                    break;
                case 15:
                    ProjectileData(f, group, block); f.F("elasticity"); f.S("smoke");
                    break;
                case 16:
                    ProjectileData(f, group, block); f.I("trailType"); f.S("trail"); f.F("trailLength"); f.F("trailWidth");
                    break;
                case 17:
                case 24:
                    ProjectileData(f, group, block); f.S("bitmap"); f.S("hitShape"); f.Flag("detach");
                    break;
                case 18:
                    GameBaseData(f); f.S("fileName");
                    break;
                case 19:
                    SensorData(f, group, block);
                    f.I("projType"); f.I("projData"); f.F("gunRange"); f.F("speed"); f.F("speedModifier"); f.F("fov");
                    // Stock slots: fire, activate (turretOn), deactivate (turretOff), turn (turretTurn).
                    TurretSounds[block] = new[] { f.Block("sfx0", GSound), f.Block("sfx1", GSound), f.Block("sfx2", GSound), f.Block("sfx3", GSound) };
                    f.Flag("sustained");
                    break;
                case GExplosion:
                    GameBaseData(f);
                    string expShape = Str(f, "shape");
                    if (!string.IsNullOrWhiteSpace(expShape)) ExplosionShapes[block] = expShape;
                    int expSnd = f.I("sound");
                    if (expSnd >= 0) ExplosionSounds[block] = expSnd;
                    f.F("timeScale");
                    f.Flag("faceCamera"); f.Flag("randomSpin");
                    if (f.Flag("light"))
                    {
                        f.F("lightRange"); f.I("t0"); f.I("t1");
                        for (int i = 0; i < 9; i++) f.F("color");
                        f.Vec("rad");
                    }
                    f.Flag("shift");
                    break;
                case 21:
                    GameBaseData(f); f.S("fileName");
                    break;
                case 22:
                    GameBaseData(f); f.I("type"); f.S("shape"); f.I("imageType"); f.I("imageSort");
                    f.F("mass"); f.F("elasticity"); f.F("friction"); f.Vec("center"); f.I("collisionMask"); f.I("knockMask");
                    f.I("animSeq"); f.F("animRestart"); f.F("minTimeout"); f.F("maxTimeout"); f.F("explodeOnBounce");
                    f.F("damage"); f.F("damageThreshold"); f.I("spawnMask"); f.F("spawnStrength"); f.F("spawnRadius");
                    f.I("spawnExplosion"); f.F("p"); f.Flag("explodeOnRest"); f.U("collisionDetail", 2);
                    break;
                case 23:
                    ItemData(f);   // MineData: hand grenades and mines explode with the ShapeBase explosion
                    if (_shapeExplosion >= 0) ProjectileExplosions[(group, block)] = _shapeExplosion;
                    break;
                case 25:
                    ProjectileData(f, group, block); f.F("specialTime"); f.F("seekRadius"); f.F("nonSeekRadius");
                    break;
                case 26:
                case 30:
                    GameBaseData(f);
                    break;
                case 28:
                case 29:
                    ProjectileData(f, group, block); f.I("divisions"); f.I("segments"); f.I("updateTime"); f.F("skip"); f.F("displaceBias"); f.F("beamWidth"); f.S("bitmap");
                    break;
                default:
                    throw new TribesDecodeException("unknown datablock group " + group, r.Position);
            }
        }

        const int AnimCount = 51, FootSoundCount = 15;
        int _shapeExplosion = -1, _ambientSound = -1;
        System.Collections.Generic.List<(string Sequence, int Sound)> _seqSounds;

        public readonly System.Collections.Generic.Dictionary<int, int> SoundProfileFlags = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, int> SoundProfiles = new System.Collections.Generic.Dictionary<int, int>();
        // A shape's named sequence sounds (the ghost's threads give DTS sequence numbers, so the names are matched
        // against the shape's own sequence list by the viewer), and a static shape's ambient sound, per (group, block).
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), System.Collections.Generic.List<(string Sequence, int Sound)>> ShapeSequenceSounds =
            new System.Collections.Generic.Dictionary<(int, int), System.Collections.Generic.List<(string, int)>>();
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), int> ShapeAmbientSounds = new System.Collections.Generic.Dictionary<(int, int), int>();
        public readonly System.Collections.Generic.Dictionary<int, int[]> MoverSounds = new System.Collections.Generic.Dictionary<int, int[]>();
        public readonly System.Collections.Generic.Dictionary<int, float> MoverSpeeds = new System.Collections.Generic.Dictionary<int, float>();
        public readonly System.Collections.Generic.Dictionary<int, int[]> TurretSounds = new System.Collections.Generic.Dictionary<int, int[]>();

        // Vehicle slots: fire, crash, mount, dismount, idle, move. A projectile's sound plays while it flies.
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), int[]> VehicleSounds = new System.Collections.Generic.Dictionary<(int, int), int[]>();
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), int> ProjectileSounds = new System.Collections.Generic.Dictionary<(int, int), int>();
        public readonly System.Collections.Generic.Dictionary<int, (float Min, float Max)> SoundProfileRanges = new System.Collections.Generic.Dictionary<int, (float Min, float Max)>();

        // A sound is at full loudness up to Min and gone at Max; (0, 0): not placed in the world (no 3D flag).
        public (float Min, float Max) SoundRange(int soundBlock) =>
            SoundProfiles.TryGetValue(soundBlock, out int p) && SoundProfileRanges.TryGetValue(p, out var range) ? range : (30f, 300f);

        // For a sound known only by its file name: the block that plays that file.
        public int SoundBlock(string wav)
        {
            foreach (var kv in SoundNames) if (string.Equals(kv.Value, wav, StringComparison.OrdinalIgnoreCase)) return kv.Key;
            return -1;
        }

        // Profile flag 2 is the loop bit in stock data (thrust, generator, machinegun, elf_fire, turret_whir).
        public bool SoundLoops(int soundBlock) =>
            SoundProfiles.TryGetValue(soundBlock, out int p) && SoundProfileFlags.TryGetValue(p, out int fl) && (fl & 2) != 0;

        void GameBaseData(Fields f) { f.SI("mapFilter", 8); _mapIcon = Str(f, "mapIcon"); f.S("description"); if (VersionMinor >= 2) f.S("v12"); }

        float ShapeBaseData(Fields f)
        {
            GameBaseData(f);
            f.S("shape"); f.S("shield"); f.Block("sfxShield", GSound); f.U("shadowMask", 8);
            _shapeExplosion = f.Block("explosion", GExplosion); f.Block("damageSkin", GDamageSkin); f.I("debris");
            float maxEnergy = f.F("maxEnergy");
            for (int i = 0; i < 16; i++)
                if (f.Flag("seq" + i))
                {
                    string seq = Str(f, "seq");
                    int snd = f.Block("sound", GSound);
                    if (snd >= 0) (_seqSounds ??= new System.Collections.Generic.List<(string, int)>()).Add((seq.ToLowerInvariant(), snd));
                }
            f.Flag("perspective");
            return maxEnergy;
        }

        void StaticBaseData(Fields f, int group, int block)
        {
            ShapeBaseData(f);
            _ambientSound = f.Block("ambient", GSound); f.Flag("translucent");
            if (f.Flag("noCollision")) NoCollision.Add((group, block));
            Fixtures[(group, block)] = (_mapIcon, f.Description);
        }

        string _mapIcon;
        // What the crosshair shows over a station, sensor or turret: its map icon and, without a name of its own, this one.
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), (string Icon, string Description)> Fixtures =
            new System.Collections.Generic.Dictionary<(int, int), (string, string)>();

        // A fixture's name under the crosshair. Null for one the crosshair passes over: only sensors, turrets and what
        // the server's sensors track (it sends that with its key in their name table) are targets.
        public string TargetName(TribesGhost g)
        {
            if (g.SensorKey < 0 && g.Class != "Sensor" && g.Class != "Turret") return null;
            string own = g.SensorKey < 0 ? null : targetNames[g.SensorKey];
            return string.IsNullOrEmpty(own) ? Fixtures.TryGetValue((g.DataGroup, g.DataBlock), out var d) ? d.Description ?? "" : "" : own;
        }

        public readonly System.Collections.Generic.HashSet<(int Group, int Block)> NoCollision =
            new System.Collections.Generic.HashSet<(int, int)>();

        void SensorData(Fields f, int group, int block)
        {
            StaticBaseData(f, group, block);
            f.I("range"); f.I("doppler"); f.Flag("supression"); f.Flag("pinger");
        }

        public readonly System.Collections.Generic.Dictionary<int, TribesItemData> Items =
            new System.Collections.Generic.Dictionary<int, TribesItemData>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageAmmoTypes = new System.Collections.Generic.Dictionary<int, int>();
        // Image datablock: [mountPoint, offset x/y/z, rotation x/y/z, weaponType (0 normal, 1 spinning, 2 sustained, 3 disc)].
        public readonly System.Collections.Generic.Dictionary<int, float[]> ImageMounts = new System.Collections.Generic.Dictionary<int, float[]>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageActivateSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageFireSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageReloadSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageSpinUpSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, int> ImageSpinDownSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, float> ImageFireTimes = new System.Collections.Generic.Dictionary<int, float>();
        // A ready weapon hums (disc launcher, mortar) once it has been drawn, or has fired and reloaded.
        public readonly System.Collections.Generic.Dictionary<int, int> ImageReadySounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, float> ImageActivateTimes = new System.Collections.Generic.Dictionary<int, float>();
        public readonly System.Collections.Generic.Dictionary<int, float> ImageReloadTimes = new System.Collections.Generic.Dictionary<int, float>();
        public readonly System.Collections.Generic.Dictionary<int, int> ExplosionSounds = new System.Collections.Generic.Dictionary<int, int>();
        public readonly System.Collections.Generic.Dictionary<int, string> ExplosionShapes = new System.Collections.Generic.Dictionary<int, string>();
        public readonly System.Collections.Generic.Dictionary<int, string> ArmorFlameShapes = new System.Collections.Generic.Dictionary<int, string>();
        public readonly System.Collections.Generic.Dictionary<(int Group, int Block), int> ProjectileExplosions = new System.Collections.Generic.Dictionary<(int, int), int>();

        TribesItemData ItemData(Fields f)
        {
            ShapeBaseData(f);
            var item = new TribesItemData { Description = f.Description, Image = f.I("image") };
            f.I("price"); f.F("mass"); f.F("drag"); f.F("density"); f.F("friction"); f.F("elasticity");
            f.S("hudIcon"); f.Flag("showInv"); f.Flag("showBar"); f.Flag("hilite"); item.Kind = Str(f, "type");
            f.I("lightType"); f.F("lightRadius"); f.F("lightTime"); f.Vec("lightColor");
            return item;
        }

        void VehicleData(Fields f, int group, int block)
        {
            StaticBaseData(f, group, block);
            f.F("mass"); f.F("drag"); f.F("density"); f.F("maxSpeed"); f.F("minSpeed"); f.B("visibleDriver"); f.I("driverPose");
            var sfx = new int[6];
            for (int i = 0; i < 6; i++) sfx[i] = f.Block("sfx" + i, GSound);
            VehicleSounds[(group, block)] = sfx;
            for (int i = 0; i < 4; i++) f.Raw("suspension", 96);
        }

        void ProjectileData(Fields f, int group = -1, int block = -1)
        {
            GameBaseData(f);
            f.S("shape"); int expId = f.I("explosion");
            if (group >= 0 && block >= 0 && expId >= 0) ProjectileExplosions[(group, block)] = expId;
            f.I("expRand"); f.Flag("collideOwner"); f.I("graceMs"); f.F("radius"); f.F("mass");
            f.F("muzzleVel"); f.F("terminalVel"); f.F("accel"); f.F("totalTime"); f.F("liveTime"); f.F("specialTime");
            f.Flag("special"); f.F("lightRange"); f.F("r"); f.F("g"); f.F("b"); int flySound = f.I("sound"); f.F("explosionRadius");
            if (group >= 0 && block >= 0 && flySound >= 0) ProjectileSounds[(group, block)] = flySound;
            if (VersionMinor >= 2) { f.I("v12a"); f.Raw("v12b", 32); }
        }
    }
}
