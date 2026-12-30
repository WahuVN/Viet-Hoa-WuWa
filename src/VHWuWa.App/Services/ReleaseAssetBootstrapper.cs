using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VHWuWa.App.Services;

/// <summary>
/// One-time bridge for v3.0.32. Older public updaters only wait 10 seconds for
/// their ready-file, so the automatic-update ZIP must stay small. The bridge
/// app reports startup health first, then fetches only the large assets that
/// actually changed between public v3.0.28 and R66.
/// </summary>
internal static class ReleaseAssetBootstrapper
{
    internal const string ReleaseVersion = "3.0.32";
    internal const string PakSha256 = "a08c46bee6f8c41d3dfba53cc8b503486f1c60224ed1bc3c2e83baf8ce366368";
    internal const long PakBytes = 127003459;
    internal const string FullUpdaterSha256 = "d694f87bc883ffd422e75e2afa8437bb119d2f8a0d1a0b8a15604fc5b64598fa";
    internal const long FullUpdaterBytes = 35129020;
    internal const string FontPakSha256 = "4b4c64be3285218b7dcfb5523b7495fd06a506b13f7d00570f21e829da6b5fc4";
    internal const long FontPakBytes = 21914040;
    internal const string FontToolSha256 = "eebb566a63d567f65383b143baa41f8616479c581fe7ddab176732850e78c36c";
    internal const long FontToolBytes = 34680843;

    private const string PakUrl =
        "https://github.com/WahuVN/Viet-Hoa-WuWa/releases/download/v3.0.32/Vietnamese_R66_99_P.pak";
    private const string UpdaterUrl =
        "https://github.com/WahuVN/Viet-Hoa-WuWa/releases/download/v3.0.32/VHWuWa.Updater-v3.0.32.exe";
    private const string FontPakUrl =
        "https://github.com/WahuVN/Viet-Hoa-WuWa/releases/download/v3.0.32/VietnameseFonts_B119_100_P.pak";
    private const string FontToolUrl =
        "https://github.com/WahuVN/Viet-Hoa-WuWa/releases/download/v3.0.32/font-weight-instance-v3.0.32.exe";

    private const string OldR29PakSha256 =
        "ef859fd0c3db9f191ef3bff13efaa684eb508c06d37dbb36e31e4a6a09cadcfc";
    private const string OldR29MarkerSha256 =
        "58ed6538f9f41285ac3578d1528119e651e50c456f7480c62768f2b7d649488f";
    private const string OldR29PakSha3026 =
        "c5b22fa5d4e9a3949adc6482789b2d9295af05274f2f58d5648ebf832a98e5b8";
    private const string OldR29MarkerSha3026 =
        "c79cf117914b137ac8128aeb78bb1d1ec63dd8124a170f371b0e220ac2e78420";

    private const string OldR65PakSha256 =
        "8b701ddef3d8150b97fc8a1f58f9622850fea295b794ef800a4ff5174d361207";

    internal sealed record Result(bool Success, bool Changed, string Message);

    internal static bool NeedsBootstrapQuick(string appDirectory)
    {
        if (Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_DISABLE") == "1") return false;
        var root = Path.GetFullPath(appDirectory);
        var pak = Path.Combine(root, "content", "4.0.12", "Vietnamese_R66_99_P.pak");
        var updater = Path.Combine(root, "VHWuWa.Updater.exe");
        var fontPak = Path.Combine(root, "content", "font", "VietnameseFonts_B119_100_P.pak");
        var fontTool = Path.Combine(root, "tools", "font-weight-instance.exe");
        return !File.Exists(pak) || new FileInfo(pak).Length != PakBytes
            || !File.Exists(updater) || new FileInfo(updater).Length != FullUpdaterBytes
            || !File.Exists(fontPak) || new FileInfo(fontPak).Length != FontPakBytes
            || !File.Exists(fontTool) || new FileInfo(fontTool).Length != FontToolBytes;
    }

    internal static async Task<Result> EnsureAsync(string appDirectory, CancellationToken ct = default)
    {
        if (Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_DISABLE") == "1")
            return new Result(true, false, "Bootstrap disabled for QA.");

        var root = Path.GetFullPath(appDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var pak = Path.Combine(root, "content", "4.0.12", "Vietnamese_R66_99_P.pak");
        var updater = Path.Combine(root, "VHWuWa.Updater.exe");
        var fontPak = Path.Combine(root, "content", "font", "VietnameseFonts_B119_100_P.pak");
        var fontTool = Path.Combine(root, "tools", "font-weight-instance.exe");
        var changed = false;

        try
        {
            if (!await MatchesAsync(pak, PakBytes, PakSha256, ct))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pak)!);
                var source = Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_PAK_SOURCE") ?? PakUrl;
                await AcquireVerifiedAsync(source, pak, PakBytes, PakSha256, ct);
                changed = true;
            }

            if (!await MatchesAsync(updater, FullUpdaterBytes, FullUpdaterSha256, ct))
            {
                var source = Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_UPDATER_SOURCE") ?? UpdaterUrl;
                await AcquireVerifiedAsync(source, updater, FullUpdaterBytes, FullUpdaterSha256, ct);
                changed = true;
            }

            if (!await MatchesAsync(fontPak, FontPakBytes, FontPakSha256, ct))
            {
                var source = Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_FONT_PAK_SOURCE") ?? FontPakUrl;
                Directory.CreateDirectory(Path.GetDirectoryName(fontPak)!);
                await AcquireVerifiedAsync(source, fontPak, FontPakBytes, FontPakSha256, ct);
                changed = true;
            }

            if (!await MatchesAsync(fontTool, FontToolBytes, FontToolSha256, ct))
            {
                var source = Environment.GetEnvironmentVariable("VHWUWA_BOOTSTRAP_FONT_TOOL_SOURCE") ?? FontToolUrl;
                Directory.CreateDirectory(Path.GetDirectoryName(fontTool)!);
                await AcquireVerifiedAsync(source, fontTool, FontToolBytes, FontToolSha256, ct);
                changed = true;
            }

            EnsureReleaseMarker(root);
            changed |= RemoveOwnedLegacy(root);

            if (!await MatchesAsync(pak, PakBytes, PakSha256, ct)
                || !await MatchesAsync(updater, FullUpdaterBytes, FullUpdaterSha256, ct)
                || !await MatchesAsync(fontPak, FontPakBytes, FontPakSha256, ct)
                || !await MatchesAsync(fontTool, FontToolBytes, FontToolSha256, ct))
                throw new InvalidDataException("Asset R66 sau bootstrap không khớp SHA-256.");

            return new Result(true, changed, changed
                ? "Đã hoàn tất R66, font B119 và updater đầy đủ."
                : "Asset R66/font/updater đã đầy đủ.");
        }
        catch (Exception ex)
        {
            return new Result(false, changed, ex.Message);
        }
    }

