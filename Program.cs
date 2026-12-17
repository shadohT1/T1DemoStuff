using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

if (args.Length == 2 && args[0] == "--index")
{
    Console.WriteLine(JsonSerializer.Serialize(DemoIndex.Read(File.ReadAllBytes(args[1]))));
    return;
}
if (args.Length == 2 && args[0] == "--facts")
{
    Console.WriteLine(DemoFacts.Json(File.ReadAllBytes(args[1])));
    return;
}
if (args.Length == 3 && args[0] == "--cut")
{
    var bytes = File.ReadAllBytes(args[1]);
    var maps = ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.ByMission(bytes, DemoIndex.Read(bytes).Info.Missions.Select(m => m.Ms).ToList());
    Directory.CreateDirectory(args[2]);
    for (int i = 0; i < maps.Count; i++)
    {
        string path = Path.Combine(args[2], $"{Path.GetFileNameWithoutExtension(args[1])}-{i + 1}.rec");
        File.WriteAllBytes(path, maps[i].Bytes);
        Console.WriteLine($"{maps[i].StartMs}\t{path}");
    }
    return;
}
if (args.Length == 5 && args[0] == "--clip")
{
    uint Ms(string seconds) => (uint)Math.Round(double.Parse(seconds, CultureInfo.InvariantCulture) * 1000);
    File.WriteAllBytes(args[4], ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.Clip(File.ReadAllBytes(args[1]), Ms(args[2]), Ms(args[3])));
    return;
}
if (args.Length == 4 && args[0] == "--prints")
{
    File.WriteAllBytes(args[3], ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingPrints.Insert(File.ReadAllBytes(args[1]), ParsePrints(File.ReadAllText(args[2]))));
    return;
}
if (args.Length == 3 && args[0] == "--stats")
{
    File.WriteAllText(args[2], DemoIndex.Read(File.ReadAllBytes(args[1])).Info.StatsHtml);
    return;
}
if (args.Length >= 2 && args[0] == "--trace")
{
    var rec = ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecording.Parse(File.ReadAllBytes(args[1]));
    int dumpFrom = args.Length >= 4 ? int.Parse(args[2]) : -1;
    int dumpTo = args.Length >= 4 ? int.Parse(args[3]) : -1;
    Console.WriteLine($"Version={rec.VersionMajor}.{rec.VersionMinor} Packets={rec.Packets.Count} Moves={rec.Moves.Count}");
    var stream = new ArenaPrototype.MapCompatibility.Tribes.Wire.TribesClientStream((int)rec.VersionMinor);
    var lines = new List<string>();
    stream.Trace = line => lines.Add(line);
    for (int i = 0; i < rec.Packets.Count; i++)
    {
        lines.Clear();
        try
        {
            stream.ReadPacket(rec.Packets[i].Data);
            if (i >= dumpFrom && i <= dumpTo)
            {
                Console.WriteLine($"PKT {i} t={rec.Packets[i].TimeMs}ms len={rec.Packets[i].Data.Length * 8}b");
                foreach (var l in lines) Console.WriteLine("  " + l);
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL pkt={i} t={rec.Packets[i].TimeMs}ms len={rec.Packets[i].Data.Length} ({rec.Packets[i].Data.Length * 8} bits): {e.Message}");
            foreach (var l in lines.TakeLast(15)) Console.WriteLine("  " + l);
            return;
        }
    }
    Console.WriteLine("ALL OK");
    return;
}
string Option(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
var game = Option("--tribes") ?? Environment.GetEnvironmentVariable("TRIBES_HOME");
var opened = new List<FileInfo>();
for (int i = 0; i < args.Length; ++i)
{
    if (args[i] is "--tribes" or "--ffmpeg") { ++i; continue; }
    if (!args[i].EndsWith(".rec", StringComparison.OrdinalIgnoreCase)) continue;
    var file = new FileInfo(args[i]);
    if (!file.Exists) { Console.Error.WriteLine("Recording not found: " + file.FullName); continue; }
    opened.Add(file);
    if (game == null && file.Directory?.Parent is { } parent && File.Exists(Path.Combine(parent.FullName, "Tribes.exe")))
        game = parent.FullName;
}
var ffmpeg = Option("--ffmpeg") ?? Environment.GetEnvironmentVariable("FFMPEG_PATH") ?? "ffmpeg";
if (ffmpeg == "ffmpeg" && OperatingSystem.IsWindows())
{
    string shotcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Shotcut", "ffmpeg.exe");
    if (File.Exists(shotcut)) ffmpeg = shotcut;
}
string ffprobe = ResolveFfprobe(ffmpeg);
var assets = new TribesGameFiles(game);
if (string.IsNullOrEmpty(game) && assets.HasAssets && File.Exists(Path.Combine(assets.TribesRoot, "Tribes.exe")))
    game = assets.TribesRoot;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = Array.Empty<string>(), WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k => {
    k.Listen(IPAddress.Loopback, 0);
    k.Limits.MaxRequestBodySize = null;
});
var app = builder.Build();
var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
var renders = new ConcurrentDictionary<string, RenderJob>();

app.Lifetime.ApplicationStopping.Register(() => {
    foreach (var id in renders.Keys.ToList())
        if (renders.TryRemove(id, out var job)) job.Cleanup();
});

app.Use(async (ctx, next) => {
    if (ctx.Request.Host.Host != "127.0.0.1") { ctx.Response.StatusCode = 403; return; }
    if (ctx.Request.Path.StartsWithSegments("/api") && ctx.Request.Headers["X-Studio-Key"] != token)
    { ctx.Response.StatusCode = 403; return; }
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    try { await next(); }
    catch (Exception e) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
    {
        ctx.Response.StatusCode = e is BadHttpRequestException b ? b.StatusCode : 400;
        await ctx.Response.WriteAsync(e.Message);
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/opened", () => opened.Select((f, i) => new { id = i, f.Name, modified = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() }));
app.MapGet("/api/opened/{id:int}", (int id) => id >= 0 && id < opened.Count
    ? Results.File(opened[id].FullName, "application/octet-stream") : Results.NotFound());
app.MapPost("/api/index", async (HttpRequest req) => {
    var bytes = await RecordingBody(req);
    return Results.Json(DemoIndex.Read(bytes));
});
app.MapPost("/api/cut", async (HttpRequest req) => {
    var bytes = await RecordingBody(req);
    var missions = req.Query["missions"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(s => uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out uint ms) ? ms : throw new InvalidDataException("Invalid mission time.")).ToList();
    return Results.Bytes(ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.Pack(bytes, missions), "application/octet-stream");
});
app.MapPost("/api/clip", async (HttpRequest req, uint from, uint to) =>
    Results.Bytes(ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingCut.Clip(await RecordingBody(req), from, to), "application/octet-stream"));
app.MapPost("/api/native",async (HttpRequest req) => {
    if (string.IsNullOrEmpty(game)) throw new InvalidOperationException("Set TRIBES_HOME to the folder that contains Tribes.exe. Restart Demo Studio.");
    var bytes = await RecordingBody(req);
    string at = req.Query["at"];
    double time = 0;
    if (at != null && (!double.TryParse(at, NumberStyles.Float, CultureInfo.InvariantCulture, out time) || !double.IsFinite(time) || time < 0))
        throw new InvalidDataException("Invalid playback time.");
    // X-Prints: URI-encoded JSON [[ms, "BP", text, timeout], ...], played as server prints (the kill popup).
    string prints = req.Headers["X-Prints"];
    if (!string.IsNullOrEmpty(prints))
        bytes = ArenaPrototype.MapCompatibility.Tribes.Wire.TribesRecordingPrints.Insert(bytes, ParsePrints(Uri.UnescapeDataString(prints)));
    NativePlayback.Start(game, bytes, time);
    return Results.Ok();
});
app.MapPost("/api/{operation:regex(^(export|finalize)$)}", async (HttpContext ctx, string operation) => {
    var query = ctx.Request.Query;
    bool finalize = operation == "finalize";
    string format = finalize ? "webm" : query["format"].ToString();
    if (!finalize && format != "mp4" && format != "mkv") throw new InvalidDataException("Select MP4 or MKV.");
    double Number(string name) => double.TryParse(query[name], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)
        ? v : throw new InvalidDataException("Invalid clip time.");
    double start = finalize ? 0 : Number("start"), end = finalize ? 0 : Number("end");
    if (!finalize && (start < 0 || end <= start)) throw new InvalidDataException("Set the end after the start.");
    var cancel = ctx.RequestAborted;
    var folder = Directory.CreateTempSubdirectory("t1-clip-");
    try
    {
        string input = Path.Combine(folder.FullName, "capture"), output = Path.Combine(folder.FullName, "clip." + format);
        await using (var f = File.Create(input)) await ctx.Request.Body.CopyToAsync(f, cancel);
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist","file,pipe",
            "-format_whitelist","matroska,webm,mov,mp4,m4a,3gp,3g2,mj2,avi", "-ss", start.ToString("R", CultureInfo.InvariantCulture),
            "-i", input, "-map", "0:v:0", "-map", "0:a:0?" }) info.ArgumentList.Add(arg);
        var encoding = finalize ? new[] { "-c", "copy" } : new[] {
            "-t", (end - start).ToString("R", CultureInfo.InvariantCulture), "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac" };
        foreach (var arg in encoding) info.ArgumentList.Add(arg);
        if (!finalize && format == "mp4") { info.ArgumentList.Add("-movflags"); info.ArgumentList.Add("+faststart"); }
        info.ArgumentList.Add(output);
        using var process = Process.Start(info);
        using var stop = cancel.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) {} });
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(cancel);
        if (process.ExitCode != 0) throw new InvalidDataException("FFmpeg could not export the clip. " + await error);
        if (!finalize) await ValidateOutputAsync(ffprobe, output, cancel);
        ctx.Response.ContentType = finalize ? "video/webm" : format == "mp4" ? "video/mp4" : "video/x-matroska";
        ctx.Response.ContentLength = new FileInfo(output).Length;
        await ctx.Response.SendFileAsync(output, cancel);
    }
    finally { folder.Delete(true); }
});

