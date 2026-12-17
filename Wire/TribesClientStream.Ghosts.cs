// Apply the object changes from each packet.
namespace ArenaPrototype.MapCompatibility.Tribes.Wire
{
    public sealed partial class TribesClientStream
    {
        void Ghost(int tag, string name, GhostReader read) => ghostClasses.Add(tag, (name, read));

        const int GArmor = 3, GStaticShape = 4, GItem = 5, GMoveable = 7, GSensor = 8, GVehicle = 9, GFlier = 10,
            GBullet = 14, GGrenade = 15, GRocket = 16, GLaser = 17, GTurret = 19, GMarker = 21, GMine = 23,
            GTargetLaser = 24, GSeekingMissile = 25, GLightning = 28, GRepairEffect = 29;

        void RegisterGhosts()
        {
            Ghost(1, "SimVolume", (f, g) => g.Name = Str(f, "file"));
            Ghost(716, "MissionCenterPos", (f, g) => { f.F("x"); f.F("y"); f.F("extentX"); f.F("extentY"); });
            Ghost(2, "SimTerrain", (f, g) =>
            {
                if (f.Flag("ted")) g.Name = Str(f, "ted");
                if (f.Flag("vis")) { TerrainVisibleDistance = AsFloat(f.I("visible")); TerrainHazeDistance = AsFloat(f.I("haze")); f.I("hazeMin"); f.I("hazeMax"); }
                if (f.Flag("detail")) { f.I("perspective"); TerrainScreenSize = AsFloat(f.I("screenSize")); }
                if (f.Flag("context")) { g.X = AsFloat(f.I("originX")); g.Y = AsFloat(f.I("originY")); f.Raw("context", 128); }
                if (f.Flag("container")) { (_, _, TerrainGravity) = f.Vec("gravity"); f.I("drag"); TerrainContainerHeight = AsFloat(f.I("height")); }
                f.Flag("suspend");
                if (f.Flag("crc")) f.I("crc");
            });
            Ghost(3, "SimPalette", (f, g) => g.Name = Str(f, "file"));
            Ghost(6, "SimLight", (f, g) =>
            {
                if (f.Flag("staticMask")) f.Flag("static");
                if (f.Flag("type")) f.U("type", 3);
                if (f.Flag("range")) f.F("range");
                if (f.Flag("color")) f.Raw("color", 96);
                if (f.Flag("ambient")) f.Raw("ambient", 96);
                if (f.Flag("pos")) Pos(f, g);
                if (f.Flag("dir")) f.Raw("dir", 96);
            });
            Ghost(522, "InteriorShape", InteriorShape);
            Ghost(523, "FearInteriorShape", InteriorShape);
            Ghost(535, "Explosion", GameBase);
            Ghost(536, "Player", Player);
            Ghost(539, "Marker", (f, g) => { GameBase(f, g); if (f.Flag("init")) DatFile(f, g, GMarker); if (f.Flag("xform")) { Pos(f, g); Rot(f, g); } });
            Ghost(542, "Mine", (f, g) => Item(f, g, GMine));
            Ghost(543, "Trigger", (f, g) => { if (f.Flag("init")) f.Raw("init", 416); if (f.Flag("xform")) f.Raw("xform", 192); });
            Ghost(544, "Moveable", Moveable);
            Ghost(545, "StaticShape", StaticShape);
            Ghost(547, "Flier", (f, g) => Vehicle(f, g, GFlier));
            Ghost(553, "Sensor", (f, g) => { StaticBase(f, g); if (f.Flag("init")) DatFile(f, g, GSensor); });
            Ghost(514, "Turret", Turret);
            Ghost(554, "Item", (f, g) => Item(f, g, GItem));
            Ghost(556, "Vehicle", (f, g) => Vehicle(f, g, GVehicle));
            Ghost(559, "Planet", Planet);
            Ghost(560, "Sky", Sky);
            Ghost(562, "StarField", (f, g) => { f.Flag("visible"); f.Flag("bottom"); f.Raw("colors", 3 * 96); f.Flag("front"); });
            Ghost(534, "Snowfall", (f, g) => { if (f.Flag("i")) g.Intensity = f.F("intensity"); if (f.Flag("w")) g.Wind = f.Vec("wind"); g.WeatherOff = f.Flag("suspend"); g.Precipitation = f.Flag("rain") ? 2 : 1; });
            Ghost(600, "Bullet", (f, g) => Projectile(f, g, GBullet));
            Ghost(601, "Grenade", (f, g) => Projectile(f, g, GGrenade));
            Ghost(602, "RocketDumb", (f, g) => Projectile(f, g, GRocket));
            Ghost(603, "LaserProjectile", (f, g) => Projectile(f, g, GLaser));
            Ghost(604, "TargetLaser", (f, g) => Projectile(f, g, GTargetLaser));
            Ghost(605, "SeekingMissile", (f, g) => Projectile(f, g, GSeekingMissile));
            Ghost(606, "Lightning", (f, g) => Projectile(f, g, GLightning));
            Ghost(607, "RepairEffect", (f, g) => Projectile(f, g, GRepairEffect));
            Ghost(561, "ObserverCamera", GameBase);

            controlReaders[536] = f =>
            {
                var c = PlayerControl ??= new TribesPlayerControl();
                c.Sensor = f.U("ping", 2); c.Yaw = f.F("yaw");
                if (f.Flag("pos"))
                {
                    (c.X, c.Y, c.Z) = f.Vec("pos");
                    (c.VX, c.VY, c.VZ) = f.Vec("vel");
                    c.HasPosition = true;
                }
                c.Pitch = f.F("pitch"); c.Energy = f.F("energy"); c.Contact = f.Flag("contact"); c.Jetting = f.Flag("jet");
                c.Traction = f.UF("traction", 7); c.Crouching = f.Flag("crouch"); c.JumpAge = f.U("jumpAge", 4);
            };
            controlReaders[547] = f =>
            {
                var v = VehicleControl ??= new TribesVehicleControl();
                v.Sensor = f.U("ping", 2);
                (v.RotX, v.RotY, v.RotZ) = f.Vec("rot");
                f.Vec("desiredRot");
                (v.X, v.Y, v.Z) = f.Vec("pos");
                v.HasPosition = true;
                v.Speed = f.UF("speed", 16); f.UF("desired", 16); v.Energy = f.UF("energy", 16);
                v.Damage = f.U("damage", 6) / 63f; f.U("fire", 2); f.U("sound", 2);
                v.Lift = f.F("lift"); v.Lateral = f.F("lateral"); v.Landed = f.Flag("landed");
                v.Version++;
            };
            // The turret the recorder steers. Its ghost updates say nothing meanwhile, so this is all there is of it; angles in
            // radians, where those have a turn and the elevate sequence go from 0 to 1.
            controlReaders[514] = f =>
            {
                var g = Ghosts[ControlGhost];
                float turn = f.F("rot") / TwoPi;
                g.TurretRot = turn - (float)System.Math.Floor(turn); g.TurretElev = f.F("elev"); g.TurretSteered = true;
                g.FireCount = f.U("fire", 2); g.FireSound = f.Flag("sound"); g.MachineState = f.U("state", 4);
                f.F("energy");
            };
            controlReaders[561] = f =>
            {
                var c = ObserverControl ??= new TribesObserverControl();
                (c.RotX, c.RotY, c.RotZ) = f.Vec("rot");
                int mode = f.U("mode", 3);
                if (mode > 4) throw new TribesDecodeException("observer camera mode " + mode, f.R.Position);
                c.Mode = mode; c.OrbitGhost = -1;
                if (mode <= 2 || mode == 4) { (c.X, c.Y, c.Z) = f.Vec("pos"); c.HasPosition = true; }
                if (mode == 3) c.OrbitGhost = f.U("orbit", 10);
                if (mode >= 3) { c.MinDistance = f.F("min"); c.MaxDistance = f.F("max"); c.Distance = f.F("cur"); }
                c.Version++;
            };
        }

