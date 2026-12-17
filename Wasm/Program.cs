using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

return;

internal sealed record SessionManifest(
    bool HasAssets,
    string SessionKey,
    string TribesRoot,
    Dictionary<string, List<string>> Effects,
    Dictionary<string, string> HudSprites,
    Dictionary<string, HudFontInfo> HudFonts,
    Dictionary<int, string> GuiPalette);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DemoIndex))]
[JsonSerializable(typeof(SessionManifest))]
[JsonSerializable(typeof(string[]))]
internal partial class WasmJsonContext : JsonSerializerContext
{
}

[SupportedOSPlatform("browser")]
internal static partial class WasmStudioApi
{
    static readonly TribesGameFiles Assets = new(memoryMode: true);

    [JSExport]
    internal static string IndexRecording(byte[] bytes)
    {
        var index = DemoIndex.Read(bytes);
        return JsonSerializer.Serialize(index, WasmJsonContext.Default.DemoIndex);
    }

    [JSExport]
    internal static byte[] CutByMap(byte[] bytes, int[] missionMs) =>
        ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.Pack(bytes, missionMs.Select(ms => (uint)ms).ToList());

    [JSExport]
    internal static byte[] Clip(byte[] bytes, int fromMs, int toMs) =>
        ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.Clip(bytes, (uint)fromMs, (uint)toMs);

    [JSExport]
    internal static bool RegisterArchive(string fileName, byte[] data) =>
        Assets.RegisterArchive(fileName, data);

    [JSExport]
    internal static void ClearArchives() =>
        Assets.ClearMemoryArchives();

    [JSExport]
    internal static bool HasAssets() =>
        Assets.HasAssets;

    [JSExport]
    internal static string EnsureSession(string volumesJson, string palette, string ted)
    {
        if (!Assets.HasAssets)
        {
            return JsonSerializer.Serialize(
                new SessionManifest(false, "", "", null, null, null, null),
                WasmJsonContext.Default.SessionManifest);
        }

        string[] volumes = string.IsNullOrWhiteSpace(volumesJson)
            ? Array.Empty<string>()
            : JsonSerializer.Deserialize(volumesJson, WasmJsonContext.Default.StringArray) ?? Array.Empty<string>();
        string sessionKey = Assets.EnsureSession(volumes, palette ?? "", ted ?? "");
        var manifest = new SessionManifest(
            true,
            sessionKey,
            "",
            Assets.GetEffectManifest(sessionKey),
            Assets.GetHudSpriteManifest(sessionKey),
            Assets.GetHudFonts(sessionKey),
            Assets.GetGuiPalette(sessionKey));
        return JsonSerializer.Serialize(manifest, WasmJsonContext.Default.SessionManifest);
    }

    [JSExport]
    internal static byte[] BuildTerrain(string sessionKey, string ted, float ox, float oy) =>
        Assets.BuildTerrainBinary(sessionKey, ted, ox, oy);

    [JSExport]
    internal static byte[] BuildInterior(string sessionKey, string path) =>
        Assets.BuildInteriorBinary(sessionKey, path);

    [JSExport]
    internal static byte[] BuildShape(string sessionKey, string path) =>
        Assets.BuildShapeBinary(sessionKey, path);

    [JSExport]
    internal static byte[] BuildTexture(string sessionKey, string path, string skin) =>
        Assets.BuildTextureRaw(sessionKey, path, skin);

    [JSExport]
    internal static byte[] ReadAudio(string name) =>
        Assets.TryReadAudioFile(name, out var bytes, out _) ? bytes : null;
}