app.MapPost("/api/render/start", async (HttpRequest req) => {
    if (renders.Count >= 2) throw new InvalidOperationException("Another export is already running.");
    string format = req.Query["format"].ToString().ToLowerInvariant();
    if (format != "mp4" && format != "mkv") throw new InvalidDataException("Select MP4 or MKV.");
    int fps = 30;
    if (req.Query.ContainsKey("fps") && (!int.TryParse(req.Query["fps"], NumberStyles.Integer, CultureInfo.InvariantCulture, out fps) || fps < 15 || fps > 60))
        throw new InvalidDataException("Frame rate must be between 15 and 60.");
    var folder = Directory.CreateTempSubdirectory("t1-render-");
    string output = Path.Combine(folder.FullName, "clip." + format);
    string audioWav = Path.Combine(folder.FullName, "audio.wav");
    bool hasAudio = false;
    try
    {
        if (req.ContentLength > 0 || req.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: req.HttpContext.RequestAborted);
            var root = doc.RootElement;
            double duration = root.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out var dv) ? dv : 0;
            if (duration > 0 && root.TryGetProperty("audioCues", out var cEl) && cEl.ValueKind == JsonValueKind.Array)
            {
                var cues = new List<AudioCueMix>();
                foreach (var item in cEl.EnumerateArray())
                {
                    if (cues.Count >= 50000) break;
                    double t = item.TryGetProperty("t", out var tv) && tv.TryGetDouble(out var td) ? td : -1;
                    string file = item.TryGetProperty("file", out var fv) ? fv.GetString() : null;
                    float gain = item.TryGetProperty("gain", out var gv) && gv.TryGetSingle(out var gf) ? gf : 0.8f;
                    float pan = item.TryGetProperty("pan", out var pv) && pv.TryGetSingle(out var pf) ? pf : 0f;
                    double dur = item.TryGetProperty("dur", out var uv) && uv.TryGetDouble(out var ud) ? ud : 0;
                    float gain2 = item.TryGetProperty("gain2", out var g2v) && g2v.TryGetSingle(out var g2f) ? g2f : gain;
                    double off = item.TryGetProperty("off", out var ov) && ov.TryGetDouble(out var od) && od is > 0 and < 1e6 ? od : 0;
                    if (!string.IsNullOrEmpty(file)) cues.Add(new AudioCueMix(t, file, gain, pan, dur, gain2, off));
                }
                if (cues.Count > 0)
                    hasAudio = await assets.BuildExportAudioWavAsync(ffmpeg, audioWav, duration, cues, req.HttpContext.RequestAborted);
            }
        }
    }
    catch { hasAudio = false; }

    var info = new ProcessStartInfo(ffmpeg)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardError = true
    };
    foreach (var arg in new[] {
        "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file,pipe",
        "-f", "image2pipe", "-vcodec", "mjpeg", "-framerate", fps.ToString(CultureInfo.InvariantCulture),
        "-i", "pipe:0"
    }) info.ArgumentList.Add(arg);
    if (hasAudio) { info.ArgumentList.Add("-i"); info.ArgumentList.Add(audioWav); }
    foreach (var arg in new[] {
        "-map", "0:v:0"
    }) info.ArgumentList.Add(arg);
    if (hasAudio) { info.ArgumentList.Add("-map"); info.ArgumentList.Add("1:a:0"); }
    foreach (var arg in new[] {
        "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2",
        "-c:v", "libx264", "-preset", "fast", "-crf", "19", "-pix_fmt", "yuv420p"
    }) info.ArgumentList.Add(arg);
    if (hasAudio)
    {
        info.ArgumentList.Add("-c:a"); info.ArgumentList.Add("aac");
        info.ArgumentList.Add("-b:a"); info.ArgumentList.Add("192k");
        info.ArgumentList.Add("-shortest");
    }
    if (format == "mp4") { info.ArgumentList.Add("-movflags"); info.ArgumentList.Add("+faststart"); }
    info.ArgumentList.Add(output);
    Process process;
    try { process = Process.Start(info) ?? throw new InvalidOperationException("Could not start FFmpeg."); }
    catch { folder.Delete(true); throw; }
    string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
    var job = new RenderJob(process, folder, output, format, process.StandardError.ReadToEndAsync());
    renders[id] = job;
    return Results.Json(new { id, hasAudio });
});