        static string Str(Fields f, string n) { string s = f.S(n); return s.Substring(1, s.Length - 2); }

        static float AsFloat(int bits) => System.BitConverter.Int32BitsToSingle(bits);
        const float TwoPi = (float)(2 * System.Math.PI);

        public float TerrainVisibleDistance = 600f, TerrainHazeDistance = 0f, TerrainScreenSize = 120f, TerrainContainerHeight = 10000f, TerrainGravity = float.NaN;

        void Pos(Fields f, TribesGhost g, string n = "pos")
        {
            var (x, y, z) = f.Vec(n);
            g.SetPosition(x, y, z);
        }

        static void Rot(Fields f, TribesGhost g) { var (x, y, z) = f.Vec("rot"); g.SetRotation(x, y, z); }

        void DatFile(Fields f, TribesGhost g, int group)
        {
            g.DataGroup = group;
            g.DataBlock = f.U("dat", GroupBits(group));
            if (g.DataBlock >= GroupCounts[group])
                throw new TribesDecodeException($"{g.Class} datablock {g.DataBlock} outside group {group} size {GroupCounts[group]}", f.R.Position);
        }

        static (float X, float Y, float Z) Normal(Fields f, int bits)
        {
            float x = f.SignedUF("nx", bits), y = f.SignedUF("ny", bits);
            float z = (float)System.Math.Sqrt(System.Math.Max(0.0, 1.0 - x * x - y * y));
            return (x, y, f.Flag("nzneg") ? -z : z);
        }