    private static async Task AcquireVerifiedAsync(
        string source, string destination, long expectedBytes, string expectedSha256, CancellationToken ct)
    {
        var temp = destination + ".bootstrap-" + Guid.NewGuid().ToString("N");
        try
        {
            if (File.Exists(source))
            {
                await using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await input.CopyToAsync(output, 1024 * 1024, ct);
            }
            else
            {
                if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("Nguồn bootstrap phải là file local hoặc HTTPS.");
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VHWuWa-Bridge/3.0.32");
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await input.CopyToAsync(output, 1024 * 1024, ct);
            }

            if (!await MatchesAsync(temp, expectedBytes, expectedSha256, ct))
                throw new InvalidDataException("Tệp bootstrap tải về không khớp SHA-256/kích thước.");

            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    private static async Task<bool> MatchesAsync(
        string path, long expectedBytes, string expectedSha256, CancellationToken ct)
    {
        if (!File.Exists(path)) return false;
        var info = new FileInfo(path);
        if (info.Length != expectedBytes) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1024 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureReleaseMarker(string root)
    {
        var marker = Path.Combine(root, "content", "r66-release.json");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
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
  "notes": "R66 Vietnamese translation for resource 4.0.12 (2026-12-31): bridge-safe PC release."
}
""";
        File.WriteAllText(marker, json + Environment.NewLine, new UTF8Encoding(false));
    }

    private static bool RemoveOwnedLegacy(string root)
    {
        var changed = false;
        var oldPak = Path.Combine(root, "content", "3.8.13", "Vietnamese_R29_99_P.pak");
        var oldMarker = Path.Combine(root, "content", "r29-release.json");
        changed |= DeleteIfOwned(oldPak, OldR29PakSha256);
        changed |= DeleteIfOwned(oldPak, OldR29PakSha3026);
        changed |= DeleteIfOwned(oldMarker, OldR29MarkerSha256);
        changed |= DeleteIfOwned(oldMarker, OldR29MarkerSha3026);

        // Public v3.0.31 (R65): only the exact shipped PAK is removed; its marker follows it.
        var r65Dir = Path.Combine(root, "content", "3.8.17");
        if (DeleteIfOwned(Path.Combine(r65Dir, "Vietnamese_R65_99_P.pak"), OldR65PakSha256))
        {
            changed = true;
            try
            {
                File.Delete(Path.Combine(root, "content", "r65-release.json"));
                if (!Directory.EnumerateFileSystemEntries(r65Dir).Any()) Directory.Delete(r65Dir);
            }
            catch { }
        }

        var oldDir = Path.Combine(root, "content", "3.8.13");
        try
        {
            if (Directory.Exists(oldDir) && !Directory.EnumerateFileSystemEntries(oldDir).Any())
            {
                Directory.Delete(oldDir);
                changed = true;
            }
        }
        catch { }
        return changed;
    }

    private static bool DeleteIfOwned(string path, string expectedSha256)
    {
        if (!File.Exists(path)) return false;
        try
        {
            string actual;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
                actual = Convert.ToHexString(SHA256.HashData(stream));
            if (!actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
