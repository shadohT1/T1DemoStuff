using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using ArenaPrototype.MapCompatibility.Tribes.Formats;

// DurSec > 0: a loop, the sound repeated for that long.
// DurSec > 0 repeats the sound for that long, from OffsetSec into it, its gain going from Gain to EndGain.
record AudioCueMix(double TimeSec, string File, float Gain, float Pan, double DurSec, float EndGain, double OffsetSec);
record HudFontInfo(int Height, int CellWidth, int Flags, int Baseline, int Spacing, Dictionary<int, int[]> Glyphs);

sealed class TribesGameFiles
{
    static readonly string[] AutoSearchRoots =
    {
        @"C:\Program Files (x86)\Dynamix\TRIBES11",
        @"C:\Program Files\Dynamix\TRIBES11",
        @"C:\realstocktribe",
        @"C:\retro_141_tribes",
        @"C:\Games\Tribes",
        @"C:\Tribes",
        @"C:\Dynamix\Tribes",
    };

    static readonly string[] SubFolders =
    {
        "base",
        Path.Combine("base", "missions"),
        "lt",
        Path.Combine("lt", "missions"),
        "dox",
        Path.Combine("dox", "missions"),
        "opencall",
        Path.Combine("opencall", "missions"),
        "balanced",
        Path.Combine("balanced", "missions"),
        "",
    };

    readonly object _gate = new();
    readonly bool _memoryMode;
    readonly ConcurrentDictionary<string, byte[]> _memoryArchives = new(StringComparer.OrdinalIgnoreCase);
    string _tribesRoot;
    readonly ConcurrentDictionary<string, DemoCatalogSession> _sessions = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, byte[]> _meshCache = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte[]> _texCache = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, TribesResourceCatalog> _audioMounts = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (byte[] Bytes, string Mime)> _audioCache = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, short[]> _pcmCache = new(StringComparer.OrdinalIgnoreCase);
    bool _audioMountsLoaded;

    public string TribesRoot
    {
        get { lock (_gate) return _tribesRoot; }
    }

    public bool HasAssets => _memoryMode
        ? !_memoryArchives.IsEmpty
        : (!string.IsNullOrEmpty(TribesRoot) && Directory.Exists(Path.Combine(TribesRoot, "base")));

    public TribesGameFiles(bool memoryMode)
    {
        _memoryMode = memoryMode;
        if (!memoryMode) _tribesRoot = DetectTribesRoot();
    }

    public TribesGameFiles(string initialRoot)
    {
        if (!string.IsNullOrWhiteSpace(initialRoot) && IsValidTribesRoot(initialRoot))
            _tribesRoot = Path.GetFullPath(initialRoot);
        else
            _tribesRoot = DetectTribesRoot();
    }

    public bool RegisterArchive(string fileName, byte[] data)
    {
        if (string.IsNullOrWhiteSpace(fileName) || data == null || data.Length < 4) return false;
        if (!TryDetectMountKind(data, out _)) return false;
        string bare = Path.GetFileName(fileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(bare)) return false;
        _memoryArchives[bare] = data;
        lock (_gate)
        {
            if (IsAudioOnlyVolume(bare))
            {
                foreach (var a in _audioMounts.Values) a.Dispose();
                _audioMounts.Clear();
                _audioCache.Clear();
                _audioMountsLoaded = false;
            }
            else
            {
                foreach (var s in _sessions.Values) s.Dispose();
                _sessions.Clear();
                _meshCache.Clear();
                _texCache.Clear();
            }
        }
        return true;
    }

    public void ClearMemoryArchives()
    {
        lock (_gate)
        {
            _memoryArchives.Clear();
            foreach (var s in _sessions.Values) s.Dispose();
            _sessions.Clear();
            _meshCache.Clear();
            _texCache.Clear();
            foreach (var a in _audioMounts.Values) a.Dispose();
            _audioMounts.Clear();
            _audioCache.Clear();
            _pcmCache.Clear();
            _audioMountsLoaded = false;
        }
    }

