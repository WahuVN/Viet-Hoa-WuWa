using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VHWuWa.Bridge;

internal static class Program
{
    private const string ReleaseVersion = "3.0.32";
    private const string RepoBase = "https://github.com/WahuVN/Viet-Hoa-WuWa/releases/download/v3.0.32/";

    private sealed record Asset(string Env, string Name, string UrlName, long Bytes, string Sha256);

    private static readonly Asset FullApp = new(
        "VHWUWA_BRIDGE_FULL_APP_SOURCE", "VHWuWa-v3.0.32-full.exe", "VHWuWa-v3.0.32-full.exe",
        77883402, "84ec0aa4eee7a098b40fd2b215de1ef4bc8f4be63fa81b142ca360eba64bdf08");
    private static readonly Asset FullUpdater = new(
        "VHWUWA_BRIDGE_UPDATER_SOURCE", "VHWuWa.Updater-v3.0.32.exe", "VHWuWa.Updater-v3.0.32.exe",
        35129020, "d694f87bc883ffd422e75e2afa8437bb119d2f8a0d1a0b8a15604fc5b64598fa");
    private static readonly Asset Pak = new(
        "VHWUWA_BRIDGE_PAK_SOURCE", "Vietnamese_R66_99_P.pak", "Vietnamese_R66_99_P.pak",
        127003459, "a08c46bee6f8c41d3dfba53cc8b503486f1c60224ed1bc3c2e83baf8ce366368");
    private static readonly Asset FontPak = new(
        "VHWUWA_BRIDGE_FONT_PAK_SOURCE", "VietnameseFonts_B119_100_P.pak", "VietnameseFonts_B119_100_P.pak",
        21914040, "4b4c64be3285218b7dcfb5523b7495fd06a506b13f7d00570f21e829da6b5fc4");
    private static readonly Asset FontTool = new(
        "VHWUWA_BRIDGE_FONT_TOOL_SOURCE", "font-weight-instance-v3.0.32.exe", "font-weight-instance-v3.0.32.exe",
        34680843, "eebb566a63d567f65383b143baa41f8616479c581fe7ddab176732850e78c36c");