app.MapPost("/api/render/{id}/frames", async (HttpContext ctx, string id) => {
    if (!renders.TryGetValue(id, out var job)) throw new InvalidDataException("Render session not found.");
    const long maxBatch = 64L * 1024 * 1024;
    if (ctx.Request.ContentLength > maxBatch) throw new BadHttpRequestException("Frame batch too large.", 413);
    await job.Lock.WaitAsync(ctx.RequestAborted);
    try
    {
        if (job.Process.HasExited) throw new InvalidDataException("FFmpeg stopped early. " + await job.StdErr);
        byte[] buffer = new byte[65536];
        long total = 0;
        int n;
        var stdin = job.Process.StandardInput.BaseStream;
        while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
        {
            total += n;
            if (total > maxBatch) throw new BadHttpRequestException("Frame batch too large.", 413);
            await stdin.WriteAsync(buffer.AsMemory(0, n), ctx.RequestAborted);
        }
        await stdin.FlushAsync(ctx.RequestAborted);
    }
    catch
    {
        if (renders.TryRemove(id, out var dead)) dead.Cleanup();
        throw;
    }
    finally { job.Lock.Release(); }
    return Results.Ok();
});

app.MapPost("/api/render/{id}/finish", async (HttpContext ctx, string id) => {
    if (!renders.TryRemove(id, out var job)) throw new InvalidDataException("Render session not found.");
    var cancel = ctx.RequestAborted;
    try
    {
        await job.Lock.WaitAsync(cancel);
        try { job.Process.StandardInput.Close(); }
        finally { job.Lock.Release(); }
        using var stop = cancel.Register(() => { try { job.Process.Kill(true); } catch (InvalidOperationException) {} });
        await job.Process.WaitForExitAsync(cancel);
        if (job.Process.ExitCode != 0) throw new InvalidDataException("FFmpeg could not encode the clip. " + await job.StdErr);
        await ValidateOutputAsync(ffprobe, job.Output, cancel);
        ctx.Response.ContentType = job.Format == "mp4" ? "video/mp4" : "video/x-matroska";
        ctx.Response.ContentLength = new FileInfo(job.Output).Length;
        await ctx.Response.SendFileAsync(job.Output, cancel);
    }
    finally { job.Cleanup(); }
});