    public static bool IsValidTribesRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string baseDir = Path.Combine(path, "base");
        if (!Directory.Exists(baseDir)) return false;
        return Directory.EnumerateFiles(baseDir, "*.vol").Any() || Directory.EnumerateFiles(baseDir, "*.zip").Any();
    }

    public static string DetectTribesRoot()
    {
        foreach (var candidate in AutoSearchRoots)
            if (IsValidTribesRoot(candidate)) return Path.GetFullPath(candidate);
        return null;
    }

    public void SetTribesRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("Enter a Tribes installation folder.");
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        if (!IsValidTribesRoot(full))
            throw new DirectoryNotFoundException("That folder does not contain a Tribes base\\ archive directory (.vol or .zip).");
        lock (_gate)
        {
            if (string.Equals(_tribesRoot, full, StringComparison.OrdinalIgnoreCase)) return;
            _tribesRoot = full;
            foreach (var s in _sessions.Values) s.Dispose();
            _sessions.Clear();
            _meshCache.Clear();
            _texCache.Clear();
            foreach (var a in _audioMounts.Values) a.Dispose();
            _audioMounts.Clear();
            _audioCache.Clear();
            _pcmCache.Clear();
            _audioMountsLoaded = false;
        }
    }

    sealed class DemoCatalogSession : IDisposable
    {
        public TribesResourceCatalog Catalog { get; }
        public TribesPalette[] Palettes { get; }
        public string PalettePath { get; }
        public string TedName { get; }

        public DemoCatalogSession(TribesResourceCatalog catalog, TribesPalette[] palettes, string palettePath, string tedName)
        {
            Catalog = catalog;
            Palettes = palettes;
            PalettePath = palettePath;
            TedName = tedName;
        }

        public void Dispose() => Catalog?.Dispose();
    }

    static bool TryDetectMountKind(ReadOnlySpan<byte> hdr, out TribesMountKind kind)
    {
        kind = TribesMountKind.Pvol;
        if (hdr.Length < 4) return false;
        if (hdr[0] == (byte)'P' && hdr[1] == (byte)'K') { kind = TribesMountKind.Zip; return true; }
        if ((hdr[0] == (byte)'P' && hdr[1] == (byte)'V' && hdr[2] == (byte)'O' && hdr[3] == (byte)'L') ||
            (hdr[0] == (byte)' ' && hdr[1] == (byte)'V' && hdr[2] == (byte)'O' && hdr[3] == (byte)'L') ||
            (hdr[0] == (byte)'V' && hdr[1] == (byte)'O' && hdr[2] == (byte)'L' && hdr[3] == (byte)' '))
        {
            kind = TribesMountKind.Pvol;
            return true;
        }
        return false;
    }

    static bool TryDetectMountKind(string path, out TribesMountKind kind)
    {
        kind = TribesMountKind.Pvol;
        try
        {
            Span<byte> hdr = stackalloc byte[4];
            using var fs = File.OpenRead(path);
            if (fs.Read(hdr) < 4) return false;
            return TryDetectMountKind(hdr, out kind);
        }
        catch { }
        return false;
    }

    static bool IsAudioOnlyVolume(string name)
    {
        string lower = name.Replace('\\', '/').ToLowerInvariant();
        if (lower.Contains("voices/") || lower.EndsWith("sound.vol") || lower.EndsWith("sound.zip")) return true;
        string bare = Path.GetFileNameWithoutExtension(lower);
        return bare.StartsWith("male") || bare.StartsWith("female");
    }

    static List<string> ArchiveCandidates(string requested, bool isTed)
    {
        string bare = Path.GetFileName(requested.Replace('\\', '/'));
        var candidates = new List<string>();
        if (isTed)
        {
            string stem = Path.GetFileNameWithoutExtension(bare);
            candidates.Add(stem + ".ted");
            candidates.Add(bare);
        }
        else
        {
            candidates.Add(bare);
            if (bare.EndsWith(".vol", StringComparison.OrdinalIgnoreCase))
                candidates.Add(bare[..^4] + ".zip");
            else if (bare.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                candidates.Add(bare[..^4] + ".vol");
            else
            {
                candidates.Add(bare + ".vol");
                candidates.Add(bare + ".zip");
            }
        }
        return candidates;
    }

    public string EnsureSession(IReadOnlyList<string> volumes, string palette, string ted)
    {
        string root = TribesRoot;
        if (!_memoryMode && string.IsNullOrEmpty(root))
            throw new InvalidOperationException("No Tribes installation folder configured.");
        var volList = (volumes ?? Array.Empty<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        string pal = string.IsNullOrWhiteSpace(palette) ? "lush.day.ppl" : palette.Trim();
        string tedFile = ted?.Trim() ?? "";
        string key = (_memoryMode ? "mem" : root) + "|" + pal.ToLowerInvariant() + "|" + tedFile.ToLowerInvariant() + "|" +
            string.Join(",", volList.Select(v => v.ToLowerInvariant()));
        if (_sessions.ContainsKey(key)) return key;

        var mounts = new List<TribesMountDefinition>();
        var addedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void TryAddArchive(string fileName, bool isTed = false)
        {
            if (mounts.Count >= TribesResourceCatalog.MaximumMounts || string.IsNullOrWhiteSpace(fileName)) return;
            if (_memoryMode)
            {
                foreach (var cand in ArchiveCandidates(fileName, isTed))
                {
                    if (_memoryArchives.TryGetValue(cand, out var bytes) && addedFiles.Add(cand) && TryDetectMountKind(bytes, out var kind))
                    {
                        string id = $"m{mounts.Count}_{SanitizeId(Path.GetFileNameWithoutExtension(cand))}";
                        mounts.Add(new TribesMountDefinition(id, mounts.Count, kind, bytes));
                        return;
                    }
                }
                return;
            }
            string found = FindArchiveFile(root, fileName, isTed);
            if (found == null || !addedFiles.Add(found)) return;
            if (!TryDetectMountKind(found, out var fkind)) return;
            string fid = $"m{mounts.Count}_{SanitizeId(Path.GetFileNameWithoutExtension(found))}";
            mounts.Add(new TribesMountDefinition(fid, mounts.Count, fkind, found));
        }

        // Priority order: mission TED, matching map volume, demo-referenced visual volumes, then stock volumes.
        // The mission's TedFile volume holds its terrain even when the names differ (FeudingNeighbors.ted
        // holds Rasputin.dtf, and Lith.ted is another mission's archive).
        string missionTed = volList.FirstOrDefault(v => v.EndsWith(".ted", StringComparison.OrdinalIgnoreCase));
        if (missionTed != null) TryAddArchive(missionTed, isTed: true);
        if (!string.IsNullOrEmpty(tedFile))
        {
            TryAddArchive(tedFile, isTed: true);
            string mapStem = Path.GetFileNameWithoutExtension(tedFile.Replace('\\', '/'));
            if (!string.IsNullOrEmpty(mapStem)) TryAddArchive(mapStem + ".vol");
        }
        foreach (var v in volList)
        {
            if (IsAudioOnlyVolume(v)) continue;
            // Skip other maps' .ted files so we don't waste mount slots
            if (v.EndsWith(".ted", StringComparison.OrdinalIgnoreCase)) continue;
            TryAddArchive(v);
        }
        foreach (var fallback in new[] { "Interface.vol", "Entities.vol", "fonts.vol", "human1DML.vol", "lushDML.vol", "lushTerrain.vol", "lushWorld.vol", "desertDML.vol", "desertTerrain.vol", "iceDML.vol", "iceTerrain.vol", "alienDML.vol", "alienTerrain.vol",
            // Stock shapes borrow other biomes' bitmaps: steamvent* uses mudTerrain, tcol1..8 titanDML.
            "mudTerrain.vol", "titanDML.vol", "savanaDML.vol", "mudDML.vol", "marsDML.vol", "marsTerrain.vol" })
            TryAddArchive(fallback);

        if (mounts.Count == 0)
            throw new FileNotFoundException("No matching Tribes .vol or .zip archives found in " + root);

        var limits = new TribesReadLimits(
            maximumInputBytes: 512L * 1024 * 1024,
            maximumCollectionCount: 2_000_000);
        if (!TribesResourceCatalog.TryBuild(mounts, out var catalog, out var diag, limits))
            throw new InvalidDataException($"Could not mount Tribes archives: {diag.Code} {diag.Field} ({diag.Actual})");

        TribesPalette[] palettes = Array.Empty<TribesPalette>();
        if (TryReadPalette(catalog, pal, out var p) ||
            TryReadPalette(catalog, "lush.day.ppl", out p) ||
            TryReadPalette(catalog, "desert.day.ppl", out p) ||
            TryReadPalette(catalog, "ice.day.ppl", out p))
        {
            palettes = p;
        }
        else
        {
            pal = "";
        }

        _sessions[key] = new DemoCatalogSession(catalog, palettes, pal, tedFile);
        return key;
    }

    public Dictionary<string, List<string>> GetEffectManifest(string sessionKey)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!_sessions.TryGetValue(sessionKey, out var session)) return result;
        var cat = session.Catalog;

        void ProbeSeq(string key, string prefix, int start, int maxCount, int pad = 2)
        {
            var list = new List<string>();
            for (int i = start; i < start + maxCount; i++)
            {
                string num = pad > 0 ? i.ToString().PadLeft(pad, '0') : i.ToString();
                string bmp = prefix + num + ".bmp";
                string png = prefix + num + ".png";
                if (TryReadResource(cat, png, out _)) list.Add(png);
                else if (TryReadResource(cat, bmp, out _)) list.Add(bmp);
                else if (list.Count > 0) break;
            }
            if (list.Count > 0) result[key] = list;
        }
        void ProbeSingle(string key, params string[] names)
        {
            foreach (var n in names)
            {
                if (TryReadResource(cat, n, out _))
                {
                    result[key] = new List<string> { n };
                    return;
                }
            }
        }

        ProbeSeq("discExp", "x", 0, 12);
        ProbeSeq("mortarExp", "em", 0, 12);
        ProbeSeq("fieryExp", "fiery", 0, 16);
        ProbeSeq("blueExp", "blue", 0, 12);
        ProbeSeq("fusionExp", "fuex", 0, 16);
        ProbeSeq("flashExp", "shflsh", 0, 10);
        ProbeSeq("energyExp", "en", 0, 12);
        ProbeSeq("plasmaExp", "bar", 0, 12);
        ProbeSeq("smoke", "smoke", 1, 18);
        ProbeSeq("rsmoke", "rsmoke", 1, 18);
        ProbeSeq("mortarTrail", "mtrl", 0, 8);
        ProbeSeq("olite", "olite", 0, 5);
        ProbeSeq("zap", "zap", 1, 8);
        ProbeSeq("laserHit", "las", 0, 16);
        ProbeSingle("shock", "shock.png", "shock.bmp");
        ProbeSingle("laserBeam", "laserpulse.png", "laserpulse.bmp");
        ProbeSingle("discGlow", "discglow1.png", "discglow1.bmp");
        return result;
    }

    public Dictionary<string, string> GetHudSpriteManifest(string sessionKey)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!_sessions.TryGetValue(sessionKey, out var session)) return result;
        var cat = session.Catalog;
        var wanted = new (string Key, string[] Names)[]
        {
            ("hhEndGreen", new[] { "HH_End_Green.bmp" }),
            ("hhEndYellow", new[] { "HH_End_Yellow.bmp" }),
            ("hhEndRed", new[] { "HH_End_Red.bmp" }),
            ("hhIconGreen", new[] { "HH_Icon_Green.bmp" }),
            ("hhIconRed", new[] { "HH_Icon_Red.bmp" }),
            ("hjIconGreen", new[] { "HJ_Icon_Green.bmp" }),
            ("hjEndGreen", new[] { "HJ_End_Green.bmp" }),
            ("reticle", new[] { "H_Reticle.bmp" }),
            ("friend", new[] { "H_Friend.bmp" }),
            ("foe", new[] { "H_Foe.bmp" }),
            ("compass", new[] { "Compass.bmp" }),
            ("infinity", new[] { "I_Infinity_on.bmp" }),
            ("w_disc", new[] { "I_disk_on.bmp" }),
            ("w_chain", new[] { "I_chain_on.bmp" }),
            ("w_grenade", new[] { "I_grenade_on.bmp" }),
            ("w_mortar", new[] { "I_mortar_on.bmp" }),
            ("w_plasma", new[] { "I_plasma_on.bmp" }),
            ("w_blaster", new[] { "I_blaster_on.bmp" }),
            ("w_sniper", new[] { "I_sniper_on.bmp" }),
            ("w_elf", new[] { "I_energyrifle_on.bmp" }),
            ("w_laser", new[] { "I_targetlaser_on.bmp" }),
            ("w_repair", new[] { "I_repair_on.bmp" }),
            ("p_energy", new[] { "I_ENERGYPACK_oN.bmp" }),
            ("p_ammo", new[] { "I_AMMOPACK_oN.bmp" }),
            ("p_shield", new[] { "I_SHIELDPACK_oN.bmp" }),
            ("p_repair", new[] { "I_REPAIRPACK_oN.bmp" }),
            ("p_jammer", new[] { "I_SENSORJAMERPACK_oN.bmp" }),
            ("p_pack", new[] { "I_backpack_on.bmp" }),
            ("i_grenade", new[] { "I_grenade_on.bmp" }),
            ("i_mine", new[] { "I_mine_on.bmp" }),
            ("i_kit", new[] { "I_health_on.bmp" }),
            ("flagBase", new[] { "flag_atbase.bmp" }),
            ("flagTaken", new[] { "flag_notatbase.bmp" }),
            ("hudtrans", new[] { "hudtrans.bmp" }),
            ("ammoSh", new[] { "ammoSh.bmp" }),
            ("infinityOff", new[] { "I_Infinity_off.bmp" }),
            ("sensorBase", new[] { "ping.bmp" }),
            ("pingLo", new[] { "HP_PingedLo.bmp" }),
            ("pingMed", new[] { "HP_PingedMed.bmp" }),
            ("pingHi", new[] { "HP_PingedHi.bmp" }),
            ("pingJammed", new[] { "HP_Supressed.bmp" }),
        };
        foreach (var (key, names) in wanted)
        {
            foreach (var n in names)
            {
                string png = Path.ChangeExtension(n, ".png");
                if (TryReadResource(cat, png, out _)) { result[key] = png; break; }
                if (TryReadResource(cat, n, out _)) { result[key] = n; break; }
            }
        }
        return result;
    }

    // Stock HUD PFT fonts: chat (system / game+command / chat / team chat), weapon ammo (on / off), then the centre /
    // bottom print's F0-F2 (FearGuiCenterPrint), and its low-resolution set below 512x384; the crosshair's target name.
    static readonly string[] HudFontNames = { "if_w_10b.pft", "sf_red_10b.pft", "sf_yellow_10b.pft", "if_g_10b.pft", "if_g_8.pft", "if_dg_8.pft",
        "sf_orange214_10.pft", "sf_orange255_10.pft", "sf_white_9b.pft", "sf_orange_6.pft", "sf_yellow_6.pft", "sf_white_6.pft", "sf_white_7.pft" };

    // Glyph metrics of each stock HUD font; the page is served by the texture endpoint as "<font>.000.png".
    public Dictionary<string, HudFontInfo> GetHudFonts(string sessionKey)
    {
        var result = new Dictionary<string, HudFontInfo>(StringComparer.OrdinalIgnoreCase);
        if (!_sessions.TryGetValue(sessionKey, out var session)) return result;
        foreach (string name in HudFontNames)
        {
            if (!TryReadResource(session.Catalog, name, out var res)) continue;
            byte[] raw = res.ToArray();
            if (raw.Length < 8) continue;
            int len = (int)Math.Min(raw.Length, 8L + BitConverter.ToUInt32(raw, 4)); // the PFON chunk alone
            using var ms = new MemoryStream(raw, 0, len, false);
            if (!TribesPftFontV1.TryRead(ms, res.LogicalPath, out var font, out _)) continue;
            var glyphs = new Dictionary<int, int[]>();
            for (int c = 32; c < 256; c++)
                if (font.TryGetGlyph((char)c, out var g) && g.Page == 0)
                    glyphs[c] = new int[] { g.X, g.Y, g.Width, g.Height, g.Baseline };
            result[name] = new HudFontInfo(font.Height, font.Width, font.Flags, font.Baseline, font.Spacing, glyphs);
        }
        return result;
    }

    // The GUI range of the game palette (indices 240-255) as CSS colours, for the HUD's palette-indexed lines.
    public Dictionary<int, string> GetGuiPalette(string sessionKey)
    {
        var result = new Dictionary<int, string>();
        if (!_sessions.TryGetValue(sessionKey, out var session) || session.Palettes == null || session.Palettes.Length == 0) return result;
        var colors = session.Palettes[0].Colors;
        for (int i = 240; i < Math.Min(256, colors.Count); i++)
            result[i] = $"rgb({colors[i].Red},{colors[i].Green},{colors[i].Blue})";
        return result;
    }

    // 1.11 .pft files carry their glyph page as a palette-less 8-bit PBMP inside the PFON chunk, after the lookup and
    // glyph tables and a short trailer. Index 0 is transparent; the rest index the game palette's GUI range.
    static byte[] DecodePftEmbeddedPage(TribesResourceCatalog catalog, string pftPath, TribesPalette[] palettes)
    {
        if (!TryReadResource(catalog, pftPath, out var res) || palettes == null || palettes.Length == 0) return null;
        byte[] raw = res.ToArray();
        if (raw.Length < 60) return null;
        long tables = 60L + BitConverter.ToInt16(raw, 56) * 2L + BitConverter.ToInt32(raw, 20) * 8L;
        int at = tables < 60 || tables >= raw.Length ? -1 : raw.AsSpan((int)tables).IndexOf("PBMP"u8);
        if (at < 0) return null;
        int p = (int)tables + at + 8;
        long end = Math.Min(raw.Length, p + (long)BitConverter.ToUInt32(raw, p - 4));
        int width = 0, height = 0, depth = 0;
        while (p + 8 <= end)
        {
            string tag = Encoding.ASCII.GetString(raw, p, 4);
            int size = BitConverter.ToInt32(raw, p + 4);
            if (size < 0 || p + 8L + size > raw.Length) return null; // the stored PBMP size runs 4 bytes short of its data
            if (tag == "head" && size >= 16)
            {
                width = BitConverter.ToInt32(raw, p + 12);
                height = BitConverter.ToInt32(raw, p + 16);
                depth = BitConverter.ToInt32(raw, p + 20);
            }
            else if (tag == "data")
            {
                if (depth != 8 || width <= 0 || height <= 0 || width > 1024 || height > 1024 || (long)width * height > size) return null;
                var colors = palettes[0].Colors;
                var pixels = new TribesRgba32[width * height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte index = raw[p + 8 + i];
                    if (index == 0 || index >= colors.Count) continue;
                    var c = colors[index];
                    pixels[i] = new TribesRgba32(c.Red, c.Green, c.Blue, 255);
                }
                return EncodePng(width, height, pixels);
            }
            p += 8 + size;
        }
        return null;
    }

    static bool TryReadPalette(TribesResourceCatalog catalog, string name, out TribesPalette[] palettes)
    {
        palettes = Array.Empty<TribesPalette>();
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (!TryReadResource(catalog, name, out var res)) return false;
        using var ms = new MemoryStream(res.ToArray(), false);
        if (!TribesResourceDecoders.TryReadPl98(ms, res.LogicalPath, out var set, out _)) return false;
        palettes = set.Palettes.ToArray();
        return palettes.Length > 0;
    }

    static bool TryReadResource(TribesResourceCatalog catalog, string path, out TribesSelectedResource resource)
    {
        resource = null;
        if (string.IsNullOrWhiteSpace(path)) return false;
        string clean = path.Trim().Replace('\\', '/');
        if (catalog.TryRead(clean, out resource, out _)) return true;
        string bare = Path.GetFileName(clean);
        if (!string.Equals(bare, clean, StringComparison.OrdinalIgnoreCase) && catalog.TryRead(bare, out resource, out _))
            return true;
        return false;
    }

    static string FindArchiveFile(string root, string requested, bool isTed)
    {
        var candidates = ArchiveCandidates(requested, isTed);
        // The known folders first, then any other mod folder (opencall2, opencall3, ...) and its missions.
        var mods = Directory.Exists(root) ? Directory.GetDirectories(root).Select(Path.GetFileName)
            .SelectMany(d => new[] { d, Path.Combine(d, "missions") }) : Enumerable.Empty<string>();
        foreach (var sub in SubFolders.Concat(mods))
        {
            string dir = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var name in candidates)
            {
                string full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
        }
        return null;
    }

    static string SanitizeId(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name)
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
        return sb.Length > 0 ? sb.ToString() : "mount";
    }

    public byte[] BuildTerrainBinary(string sessionKey, string tedName, float originX, float originY)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
            throw new InvalidDataException("Asset session not found.");
        string cacheKey = $"terrain|{sessionKey}|{tedName}|{originX}|{originY}";
        if (_meshCache.TryGetValue(cacheKey, out var cached)) return cached;

        string stem = Path.GetFileNameWithoutExtension(tedName.Replace('\\', '/'));
        string dtfName = stem + ".dtf";
        if (!session.Catalog.TryRead(dtfName, out _, out _))
        {
            // A mission .ted's terrain need not share its name (FeudingNeighbors.ted holds rasputin.dtf):
            // take the .dtf from the earliest mount, which is the mission's own .ted.
            string inner = session.Catalog.ListPaths()
                .Where(p => p.EndsWith(".dtf", StringComparison.OrdinalIgnoreCase))
                .Select(p => session.Catalog.TryRead(p, out var r, out _) ? (Path: p, r.MountOrdinal) : (Path: p, MountOrdinal: int.MaxValue))
                .OrderBy(e => e.MountOrdinal).Select(e => e.Path).FirstOrDefault();
            if (inner != null) dtfName = inner;
        }
        if (!TribesTerrainPlanBuilder.TryBuild(
            session.Catalog, dtfName, session.PalettePath,
            materialDetailIndex: 0, chunkSquares: 32,
            observerFileX: 0f, observerFileY: 0f, distancePerLod: 4096f,
            out var plan, out var diag))
        {
            throw new InvalidDataException($"Could not decode terrain {dtfName}: {diag.Code} {diag.Field} ({diag.Actual})");
        }

        // Map material index -> texture logical path
        var matPaths = new Dictionary<int, string>();
        var surfaceTypes = SurfaceTypes(plan.Materials);
        if (plan.Materials != null)
        {
            foreach (var slot in plan.Materials.Slots)
                if (slot.Frames.Count > 0)
                    matPaths[slot.MaterialIndex] = slot.Frames[0].LogicalPath;
                else if (slot.Material != null && (slot.Material.Flags & 0x0f) is not (0 or 2)) // not null, not embedded colour
                    Console.WriteLine($"Missing texture {slot.Material.TexturePath} in {dtfName}"); // drawn untextured
        }

        // Build each unique terrain block once, grouped by material index!
        var layout = plan.Layout;
        int scale = layout.Index.Scale;
        float step = 1 << scale;
        var uniqueBlocks = new Dictionary<int, TribesTerrainBlock>();
        foreach (var cell in layout.Cells)
            if (!uniqueBlocks.ContainsKey(cell.BlockId))
                uniqueBlocks[cell.BlockId] = cell.Block;

        // Pick primary block (usually only 1 block repeated across the 3x3 grid!)
        // For multi-block maps, merge all unique cells into world batches using (originX + cell.FileX, originY + cell.FileY),
        // OR if all cells share 1 blockId, build that 1 block and send cell offsets for instant instancing!
        bool singleBlock = uniqueBlocks.Count == 1;
        bool wrapEdges = singleBlock && layout.Cells.Count > 1;
        var batches = new Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>(StringComparer.OrdinalIgnoreCase);

        void EmitBlock(TribesTerrainBlock block, float ox, float oy)
        {
            int sx = block.Size.X, sy = block.Size.Y;
            float[] h = block.CopyHeights();
            int stride = sx + 1;
            ushort[] lm = block.CopyLightMap();
            int lmW = block.LightMapWidth;

            // Repeating single-block maps (e.g. 5_CTF, CloakOfNight, TwinPeaksLT) can have mismatched opposite
            // edges; wrapping x % sx / y % sy matches Tribes 1's repeat-edge stitching and closes open sky cracks.
            float H(int x, int y)
            {
                if (wrapEdges)
                {
                    int wx = ((x % sx) + sx) % sx;
                    int wy = ((y % sy) + sy) % sy;
                    return h[wy * stride + wx];
                }
                return h[Math.Clamp(y, 0, sy) * stride + Math.Clamp(x, 0, sx)];
            }
            (float nx, float ny, float nz) Normal(int x, int y)
            {
                float hl = H(x - 1, y), hr = H(x + 1, y);
                float hd = H(x, y - 1), hu = H(x, y + 1);
                float dx = (hl - hr) / (2f * step);
                float dy = (hd - hu) / (2f * step);
                float inv = 1f / MathF.Sqrt(dx * dx + dy * dy + 1f);
                return (dx * inv, dy * inv, inv);
            }
            // Stock light map: ((size << lightScale) + 1)^2 words M R G B (bits 12-15, 8-11, 4-7, 0-3), the texel on the
            // vertex. Returns the 12-bit R G B word (the shader reads each nibble as n / 15), or -1 without a light map.
            int lightScale = Math.Max(0, block.LightScale);
            float LightAt(int x, int y)
            {
                if (lm == null || lmW <= 0 || lm.Length < lmW * lmW) return -1f;
                // Stock reads texel (x % n, y % n): the far edge takes the next repeat's first column, not texel n.
                int lx = Math.Min((x % sx) << lightScale, lmW - 1), ly = Math.Min((y % sy) << lightScale, lmW - 1);
                return lm[ly * lmW + lx] & 0xfff;
            }

            // Corner point indices into TribesTerrainSurface.TextureCoordinate(orient, ptIdx):
            // 0=LowerLeft(0,1), 2=UpperLeft(0,0), 4=UpperRight(1,0), 6=LowerRight(1,1)
            for (int y = 0; y < sy; y++)
            {
                for (int x = 0; x < sx; x++)
                {
                    var mat = block.MaterialAt(x, y);
                    if (mat.EmptyLevel != 0) continue;
                    string tex = matPaths.TryGetValue(mat.Index, out var tp) ? tp : "";
                    string batchKey = $"0,{surfaceTypes.GetValueOrDefault(mat.Index)}|{tex}";
                    if (!batches.TryGetValue(batchKey, out var batch))
                    {
                        batch = (new List<float>(4096), new List<uint>(2048), 0);
                        batches[batchKey] = batch;
                    }
                    int orient = mat.Orientation;
                    var uvLL = TribesTerrainSurface.TextureCoordinate(orient, 0);
                    var uvUL = TribesTerrainSurface.TextureCoordinate(orient, 2);
                    var uvUR = TribesTerrainSurface.TextureCoordinate(orient, 4);
                    var uvLR = TribesTerrainSurface.TextureCoordinate(orient, 6);

                    uint baseV = (uint)(batch.Verts.Count / 9);
                    void AddV(int gx, int gy, TribesFloat2 uv)
                    {
                        var (nx, ny, nz) = Normal(gx, gy);
                        batch.Verts.Add(ox + gx * step);
                        batch.Verts.Add(oy + gy * step);
                        batch.Verts.Add(H(gx, gy));
                        batch.Verts.Add(nx); batch.Verts.Add(ny); batch.Verts.Add(nz);
                        batch.Verts.Add(uv.X); batch.Verts.Add(uv.Y);
                        batch.Verts.Add(LightAt(gx, gy));
                    }
                    AddV(x, y, uvLL);         // 0 = LL
                    AddV(x + 1, y, uvLR);     // 1 = LR
                    AddV(x + 1, y + 1, uvUR); // 2 = UR
                    AddV(x, y + 1, uvUL);     // 3 = UL

                    if (TribesTerrainBlock.SplitAt(x, y) == TribesTerrainSplit.Diagonal45)
                    {
                        batch.Indices.Add(baseV + 0); batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 2);
                        batch.Indices.Add(baseV + 0); batch.Indices.Add(baseV + 2); batch.Indices.Add(baseV + 3);
                    }
                    else
                    {
                        batch.Indices.Add(baseV + 0); batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 3);
                        batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 2); batch.Indices.Add(baseV + 3);
                    }
                }
            }
        }

        var cellOffsets = new List<(float X, float Y)>();
        if (singleBlock)
        {
            EmitBlock(uniqueBlocks.Values.First(), 0f, 0f);
            foreach (var cell in layout.Cells)
                cellOffsets.Add((originX + cell.FileX, originY + cell.FileY));
        }
        else
        {
            foreach (var cell in layout.Cells)
                EmitBlock(cell.Block, originX + cell.FileX, originY + cell.FileY);
            cellOffsets.Add((0f, 0f));
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, true);
        bw.Write((uint)cellOffsets.Count);
        foreach (var (cx, cy) in cellOffsets) { bw.Write(cx); bw.Write(cy); }
        WriteBatches(bw, batches);
        byte[] result = ms.ToArray();
        _meshCache[cacheKey] = result;
        return result;
    }

    public byte[] BuildInteriorBinary(string sessionKey, string disPath)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
            throw new InvalidDataException("Asset session not found.");
        string cacheKey = $"interior|{sessionKey}|{disPath}";
        if (_meshCache.TryGetValue(cacheKey, out var cached)) return cached;

        // Custom maps place pre-lit instances of stock buildings (lrock3.1.dis, esmblock.2.dis) whose lit copy
        // ships only in the map's own volume: without it, draw the stock unlit building.
        string buildPath = disPath;
        var lit = Regex.Match(disPath, @"^(.+)\.\d+\.dis$", RegexOptions.IgnoreCase);
        if (lit.Success && !session.Catalog.TryRead(disPath, out _, out _) && session.Catalog.TryRead(lit.Groups[1].Value + ".dis", out _, out _))
            buildPath = lit.Groups[1].Value + ".dis";
        if (!TribesInteriorPlanBuilder.TryBuild(
            session.Catalog, buildPath, session.PalettePath,
            stateIndex: 0, projectedPixels: 100000, materialDetailIndex: 0, includeCollision: false,
            out var plan, out var diag))
        {
            throw new FileNotFoundException($"Could not decode interior {disPath}: {diag.Code} {diag.Field} {diag.LogicalPath}");
        }

        var matInfo = new Dictionary<int, (string Path, byte Flags, bool Skip)>();
        if (plan.Materials != null)
        {
            foreach (var slot in plan.Materials.Slots)
                matInfo[slot.MaterialIndex] = DescribeMaterial(slot, disPath);
        }
        var surfaceTypes = SurfaceTypes(plan.Materials);

        var batches = new Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>(StringComparer.OrdinalIgnoreCase);
        foreach (var surf in plan.RenderMesh.Surfaces)
        {
            if (!surf.IsRenderable || surf.Indices.Count < 3) continue;
            var (tex, flags, skip) = matInfo.TryGetValue(surf.MaterialIndex, out var mi) ? mi : ("", (byte)0, false);
            if (skip) continue;
            string batchKey = $"{flags},{surfaceTypes.GetValueOrDefault(surf.MaterialIndex)}|{tex}";
            if (!batches.TryGetValue(batchKey, out var batch))
            {
                batch = (new List<float>(1024), new List<uint>(512), flags);
                batches[batchKey] = batch;
            }
            uint baseV = (uint)(batch.Verts.Count / 9);
            var n = surf.FacingNormal;
            for (int i = 0; i < surf.Vertices.Count; i++)
            {
                var v = surf.Vertices[i];
                var uv = surf.TextureCoordinates[i];
                batch.Verts.Add(v.X); batch.Verts.Add(v.Y); batch.Verts.Add(v.Z);
                batch.Verts.Add(n.X); batch.Verts.Add(n.Y); batch.Verts.Add(n.Z);
                batch.Verts.Add(uv.X); batch.Verts.Add(uv.Y);
                batch.Verts.Add(1.0f);
            }
            foreach (int idx in surf.Indices)
                batch.Indices.Add(baseV + (uint)idx);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, true);
        WriteBatches(bw, batches);
        byte[] result = ms.ToArray();
        _meshCache[cacheKey] = result;
        return result;
    }

    public byte[] BuildShapeBinary(string sessionKey, string dtsPath)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
            throw new InvalidDataException("Asset session not found.");
        string normalized = dtsPath.Trim();
        if (!normalized.EndsWith(".dts", StringComparison.OrdinalIgnoreCase)) normalized += ".dts";
        string cacheKey = $"shape|{sessionKey}|{normalized}";
        if (_meshCache.TryGetValue(cacheKey, out var cached)) return cached;

        if (!TribesShapeRenderPlanBuilder.TryBuild(
            session.Catalog, normalized, session.PalettePath,
            detailIndex: 0, materialDetailIndex: 0,
            out var plan, out var diag))
        {
            throw new FileNotFoundException($"Could not decode shape {normalized}: {diag.Code} {diag.Field} {diag.LogicalPath}");
        }

        var matInfo = new Dictionary<int, (string Path, byte Flags, bool Skip)>();
        if (plan.Materials != null)
        {
            foreach (var slot in plan.Materials.Slots)
                matInfo[slot.MaterialIndex] = DescribeMaterial(slot, normalized, shape: true);
        }

        // Rigid shapes (players, weapons, most items) export part-space vertices + real DTS sequence
        // keyframes as per-part matrices so the browser can play run/jet/fire/spin/death animations.
        // Only the jet flames play cel frames in the viewer; other shapes keep the static default geometry.
        bool celFlame = Path.GetFileName(normalized).EndsWith("flame.dts", StringComparison.OrdinalIgnoreCase);
        byte[] animated = (celFlame ? TryBuildMorphShapeBinary(plan, matInfo) : null)
            ?? TryBuildAnimatedShapeBinary(plan, matInfo, allowMultiFrame: !celFlame);
        if (animated != null) return _meshCache[cacheKey] = WithBox(animated, plan.Shape.Shape);

        var geometry = plan.Geometry;
        // Player/character DTS files store their standing stance in "root"; static structures (inventory stations,
        // generators, sensors, turrets) hide destroyed-state debris meshes via frame 0 of "visibility".
        var seqs = plan.Shape.Shape.Sequences;
        var names = plan.Shape.Shape.Names;
        int fallbackSeq = -1;
        for (int si = 0; si < seqs.Count; si++)
        {
            int ni = seqs[si].NameIndex;
            if (ni < 0 || ni >= names.Count) continue;
            if (names[ni].Equals("root", StringComparison.OrdinalIgnoreCase)) { fallbackSeq = si; break; }
            if (fallbackSeq < 0 && names[ni].Equals("visibility", StringComparison.OrdinalIgnoreCase)) fallbackSeq = si;
        }
        if (fallbackSeq >= 0 && TribesShapeStaticMeshBuilder.TryBuildPositionSample(plan.Shape, fallbackSeq, 0f, out var posed, out _))
            geometry = posed;

        var batches = new Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>(StringComparer.OrdinalIgnoreCase);
        foreach (var tri in geometry.Triangles)
        {
            var (tex, flags, skip) = matInfo.TryGetValue(tri.MaterialIndex, out var mi) ? mi : ("", (byte)0, true);
            if (skip) continue;
            string batchKey = $"{flags}|{tex}";
            if (!batches.TryGetValue(batchKey, out var batch))
            {
                batch = (new List<float>(512), new List<uint>(256), flags);
                batches[batchKey] = batch;
            }
            uint baseV = (uint)(batch.Verts.Count / 9);
            void AddV(TribesShapeStaticVertex sv)
            {
                batch.Verts.Add(sv.Position.X); batch.Verts.Add(sv.Position.Y); batch.Verts.Add(sv.Position.Z);
                batch.Verts.Add(sv.Normal.X); batch.Verts.Add(sv.Normal.Y); batch.Verts.Add(sv.Normal.Z);
                batch.Verts.Add(sv.TextureCoordinate.X); batch.Verts.Add(sv.TextureCoordinate.Y);
                batch.Verts.Add(1.0f);
            }
            AddV(tri.Vertex0); AddV(tri.Vertex1); AddV(tri.Vertex2);
            batch.Indices.Add(baseV); batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 2);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, true);
        WriteBatches(bw, batches);
        return _meshCache[cacheKey] = WithBox(ms.ToArray(), plan.Shape.Shape);
    }

    // Last in the file: "BOX1" and the shape's own box (minimum, maximum), which the game aims at. It is not that of the
    // drawn faces: a folded turret's is as high as the open one.
    static byte[] WithBox(byte[] mesh, TribesShape shape)
    {
        if (!shape.HasBounds) return mesh;
        TribesFloat3 a = shape.BoundsMinimum, b = shape.BoundsMaximum;
        return mesh.Concat(Encoding.ASCII.GetBytes("BOX1")).Concat(new[] { a.X, a.Y, a.Z, b.X, b.Y, b.Z }.SelectMany(BitConverter.GetBytes)).ToArray();
    }

    const int MaxMorphTriangles = 600;

    // Mesh-frame (cel) animated shapes such as the lflame/mflame/hflame jet flames: bake the first
    // sequence into whole-mesh frames. Layout after the batch list: "MRF1", u32 frameCount, f32 duration,
    // u8 cyclic, then per frame and per batch vCount*9 f32 interleaved vertices (same layout as batches).
    static byte[] TryBuildMorphShapeBinary(TribesShapeRenderPlan plan,
        Dictionary<int, (string Path, byte Flags, bool Skip)> matInfo)
    {
        var shape = plan.Shape.Shape;
        if (shape.Sequences.Count == 0) return null;
        if (!TribesShapeStaticMeshBuilder.PositionSampler.TryCreate(plan.Shape, out var sampler, out _)) return null;
        if (sampler.Triangles.Length == 0 || sampler.Triangles.Length > MaxMorphTriangles) return null;
        var seq = shape.Sequences[0];
        float duration = float.IsFinite(seq.Duration) && seq.Duration > 0 ? seq.Duration : 1f;
        bool cyclic = seq.Cyclic != 0;
        int frames = Math.Clamp((int)MathF.Ceiling(duration * 20f) + 1, 2, 24);
        var frameBatches = new List<Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>>();
        for (int k = 0; k < frames; k++)
        {
            float t = cyclic ? k / (float)frames : k / (float)(frames - 1);
            if (!sampler.Sample(new[] { new TribesShapeStaticSequenceSample(0, t) }, false, out _)) return null;
            var batches = new Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>(StringComparer.OrdinalIgnoreCase);
            foreach (var tri in sampler.Triangles)
            {
                var (tex, flags, skip) = matInfo.TryGetValue(tri.MaterialIndex, out var mi) ? mi : ("", (byte)0, false);
                if (skip) continue;
                string batchKey = $"{flags}|{tex}";
                if (!batches.TryGetValue(batchKey, out var batch))
                    batches[batchKey] = batch = (new List<float>(256), new List<uint>(64), flags);
                uint baseV = (uint)(batch.Verts.Count / 9);
                foreach (var sv in new[] { tri.Vertex0, tri.Vertex1, tri.Vertex2 })
                {
                    batch.Verts.Add(sv.Position.X); batch.Verts.Add(sv.Position.Y); batch.Verts.Add(sv.Position.Z);
                    batch.Verts.Add(sv.Normal.X); batch.Verts.Add(sv.Normal.Y); batch.Verts.Add(sv.Normal.Z);
                    batch.Verts.Add(sv.TextureCoordinate.X); batch.Verts.Add(sv.TextureCoordinate.Y);
                    batch.Verts.Add(1.0f);
                }
                batch.Indices.Add(baseV); batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 2);
            }
            if (k > 0 && !batches.Keys.SequenceEqual(frameBatches[0].Keys)) return null;
            frameBatches.Add(batches);
        }
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, true);
        WriteBatches(bw, frameBatches[0]);
        bw.Write(Encoding.ASCII.GetBytes("MRF1"));
        bw.Write((uint)frames);
        bw.Write(duration);
        bw.Write((byte)(cyclic ? 1 : 0));
        foreach (var fb in frameBatches)
            foreach (var b in fb.Values)
                foreach (float f in b.Verts) bw.Write(f);
        bw.Flush();
        return ms.ToArray();
    }

    const int MaxAnimatedParts = 64;      // matches MAX_PARTS in renderer3d.js (3 vec4 uniforms per part)
    const int MaxFramesPerSequence = 40;
    static readonly string[] UnplayedSequencePrefixes = { "sign ", "celebration", "taunt", "pose ", "wave", "pda access" };
    static readonly string[] MountNodePrefixes = { "dummy eye", "dummy hand", "dummy midback", "dummy lowback", "dummyalways muzzle", "dummy muzzle" };

    // Layout after the ordinary batch list: "ANM1", u32 partCount, u8 nodeCount + (u8 len, name) per node,
    // rest pose, per batch u16 part index per vertex, u32 sequenceCount, then per sequence:
    // u16 nameLen + UTF-8 name, f32 duration (s), u8 cyclic, u16 frameCount, frames of poses.
    // A pose is (partCount + nodeCount) * 12 f32: part matrices then node matrices, each with rows
    // [M00 M01 M02 X][M10 M11 M12 Y][M20 M21 M22 Z]; hidden parts are all zero.
    static byte[] TryBuildAnimatedShapeBinary(TribesShapeRenderPlan plan,
        Dictionary<int, (string Path, byte Flags, bool Skip)> matInfo, bool allowMultiFrame = false)
    {
        var shapePlan = plan.Shape;
        var shape = shapePlan.Shape;
        if (shape.Sequences.Count == 0) return null;
        if (!TribesShapeStaticMeshBuilder.PositionSampler.TryCreate(shapePlan, out var sampler, out _)) return null;
        if (allowMultiFrame) sampler.EnableRigidPose(allowMultiFrame: true);
        if (!sampler.SupportsRigidPose || sampler.RigidPartCount == 0 || sampler.RigidPartCount > MaxAnimatedParts) return null;
        int parts = sampler.RigidPartCount;
        var tris = (TribesShapeStaticTriangle[])sampler.Triangles.Clone();
        sampler.GetRigidBindCorners(out int[] cornerParts, out float[] positions, out float[] normals);

        int rootSeq = -1, visSeq = -1;
        for (int si = 0; si < shape.Sequences.Count; si++)
        {
            int ni = shape.Sequences[si].NameIndex;
            if (ni < 0 || ni >= shape.Names.Count) continue;
            if (shape.Names[ni].Equals("root", StringComparison.OrdinalIgnoreCase)) rootSeq = si;
            else if (shape.Names[ni].Equals("visibility", StringComparison.OrdinalIgnoreCase)) visSeq = si;
        }
        // Mount/eye/muzzle nodes ride along with every pose so the browser can attach weapons and packs.
        var nodeKeys = new List<string>();
        var nodeNames = new List<string>();
        foreach (string prefix in MountNodePrefixes)
        {
            foreach (var node in shape.Nodes)
            {
                string nm = node.NameIndex >= 0 && node.NameIndex < shape.Names.Count ? shape.Names[node.NameIndex] : "";
                if (!nm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (nodeKeys.Contains(prefix.Replace("dummyalways", "dummy"))) break;
                nodeKeys.Add(prefix.Replace("dummyalways", "dummy"));
                nodeNames.Add(nm);
                break;
            }
        }
        // Node 0's default transform: mounted images (weapons, packs) put it in front of the mount transform.
        var rd = sampler.DefaultCollisionRootDelta;
        float[] rootDelta = { rd.AxisX.X, rd.AxisY.X, rd.AxisZ.X, rd.Position.X, rd.AxisX.Y, rd.AxisY.Y, rd.AxisZ.Y, rd.Position.Y, rd.AxisX.Z, rd.AxisY.Z, rd.AxisZ.Z, rd.Position.Z };
        nodeKeys.Add("root delta");
        int stride = (parts + nodeKeys.Count) * 12;
        int SeqIndex(string want)
        {
            for (int si = 0; si < shape.Sequences.Count; si++)
            {
                int ni = shape.Sequences[si].NameIndex;
                if (ni >= 0 && ni < shape.Names.Count && shape.Names[ni].Equals(want, StringComparison.OrdinalIgnoreCase)) return si;
            }
            return -1;
        }
        int crouchRootSeq = SeqIndex("crouch root");
        int looksSeq = SeqIndex("looks"), crouchLooksSeq = SeqIndex("crouch looks");
        int lowerBackNode = -1;
        for (int ni = 0; ni < shape.Nodes.Count && lowerBackNode < 0; ni++)
        {
            int nm = shape.Nodes[ni].NameIndex;
            if (nm >= 0 && nm < shape.Names.Count && shape.Names[nm].StartsWith("lowerback", StringComparison.OrdinalIgnoreCase)) lowerBackNode = ni;
        }
        float[] SamplePose(int seq, float t)
        {
            // The looks thread only turns the upper body: stock players run it over the stance thread.
            // For static structures with a "visibility" damage-state sequence (inventory stations, generators,
            // sensors, turrets), layer visibility(0) so intact poses always hide destroyed debris sub-meshes.
            int baseSeq = seq == looksSeq ? rootSeq : seq == crouchLooksSeq ? crouchRootSeq : (visSeq >= 0 && seq != visSeq ? visSeq : -1);
            var samples = seq < 0 ? Array.Empty<TribesShapeStaticSequenceSample>()
                : baseSeq >= 0 ? new[] { new TribesShapeStaticSequenceSample(seq, Math.Clamp(t, 0f, 1f)), new TribesShapeStaticSequenceSample(baseSeq, baseSeq == crouchRootSeq ? 1f : 0f) } // first sample has node priority; "crouch root" ends crouched
                : new[] { new TribesShapeStaticSequenceSample(seq, Math.Clamp(t, 0f, 1f)) };
            // TS ShapeInstance keeps node 0 identity: its keys are the ground travel of the run/side cycles (about 3 m per run
            // loop), which the bounds path drives, not the drawn body. Applying them slides the body and snaps it back every loop.
            if (!sampler.SampleRigid(samples, false, out _, rootNodeIdentity: true)) return null;
            // The looks poses are the first person pose (view mode 2): the "lowerback*" node hangs from a fixed frame,
            // 90 degrees about z at the height of "dummyalways root", instead of its animated parent (RenderInstance 3.4).
            if (baseSeq >= 0 && lowerBackNode >= 0 && sampler.TryGetNodePose("dummyalways root", out var rootPose, out _)
                && !sampler.SampleRigid(samples, false, out _, rootNodeIdentity: true, playerViewNode: lowerBackNode, viewHeight: rootPose.Position.Z)) return null;
            var m = new float[stride];
            Array.Copy(sampler.RigidWorlds, m, parts * 12);
            for (int p = 0; p < parts; p++) if (!sampler.RigidVisible[p]) Array.Clear(m, p * 12, 12);
            for (int n = 0; n < nodeNames.Count; n++)
            {
                if (!sampler.TryGetNodePose(nodeNames[n], out var np, out _)) continue;
                int o = (parts + n) * 12;
                m[o] = np.AxisX.X; m[o + 1] = np.AxisY.X; m[o + 2] = np.AxisZ.X; m[o + 3] = np.Position.X;
                m[o + 4] = np.AxisX.Y; m[o + 5] = np.AxisY.Y; m[o + 6] = np.AxisZ.Y; m[o + 7] = np.Position.Y;
                m[o + 8] = np.AxisX.Z; m[o + 9] = np.AxisY.Z; m[o + 10] = np.AxisZ.Z; m[o + 11] = np.Position.Z;
            }
            Array.Copy(rootDelta, 0, m, (parts + nodeNames.Count) * 12, 12);
            return m;
        }
        float[] rest = SamplePose(rootSeq >= 0 ? rootSeq : visSeq, 0f) ?? SamplePose(-1, 0f);
        if (rest == null) return null;

        var batches = new Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)>(StringComparer.OrdinalIgnoreCase);
        var batchParts = new Dictionary<string, List<ushort>>(StringComparer.OrdinalIgnoreCase);
        for (int t = 0; t < tris.Length; t++)
        {
            var tri = tris[t];
            var (tex, flags, skip) = matInfo.TryGetValue(tri.MaterialIndex, out var mi) ? mi : ("", (byte)0, true);
            if (skip) continue;
            string batchKey = $"{flags}|{tex}";
            if (!batches.TryGetValue(batchKey, out var batch))
            {
                batch = (new List<float>(512), new List<uint>(256), flags);
                batches[batchKey] = batch;
                batchParts[batchKey] = new List<ushort>(256);
            }
            var plist = batchParts[batchKey];
            uint baseV = (uint)(batch.Verts.Count / 9);
            var uvs = new[] { tri.Vertex0.TextureCoordinate, tri.Vertex1.TextureCoordinate, tri.Vertex2.TextureCoordinate };
            for (int k = 0; k < 3; k++)
            {
                int c = t * 3 + k;
                batch.Verts.Add(positions[c * 3]); batch.Verts.Add(positions[c * 3 + 1]); batch.Verts.Add(positions[c * 3 + 2]);
                batch.Verts.Add(normals[c * 3]); batch.Verts.Add(normals[c * 3 + 1]); batch.Verts.Add(normals[c * 3 + 2]);
                batch.Verts.Add(uvs[k].X); batch.Verts.Add(uvs[k].Y);
                batch.Verts.Add(1.0f);
                plist.Add((ushort)cornerParts[c]);
            }
            batch.Indices.Add(baseV); batch.Indices.Add(baseV + 1); batch.Indices.Add(baseV + 2);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, true);
        WriteBatches(bw, batches);
        bw.Write(Encoding.ASCII.GetBytes("ANM1"));
        bw.Write((uint)parts);
        bw.Write((byte)nodeKeys.Count);
        foreach (string k in nodeKeys) { byte[] kb = Encoding.UTF8.GetBytes(k); bw.Write((byte)kb.Length); bw.Write(kb); }
        foreach (float f in rest) bw.Write(f);
        foreach (var key in batches.Keys)
            foreach (ushort p in batchParts[key]) bw.Write(p);
        long countPos = ms.Position;
        bw.Write(0u);
        uint written = 0;
        for (int si = 0; si < shape.Sequences.Count; si++)
        {
            var seq = shape.Sequences[si];
            int ni = seq.NameIndex;
            string name = ni >= 0 && ni < shape.Names.Count ? shape.Names[ni] : "seq" + si;
            // Emotes, signs and poses are command-driven and never inferable from a recording.
            if (UnplayedSequencePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
            float duration = float.IsFinite(seq.Duration) && seq.Duration > 0 ? seq.Duration : 1f;
            bool cyclic = seq.Cyclic != 0;
            // ponytail: fixed-rate matrix samples lerped in the shader; exact keyframe times if this ever looks steppy.
            int frames = Math.Clamp((int)MathF.Ceiling(duration * 20f) + 1, 2, MaxFramesPerSequence);
            var data = new List<float[]>(frames);
            for (int k = 0; k < frames; k++)
            {
                float t = cyclic ? k / (float)frames : k / (float)(frames - 1);
                var pose = SamplePose(si, t);
                if (pose == null) { data = null; break; }
                data.Add(pose);
            }
            if (data == null) continue;
            byte[] nb = Encoding.UTF8.GetBytes(name);
            bw.Write((ushort)nb.Length); bw.Write(nb);
            bw.Write(duration);
            bw.Write((byte)(cyclic ? 1 : 0));
            bw.Write((ushort)frames);
            foreach (var pose in data) foreach (float f in pose) bw.Write(f);
            written++;
        }
        bw.Flush();
        long end = ms.Position;
        ms.Position = countPos; bw.Write(written); bw.Flush(); ms.Position = end;
        if (SeqIndex("turn") >= 0 && SeqIndex("elevate") >= 0) WriteTurretThreads(bw, shape, sampler, nodeNames, SeqIndex, visSeq);
        return ms.ToArray();
    }

    // A turret runs several threads at once (aim, height and power, shot or deploy), and a node moved by more than one
    // follows the thread of the lowest priority number, so whole poses can't be combined: the page builds them from the
    // nodes. Layout after the sequences: "TRE1", u16 node count, per node i16 parent and its default transform in it; per
    // part u16 node and offset; per mount node (all but the last, the root delta) u16 node; f32 elevation of a level
    // barrel; u8 thread count, then per thread, first in priority first: name as above, f32 duration (s), u16 frames, u16
    // nodes moved, per node u16 node and its transform at each frame; per frame one byte per part, 1 if drawn.
    static void WriteTurretThreads(BinaryWriter bw, TribesShape shape, TribesShapeStaticMeshBuilder.PositionSampler sampler,
        List<string> mounts, Func<string, int> seqIndex, int visSeq)
    {
        int parts = sampler.RigidPartCount;
        var nodes = new List<int>(); // parents first
        void Add(int node) { if (node < 0 || nodes.Contains(node)) return; Add(sampler.NodeParent(node)); nodes.Add(node); }
        int NodeOf(string name) => Enumerable.Range(0, shape.Nodes.Count).First(i => shape.Nodes[i].NameIndex is int n && n >= 0 && n < shape.Names.Count && shape.Names[n] == name);
        for (int p = 0; p < parts; p++) Add(sampler.RigidPartMount(p).Node);
        foreach (string m in mounts) Add(NodeOf(m));
        void Rows(float[] m) { foreach (float f in m) bw.Write(f); }

        bw.Write(Encoding.ASCII.GetBytes("TRE1"));
        bw.Write((ushort)nodes.Count);
        foreach (int n in nodes)
        {
            bw.Write((short)nodes.IndexOf(sampler.NodeParent(n)));
            Rows(n == 0 ? new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 } : sampler.NodeLocal(n, false)); // node 0 stays identity, as above
        }
        for (int p = 0; p < parts; p++)
        {
            var (node, at) = sampler.RigidPartMount(p);
            bw.Write((ushort)nodes.IndexOf(node)); bw.Write(at.X); bw.Write(at.Y); bw.Write(at.Z);
        }
        foreach (string m in mounts) bw.Write((ushort)nodes.IndexOf(NodeOf(m)));

        bool Pose(int seq, float t)
        {
            var samples = new List<TribesShapeStaticSequenceSample> { new(seq, t) };
            if (visSeq >= 0) samples.Add(new TribesShapeStaticSequenceSample(visSeq, 0f));
            return sampler.SampleRigid(samples, false, out _, rootNodeIdentity: true);
        }
        // The game reads the barrel's lowest and highest angle from the two ends of the elevate sequence; level is 0.
        float Angle(float t) => Pose(seqIndex("elevate"), t) && sampler.TryGetNodePose("dummy muzzle", out var m, out _)
            ? MathF.Asin(Math.Clamp(m.AxisY.Z, -1f, 1f)) : 0f;
        float low = Angle(0f), high = Angle(1f);
        bw.Write(high != low ? Math.Clamp(-low / (high - low), 0f, 1f) : 0.5f);

        // The game puts power at priority -1 and the shot at 0, ahead of what the file gives the others.
        bool powered = seqIndex("power") >= 0;
        var threads = new[] { "power", "fire", "deploy", "turn", "elevate" }.Where(n => seqIndex(n) >= 0 && (powered || n != "fire"))
            .OrderBy(n => n == "power" ? -1 : n == "fire" ? 0 : shape.Sequences[seqIndex(n)].Priority).ToList();
        bw.Write((byte)threads.Count);
        foreach (string name in threads)
        {
            int si = seqIndex(name);
            float duration = shape.Sequences[si].Duration;
            int frames = name is "turn" ? 65 : name is "elevate" ? 17 : Math.Clamp((int)MathF.Ceiling(duration * 30f) + 1, 2, 200);
            var moved = new SortedDictionary<int, List<float[]>>();
            var drawn = new List<byte>();
            for (int k = 0; k < frames; k++)
            {
                Pose(si, k / (float)(frames - 1));
                for (int i = 0; i < nodes.Count; i++)
                    if (nodes[i] != 0 && sampler.NodeLocal(nodes[i], true) is { } m)
                    {
                        if (!moved.TryGetValue(i, out var list)) moved[i] = list = new List<float[]>();
                        list.Add(m);
                    }
                for (int p = 0; p < parts; p++) drawn.Add((byte)(sampler.RigidVisible[p] ? 1 : 0));
            }
            byte[] nb = Encoding.UTF8.GetBytes(name);
            bw.Write((ushort)nb.Length); bw.Write(nb);
            bw.Write(duration); bw.Write((ushort)frames); bw.Write((ushort)moved.Count);
            foreach (var (i, list) in moved) { bw.Write((ushort)i); foreach (var m in list) Rows(m); }
            bw.Write(drawn.ToArray());
        }
    }

    // Decodes a texture for WebAssembly without re-encoding palettized bitmaps through ZLib PNG compression:
    // returns raw PNG bytes when the source is already PNG, or a tagged raw RGBA payload
    // ("RGBA" magic + uint32 width + uint32 height + RGBA8 bytes) when decoded from PBMP or embedded PFT.
    public byte[] BuildTextureRaw(string sessionKey, string texPath, string skin = null)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
            throw new InvalidDataException("Asset session not found.");
        string clean = (texPath ?? "").Trim().Replace('\\', '/');
        if (string.IsNullOrEmpty(clean)) throw new FileNotFoundException("Empty texture path.");
        string cacheKey = $"rawtex|{sessionKey}|{clean}|{skin ?? ""}";
        if (_texCache.TryGetValue(cacheKey, out var cached)) return cached;

        string lookup = clean;
        if (!string.IsNullOrWhiteSpace(skin) && !skin.Equals("base", StringComparison.OrdinalIgnoreCase))
        {
            string bare = Path.GetFileName(clean);
            if (bare.StartsWith("base.", StringComparison.OrdinalIgnoreCase))
            {
                string skinned = skin.Trim() + bare[4..];
                if (TryReadResource(session.Catalog, skinned, out _)) lookup = skinned;
            }
        }

        string stem = Path.ChangeExtension(lookup, null);
        if (lookup.EndsWith(".pft.000.png", StringComparison.OrdinalIgnoreCase) && !TryReadResource(session.Catalog, lookup, out _))
        {
            byte[] page = DecodePftEmbeddedPageRgba(session.Catalog, lookup[..^8], session.Palettes)
                ?? throw new FileNotFoundException("Font page not found: " + lookup);
            return _texCache[cacheKey] = page;
        }
        TribesSelectedResource res = null;
        bool isPng = false;
        if (lookup.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && TryReadResource(session.Catalog, lookup, out res))
            isPng = true;
        else if (TryReadResource(session.Catalog, stem + ".png", out res))
            isPng = true;
        else if (!TryReadResource(session.Catalog, lookup, out res) && !TryReadResource(session.Catalog, clean, out res))
            throw new FileNotFoundException("Texture not found: " + lookup);
        byte[] raw = res.ToArray();
        string logical = res.LogicalPath;

        if (isPng || (raw.Length > 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47))
            return _texCache[cacheKey] = raw;

        using var ms = new MemoryStream(raw, false);
        if (!TribesResourceDecoders.TryReadBitmap(ms, logical, out var bmp, out _))
            throw new InvalidDataException("Unsupported bitmap format: " + logical);

        var pixels = DecodeBitmapPixels(bmp, logical, session.Palettes);
        return _texCache[cacheKey] = EncodeRawRgba(bmp.Width, bmp.Height, pixels);
    }

    static byte[] EncodeRawRgba(int width, int height, TribesRgba32[] pixels)
    {
        var buf = new byte[12 + pixels.Length * 4];
        buf[0] = (byte)'R'; buf[1] = (byte)'G'; buf[2] = (byte)'B'; buf[3] = (byte)'A';
        BitConverter.TryWriteBytes(buf.AsSpan(4, 4), (uint)width);
        BitConverter.TryWriteBytes(buf.AsSpan(8, 4), (uint)height);
        int dst = 12;
        for (int i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            buf[dst++] = p.Red;
            buf[dst++] = p.Green;
            buf[dst++] = p.Blue;
            buf[dst++] = p.Alpha;
        }
        return buf;
    }

    static TribesRgba32[] DecodeBitmapPixels(TribesBitmap bmp, string logical, TribesPalette[] palettes)
    {
        TribesRgba32[] pixels;
        if (!TribesBitmapRgbaDecoder.TryDecodeMipLevel(
            bmp, 0, logical, 0, palettes, out pixels, out _,
            allowEnvironmentIndexedColorKey: true, allowDrawFlags: true))
        {
            pixels = FallbackDecodeBitmap(bmp, palettes);
        }
        string bareLower = Path.GetFileName(logical).ToLowerInvariant();
        if (bareLower.StartsWith("hh_") || bareLower.StartsWith("hj_") || bareLower.StartsWith("hw_") ||
            bareLower.StartsWith("hp_") || bareLower.StartsWith("h_") || bareLower.StartsWith("i_") || bareLower.EndsWith(".pft"))
        {
            for (int i = 0; i < pixels.Length; i++)
            {
                var px = pixels[i];
                if (px.Red <= 2 && px.Green <= 2 && px.Blue <= 2)
                    pixels[i] = new TribesRgba32(0, 0, 0, 0);
            }
        }
        else if ((bareLower.StartsWith("smoke") || bareLower.StartsWith("rsmoke")) && pixels.All(p => p.Alpha == 255))
        {
            // Alpha from luminance over the bitmap's own peak: the dark rsmoke01 (peak ~36) would cap at alpha 29 over a fixed 190.
            int peak = 0;
            foreach (var px in pixels) peak = Math.Max(peak, Math.Max(px.Red, Math.Max(px.Green, px.Blue)));
            int span = Math.Clamp(peak - 14, 1, 190);
            for (int i = 0; i < pixels.Length; i++)
            {
                var px = pixels[i];
                int lum = Math.Max(px.Red, Math.Max(px.Green, px.Blue));
                byte a = (byte)Math.Clamp((lum - 14) * 255 / span, 0, 220);
                pixels[i] = new TribesRgba32(px.Red, px.Green, px.Blue, a);
            }
        }
        return pixels;
    }

    static byte[] DecodePftEmbeddedPageRgba(TribesResourceCatalog catalog, string pftPath, TribesPalette[] palettes)
    {
        if (!TryReadResource(catalog, pftPath, out var res) || palettes == null || palettes.Length == 0) return null;
        byte[] raw = res.ToArray();
        if (raw.Length < 60) return null;
        long tables = 60L + BitConverter.ToInt16(raw, 56) * 2L + BitConverter.ToInt32(raw, 20) * 8L;
        int at = tables < 60 || tables >= raw.Length ? -1 : raw.AsSpan((int)tables).IndexOf("PBMP"u8);
        if (at < 0) return null;
        int p = (int)tables + at + 8;
        long end = Math.Min(raw.Length, p + (long)BitConverter.ToUInt32(raw, p - 4));
        int width = 0, height = 0, depth = 0;
        while (p + 8 <= end)
        {
            string tag = Encoding.ASCII.GetString(raw, p, 4);
            int size = BitConverter.ToInt32(raw, p + 4);
            if (size < 0 || p + 8L + size > raw.Length) return null;
            if (tag == "head" && size >= 16)
            {
                width = BitConverter.ToInt32(raw, p + 12);
                height = BitConverter.ToInt32(raw, p + 16);
                depth = BitConverter.ToInt32(raw, p + 20);
            }
            else if (tag == "data")
            {
                if (depth != 8 || width <= 0 || height <= 0 || width > 1024 || height > 1024 || (long)width * height > size) return null;
                var colors = palettes[0].Colors;
                var pixels = new TribesRgba32[width * height];
                for (int i = 0; i < pixels.Length; i++)
                {
                    byte index = raw[p + 8 + i];
                    if (index == 0 || index >= colors.Count) continue;
                    var c = colors[index];
                    pixels[i] = new TribesRgba32(c.Red, c.Green, c.Blue, 255);
                }
                return EncodeRawRgba(width, height, pixels);
            }
            p += 8 + size;
        }
        return null;
    }

    public byte[] BuildTexturePng(string sessionKey, string texPath, string skin = null)
    {
        if (!_sessions.TryGetValue(sessionKey, out var session))
            throw new InvalidDataException("Asset session not found.");
        string clean = (texPath ?? "").Trim().Replace('\\', '/');
        if (string.IsNullOrEmpty(clean)) throw new FileNotFoundException("Empty texture path.");
        string cacheKey = $"tex|{sessionKey}|{clean}|{skin ?? ""}";
        if (_texCache.TryGetValue(cacheKey, out var cached)) return cached;

        // Optional team skin substitution (e.g., base.larmor.bmp -> beagle.larmor.bmp)
        string lookup = clean;
        if (!string.IsNullOrWhiteSpace(skin) && !skin.Equals("base", StringComparison.OrdinalIgnoreCase))
        {
            string bare = Path.GetFileName(clean);
            if (bare.StartsWith("base.", StringComparison.OrdinalIgnoreCase))
            {
                string skinned = skin.Trim() + bare[4..];
                if (TryReadResource(session.Catalog, skinned, out _)) lookup = skinned;
            }
        }

        // Prefer .png override if present in a mod/zip, else .bmp
        string stem = Path.ChangeExtension(lookup, null);
        // 1.11 fonts have no "<font>.000.png" page (1.40 ships one); decode the page embedded in the .pft instead
        if (lookup.EndsWith(".pft.000.png", StringComparison.OrdinalIgnoreCase) && !TryReadResource(session.Catalog, lookup, out _))
        {
            byte[] page = DecodePftEmbeddedPage(session.Catalog, lookup[..^8], session.Palettes)
                ?? throw new FileNotFoundException("Font page not found: " + lookup);
            return _texCache[cacheKey] = page;
        }
        TribesSelectedResource res = null;
        bool isPng = false;
        if (lookup.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && TryReadResource(session.Catalog, lookup, out res))
            isPng = true;
        else if (TryReadResource(session.Catalog, stem + ".png", out res))
            isPng = true;
        else if (!TryReadResource(session.Catalog, lookup, out res) && !TryReadResource(session.Catalog, clean, out res))
            throw new FileNotFoundException("Texture not found: " + lookup);
        byte[] raw = res.ToArray();
        string logical = res.LogicalPath;

        byte[] pngBytes;
        if (isPng)
        {
            pngBytes = raw;
        }
        else
        {
            using var ms = new MemoryStream(raw, false);
            if (TribesResourceDecoders.TryReadBitmap(ms, logical, out var bmp, out _))
            {
                TribesRgba32[] pixels;
                if (!TribesBitmapRgbaDecoder.TryDecodeMipLevel(
                    bmp, 0, logical, 0, session.Palettes, out pixels, out _,
                    allowEnvironmentIndexedColorKey: true, allowDrawFlags: true))
                {
                    // Fallback: decode indexed8 with first palette directly
                    pixels = FallbackDecodeBitmap(bmp, session.Palettes);
                }
                // Stock Tribes 1 Interface.vol HUD sprites use pure black (0,0,0) as transparent color-key.
                string bareLower = Path.GetFileName(logical).ToLowerInvariant();
                if (bareLower.StartsWith("hh_") || bareLower.StartsWith("hj_") || bareLower.StartsWith("hw_") ||
                    bareLower.StartsWith("hp_") || bareLower.StartsWith("h_") || bareLower.StartsWith("i_") || bareLower.EndsWith(".pft"))
                {
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        var px = pixels[i];
                        if (px.Red <= 2 && px.Green <= 2 && px.Blue <= 2)
                            pixels[i] = new TribesRgba32(0, 0, 0, 0);
                    }
                }
                // Smoke bitmaps without embedded alpha use dark background; derive smooth alpha from luminance.
                else if ((bareLower.StartsWith("smoke") || bareLower.StartsWith("rsmoke")) && pixels.All(p => p.Alpha == 255))
                {
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        var px = pixels[i];
                        int lum = Math.Max(px.Red, Math.Max(px.Green, px.Blue));
                        byte a = (byte)Math.Clamp((lum - 14) * 255 / 190, 0, 220);
                        pixels[i] = new TribesRgba32(px.Red, px.Green, px.Blue, a);
                    }
                }
                pngBytes = EncodePng(bmp.Width, bmp.Height, pixels);
            }
            else if (raw.Length > 8 && raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47)
            {
                pngBytes = raw;
            }
            else
            {
                throw new InvalidDataException("Unsupported bitmap format: " + logical);
            }
        }

        _texCache[cacheKey] = pngBytes;
        return pngBytes;
    }

    static TribesRgba32[] FallbackDecodeBitmap(TribesBitmap bmp, TribesPalette[] palettes)
    {
        var level = bmp.MipLevels[0];
        byte[] src = level.CopyPixels();
        int count = level.Width * level.Height;
        var outPx = new TribesRgba32[count];
        TribesPalette matchedPal = null;
        IReadOnlyList<TribesColor32> pal = null;
        if (bmp.EmbeddedPalette != null && bmp.EmbeddedPalette.Count > 0)
        {
            pal = bmp.EmbeddedPalette;
        }
        else if (palettes != null && palettes.Length > 0)
        {
            if (bmp.PaletteIndex.HasValue)
            {
                uint wanted = bmp.PaletteIndex.Value;
                foreach (var cand in palettes)
                    if (cand != null && cand.Index == wanted) { matchedPal = cand; break; }
            }
            matchedPal ??= palettes[0];
            pal = matchedPal.Colors;
        }
        bool colorKey = (bmp.Flags & 1u) != 0;
        bool translucent = (bmp.Flags & 4u) != 0;
        bool palHasAlpha = false;
        if (translucent && pal != null)
        {
            for (int i = 0; i < pal.Count; i++)
                if (pal[i].Flags > 0 && pal[i].Flags < 255) { palHasAlpha = true; break; }
        }
        if (bmp.PixelFormat == TribesPixelFormat.Indexed8 && pal != null && src.Length >= count)
        {
            for (int i = 0; i < count; i++)
            {
                int idx = src[i];
                var c = idx < pal.Count ? pal[idx] : new TribesColor32(160, 160, 160, 255);
                byte a = (colorKey && idx == 0) ? (byte)0
                    : palHasAlpha ? c.Flags
                    : (translucent && idx == 0) ? (byte)0
                    : (byte)255;
                outPx[i] = new TribesRgba32(c.Red, c.Green, c.Blue, a);
            }
        }
        else
        {
            Array.Fill(outPx, new TribesRgba32(160, 160, 160, 255));
        }
        return outPx;
    }

    // Flags: 1 colour-key cutout, 2 additive, 4 translucent, 8 unlit (self-illuminated: no sun or ambient shading).
    static (string Path, byte Flags, bool Skip) DescribeMaterial(TribesInteriorMaterialSlot slot, string owner, bool shape = false)
    {
        var mat = slot.Material;
        int mode = mat != null ? (mat.Flags & 0x0f) : 3;
        if (mode == 0) return ("", 0, true); // null/invisible material
        // Shape materials with ShadingNone are self-lit (lights, screens, flashes); interiors keep their light maps.
        byte flags = (byte)(shape && mat != null && (mat.Flags & 0x0700) == 0x0100 ? 8 : 0);
        if (slot.Frames.Count > 0)
        {
            var frame = slot.Frames[0];
            uint bmpFlags = frame.Bitmap != null ? frame.Bitmap.Flags : (frame.Png != null ? frame.Png.DrawFlags : 0u);
            if ((bmpFlags & 0x01u) != 0) flags |= 1; // color-key cutout
            if ((bmpFlags & 0x10u) != 0) flags |= 2; // additive blend (thruster flames, glows)
            if ((bmpFlags & 0x04u) != 0 || (mat != null && mat.Alpha > 0f && mat.Alpha < 0.98f)) flags |= 4; // translucent
            // Thruster flame bitmaps on vehicles use additive glow
            if (frame.LogicalPath.Contains("flame", StringComparison.OrdinalIgnoreCase)) flags |= 2;
            return (frame.LogicalPath, flags, false);
        }
        if (mode != 2)
        {
            // Its bitmap is missing from every mounted archive: not drawn.
            Console.WriteLine($"Missing texture {mat?.TexturePath} in {owner}");
            return ("", 0, true);
        }
        // Embedded RGB / flat-color material (e.g. Scout translucent cockpit glass)
        if (mat != null)
        {
            var c = mat.Color;
            float alpha = (mat.Alpha > 0f && mat.Alpha <= 1f) ? mat.Alpha : 1f;
            if (alpha < 0.98f) flags |= 4;
            int aByte = (int)Math.Clamp(Math.Round(alpha * 255f), 0, 255);
            return ($"#rgba:{c.Red},{c.Green},{c.Blue},{aByte}", flags, false);
        }
        return ("", 0, false);
    }

    // A material's surface type (ts_material.h: 1 concrete, 3 metal, 8 snow, ...): it picks the footstep sound.
    static Dictionary<int, byte> SurfaceTypes(TribesInteriorMaterialBinding materials) =>
        materials?.Slots.ToDictionary(s => s.MaterialIndex, s => (byte)Math.Clamp(s.Material?.Type ?? 0, 0, 14)) ?? new();

    // A batch is keyed "flags|texture" or "flags,surfaceType|texture".
    static void WriteBatches(BinaryWriter bw, Dictionary<string, (List<float> Verts, List<uint> Indices, byte Flags)> batches)
    {
        bw.Write((uint)batches.Count);
        foreach (var kv in batches)
        {
            string tex = kv.Key;
            int sep = tex.IndexOf('|');
            int comma = tex.IndexOf(',');
            byte type = comma >= 0 && comma < sep && byte.TryParse(tex[(comma + 1)..sep], out var t) ? t : (byte)0;
            if (sep >= 0 && sep <= 6) tex = tex[(sep + 1)..];
            byte[] nameBytes = Encoding.UTF8.GetBytes(tex);
            bw.Write((ushort)nameBytes.Length);
            bw.Write(nameBytes);
            bw.Write(kv.Value.Flags);
            bw.Write(type);
            uint vCount = (uint)(kv.Value.Verts.Count / 9);
            uint iCount = (uint)kv.Value.Indices.Count;
            bw.Write(vCount);
            bw.Write(iCount);
            foreach (float f in kv.Value.Verts) bw.Write(f);
            foreach (uint idx in kv.Value.Indices) bw.Write(idx);
        }
    }

    // Minimal pure-C# RGBA PNG encoder using ZLibStream (zero NuGet dependencies).
    static byte[] EncodePng(int width, int height, TribesRgba32[] pixels)
    {
        using var ms = new MemoryStream(width * height * 4 + 128);
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        void WriteChunk(string type, byte[] data)
        {
            WriteBE32(ms, (uint)data.Length);
            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            ms.Write(typeBytes);
            ms.Write(data);
            uint crc = Crc32(typeBytes, data);
            WriteBE32(ms, crc);
        }

        var ihdr = new byte[13];
        WriteBE32(ihdr, 0, (uint)width);
        WriteBE32(ihdr, 4, (uint)height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WriteChunk("IHDR", ihdr);

        byte[] raw = new byte[height * (1 + width * 4)];
        int dst = 0, src = 0;
        for (int y = 0; y < height; y++)
        {
            raw[dst++] = 0; // filter None
            for (int x = 0; x < width; x++)
            {
                var p = pixels[src++];
                raw[dst++] = p.Red;
                raw[dst++] = p.Green;
                raw[dst++] = p.Blue;
                raw[dst++] = p.Alpha;
            }
        }
        byte[] idat;
        using (var zms = new MemoryStream())
        {
            using (var zs = new ZLibStream(zms, CompressionLevel.Fastest, leaveOpen: true))
                zs.Write(raw, 0, raw.Length);
            idat = zms.ToArray();
        }
        WriteChunk("IDAT", idat);
        WriteChunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    static void WriteBE32(Stream s, uint v)
    {
        s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v);
    }

    static void WriteBE32(byte[] buf, int off, uint v)
    {
        buf[off] = (byte)(v >> 24); buf[off + 1] = (byte)(v >> 16);
        buf[off + 2] = (byte)(v >> 8); buf[off + 3] = (byte)v;
    }

    static readonly uint[] CrcTable = BuildCrcTable();
    static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            t[n] = c;
        }
        return t;
    }

    static uint Crc32(byte[] a, byte[] b)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (byte x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    void EnsureAudioMounts()
    {
        if (_audioMountsLoaded) return;
        lock (_gate)
        {
            if (_audioMountsLoaded) return;
            var limits = new TribesReadLimits(maximumInputBytes: 256L * 1024 * 1024, maximumCollectionCount: 500_000);
            if (_memoryMode)
            {
                void MountMem(string key, params string[] names)
                {
                    foreach (var n in names)
                    {
                        if (!_memoryArchives.TryGetValue(n, out var bytes) || !TryDetectMountKind(bytes, out var kind)) continue;
                        var def = new TribesMountDefinition(SanitizeId(key), 0, kind, bytes);
                        if (TribesResourceCatalog.TryBuild(new[] { def }, out var cat, out _, limits))
                        {
                            _audioMounts[key] = cat;
                            return;
                        }
                    }
                }
                MountMem("sound", "sound.vol", "sound.zip");
                foreach (var gender in new[] { "male", "female" })
                    for (int i = 1; i <= 5; i++)
                    {
                        string v = gender + i;
                        MountMem(v, v + ".vol", v + ".zip");
                    }
                _audioMountsLoaded = true;
                return;
            }
            string root = _tribesRoot;
            if (string.IsNullOrEmpty(root)) { _audioMountsLoaded = true; return; }
            void MountSingle(string key, params string[] relPaths)
            {
                foreach (var rel in relPaths)
                {
                    string full = Path.Combine(root, rel);
                    if (!File.Exists(full) || !TryDetectMountKind(full, out var kind)) continue;
                    var def = new TribesMountDefinition(SanitizeId(key), 0, kind, full);
                    if (TribesResourceCatalog.TryBuild(new[] { def }, out var cat, out _, limits))
                    {
                        _audioMounts[key] = cat;
                        return;
                    }
                }
            }
            MountSingle("sound", Path.Combine("base", "sound.vol"), Path.Combine("base", "sound.zip"));
            foreach (var gender in new[] { "male", "female" })
                for (int i = 1; i <= 5; i++)
                {
                    string v = gender + i;
                    MountSingle(v,
                        Path.Combine("base", "voices", v + ".vol"),
                        Path.Combine("base", "voices", v + ".zip"),
                        Path.Combine("base", v + ".vol"),
                        Path.Combine("base", v + ".zip"));
                }
            _audioMountsLoaded = true;
        }
    }

    public bool TryReadAudioFile(string name, out byte[] bytes, out string mime)
    {
        bytes = null; mime = null;
        if (!HasAssets || string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().Replace('\\', '/');
        if (_audioCache.TryGetValue(clean, out var cached))
        {
            bytes = cached.Bytes; mime = cached.Mime;
            return bytes != null;
        }
        EnsureAudioMounts();

        string voicePack = null;
        string clip = clean;
        int slash = clean.IndexOf('/');
        if (slash > 0)
        {
            voicePack = clean[..slash];
            clip = clean[(slash + 1)..];
        }
        string bare = Path.GetFileName(clip);
        string stem = Path.GetFileNameWithoutExtension(bare);

        bool TryFromCatalog(TribesResourceCatalog cat, IEnumerable<string> candidates, out byte[] data, out string ct)
        {
            data = null; ct = null;
            if (cat == null) return false;
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                if (cat.TryRead(c, out var res, out _))
                {
                    data = res.ToArray();
                    ct = c.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? "audio/ogg" : "audio/wav";
                    return true;
                }
            }
            return false;
        }

        // 1. Voice pack catalog (if a voice prefix was provided; fall back to stock male1/female1 for missing custom voice packs)
        if (!string.IsNullOrEmpty(voicePack))
        {
            string fallbackPack = voicePack.Contains("fem", StringComparison.OrdinalIgnoreCase) ||
                                  voicePack.Contains("girl", StringComparison.OrdinalIgnoreCase) ||
                                  voicePack.Contains("lady", StringComparison.OrdinalIgnoreCase)
                ? "female1" : "male1";
            var tryPacks = string.Equals(voicePack, fallbackPack, StringComparison.OrdinalIgnoreCase)
                ? new[] { voicePack }
                : new[] { voicePack, fallbackPack };
            foreach (var vp in tryPacks)
            {
                if (!_audioMounts.TryGetValue(vp, out var vcat)) continue;
                var voiceCandidates = new[]
                {
                    $"{vp}.{bare}",
                    $"{vp}.{stem}.wav",
                    $"{vp}.{stem}.ogg",
                    $"{vp}.w{stem}.wav",
                    $"{vp}.w{stem}.ogg",
                    bare,
                    stem + ".wav",
                    stem + ".ogg",
                };
                if (TryFromCatalog(vcat, voiceCandidates, out bytes, out mime))
                {
                    _audioCache[clean] = (bytes, mime);
                    return true;
                }
            }
        }

        // 2. Main sound.vol / sound.zip catalog
        if (_audioMounts.TryGetValue("sound", out var scat))
        {
            var soundCandidates = new[] { bare, stem + ".wav", stem + ".ogg", clip };
            if (TryFromCatalog(scat, soundCandidates, out bytes, out mime))
            {
                _audioCache[clean] = (bytes, mime);
                return true;
            }
        }

        // 2b. A bare voice clip (oops1, taunt10, dsgst1, thanks...) from a message without a sender's pack: male1.
        if (voicePack == null && _audioMounts.TryGetValue("male1", out var m1cat) &&
            TryFromCatalog(m1cat, new[] { $"male1.w{stem}.wav", $"male1.{stem}.wav", $"male1.w{stem}.ogg", $"male1.{stem}.ogg" }, out bytes, out mime))
        {
            _audioCache[clean] = (bytes, mime);
            return true;
        }

        // 3. Loose files in base\voices or base\sound
        string root = TribesRoot;
        if (!string.IsNullOrEmpty(root))
        {
            foreach (var sub in new[] { Path.Combine("base", "voices"), Path.Combine("base", "sound"), "base" })
            {
                foreach (var candidate in new[] { bare, stem + ".wav", stem + ".ogg" })
                {
                    string full = Path.Combine(root, sub, candidate);
                    if (File.Exists(full))
                    {
                        bytes = File.ReadAllBytes(full);
                        mime = candidate.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ? "audio/ogg" : "audio/wav";
                        _audioCache[clean] = (bytes, mime);
                        return true;
                    }
                }
            }
        }

        _audioCache[clean] = (null, null);
        return false;
    }

    [UnsupportedOSPlatform("browser")]
    async Task<short[]> DecodePcmMono44kAsync(string ffmpegPath, string soundName, CancellationToken cancel)
    {
        if (_pcmCache.TryGetValue(soundName, out var cached)) return cached;
        if (!TryReadAudioFile(soundName, out var raw, out _)) { _pcmCache[soundName] = Array.Empty<short>(); return Array.Empty<short>(); }
        var info = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-i", "pipe:0", "-f", "s16le", "-ac", "1", "-ar", "44100", "pipe:1" })
            info.ArgumentList.Add(arg);
        using var proc = Process.Start(info);
        if (proc == null) return Array.Empty<short>();
        var writeTask = Task.Run(async () =>
        {
            try
            {
                await proc.StandardInput.BaseStream.WriteAsync(raw, cancel);
                proc.StandardInput.Close();
            }
            catch { }
        }, cancel);
        using var ms = new MemoryStream();
        var readTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, cancel);
        var errTask = proc.StandardError.ReadToEndAsync();
        await Task.WhenAll(writeTask, readTask, errTask);
        await proc.WaitForExitAsync(cancel);
        byte[] pcmBytes = ms.ToArray();
        int count = pcmBytes.Length / 2;
        var samples = new short[count];
        Buffer.BlockCopy(pcmBytes, 0, samples, 0, count * 2);
        _pcmCache[soundName] = samples;
        return samples;
    }

    [UnsupportedOSPlatform("browser")]
    public async Task<bool> BuildExportAudioWavAsync(
        string ffmpegPath, string outputWavPath, double durationSec,
        IReadOnlyList<AudioCueMix> cues, CancellationToken cancel)
    {
        if (!HasAssets || cues == null || cues.Count == 0 || durationSec <= 0 || durationSec > 3600) return false;
        const int rate = 44100;
        int totalFrames = Math.Max(1, (int)Math.Ceiling(durationSec * rate));
        var mix = new float[totalFrames * 2];
        int mixedCount = 0;

        foreach (var cue in cues)
        {
            if (cue.TimeSec < -0.25 || cue.TimeSec >= durationSec || Math.Max(cue.Gain, cue.EndGain) <= 0.005f) continue;
            var samples = await DecodePcmMono44kAsync(ffmpegPath, cue.File, cancel);
            if (samples.Length == 0) continue;
            int startFrame = (int)Math.Round(cue.TimeSec * rate);
            int srcStart = startFrame < 0 ? -startFrame : 0;
            int dstStart = Math.Max(0, startFrame);
            int srcLen = cue.DurSec > 0 ? (int)Math.Min(cue.DurSec * rate, totalFrames) : samples.Length;
            int len = Math.Min(srcLen - srcStart, totalFrames - dstStart);
            if (len <= 0) continue;
            float pan = Math.Clamp(cue.Pan, -1f, 1f);
            float gain = Math.Clamp(cue.Gain, 0f, 1.5f), step = (Math.Clamp(cue.EndGain, 0f, 1.5f) - gain) / srcLen;
            long offset = (long)(cue.OffsetSec * rate) + srcStart;
            float lp = MathF.Sqrt(0.5f * (1f - pan)) / 32768f;
            float rp = MathF.Sqrt(0.5f * (1f + pan)) / 32768f;
            for (int i = 0; i < len; i++)
            {
                float s = samples[(offset + i) % samples.Length] * (gain + step * (srcStart + i));
                int di = (dstStart + i) * 2;
                mix[di] += s * lp;
                mix[di + 1] += s * rp;
            }
            mixedCount++;
        }
        if (mixedCount == 0) return false;

        // Write 16-bit stereo 44.1 kHz RIFF WAVE with gentle tanh limiter
        await using var fs = File.Create(outputWavPath);
        using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true);
        int dataBytes = totalFrames * 4;
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataBytes);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);      // PCM
        bw.Write((short)2);      // stereo
        bw.Write(rate);          // sample rate
        bw.Write(rate * 4);      // byte rate
        bw.Write((short)4);      // block align
        bw.Write((short)16);     // bits per sample
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataBytes);
        byte[] chunk = new byte[Math.Min(65536, dataBytes)];
        int pos = 0;
        for (int i = 0; i < mix.Length; i++)
        {
            float v = MathF.Tanh(mix[i]);
            short s16 = (short)Math.Clamp((int)MathF.Round(v * 32767f), -32768, 32767);
            chunk[pos++] = (byte)(s16 & 0xFF);
            chunk[pos++] = (byte)((s16 >> 8) & 0xFF);
            if (pos == chunk.Length) { bw.Write(chunk, 0, pos); pos = 0; }
        }
        if (pos > 0) bw.Write(chunk, 0, pos);
        return true;
    }
}