    private const string OldR65PakSha = "8b701ddef3d8150b97fc8a1f58f9622850fea295b794ef800a4ff5174d361207";
    private const string OldR29PakSha = "ef859fd0c3db9f191ef3bff13efaa684eb508c06d37dbb36e31e4a6a09cadcfc";
    private const string OldR29MarkerSha = "58ed6538f9f41285ac3578d1528119e651e50c456f7480c62768f2b7d649488f";
    private const string OldR29PakSha3026 = "c5b22fa5d4e9a3949adc6482789b2d9295af05274f2f58d5648ebf832a98e5b8";
    private const string OldR29MarkerSha3026 = "c79cf117914b137ac8128aeb78bb1d1ec63dd8124a170f371b0e220ac2e78420";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            return MainAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log("FATAL " + ex);
            MessageBoxW(0,
                "Không thể hoàn tất cập nhật tự động.\n\n" + ex.Message
                + "\n\nBạn có thể mở lại ứng dụng để thử lại; dữ liệu tải xuống đều được kiểm SHA-256.",
                "WuWa Việt Hóa — Lỗi cập nhật", 0x10);
            return 10;
        }
    }

    private static async Task<int> MainAsync(string[] args)
    {
        var opt = Parse(args);
        if (opt.ContainsKey("bridge-helper"))
            return await RunHelperAsync(opt);
        return await RunBridgeAsync(opt);
    }

    private static async Task<int> RunBridgeAsync(Dictionary<string, string> opt)
    {
        // The very first action is the old-updater health handshake. No network, hashing,
        // extraction or UI is allowed before this point.
        SignalOldUpdaterHealth(opt);
        Log("Bridge started; old-updater health signaled.");

        var target = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var bridgeRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VHWuWa", "UpdateStaging", "VHWuWa_Update_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bridgeRoot);

        var fullApp = await AcquireAsync(bridgeRoot, FullApp);
        var fullUpdater = await AcquireAsync(bridgeRoot, FullUpdater);
        var pak = await AcquireAsync(bridgeRoot, Pak);

        var localFontPak = Path.Combine(target, "content", "font", "VietnameseFonts_B119_100_P.pak");
        string? fontPak = null;
        if (!Matches(localFontPak, FontPak.Bytes, FontPak.Sha256))
            fontPak = await AcquireAsync(bridgeRoot, FontPak);

        var localFontTool = Path.Combine(target, "tools", "font-weight-instance.exe");
        string? fontTool = null;
        if (!Matches(localFontTool, FontTool.Bytes, FontTool.Sha256))
            fontTool = await AcquireAsync(bridgeRoot, FontTool);

        await WaitForOldUpdaterAsync(opt, TimeSpan.FromMinutes(3));
        TryDeleteOldCleanup(opt.GetValueOrDefault("update-cleanup-dir"));

        var helper = Path.Combine(bridgeRoot, "VHWuWa.BridgeHelper.run.exe");
        File.Copy(Environment.ProcessPath ?? throw new InvalidOperationException("Không xác định được bridge executable."),
            helper, overwrite: true);

        using var current = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = bridgeRoot
        };
        Add(start, "--bridge-helper", "true");
        Add(start, "--target", target);
        Add(start, "--full-app", fullApp);
        Add(start, "--full-updater", fullUpdater);
        Add(start, "--pak", pak);
        if (fontPak is not null) Add(start, "--font-pak", fontPak);
        if (fontTool is not null) Add(start, "--font-tool", fontTool);
        Add(start, "--parent-pid", Environment.ProcessId.ToString());
        Add(start, "--parent-start-ticks", current.StartTime.ToUniversalTime().Ticks.ToString());
        Add(start, "--stage", bridgeRoot);

        _ = Process.Start(start) ?? throw new InvalidOperationException("Không mở được bridge helper.");
        Log("Bridge helper started; bridge process exiting.");
        return 0;
    }

    private static async Task<int> RunHelperAsync(Dictionary<string, string> opt)
    {
        var target = Required(opt, "target");
        var fullApp = Required(opt, "full-app");
        var fullUpdater = Required(opt, "full-updater");
        var pak = Required(opt, "pak");
        var stage = Required(opt, "stage");

        await WaitForParentAsync(opt, TimeSpan.FromMinutes(2));
        Log("Bridge parent exited; finalizing files.");

        VerifyStaged(fullApp, FullApp);
        VerifyStaged(fullUpdater, FullUpdater);
        VerifyStaged(pak, Pak);
        if (opt.TryGetValue("font-pak", out var fontPak)) VerifyStaged(fontPak, FontPak);
        if (opt.TryGetValue("font-tool", out var fontTool)) VerifyStaged(fontTool, FontTool);

        var backupDir = Path.Combine(stage, "backup");
        Directory.CreateDirectory(backupDir);
        var appDest = Path.Combine(target, "VHWuWa.exe");
        var updaterDest = Path.Combine(target, "VHWuWa.Updater.exe");
        BackupIfExists(appDest, Path.Combine(backupDir, "VHWuWa.exe"));
        BackupIfExists(updaterDest, Path.Combine(backupDir, "VHWuWa.Updater.exe"));

        try
        {
            ReplaceWithRetry(fullApp, appDest);
            ReplaceWithRetry(fullUpdater, updaterDest);
            ReplaceWithRetry(pak, Path.Combine(target, "content", "4.0.12", "Vietnamese_R66_99_P.pak"));
            if (opt.TryGetValue("font-pak", out fontPak))
                ReplaceWithRetry(fontPak, Path.Combine(target, "content", "font", "VietnameseFonts_B119_100_P.pak"));
            if (opt.TryGetValue("font-tool", out fontTool))
                ReplaceWithRetry(fontTool, Path.Combine(target, "tools", "font-weight-instance.exe"));

            WriteMarker(target);
            RemoveOwnedLegacy(target);

            if (!Matches(appDest, FullApp.Bytes, FullApp.Sha256)
                || !Matches(updaterDest, FullUpdater.Bytes, FullUpdater.Sha256)
                || !Matches(Path.Combine(target, "content", "4.0.12", "Vietnamese_R66_99_P.pak"), Pak.Bytes, Pak.Sha256))
                throw new InvalidDataException("Final files failed SHA-256 verification.");

            // The full app accepts health/cleanup only from its dedicated
            // UpdateStaging namespace. BridgeStaging is intentionally separate and must
            // never be passed as --update-cleanup-dir or the app will reject health.
            var healthStage = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VHWuWa", "UpdateStaging", "VHWuWa_Update_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(healthStage);
            var health = Path.Combine(healthStage, "startup-health.txt");
            try { if (File.Exists(health)) File.Delete(health); } catch { }
            using var self = Process.GetCurrentProcess();
            var appStart = new ProcessStartInfo(appDest)
            {
                UseShellExecute = false,
                WorkingDirectory = target
            };
            Add(appStart, "--update-health-file", health);
            Add(appStart, "--update-expected-version", ReleaseVersion);
            Add(appStart, "--update-cleanup-dir", healthStage);
            Add(appStart, "--update-updater-pid", Environment.ProcessId.ToString());
            Add(appStart, "--update-updater-start-ticks", self.StartTime.ToUniversalTime().Ticks.ToString());
            var app = Process.Start(appStart) ?? throw new InvalidOperationException("Không mở được app đầy đủ sau bridge.");

            if (!await WaitForHealthAsync(app, health, TimeSpan.FromSeconds(60)))
                throw new InvalidOperationException("App đầy đủ không xác nhận health trong 60 giây.");

            Log("Bridge final health PASS.");
            return 0;
        }
        catch
        {
            RestoreIfPresent(Path.Combine(backupDir, "VHWuWa.exe"), appDest);
            RestoreIfPresent(Path.Combine(backupDir, "VHWuWa.Updater.exe"), updaterDest);
            throw;
        }
    }

    private static void SignalOldUpdaterHealth(Dictionary<string, string> opt)
    {
        if (!opt.TryGetValue("update-health-file", out var health)
            || !opt.TryGetValue("update-expected-version", out var expected)) return;
        if (!string.Equals(Normalize(expected), ReleaseVersion, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Bridge expected-version không phải 3.0.32.");
        var full = Path.GetFullPath(health);
        if (!opt.TryGetValue("update-cleanup-dir", out var cleanup) || string.IsNullOrWhiteSpace(cleanup))
            throw new InvalidDataException("Bridge thiếu cleanup-dir cho health handshake.");
        var cleanupFull = Path.GetFullPath(cleanup).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = cleanupFull + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Health-file không nằm trong cleanup-dir.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, ReleaseVersion, new UTF8Encoding(false));
    }

    private static async Task<string> AcquireAsync(string root, Asset asset)
    {
        var destination = Path.Combine(root, asset.Name);
        if (Matches(destination, asset.Bytes, asset.Sha256)) return destination;
        try { if (File.Exists(destination)) File.Delete(destination); } catch { }

        var source = Environment.GetEnvironmentVariable(asset.Env);
        if (!string.IsNullOrWhiteSpace(source) && File.Exists(source))
        {
            await CopyAsync(source, destination);
        }
        else
        {
            var url = RepoBase + asset.UrlName;
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VHWuWa-Bridge/3.0.32");
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write,
                FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(output, 1024 * 1024);
        }

        VerifyStaged(destination, asset);
        Log("Downloaded/verified " + asset.Name);
        return destination;
    }

    private static async Task CopyAsync(string source, string destination)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await input.CopyToAsync(output, 1024 * 1024);
    }

    private static void VerifyStaged(string path, Asset asset)
    {
        if (!Matches(path, asset.Bytes, asset.Sha256))
            throw new InvalidDataException(asset.Name + " không khớp SHA-256/kích thước.");
    }

    private static bool Matches(string path, long bytes, string sha)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != bytes) return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        return actual.Equals(sha, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task WaitForOldUpdaterAsync(Dictionary<string, string> opt, TimeSpan timeout)
    {
        if (!opt.TryGetValue("update-updater-pid", out var pidText) || !int.TryParse(pidText, out var pid)) return;
        var ticks = opt.TryGetValue("update-updater-start-ticks", out var tickText) && long.TryParse(tickText, out var t) ? t : 0;
        await WaitForPidAsync(pid, ticks, timeout);
    }

    private static async Task WaitForParentAsync(Dictionary<string, string> opt, TimeSpan timeout)
    {
        if (!int.TryParse(Required(opt, "parent-pid"), out var pid)) return;
        var ticks = long.TryParse(opt.GetValueOrDefault("parent-start-ticks"), out var t) ? t : 0;
        await WaitForPidAsync(pid, ticks, timeout);
    }

    private static async Task WaitForPidAsync(int pid, long ticks, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (ticks > 0 && process.StartTime.ToUniversalTime().Ticks != ticks) return;
            using var cts = new CancellationTokenSource(timeout);
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) { throw new TimeoutException("Tiến trình cũ chưa thoát đúng hạn."); }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    private static async Task<bool> WaitForHealthAsync(Process app, string health, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            if (app.HasExited) return false;
            if (File.Exists(health))
            {
                try
                {
                    var text = File.ReadAllText(health).Trim();
                    if (!string.Equals(Normalize(text), ReleaseVersion, StringComparison.OrdinalIgnoreCase)) return false;
                    await Task.Delay(1500);
                    return !app.HasExited;
                }
                catch (IOException) { }
            }
            await Task.Delay(150);
        }
        return false;
    }

    private static void ReplaceWithRetry(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".bridge-new";
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                File.Copy(source, temp, overwrite: true);
                File.Move(temp, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 29) { Thread.Sleep(500); }
            catch (UnauthorizedAccessException) when (attempt < 29) { Thread.Sleep(500); }
            finally
            {
                try { if (File.Exists(temp) && attempt == 29) File.Delete(temp); } catch { }
            }
        }
        throw new IOException("Không thể thay file sau nhiều lần thử: " + destination);
    }

    private static void BackupIfExists(string source, string backup)
    {
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(source, backup, overwrite: true);
    }

    private static void RestoreIfPresent(string backup, string destination)
    {
        try { if (File.Exists(backup)) File.Copy(backup, destination, overwrite: true); } catch { }
    }

    private static void RemoveOwnedLegacy(string root)
    {
        var oldPak = Path.Combine(root, "content", "3.8.13", "Vietnamese_R29_99_P.pak");
        var oldMarker = Path.Combine(root, "content", "r29-release.json");
        DeleteIfOwned(oldPak, OldR29PakSha);
        DeleteIfOwned(oldPak, OldR29PakSha3026);
        DeleteIfOwned(oldMarker, OldR29MarkerSha);
        DeleteIfOwned(oldMarker, OldR29MarkerSha3026);

        // Public v3.0.31 (R65): only the exact shipped PAK is removed; its marker follows it.
        var r65Dir = Path.Combine(root, "content", "3.8.17");
        var r65Pak = Path.Combine(r65Dir, "Vietnamese_R65_99_P.pak");
        if (File.Exists(r65Pak))
        {
            DeleteIfOwned(r65Pak, OldR65PakSha);
            try
            {
                if (!File.Exists(r65Pak)) File.Delete(Path.Combine(root, "content", "r65-release.json"));
                if (!Directory.EnumerateFileSystemEntries(r65Dir).Any()) Directory.Delete(r65Dir);
            }
            catch { }
        }
        var dir = Path.Combine(root, "content", "3.8.13");
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }

    private static void DeleteIfOwned(string path, string expected)
    {
        if (!File.Exists(path)) return;
        try
        {
            string actual;
            using (var stream = File.OpenRead(path))
                actual = Convert.ToHexString(SHA256.HashData(stream));
            if (actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                File.Delete(path);
        }
        catch { }
    }

    private static void WriteMarker(string root)
    {
        var path = Path.Combine(root, "content", "r66-release.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = """
{
  "schema": 2,
  "appVersion": "3.0.32",
  "translationRelease": "R66",
  "resourceVersion": "4.0.12",
  "pakPath": "content/4.0.12/Vietnamese_R66_99_P.pak",
  "pakSha256": "a08c46bee6f8c41d3dfba53cc8b503486f1c60224ed1bc3c2e83baf8ce366368",
  "pakBytes": 127003459,
  "fontPakPath": "content/font/VietnameseFonts_B119_100_P.pak",
  "fontPakSha256": "4b4c64be3285218b7dcfb5523b7495fd06a506b13f7d00570f21e829da6b5fc4",
  "fontPakBytes": 21914040,
  "fontAssets": 10,
  "fontProfile": "B119_STYLED_VI_REAL_INK_LEXEND660",
  "notes": "R66 bridge-safe v3.0.32."
}
""";
        File.WriteAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
    }

    private static void TryDeleteOldCleanup(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VHWuWa", "UpdateStaging");
            if (!full.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)) return;
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
        }
        catch { }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            var key = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[++i] : "true";
            result[key] = value;
        }
        return result;
    }

    private static void Add(ProcessStartInfo psi, string key, string value)
    {
        psi.ArgumentList.Add(key);
        psi.ArgumentList.Add(value);
    }

    private static string Required(Dictionary<string, string> opt, string key) =>
        opt.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException("Thiếu tham số --" + key);

    private static string Normalize(string value) => System.Version.TryParse(value, out var v)
        ? new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build)).ToString()
        : value.Trim();

    private static void Log(string message)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VHWuWa", "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "bridge-v3032.log"),
                DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { }
    }
}