app.MapPost("/api/render/{id}/cancel", (string id) => {
    if (renders.TryRemove(id, out var job)) job.Cleanup();
    return Results.Ok();
});

app.MapGet("/api/assets/status", () => Results.Json(new { hasAssets = assets.HasAssets, tribesRoot = assets.TribesRoot ?? "" }));
app.MapPost("/api/assets/tribes-root", async (HttpRequest req) => {
    using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: req.HttpContext.RequestAborted);
    string path = doc.RootElement.TryGetProperty("path", out var p) ? p.GetString() : "";
    assets.SetTribesRoot(path);
    if (File.Exists(Path.Combine(assets.TribesRoot, "Tribes.exe"))) game = assets.TribesRoot;
    return Results.Json(new { hasAssets = assets.HasAssets, tribesRoot = assets.TribesRoot ?? "" });
});
app.MapPost("/api/assets/session", async (HttpRequest req) => {
    if (!assets.HasAssets) return Results.Json(new { hasAssets = false, sessionKey = "", tribesRoot = "" });
    using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: req.HttpContext.RequestAborted);
    var root = doc.RootElement;
    var vols = new List<string>();
    if (root.TryGetProperty("volumes", out var va) && va.ValueKind == JsonValueKind.Array)
        foreach (var el in va.EnumerateArray())
            if (el.ValueKind == JsonValueKind.String) vols.Add(el.GetString());
    string pal = root.TryGetProperty("palette", out var pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : "";
    string ted = root.TryGetProperty("ted", out var te) && te.ValueKind == JsonValueKind.String ? te.GetString() : "";
    string sessionKey = assets.EnsureSession(vols, pal, ted);
    return Results.Json(new { hasAssets = true, sessionKey, tribesRoot = assets.TribesRoot ?? "", effects = assets.GetEffectManifest(sessionKey), hudSprites = assets.GetHudSpriteManifest(sessionKey), hudFonts = assets.GetHudFonts(sessionKey), guiPalette = assets.GetGuiPalette(sessionKey) });
});
app.MapGet("/api/assets/terrain", (HttpRequest req) => {
    string s = req.Query["session"].ToString();
    string ted = req.Query["ted"].ToString();
    float ox = float.TryParse(req.Query["ox"], NumberStyles.Float, CultureInfo.InvariantCulture, out var vx) ? vx : 0f;
    float oy = float.TryParse(req.Query["oy"], NumberStyles.Float, CultureInfo.InvariantCulture, out var vy) ? vy : 0f;
    return Results.Bytes(assets.BuildTerrainBinary(s, ted, ox, oy), "application/octet-stream");
});
app.MapGet("/api/assets/interior", (HttpRequest req) => {
    string s = req.Query["session"].ToString();
    string path = req.Query["path"].ToString();
    return Results.Bytes(assets.BuildInteriorBinary(s, path), "application/octet-stream");
});
app.MapGet("/api/assets/shape", (HttpRequest req) => {
    string s = req.Query["session"].ToString();
    string path = req.Query["path"].ToString();
    return Results.Bytes(assets.BuildShapeBinary(s, path), "application/octet-stream");
});
app.MapGet("/api/assets/texture", (HttpRequest req) => {
    string s = req.Query["session"].ToString();
    string path = req.Query["path"].ToString();
    string skin = req.Query["skin"].ToString();
    return Results.Bytes(assets.BuildTexturePng(s, path, skin), "image/png");
});
app.MapGet("/api/assets/audio", (HttpRequest req) => {
    string name = req.Query["name"].ToString();
    if (!assets.TryReadAudioFile(name, out var bytes, out var mime)) return Results.NotFound();
    return Results.Bytes(bytes, mime);
});