        void GameBase(Fields f, TribesGhost g)
        {
            if (!f.Flag("base")) return;
            g.Team = f.U("team", 4);
            if (f.Flag("ctrl")) g.ControlClient = f.U("ctrlClient", 7);
            if (f.Flag("owner")) g.OwnerClient = f.U("ownerClient", 7);
        }

        void ShapeBase(Fields f, TribesGhost g)
        {
            GameBase(f, g);
            if (f.Flag("shield")) { Normal(f, 7); f.UF("zOffset", 8); }
            if (f.Flag("threads"))
            {
                for (int i = 0; i < 3; i++)
                    if (f.Flag("thread" + i))
                        g.Threads[i] = new TribesThread
                        {
                            Active = true, Sequence = f.U("seq", 4), State = f.U("state", 2), Forward = f.Flag("fwd"), AtEnd = f.Flag("atEnd")
                        };
                g.PoseVersion++;
            }
            g.Fade = !f.Flag("fade") ? 0 : f.Flag("in") ? 2 : 1;
        }

        void StaticBase(Fields f, TribesGhost g)
        {
            ShapeBase(f, g);
            if (f.Flag("xform")) { Pos(f, g); Rot(f, g); }
            if (f.Flag("damage"))
            {
                g.DamageState = f.Flag("enabled") ? 0 : f.Flag("disabled") ? 1 : 2;
                g.DamageLevel = f.UF("level", 6);
                g.PoseVersion++;
            }
            if (f.Flag("target")) f.Flag("isTarget");
        }

        void StaticShape(Fields f, TribesGhost g)
        {
            StaticBase(f, g);
            if (f.Flag("init")) { DatFile(f, g, GStaticShape); if (f.Flag("sensor")) g.SensorKey = f.U("key", 7); }
        }

        void Item(Fields f, TribesGhost g, int group)
        {
            StaticBase(f, g);
            if (f.Flag("init"))
            {
                DatFile(f, g, group);
                if (f.Flag("sensor")) f.U("key", 7);
                if (f.Flag("thrower")) f.U("ghost", 10);
                f.Flag("rotate"); g.Collides = f.Flag("collide");
            }
            if (f.Flag("rot")) g.SetRotation(0, 0, f.UF("z", 8) * TwoPi);
            if (f.Flag("pos")) Pos(f, g);
            g.AtRest = f.Flag("atRest");
            if (g.AtRest) g.VX = g.VY = g.VZ = 0;
            else if (f.Flag("vel")) (g.VX, g.VY, g.VZ) = f.Vec("vel");
        }

        void Turret(Fields f, TribesGhost g)
        {
            if (f.Flag("skip")) return;
            StaticBase(f, g);
            if (f.Flag("init")) DatFile(f, g, GTurret);
            float rot = g.TurretRot, elev = g.TurretElev;
            if (f.Flag("rot")) g.TurretRot = f.UF("rot", 8);
            if (f.Flag("elev")) { g.TurretElev = f.UF("elev", 8); g.TurretSteered = false; }
            g.Turning = rot != g.TurretRot || elev != g.TurretElev;
            g.TurretUpdates++;
            if (f.Flag("fire")) g.FireCount = f.U("count", 2);
            if (f.Flag("state")) g.MachineState = f.U("state", 4);
            g.FireSound = f.Flag("fireSound");
        }

        void Moveable(Fields f, TribesGhost g)
        {
            StaticBase(f, g);
            if (g.Updates == 0) DatFile(f, g, GMoveable);
            if (f.Flag("path")) g.Path = f.U("path", 8);
            if (f.Flag("wp")) { g.Waypoint = f.U("wp", 4); g.PathTime = f.F("time"); }
            if (f.Flag("state")) { g.Blocked = f.Flag("blocked"); f.U("stop", 4); g.MachineState = f.U("state", 2); }
            PlaceMoveable(g);
        }

        // SimPath events, per path: 12 numbers a waypoint (turn and way to the next one, rotation, position).
        readonly string[] targetNames = new string[128];
        readonly System.Collections.Generic.Dictionary<int, float[]> paths = new System.Collections.Generic.Dictionary<int, float[]>();

        // A door or elevator never sends a position: it is so many seconds of its speed along the way from its waypoint to
        // the next (Moveable::updatePosition).
        void PlaceMoveable(TribesGhost g)
        {
            if (!paths.TryGetValue(g.Path, out var p) || p.Length == 0) return;
            int at = g.Waypoint * 12;
            float time = g.PathTime;
            if (at >= p.Length) { at = 0; time = 0; }
            float speed = MoverSpeeds.TryGetValue(g.DataBlock, out float s) ? s : 1;
            float full = (float)System.Math.Sqrt(p[at + 3] * p[at + 3] + p[at + 4] * p[at + 4] + p[at + 5] * p[at + 5]) / speed;
            float part = System.Math.Min(time / (full > 0 ? full : 1), 1);
            g.SetRotation(p[at + 6] + p[at] * part, p[at + 7] + p[at + 1] * part, p[at + 8] + p[at + 2] * part);
            g.SetPosition(p[at + 9] + p[at + 3] * part, p[at + 10] + p[at + 4] * part, p[at + 11] + p[at + 5] * part);
        }

        bool Move(Fields f) { f.U("fwd", 4); f.U("back", 4); f.U("left", 4); f.U("right", 4); bool jet = f.Flag("jet"); f.Flag("jump"); f.Flag("crouch"); return jet; }

        void Vehicle(Fields f, TribesGhost g, int group)
        {
            if (f.Flag("skip")) return;
            StaticBase(f, g);
            if (g.Updates == 0) DatFile(f, g, group);
            if (f.Flag("xform"))
            {
                Rot(f, g); Pos(f, g);
                if (f.Flag("move")) { Move(f); f.UF("speed", 10); f.F("lift"); f.U("skip", 4); }
            }
            if (f.Flag("speed")) { f.UF("speed", 10); f.UF("desired", 10); }
            if (f.Flag("fire")) g.FireCount = f.U("count", 2);
            if (f.Flag("damage"))
            {
                float level = f.UF("level", 6);
                if (level > g.DamageLevel && g.Updates > 0) g.CrashCount++; // the client plays the crash sound here
                g.DamageLevel = level;
            }
            if (f.Flag("sound")) g.MachineState = f.U("state", 2); // engine: 2 under power, else 0 or 1
        }

        const float PlayerMaxPitch = 88f * (float)System.Math.PI / 180f;