await app.StartAsync();
var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>().Addresses.Single() + "/#" + token;
Console.WriteLine("Open Demo Studio: " + url);
if (!args.Contains("--no-browser")) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
await app.WaitForShutdownAsync();

static string ResolveFfprobe(string ffmpegPath)
{
    string env = Environment.GetEnvironmentVariable("FFPROBE_PATH");
    if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
    string name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
    string dir = Path.GetDirectoryName(ffmpegPath);
    if (!string.IsNullOrEmpty(dir))
    {
        string sibling = Path.Combine(dir, name);
        if (File.Exists(sibling)) return sibling;
    }
    if (OperatingSystem.IsWindows())
    {
        string shotcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Shotcut", "ffprobe.exe");
        if (File.Exists(shotcut)) return shotcut;
    }
    return null;
}

static async Task ValidateOutputAsync(string ffprobePath, string outputPath, CancellationToken cancel)
{
    if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath)) return;
    var info = new ProcessStartInfo(ffprobePath)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_type:format=duration", "-of", "json", outputPath })
        info.ArgumentList.Add(arg);
    using var p = Process.Start(info);
    if (p == null) return;
    var stdoutTask = p.StandardOutput.ReadToEndAsync();
    var stderrTask = p.StandardError.ReadToEndAsync();
    await p.WaitForExitAsync(cancel);
    if (p.ExitCode != 0) throw new InvalidDataException("Exported video failed verification. " + await stderrTask);
    using var doc = JsonDocument.Parse(await stdoutTask);
    bool hasVideo = doc.RootElement.TryGetProperty("streams", out var streams) &&
        streams.EnumerateArray().Any(s => s.TryGetProperty("codec_type", out var ct) && ct.GetString() == "video");
    double dur = doc.RootElement.TryGetProperty("format", out var fmt) &&
        fmt.TryGetProperty("duration", out var d) &&
        double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    if (!hasVideo || !double.IsFinite(dur) || dur <= 0)
        throw new InvalidDataException("Exported file has no valid video stream.");
}