        void Player(Fields f, TribesGhost g)
        {
            bool initial = g.Updates == 0;
            var p = g.Player ??= new TribesPlayerState();
            ShapeBase(f, g);
            if (f.Flag("dat")) { DatFile(f, g, GArmor); f.Flag("ai"); }
            if (f.Flag("mountMask"))
            {
                if (f.Flag("mounted")) { p.MountGhost = f.U("mount", 10); p.MountPoint = f.U("point", 5); }
                else { p.MountGhost = -1; p.MountPoint = -1; }
            }
            if (f.Flag("life"))
            {
                p.Dead = f.Flag("dead");
                if (p.Dead)
                {
                    p.Damage = 1f;
                    p.DeathAnimation = (p.BlownUp = f.Flag("blownUp")) ? -1 : f.U("anim", 6);
                }
                else { p.Damage = f.U("damage", 6) / 63f; p.BlownUp = false; p.DeathAnimation = -1; }
                p.Version++;
            }
            if (f.Flag("move"))
            {
                p.Pitch = f.SignedUF("pitch", 5) * PlayerMaxPitch; Pos(f, g);
                if (f.Flag("vel"))
                {
                    p.Speed = f.U("speed", 17) / 512f;
                    var (nx, ny, nz) = Normal(f, 10);
                    (p.VX, p.VY, p.VZ) = (nx * p.Speed, ny * p.Speed, nz * p.Speed);
                }
                else { p.Speed = 0; p.VX = p.VY = p.VZ = 0; }
                p.Contact = f.Flag("contact"); g.SetRotation(0, 0, f.U("rot", 9) * (TwoPi / 511));
                p.NoInterp = true;
                if (!initial) { p.Jetting = Move(f); p.EnergyFraction = f.U("energy", 7) / 127f; f.U("skip", 4); p.NoInterp = f.Flag("noInterp"); }
                p.Version++; p.MoveVersion++;
            }
            if (f.Flag("anim")) { p.Animation = f.U("anim", 6); p.AnimationVersion++; p.Version++; }
            if (f.Flag("recharge")) p.RechargeRate = f.F("rate");
            bool pda = f.Flag("pda"), crouch = f.Flag("crouch");
            if (pda != p.Pda || crouch != p.Crouching) { p.Pda = pda; p.Crouching = crouch; p.Version++; }
            if (f.Flag("images"))
            {
                for (int i = 0; i < 8; i++)
                    if (f.Flag("image" + i))
                    {
                        var image = new TribesItemImage { Type = f.U("type", 8) - 1, Team = -1 };
                        if (f.Flag("team")) image.Team = f.U("team", 3);
                        image.Trigger = f.Flag("trigger"); image.Ammo = f.Flag("ammo"); image.FireCount = f.U("fire", 3);
                        if (initial) image.Firing = f.Flag("firing");
                        p.Images[i] = image;
                    }
                p.ImageVersion++;
            }
            if (VersionMinor >= 2) f.U("v12", 3);
        }

        void InteriorShape(Fields f, TribesGhost g)
        {
            GameBase(f, g);
            if (f.Flag("init"))
            {
                g.Name = Str(f, "file"); f.SI("container", 2); Pos(f, g); Rot(f, g);
                int checks = f.I("checks");
                for (int i = 0; i < checks; i++) f.I("check");
                int lights = f.I("lights");
                g.LightCount = lights;
                for (int i = 0; i < lights; i++) f.Raw("light", 128);
                f.Flag("noCollision");
                return;
            }
            if (f.Flag("xform")) { Pos(f, g); Rot(f, g); }
            if (f.Flag("lights"))
            {
                if (g.LightCount < 0) throw new TribesDecodeException("interior light update needs the light count", f.R.Position);
                f.Raw("lights", g.LightCount);
            }
            if (f.Flag("edit")) f.Flag("force");
        }

        static float[] Color(Fields f, string n) => new[] { AsFloat(f.I(n + ".r")), AsFloat(f.I(n + ".g")), AsFloat(f.I(n + ".b")) };

        void Sky(Fields f, TribesGhost g)
        {
            var s = g.Sky = new TribesSkyData();
            g.Name = s.Dml = Str(f, "dml"); s.SkyColor = Color(f, "sky"); s.HazeColor = Color(f, "haze");
            s.Feature = f.F("feature"); s.Size = f.F("size");
            for (int i = 0; i < 16; i++) s.Textures[i] = f.U("tex", 4);
        }

        void Planet(Fields f, TribesGhost g)
        {
            var p = g.Planet = new TribesPlanetData();
            g.Name = p.File = Str(f, "file"); p.Azimuth = f.F("azimuth"); p.Incidence = f.F("incidence");
            p.Shadows = f.B("shadows") != 0; p.Flare = f.B("flare") != 0;
            p.Intensity = Color(f, "intensity"); p.Ambient = Color(f, "ambient"); p.Size = f.F("size"); p.Distance = f.F("distance");
        }