static List<(uint, string, string, int)> ParsePrints(string json) =>
    JsonSerializer.Deserialize<JsonElement[][]>(json).Select(p => p.Length == 4 && p[1].GetString() is "BP" or "CP" or "TP"
        ? (p[0].GetUInt32(), p[1].GetString(), p[2].GetString(), p[3].GetInt32())
        : throw new InvalidDataException("Invalid print.")).ToList();

static async Task<byte[]> RecordingBody(HttpRequest req)
{
    const int limit = 128 * 1024 * 1024;
    if (req.ContentLength > limit) throw new BadHttpRequestException("The recording exceeds 128 MiB.", 413);
    using var data = new MemoryStream();
    byte[] block = new byte[65536];
    int n;
    while ((n = await req.Body.ReadAsync(block, req.HttpContext.RequestAborted)) > 0)
    {
        if (data.Length + n > limit) throw new BadHttpRequestException("The recording exceeds 128 MiB.", 413);
        data.Write(block, 0, n);
    }
    return data.ToArray();
}

// --facts: what the stats pipeline keeps of a recording, so the recording itself can be deleted.
static class DemoFacts
{
    public const int Schema = 1;
    static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string Json(byte[] bytes)
    {
        var index = DemoIndex.Read(bytes);
        var i = index.Info;
        return JsonSerializer.Serialize(new
        {
            Schema,
            // Version plus the commit it was built from, to tell which facts a parser fix should rebuild.
            Parser = typeof(DemoFacts).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            Bytes = bytes.Length,
            index.Version, index.Duration, index.Packets, index.Decoded, index.Warning,
            i.RecordingFormat, i.ServerVersion, i.Host, i.Mods, i.ServerText, i.ModInfo, i.Recorder,
            i.TeamNames, i.Missions, i.Players, i.Matches, i.Events, i.Messages, i.Prints,
        }, Options);
    }
}

sealed class RenderJob
{
    public Process Process { get; }
    public DirectoryInfo Folder { get; }
    public string Output { get; }
    public string Format { get; }
    public Task<string> StdErr { get; }
    public SemaphoreSlim Lock { get; } = new(1, 1);

    public RenderJob(Process process, DirectoryInfo folder, string output, string format, Task<string> stdErr)
    {
        Process = process;
        Folder = folder;
        Output = output;
        Format = format;
        StdErr = stdErr;
    }

    public void Cleanup()
    {
        try { if (!Process.HasExited) Process.Kill(true); } catch { }
        try { Process.Dispose(); } catch { }
        try { Lock.Dispose(); } catch { }
        try { if (Folder.Exists) Folder.Delete(true); } catch { }
    }
}