        void Projectile(Fields f, TribesGhost g, int group)
        {
            if (VersionMinor >= 2 && g.Updates == 0 && f.Flag("v12p")) f.U("v12p", 5);
            GameBase(f, g);
            var p = g.Projectile ??= new TribesProjectileState();
            if (!f.Flag("noExplosion") && f.Flag("explode")) Explosion(f, group, g, p);
            if (f.Flag("init"))
            {
                DatFile(f, g, group);
                bool shooter = false;
                if (f.Flag("shooter")) { int s = f.U("shooter", 10); shooter = Ghosts[s] != null; p.Shooter = s; }
                switch (group)
                {
                    case GBullet:
                    {
                        Pos(f, g); p.ElapsedMs = f.U("elapsed", 15);
                        var (dx, dy, dz) = Normal(f, 20);
                        float speed = f.U("speed", 14) / 16f;
                        p.VX = dx * speed; p.VY = dy * speed; p.VZ = dz * speed;
                        if (VersionMinor >= 2) f.Raw("v12b", 38);
                        break;
                    }
                    case GGrenade: case GRocket: case GSeekingMissile: Pos(f, g); (p.VX, p.VY, p.VZ) = f.Vec("vel"); break;
                    case GLaser:
                        if (!shooter) Pos(f, g, "start");
                        p.Hit = f.Flag("hit"); (p.EndX, p.EndY, p.EndZ) = f.Vec("end"); p.HasEnd = true; f.UF("intensity", 5);
                        break;
                    case GTargetLaser:
                    {
                        Pos(f, g, "start"); (p.EndX, p.EndY, p.EndZ) = f.Vec("end"); p.HasEnd = true;
                        int player = f.U("player", 10);
                        if (p.Shooter < 0) p.Shooter = player;
                        f.U("team", 3); p.Hit = f.Flag("hit");
                        break;
                    }
                    case GLightning: case GRepairEffect: BeamTarget(f, p, f.Flag("hitting")); break;
                }
                p.Version++;
                return;
            }
            switch (group)
            {
                case GGrenade:
                    if (f.Flag("pos")) Pos(f, g);
                    // Full velocity at bounces and rest (zero); in flight only its 9-bit direction.
                    if (f.Flag("vel")) (p.VX, p.VY, p.VZ) = f.Vec("vel"); else Normal(f, 9);
                    if (f.Flag("sound")) f.U("sound", 4);
                    p.Version++;
                    break;
                case GRocket: if (f.Flag("pos")) Pos(f, g); f.Flag("live"); break;
                case GSeekingMissile: if (f.Flag("pos")) Pos(f, g); break;
                case GTargetLaser: Pos(f, g, "start"); (p.EndX, p.EndY, p.EndZ) = f.Vec("end"); p.Hit = f.Flag("hit"); p.Version++; break;
                case GLightning: case GRepairEffect: if (f.Flag("target")) { BeamTarget(f, p, f.Flag("has")); p.Version++; } break;
                case GBullet: case GLaser: break;
            }
        }

        static void BeamTarget(Fields f, TribesProjectileState p, bool has)
        {
            if (!has) { p.Target = -1; return; }
            p.Target = f.U("target", 10);
            (p.OX, p.OY, p.OZ) = f.Vec("offset");
        }

        void Explosion(Fields f, int group, TribesGhost g, TribesProjectileState p)
        {
            switch (group)
            {
                case GBullet:
                    p.ExplodeMs = f.U("ms", 15); (p.NX, p.NY, p.NZ) = Normal(f, 6);
                    p.ExplosionBlock = f.U("explosion", GroupBits(GExplosion));
                    p.Exploded = true;
                    break;
                case GRocket: case GSeekingMissile:
                    if (!f.Flag("here"))
                    {
                        (p.EX, p.EY, p.EZ) = f.Vec("pos"); (p.NX, p.NY, p.NZ) = Normal(f, 5);
                        p.ExplosionBlock = f.U("explosion", GroupBits(GExplosion));
                        p.HasExplodePosition = true;
                    }
                    else p.ExplodedHere = true;
                    p.Exploded = true;
                    break;
            }
        }
    }
}
