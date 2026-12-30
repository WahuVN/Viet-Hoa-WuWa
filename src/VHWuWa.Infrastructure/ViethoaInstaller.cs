using System.Text.Json;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using VHWuWa.Core.Abstractions;
using VHWuWa.Core.Models;
using VHWuWa.Core.Services;

namespace VHWuWa.Infrastructure;

/// <summary>
/// Cài Việt hóa trực tiếp từ thư mục <c>content\</c> đi kèm app — GIỐNG HỆT cách tool dịch Wahu cài
/// (bộ cài WuwaVH_BanCai):
///   • Pak + font  ->  <c>&lt;game&gt;\Client\Content\Paks\~WuWaMods\</c>  (game tự quét &amp; mount)
///   • Mỗi pak kèm 1 file <c>.sig</c> (copy từ .sig gốc của game, hoặc tạo placeholder rỗng)
///   • Loader ->  <c>Win64\</c>: <c>version.dll</c>, <c>verorg.dll</c>, <c>WuWaVH.dll</c> (backup version.dll gốc)
/// Hỗ trợ cả bản Launcher (Kuro) lẫn Steam vì chỉ dựa vào đường dẫn tương đối Client\.
/// </summary>
public sealed class ViethoaInstaller : IViethoaInstaller
{
    private const string PakName = "WuWaVH_99_P.pak";        // tên pak bản dịch trong ~WuWaMods
    private const string ModsFolder = "~WuWaMods";
    private const string MarkerName = "vhwuwa_install.json";
    private static readonly HashSet<string> ModExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pak", ".sig", ".utoc", ".ucas" };
    private static readonly string[] ProxyLoaders =
        { "version.dll", "dxgi.dll", "d3d11.dll", "dinput8.dll", "winmm.dll", "xinput1_3.dll", "xinput1_4.dll", "dsound.dll", "winhttp.dll" };
    private static readonly string[] KnownForeignWin64Files =
        {
            "d3dx.ini", "3DMigoto Loader.exe",
            // Artifact Việt hóa/mod ngoài từng thấy trong workspace/tài liệu nghiên cứu; không phải file managed của VHWuWa.
            "wuwaVietHoa.dll", "wuwaVietHoa_Wahu_SDK.dll", "wuwaVietHoa_SDK.dll",
            "wuwaVietHoa_VH.dll", "wuwaVietHoa.off", "SigPakV2.dll",
            // Mod camera/injector từng dùng chung cơ chế proxy version.dll.
            "camera.dll", "photoCloseUp.dll", "photoCloseUp_full.dll", "injectdll.exe",
            // Backup files are deliberately excluded from automatic deletion.
        };
    private static readonly string[] KnownForeignWin64Dirs =
        { "Mods", "WWMI", "3Dmigoto", "ShaderFixes", "ShaderCache", "ue4ss", "RE-UE4SS", "wuwaVietHoa", "wuwaIndonesia" };
    // Latest quarantine is retained for the UI even when cleanup was triggered automatically.
    public string? LastQuarantineDirectory { get; private set; }
    public int LastAutoDeletedConflictCount { get; private set; }
    private readonly ILogService _log;
    private readonly string _contentDir;
    private readonly string _quarantineRoot;
    private readonly Func<bool> _isGameRunning;
    private readonly bool _usesDefaultGameRunningDetector;

    private sealed class OperationLease : IDisposable
    {
        private Semaphore? _semaphore;

        public OperationLease(Semaphore semaphore) => _semaphore = semaphore;

        public void Dispose()
        {
            var semaphore = Interlocked.Exchange(ref _semaphore, null);
            if (semaphore is null) return;
            try { semaphore.Release(); }
            finally { semaphore.Dispose(); }
        }
    }

    public ViethoaInstaller(ILogService log, string? contentDir = null, string? quarantineRoot = null,
        Func<bool>? isGameRunning = null)
    {
        _log = log;
        _contentDir = contentDir ?? Path.Combine(AppContext.BaseDirectory, "content");
        _quarantineRoot = quarantineRoot ?? Path.Combine(AppPaths.AppData, "Quarantine");
        _usesDefaultGameRunningDetector = isGameRunning is null;
        _isGameRunning = isGameRunning ?? DetectGameRunning;
    }

    private string HanVietPak => Path.Combine(_contentDir, "WuWaVH_HanViet_99_P.pak");
    private string EnPak => Path.Combine(_contentDir, "WuWaVH_EN_99_P.pak");
    private string LoaderDir => Path.Combine(_contentDir, "loader");
    private string DefaultR29FontPak => Path.Combine(_contentDir, "font", "VietnameseFonts_B119_100_P.pak");

    private string? FindFontPak()
    {
        var fdir = Path.Combine(_contentDir, "font");
        if (!Directory.Exists(fdir)) return null;
        var preferred = Path.Combine(fdir, "WahuFont_100_P.pak");
        if (File.Exists(preferred)) return preferred;
        return Directory.EnumerateFiles(fdir, "*.pak")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    public ViethoaContent InspectContent()
    {
        var c = new ViethoaContent { ContentDir = _contentDir };
        c.HasHanViet = File.Exists(HanVietPak);
        c.HasEnglish = File.Exists(EnPak);
        c.HasLoader = File.Exists(Path.Combine(LoaderDir, "version.dll"))
                   && File.Exists(Path.Combine(LoaderDir, "verorg.dll"))
                   && File.Exists(Path.Combine(LoaderDir, "WuWaVH.dll"));
        c.FontPak = FindFontPak();
        return c;
    }

    private static string Win64Of(string gamePath) =>
        Path.Combine(gamePath, "Client", "Binaries", "Win64");

    // Official DangDevVH 2.3.0 installs winhttp.dll and Win64\wuwaVietHoa.
    // An older public fork uses Win64\wuwaIndonesia. Detect both before cleanup.
    private static bool HasForeignWinHttpPakLoader(string gamePath)
    {
        var win64 = Win64Of(gamePath);
        foreach (var name in new[] { "wuwaVietHoa", "wuwaIndonesia" })
        {
            var path = Path.Combine(win64, name);
            if (Directory.Exists(path) && (IsLinkedDirectory(path) || DirectoryHasForeignFiles(gamePath, path)))
                return true;
        }

        // A partial DangDev installation may retain only the official DLL.
        // Match the immutable SHA-256 from the publisher's Wuwa/dlls/winhttp.dll.
        var loader = Path.Combine(win64, "winhttp.dll");
        if (!File.Exists(loader)) return false;
        try
        {
            using var stream = File.OpenRead(loader);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return hash.Equals("E757622BB86041860CEA04EB164D298C21B5AC3565EF7B44C0D6126939F4E083",
                StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static string ForeignWinHttpInstallWarning =>
        "Phát hiện dấu vết bộ Việt hoá khác (Win64\\wuwaVietHoa, wuwaIndonesia "
        + "hoặc winhttp.dll của Đặng Dev). Không tự dọn hoặc cài chồng lên WAHU "
        + "vì có thể nạp hai bộ PAK cùng lúc. Chưa xóa hoặc ghi đè file nào. "
        + "Hãy quét mod, xác minh nguồn file và gỡ bộ không dùng trước khi cài.";
    private static string PaksOf(string gamePath) =>
        Path.Combine(gamePath, "Client", "Content", "Paks");
    private static string ModsOf(string gamePath) =>
        Path.Combine(PaksOf(gamePath), ModsFolder);

    private static bool? LatestOfficialManifestContains(string gamePath, string destination)
    {
        try
        {
            var launcherDownload = Path.Combine(gamePath, "launcherDownload");
            if (!Directory.Exists(launcherDownload)) return null;
            var manifest = Directory.EnumerateFiles(launcherDownload, "OriginResource.json", SearchOption.AllDirectories)
                .Select(path =>
                {
                    var folder = Path.GetFileName(Path.GetDirectoryName(path));
                    var parsed = Version.TryParse(folder, out var version) ? version : null;
                    return new { Path = path, Version = parsed, LastWrite = File.GetLastWriteTimeUtc(path) };
                })
                .OrderByDescending(x => x.Version is not null)
                .ThenByDescending(x => x.Version)
                .ThenByDescending(x => x.LastWrite)
                .Select(x => x.Path)
                .FirstOrDefault();
            if (manifest is null) return null;

            using var stream = File.OpenRead(manifest);
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("resource", out var resources)
                || resources.ValueKind != JsonValueKind.Array)
                return null;

            var expected = destination.Replace('\\', '/');
            foreach (var item in resources.EnumerateArray())
            {
                if (!item.TryGetProperty("dest", out var dest) || dest.ValueKind != JsonValueKind.String)
                    continue;
                if (string.Equals(dest.GetString()?.Replace('\\', '/'), expected,
                        StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsOfficialGameFile(string gamePath, string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return false;
            var relative = Path.GetRelativePath(gamePath, filePath).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal)
                || relative.Equals("..", StringComparison.Ordinal))
                return false;
            return LatestOfficialManifestContains(gamePath, relative) == true;
        }
        catch
        {
            return false;
        }
    }

    private static bool DirectoryHasForeignFiles(string gamePath, string directory)
    {
        if (!Directory.Exists(directory)) return false;
        return SafeEnumerateFiles(directory).Any(file =>
            !IsProtectedBackupFile(file) && !IsOfficialGameFile(gamePath, file));
    }

    private static bool IsStaleVersionBackup(string gamePath)
    {
        var backup = Path.Combine(Win64Of(gamePath), "version_goc.dll");
        return File.Exists(backup)
               && LatestOfficialManifestContains(gamePath, "Client/Binaries/Win64/version.dll") != true;
    }

    internal static bool DetectGameRunning()
    {
        try
        {
            var processes = Process.GetProcessesByName("Client-Win64-Shipping")
                .Concat(Process.GetProcessesByName("Wuthering Waves"))
                .ToArray();
            try { return processes.Length > 0; }
            finally { foreach (var process in processes) process.Dispose(); }
        }
        catch { return false; }
    }

    private bool IsGameRunning() => _isGameRunning();

    private bool EnsureGameClosedForInstall(string gamePath)
    {
        if (_usesDefaultGameRunningDetector)
            GameProcessCloseService.EnsureClosedForInstall(gamePath);
        return _isGameRunning();
    }

    private static string CurrentPackageVersion()
    {
        var version = typeof(ViethoaInstaller).Assembly.GetName().Version;
        return version is null ? "" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    internal static IDisposable? AcquireFontOperationLock(string gamePath) => TryAcquireOperationLock(gamePath);

    private static OperationLease? TryAcquireOperationLock(string gamePath)
    {
        var normalized = Path.GetFullPath(gamePath).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..20];
        var semaphore = new Semaphore(1, 1, @"Local\VHWuWa.Install." + id);
        try
        {
            if (semaphore.WaitOne(0)) return new OperationLease(semaphore);
        }
        catch
        {
            semaphore.Dispose();
            throw;
        }
        semaphore.Dispose();
        return null;
    }

    private static bool HasLegacyInstallFiles(string gamePath)
    {
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);
        // Các file thuộc cơ chế cài cũ. Không coi version.dll đứng một mình là của WAHU.
        // Chỉ phát hiện ở bước này, tuyệt đối không xóa hoặc ghi đè file/mod không rõ nguồn.
        return File.Exists(Path.Combine(mods, PakName))
            || File.Exists(Path.Combine(mods, Path.ChangeExtension(PakName, ".sig")))
            || File.Exists(Path.Combine(win64, "WuWaVH.dll"))
            || File.Exists(Path.Combine(win64, "verorg.dll"));
    }

    public ViethoaStatus GetStatus(string gamePath)
    {
        var st = new ViethoaStatus { GamePath = gamePath };
        try
        {
            st.LegacyFilesPresent = HasLegacyInstallFiles(gamePath);
            if (R29MountedPak.IsInstalled(gamePath))
            {
                st.Installed = true;
                st.Version = R29MountedPak.Release;
                st.Variant = "en";
                return st;
            }
            if (R29MountedPak.IsKnownPriorInstalled(gamePath))
            {
                st.Installed = true;
                st.Version = "R29-cũ";
                st.Variant = "en";
                return st;
            }
            var mods = ModsOf(gamePath);
            var win64 = Win64Of(gamePath);
            var marker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));
            var hasWahuFiles = File.Exists(Path.Combine(mods, PakName))
                || File.Exists(Path.Combine(win64, "WuWaVH.dll"))
                || File.Exists(Path.Combine(win64, "verorg.dll"));
            // A single foreign DLL using the same filename does not prove that
            // VHWuWa is installed. Require a valid marker or a complete legacy set.
            st.Installed = (marker is not null && hasWahuFiles)
                || IsLegacyVhwuwaBundle(gamePath, marker);
            if (marker is not null)
            {
                st.Version = string.IsNullOrWhiteSpace(marker.PackageVersion)
                    ? CurrentPackageVersion()
                    : marker.PackageVersion;
                st.Variant = marker.Variant;
                st.FontPak = marker.Font;
            }
            else if (st.Installed) st.Version = ""; // Legacy chưa có marker: không giả là phiên bản hiện tại.
        }
        catch (Exception ex) { _log.Warn("Viethoa", "Đọc trạng thái lỗi: " + ex.Message); }
        return st;
    }

    private static bool IsLegacyVhwuwaBundle(string gamePath, ViethoaInstallMarker? marker)
    {
        // Các bản VHWuWa cũ có thể chưa có marker v2. Chỉ coi là legacy khi
        // thấy đủ bộ file đặc trưng của chính VHWuWa, tránh bỏ qua mod ngoài
        // chỉ vì trùng một tên file đơn lẻ.
        if (marker is not null) return false;
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);
        return File.Exists(Path.Combine(mods, PakName))
            && File.Exists(Path.Combine(win64, "version.dll"))
            && File.Exists(Path.Combine(win64, "verorg.dll"))
            && File.Exists(Path.Combine(win64, "WuWaVH.dll"));
    }

    private static bool IsLegacyVhwuwaModFile(string filePath, bool legacyBundle)
    {
        if (!legacyBundle) return false;
        var name = Path.GetFileName(filePath);
        return name.Equals(PakName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(Path.ChangeExtension(PakName, ".sig"), StringComparison.OrdinalIgnoreCase)
            || name.Equals("WahuFont_100_P.pak", StringComparison.OrdinalIgnoreCase)
            || name.Equals("WahuFont_100_P.sig", StringComparison.OrdinalIgnoreCase);
    }

    private HashSet<string> OwnedModFiles(string mods)
    {
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PakName, Path.ChangeExtension(PakName, ".sig"), MarkerName
        };

        var marker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));
        if (!string.IsNullOrWhiteSpace(marker?.Font))
        {
            var name = Path.GetFileName(marker.Font);
            owned.Add(name);
            owned.Add(Path.ChangeExtension(name, ".sig"));
        }
        if (marker is not null)
        {
            foreach (var key in marker.ManagedFiles.Keys)
            {
                if (!key.StartsWith("mods/", StringComparison.OrdinalIgnoreCase)) continue;
                owned.Add(Path.GetFileName(key));
            }
        }
        return owned;
    }

    private bool MatchesLegacyManagedFile(ViethoaInstallMarker? marker, string scope, string filePath)
    {
        if (!File.Exists(filePath)) return true;
        if (marker is not null)
        {
            var key = scope.Equals("win64", StringComparison.OrdinalIgnoreCase)
                ? ViethoaInstallMarker.LoaderKey(Path.GetFileName(filePath))
                : ViethoaInstallMarker.ModKey(Path.GetFileName(filePath));
            if (marker.ManagedFiles.ContainsKey(key)) return marker.Matches(scope, filePath);
        }

        var name = Path.GetFileName(filePath);
        if (scope.Equals("win64", StringComparison.OrdinalIgnoreCase))
        {
            var source = Path.Combine(LoaderDir, name);
            return File.Exists(source) && SameFile(filePath, source);
        }
        if (name.Equals(PakName, StringComparison.OrdinalIgnoreCase))
        {
            var source = marker?.Variant == "en" ? EnPak : HanVietPak;
            return File.Exists(source) && SameFile(filePath, source);
        }
        if (!string.IsNullOrWhiteSpace(marker?.Font)
            && name.Equals(Path.GetFileName(marker.Font), StringComparison.OrdinalIgnoreCase))
        {
            var bundled = FindFontPak();
            return bundled is null || !Path.GetFileName(bundled).Equals(name, StringComparison.OrdinalIgnoreCase)
                || SameFile(filePath, bundled);
        }
        return true;
    }

    private IReadOnlyList<string> FindManagedFileChanges(string gamePath)
    {
        var changes = new List<string>();
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);
        var marker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));

        foreach (var name in OwnedModFiles(mods).Where(n => !n.Equals(MarkerName, StringComparison.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(mods, name);
            if (File.Exists(path) && !MatchesLegacyManagedFile(marker, "mods", path))
                changes.Add("File Việt hóa/font đã bị thay đổi: " + Path.Combine(ModsFolder, name));
        }
        foreach (var name in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
        {
            var path = Path.Combine(win64, name);
            if (File.Exists(path) && !MatchesLegacyManagedFile(marker, "win64", path))
                changes.Add("Loader Việt hóa đã bị mod khác ghi đè: Win64\\" + name);
        }
        return changes;
    }

    private static bool SameFile(string left, string right)
    {
        try
        {
            if (!File.Exists(left) || !File.Exists(right)) return false;
            var a = new FileInfo(left); var b = new FileInfo(right);
            if (a.Length != b.Length) return false;
            using var x = File.OpenRead(left); using var y = File.OpenRead(right);
            return SHA256.HashData(x).SequenceEqual(SHA256.HashData(y));
        }
        catch { return false; }
    }

    private IReadOnlyList<string> VerifyInstallation(string gamePath, string sourcePak,
        NameVariant variant, string? sourceFont, string? fontName)
    {
        var errors = new List<string>();
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);

        static void CheckCopy(List<string> output, string label, string source, string destination)
        {
            if (!File.Exists(destination))
                output.Add($"Thiếu {label}: {destination}");
            else if (!SameFile(source, destination))
                output.Add($"Sai dung lượng hoặc SHA-256 của {label}: {destination}");
        }

        CheckCopy(errors, "PAK bản dịch", sourcePak, Path.Combine(mods, PakName));
        if (!File.Exists(Path.Combine(mods, Path.ChangeExtension(PakName, ".sig"))))
            errors.Add("Gói Việt hóa chưa đầy đủ: " + Path.ChangeExtension(PakName, ".sig"));

        if (sourceFont is not null && fontName is not null)
        {
            CheckCopy(errors, "font", sourceFont, Path.Combine(mods, fontName));
            if (!File.Exists(Path.Combine(mods, Path.ChangeExtension(fontName, ".sig"))))
                errors.Add("Gói font chưa đầy đủ: " + Path.ChangeExtension(fontName, ".sig"));
        }

        foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
            CheckCopy(errors, "loader " + dll, Path.Combine(LoaderDir, dll), Path.Combine(win64, dll));

        var markerPath = Path.Combine(mods, MarkerName);
        if (!File.Exists(markerPath))
            errors.Add("Thiếu file xác nhận cài đặt: " + MarkerName);
        else
        {
            try
            {
                using var marker = JsonDocument.Parse(File.ReadAllText(markerPath));
                var expectedVariant = variant == NameVariant.English ? "en" : "hanviet";
                var actualVariant = marker.RootElement.TryGetProperty("variant", out var value)
                    ? value.GetString() : null;
                if (!string.Equals(expectedVariant, actualVariant, StringComparison.Ordinal))
                    errors.Add($"Marker sai biến thể: cần {expectedVariant}, nhận {actualVariant ?? "(trống)"}");
                var actualFont = marker.RootElement.TryGetProperty("font", out var font)
                    && font.ValueKind != JsonValueKind.Null ? font.GetString() : null;
                if (!string.Equals(fontName, actualFont, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Marker sai font: cần {fontName ?? "(không cài)"}, nhận {actualFont ?? "(không cài)"}");
            }
            catch (Exception ex)
            {
                errors.Add("File xác nhận cài đặt không đọc được: " + ex.Message);
            }
        }
        // Read the persisted marker again: existence alone is insufficient.
        // Every managed PAK/SIG/DLL must have a matching SHA-256 entry.
        if (File.Exists(markerPath))
        {
            var attestation = ViethoaInstallMarker.Load(markerPath);
            if (attestation is null)
                errors.Add("Marker quản lý file không đọc được hoặc bị hỏng.");
            else
            {
                var expected = new List<(string Scope, string Path)>
                {
                    ("mods", Path.Combine(mods, PakName)),
                    ("mods", Path.Combine(mods, Path.ChangeExtension(PakName, ".sig"))),
                    ("win64", Path.Combine(win64, "version.dll")),
                    ("win64", Path.Combine(win64, "verorg.dll")),
                    ("win64", Path.Combine(win64, "WuWaVH.dll"))
                };
                if (fontName is not null)
                {
                    expected.Add(("mods", Path.Combine(mods, fontName)));
                    expected.Add(("mods", Path.Combine(mods, Path.ChangeExtension(fontName, ".sig"))));
                }
                foreach (var (scope, installedFile) in expected)
                {
                    var key = scope == "mods"
                        ? ViethoaInstallMarker.ModKey(Path.GetFileName(installedFile))
                        : ViethoaInstallMarker.LoaderKey(Path.GetFileName(installedFile));
                    if (!attestation.ManagedFiles.TryGetValue(key, out var sha))
                    {
                        errors.Add("Marker thiếu SHA-256 cho file: " + key);
                        continue;
                    }
                    try
                    {
                        if (!string.Equals(sha, ViethoaInstallMarker.Sha256(installedFile),
                            StringComparison.OrdinalIgnoreCase))
                            errors.Add("SHA-256 file cài không khớp marker: " + key);
                    }
                    catch (Exception ex)
                    {
                        errors.Add("Không thể kiểm tra SHA-256 " + key + ": " + ex.Message);
                    }
                }
            }
        }
        return errors;
    }

    private static IEnumerable<string> EnumerateModFolders(string paks) =>
        Directory.Exists(paks)
            ? Directory.EnumerateDirectories(paks, "*", SearchOption.TopDirectoryOnly)
            : Enumerable.Empty<string>();

    private void CleanCorruptManagedMarkerIfNeeded(string mods)
    {
        var markerPath = Path.Combine(mods, MarkerName);
        if (!File.Exists(markerPath) || ViethoaInstallMarker.Load(markerPath) is not null) return;
        try
        {
            PrepareManagedDestination(markerPath);
            File.Delete(markerPath);
            _log.Warn("Viethoa", "Đã tự xóa vhwuwa_install.json bị hỏng để ghi lại marker mới.");
        }
        catch { }
    }

    private static bool IsReservedWahuModName(string name) =>
        name.Equals(PakName, StringComparison.OrdinalIgnoreCase)
        || name.Equals(Path.ChangeExtension(PakName, ".sig"), StringComparison.OrdinalIgnoreCase)
        || name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase);

    private static bool IsLinkedDirectory(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static bool IsProtectedBackupFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("version_goc.dll", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".bak_wuwa", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".orig", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase);
    }

    // Stock game sidecars are NEVER third-party mods even when OriginResource.json
    // is unavailable or does not list Saved/Resources/<ver>/Mount/*.txt.
    private static bool IsStockResourceMountName(string name) =>
        name.StartsWith("MountLang_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountOption_Pack_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountResource", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountRoleVoice", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountAudio", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountMovie", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountVideo", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("MountDiff", StringComparison.OrdinalIgnoreCase)
        || name.Equals("MountLauncher.txt", StringComparison.OrdinalIgnoreCase);

    private static bool IsStockResourceDirName(string name) =>
        name.Equals("Diff", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Launcher", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Mount", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ResManifest", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Resource", StringComparison.OrdinalIgnoreCase)
        || name.Equals("RoleVoice", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Lang_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Option_Pack_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Resource_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("RoleVoice", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Audio", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Movie", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Video", StringComparison.OrdinalIgnoreCase);

    private static bool IsWahuManagedResourceDirName(string name) =>
        name.Equals("Vietnamese", StringComparison.OrdinalIgnoreCase)
        || name.Equals("VietnameseFonts", StringComparison.OrdinalIgnoreCase)
        || name.Equals("VietnameseUid", StringComparison.OrdinalIgnoreCase)
        || name.Equals("wahuviethoa", StringComparison.OrdinalIgnoreCase)
        || name.Equals("wahufont", StringComparison.OrdinalIgnoreCase);

    private static bool IsStockOnlyMountSidecar(string sidecarPath)
    {
        try
        {
            if (!Path.GetFileName(sidecarPath).StartsWith("Mount", StringComparison.OrdinalIgnoreCase))
                return false;
            var lines = File.ReadAllLines(sidecarPath);
            var mountEntries = 0;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line == "::Mount::" || line == "::Del::") continue;
                var fields = line.Split(',');
                if (fields.Length < 4) return false;
                var rel = fields[0].Trim().Replace('\\', '/');
                var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return false;
                if (!IsStockResourceDirName(parts[0])
                    || !parts[^1].StartsWith("pakchunk", StringComparison.OrdinalIgnoreCase))
                    return false;
                mountEntries++;
            }
            return mountEntries > 0;
        }
        catch { return false; }
    }

    private IReadOnlyList<string> ResourceMountConflictFiles(string gamePath)
    {
        var resources = R29MountedPak.ResolveResourceDir(gamePath);
        if (!Directory.Exists(resources)) return Array.Empty<string>();
        var mounts = Path.Combine(resources, "Mount");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(mounts) && !IsLinkedDirectory(mounts))
        {
            foreach (var sidecar in Directory.EnumerateFiles(mounts, "*.txt", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sidecar);
                if (IsStockResourceMountName(name)
                    || name.Equals("Vietnamese.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("VietnameseFonts.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("VietnameseUid.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("wahuviethoa.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("wahufont.txt", StringComparison.OrdinalIgnoreCase)
                    || IsOfficialGameFile(gamePath, sidecar)
                    || IsProtectedBackupFile(sidecar)
                    || IsStockOnlyMountSidecar(sidecar))
                    continue;

                targets.Add(Path.GetFullPath(sidecar));
                foreach (var line in File.ReadAllLines(sidecar))
                {
                    var fields = line.Split(',');
                    if (fields.Length < 4) continue;
                    var relative = fields[0].Trim().Replace('/', Path.DirectorySeparatorChar);
                    if (!PathValidation.IsSafeRelativePath(relative)
                        || relative.StartsWith("Lang_", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Resource", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Option_Pack_", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Launcher", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("RoleVoice", StringComparison.OrdinalIgnoreCase)
                        || relative.Contains("pakchunk", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Vietnamese" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("VietnameseFonts" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("VietnameseUid" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("wahuviethoa" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("wahufont" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        continue;
                    foreach (var ext in ModExtensions)
                    {
                        var candidate = PathValidation.ResolveInsideRoot(resources, relative + ext);
                        if (File.Exists(candidate)
                            && !IsProtectedBackupFile(candidate)
                            && !IsOfficialGameFile(gamePath, candidate))
                            targets.Add(candidate);
                    }
                }
            }
        }

        if (!IsLinkedDirectory(resources))
        {
            foreach (var dir in Directory.EnumerateDirectories(resources, "*", SearchOption.TopDirectoryOnly))
            {
                if (IsLinkedDirectory(dir)) continue;
                var dirName = Path.GetFileName(dir);
                if (dirName.StartsWith("Lang_", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var file in SafeEnumerateFiles(dir))
                    {
                        var fName = Path.GetFileName(file);
                        if (ModExtensions.Contains(Path.GetExtension(file))
                            && !fName.StartsWith("pakchunk", StringComparison.OrdinalIgnoreCase)
                            && !IsProtectedBackupFile(file)
                            && !IsOfficialGameFile(gamePath, file))
                            targets.Add(Path.GetFullPath(file));
                    }
                    continue;
                }
                if (IsStockResourceDirName(dirName) || IsWahuManagedResourceDirName(dirName))
                    continue;
                foreach (var file in SafeEnumerateFiles(dir))
                {
                    if (!IsProtectedBackupFile(file) && !IsOfficialGameFile(gamePath, file))
                        targets.Add(Path.GetFullPath(file));
                }
            }
        }
        return targets.ToList();
    }

    private IReadOnlyList<string> CollectConflictJunctions(string gamePath, bool oldTranslationOnly = false)
    {
        var junctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var win64 = Win64Of(gamePath);
        if (oldTranslationOnly)
        {
            foreach (var folder in new[] { "wuwaVietHoa", "wuwaIndonesia" })
            {
                var dir = Path.Combine(win64, folder);
                if (Directory.Exists(dir) && IsLinkedDirectory(dir))
                    junctions.Add(Path.GetFullPath(dir));
            }
            return junctions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        var paks = PaksOf(gamePath);
        if (Directory.Exists(paks) && !IsLinkedDirectory(paks))
        {
            foreach (var dir in EnumerateModFolders(paks))
            {
                if (IsLinkedDirectory(dir))
                    junctions.Add(Path.GetFullPath(dir));
            }
        }
        if (Directory.Exists(win64) && !IsLinkedDirectory(win64))
        {
            foreach (var dirName in KnownForeignWin64Dirs)
            {
                var dir = Path.Combine(win64, dirName);
                if (Directory.Exists(dir) && IsLinkedDirectory(dir))
                    junctions.Add(Path.GetFullPath(dir));
            }
        }
        var resources = R29MountedPak.ResolveResourceDir(gamePath);
        if (Directory.Exists(resources) && !IsLinkedDirectory(resources))
        {
            foreach (var dir in Directory.EnumerateDirectories(resources, "*", SearchOption.TopDirectoryOnly))
            {
                var dirName = Path.GetFileName(dir);
                if (!IsStockResourceDirName(dirName) && !IsWahuManagedResourceDirName(dirName) && IsLinkedDirectory(dir))
                    junctions.Add(Path.GetFullPath(dir));
            }
        }
        return junctions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Dò mod phổ biến nhưng tránh quét nhầm pakchunk/mount chính thức của Kuro.</summary>
    public IReadOnlyList<string> FindConflicts(string gamePath)
    {
        var conflicts = new List<string>();
        try
        {
            var paks = PaksOf(gamePath);
            var mods = ModsOf(gamePath);
            var marker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));
            var markerValid = marker is not null;
            var legacyBundle = IsLegacyVhwuwaBundle(gamePath, marker);
            var owned = OwnedModFiles(mods);

            if (Directory.Exists(paks))
            {
                foreach (var file in Directory.EnumerateFiles(paks, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    var extension = Path.GetExtension(file);
                    if (!ModExtensions.Contains(extension)
                        || IsProtectedBackupFile(file)
                        || name.StartsWith("pakchunk", StringComparison.OrdinalIgnoreCase)
                        || IsOfficialGameFile(gamePath, file))
                        continue;
                    if (extension.Equals(".sig", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(Path.ChangeExtension(file, ".pak"))) continue;
                    conflicts.Add("Mod ngoài ở thư mục Paks: " + name);
                }

                foreach (var dir in EnumerateModFolders(paks))
                {
                    if (IsLinkedDirectory(dir))
                    {
                        conflicts.Add("Thư mục mod liên kết xung đột: " + Path.GetRelativePath(paks, dir));
                        continue;
                    }
                    var isOwnDirectory = Path.GetFullPath(dir)
                        .Equals(Path.GetFullPath(mods), StringComparison.OrdinalIgnoreCase);
                    foreach (var file in SafeEnumerateFiles(dir))
                    {
                        if (IsProtectedBackupFile(file) || IsOfficialGameFile(gamePath, file)) continue;
                        var isTopLevel = Path.GetDirectoryName(file)!
                            .Equals(dir, StringComparison.OrdinalIgnoreCase);
                        var name = Path.GetFileName(file);

                        if (isOwnDirectory && isTopLevel)
                        {
                            if (marker is null && IsReservedWahuModName(name)) continue;
                            if (IsLegacyVhwuwaModFile(file, legacyBundle)) continue;
                            if (markerValid && owned.Contains(name))
                            {
                                if (!MatchesLegacyManagedFile(marker, "mods", file))
                                    conflicts.Add("File của Việt hóa đã bị mod khác ghi đè: "
                                        + Path.GetRelativePath(paks, file));
                                continue;
                            }
                        }

                        if (Path.GetExtension(file).Equals(".sig", StringComparison.OrdinalIgnoreCase)
                            && File.Exists(Path.ChangeExtension(file, ".pak"))) continue;

                        conflicts.Add((isOwnDirectory ? "Mod khác: " : "Thư mục mod khác: ")
                            + Path.GetRelativePath(paks, file));
                    }
                }
            }

            foreach (var path in ResourceMountConflictFiles(gamePath))
                conflicts.Add("Gói dữ liệu mod xung đột: " + Path.GetRelativePath(gamePath, path));

            var resources = R29MountedPak.ResolveResourceDir(gamePath);
            if (Directory.Exists(resources) && !IsLinkedDirectory(resources))
            {
                foreach (var dir in Directory.EnumerateDirectories(resources, "*", SearchOption.TopDirectoryOnly))
                {
                    var dirName = Path.GetFileName(dir);
                    if (!IsStockResourceDirName(dirName) && !IsWahuManagedResourceDirName(dirName) && IsLinkedDirectory(dir))
                        conflicts.Add("Thư mục tài nguyên liên kết xung đột: " + Path.GetRelativePath(gamePath, dir));
                }
            }

            var win64 = Win64Of(gamePath);
            foreach (var name in ProxyLoaders)
            {
                var installed = Path.Combine(win64, name);
                if (!File.Exists(installed) || IsOfficialGameFile(gamePath, installed)) continue;
                if (legacyBundle && name.Equals("version.dll", StringComparison.OrdinalIgnoreCase)) continue;
                var ownSource = Path.Combine(LoaderDir, name);
                if (markerValid && File.Exists(ownSource)
                    && MatchesLegacyManagedFile(marker, "win64", installed)) continue;
                conflicts.Add("Loader/proxy khác: Win64\\" + name);
            }
            foreach (var name in new[] { "verorg.dll", "WuWaVH.dll" })
            {
                var installed = Path.Combine(win64, name);
                if (markerValid && File.Exists(installed)
                    && !MatchesLegacyManagedFile(marker, "win64", installed))
                    conflicts.Add("Loader Việt hóa đã bị mod khác ghi đè: Win64\\" + name);
            }
            foreach (var name in KnownForeignWin64Files)
            {
                var installed = Path.Combine(win64, name);
                if (File.Exists(installed) && !IsProtectedBackupFile(installed)
                    && !IsOfficialGameFile(gamePath, installed))
                    conflicts.Add("File mod ngoài: Win64\\" + name);
            }
            foreach (var dirName in KnownForeignWin64Dirs)
            {
                var dir = Path.Combine(win64, dirName);
                if (Directory.Exists(dir) && IsLinkedDirectory(dir))
                    conflicts.Add("Thư mục mod liên kết xung đột: Win64\\" + dirName);
                else if (DirectoryHasForeignFiles(gamePath, dir))
                    conflicts.Add("Bộ nạp/mod khác: Win64\\" + dirName + "\\");
            }
        }
        catch (Exception ex)
        {
            conflicts.Add("Không thể kiểm tra mod: " + ex.Message);
        }
        return conflicts.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
    }

    public Result<ModQuarantineReport> QuarantineConflicts(string gamePath) =>
        QuarantineConflictsCore(gamePath, acquireLock: true);

    private IReadOnlyList<string> CollectOldTranslationFiles(string gamePath)
    {
        var win64 = Win64Of(gamePath);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in new[] { "wuwaVietHoa", "wuwaIndonesia" })
        {
            var dir = Path.Combine(win64, folder);
            if (IsLinkedDirectory(dir)) continue;
            foreach (var file in SafeEnumerateFiles(dir))
            {
                if (!IsProtectedBackupFile(file) && !IsOfficialGameFile(gamePath, file))
                    found.Add(Path.GetFullPath(file));
            }
        }

        var winhttp = Path.Combine(win64, "winhttp.dll");
        if (File.Exists(winhttp) && !IsProtectedBackupFile(winhttp) && !IsOfficialGameFile(gamePath, winhttp))
            found.Add(Path.GetFullPath(winhttp));

        return found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<string> FindOldTranslationConflicts(string gamePath)
    {
        try
        {
            var root = Path.GetFullPath(gamePath);
            return CollectOldTranslationFiles(root)
                .Concat(CollectConflictJunctions(root, oldTranslationOnly: true))
                .Select(file => Path.GetRelativePath(root, file)).ToList();
        }
        catch (Exception ex)
        {
            return new[] { "Không thể kiểm tra mod: " + ex.Message };
        }
    }

    public Result<ModQuarantineReport> QuarantineOldTranslationConflicts(string gamePath) =>
        QuarantineConflictsCore(gamePath, acquireLock: true, oldTranslationOnly: true);

    private static IReadOnlyList<string> OldWahuFilesToDeactivate(string gamePath)
    {
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);
        var names = new[]
        {
            Path.Combine(mods, PakName),
            Path.Combine(mods, Path.ChangeExtension(PakName, ".sig")),
            Path.Combine(mods, "WahuFont_100_P.pak"),
            Path.Combine(mods, "WahuFont_100_P.sig"),
            Path.Combine(mods, MarkerName),
            Path.Combine(win64, "version.dll"),
            Path.Combine(win64, "verorg.dll"),
            Path.Combine(win64, "WuWaVH.dll")
        };
        return HasLegacyInstallFiles(gamePath) || File.Exists(Path.Combine(mods, MarkerName))
            ? names.Where(File.Exists)
                .Where(path => !IsProtectedBackupFile(path)
                    && !IsOfficialGameFile(gamePath, path))
                .ToList()
            : Array.Empty<string>();
    }

    private IReadOnlyList<string> IncompleteR29Files(string gamePath)
    {
        var root = R29MountedPak.ResolveResourceDir(gamePath);
        var mounts = Path.Combine(root, "Mount");
        var files = new List<string>();
        foreach (var legacyDir in new[] { "wahuviethoa", "wahufont", "wahuedits", "VietnameseEdits", "VietnameseBackup" })
        {
            var dirPath = Path.Combine(root, legacyDir);
            if (Directory.Exists(dirPath) && !IsLinkedDirectory(dirPath))
                files.AddRange(SafeEnumerateFiles(dirPath));
        }
        files.Add(Path.Combine(mounts, "wahuviethoa.txt"));
        files.Add(Path.Combine(mounts, "wahufont.txt"));
        files.Add(Path.Combine(mounts, "wahuedits.txt"));

        if (!R29MountedPak.IsInstalled(gamePath))
        {
            var vnDir = Path.Combine(root, "Vietnamese");
            if (Directory.Exists(vnDir) && !IsLinkedDirectory(vnDir))
                files.AddRange(SafeEnumerateFiles(vnDir));
            files.Add(Path.Combine(mounts, "Vietnamese.txt"));
        }
        if (R29FontMountedPak.CurrentFontPak(gamePath) is null)
        {
            var fnDir = Path.Combine(root, "VietnameseFonts");
            if (Directory.Exists(fnDir) && !IsLinkedDirectory(fnDir))
                files.AddRange(SafeEnumerateFiles(fnDir));
            files.Add(Path.Combine(mounts, "VietnameseFonts.txt"));
        }
        return files.Where(File.Exists)
            .Where(path => !IsOfficialGameFile(gamePath, path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void DetachDirectoryJunction(string path)
    {
        if (!Directory.Exists(path) || !IsLinkedDirectory(path)) return;
        var attrs = File.GetAttributes(path);
        var clean = attrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        if (clean != attrs)
        {
            try { File.SetAttributes(path, clean); } catch { }
        }
        Directory.Delete(path, recursive: false);
    }

    private Result<int> DeleteOldWahuFilesPermanently(string gamePath)
    {
        try
        {
            var gameRoot = Path.GetFullPath(gamePath);
            var targets = OldWahuFilesToDeactivate(gamePath)
                .Concat(IncompleteR29Files(gamePath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (targets.Count == 0) return Result<int>.Ok(0);

            foreach (var source in targets)
            {
                var relative = Path.GetRelativePath(gameRoot, source);
                if (relative.StartsWith("..", StringComparison.Ordinal)
                    || IsOfficialGameFile(gamePath, source))
                    return Result<int>.Fail("Từ chối xóa file không thuộc WAHU cũ: " + source);
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) == 0)
                {
                    using var probe = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);
                }
            }

            var deleted = 0;
            foreach (var source in targets)
            {
                var attributes = File.GetAttributes(source);
                var writable = attributes &
                    ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
                if (attributes != writable) File.SetAttributes(source, writable);
                File.Delete(source);
                deleted++;
            }

            RemoveEmptyModDirectories(gamePath);
            var resources = R29MountedPak.ResolveResourceDir(gamePath);
            foreach (var folder in new[] { "Vietnamese", "VietnameseFonts", "VietnameseUid", "wahuviethoa", "wahufont", "wahuedits", "VietnameseEdits", "VietnameseBackup" })
                RemoveEmptyTree(Path.Combine(resources, folder));
            _log.Info("Conflict", $"Đã xóa vĩnh viễn {deleted} file WAHU cũ/cài dở trước khi cài R66.");
            return Result<int>.Ok(deleted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidDataException)
        {
            return Result<int>.Fail("Không thể xóa sạch file WAHU cũ: " + ex.Message, ex);
        }
    }

    private Result AutoDeactivateConflictingMods(string gamePath, bool includeOldWahu)
    {
        CleanCorruptManagedMarkerIfNeeded(ModsOf(gamePath));
        var deletedOld = 0;
        if (includeOldWahu)
        {
            var purge = DeleteOldWahuFilesPermanently(gamePath);
            if (!purge.Success)
                return Result.Fail(purge.Error ?? "Không thể xóa file WAHU cũ.");
            deletedOld = purge.Value;
            LastAutoDeletedConflictCount += deletedOld;
        }

        var found = FindConflicts(gamePath);
        var error = found.FirstOrDefault(x =>
            x.StartsWith("Không thể kiểm tra mod:", StringComparison.OrdinalIgnoreCase));
        if (error is not null)
            return Result.Fail(error);
        if (found.Count == 0)
            return Result.Ok();

        var removal = QuarantineConflictsCore(gamePath, acquireLock: false, allowWhileGameRunning: true);
        if (!removal.Success || removal.Value is null)
            return Result.Fail("Không thể tự xóa mod xung đột: " + removal.Error);

        LastAutoDeletedConflictCount += removal.Value.MovedFiles.Count;
        var remaining = FindConflicts(gamePath);
        if (remaining.Count > 0 || (includeOldWahu && HasLegacyInstallFiles(gamePath)))
            return Result.Fail("Vẫn còn file/mod xung đột sau khi xóa; dừng cài để tránh load chồng.");
        _log.Info("Conflict",
            $"Đã xóa vĩnh viễn {deletedOld} file WAHU cũ và {removal.Value.MovedFiles.Count} mục mod xung đột trước khi cài/cập nhật.");
        return Result.Ok();
    }

    // Direct permanent deletion of conflicting mods & junctions (no quarantine copies).
    private Result<ModQuarantineReport> QuarantineConflictsCore(string gamePath, bool acquireLock,
        bool oldTranslationOnly = false, IReadOnlyList<string>? extraFiles = null,
        bool allowWhileGameRunning = false)
    {
        try
        {
            if (!allowWhileGameRunning && EnsureGameClosedForInstall(gamePath))
                return Result<ModQuarantineReport>.Fail("Game Wuthering Waves đang chạy. Hãy đóng hẳn game trước khi xóa mod xung đột.");
            if (oldTranslationOnly && (!File.Exists(Path.Combine(Win64Of(gamePath), "Client-Win64-Shipping.exe"))
                || !Directory.Exists(PaksOf(gamePath))))
                return Result<ModQuarantineReport>.Fail("Hãy chọn đúng thư mục gốc game (có Client\\Binaries\\Win64 và Client\\Content\\Paks).");

            using var operationLock = acquireLock ? TryAcquireOperationLock(gamePath) : null;
            if (acquireLock && operationLock is null)
                return Result<ModQuarantineReport>.Fail("Đang có một tiến trình VHWuWa khác cài/gỡ. Hãy chờ hoàn tất.");

            if (!oldTranslationOnly)
                CleanCorruptManagedMarkerIfNeeded(ModsOf(gamePath));

            var targets = (oldTranslationOnly
                    ? CollectOldTranslationFiles(gamePath)
                    : CollectConflictFiles(gamePath, allowUnreadableWahuMarker: true))
                .Concat(extraFiles ?? Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var junctions = CollectConflictJunctions(gamePath, oldTranslationOnly);

            if (targets.Count == 0 && junctions.Count == 0)
                return Result<ModQuarantineReport>.Fail(oldTranslationOnly
                    ? "Không tìm thấy file Việt hóa cũ xung đột để xóa."
                    : "Không tìm thấy file mod xung đột để xóa.");

            var gameRoot = Path.GetFullPath(gamePath);
            foreach (var source in targets)
            {
                var relative = Path.GetRelativePath(gameRoot, source);
                if (relative.StartsWith("..", StringComparison.Ordinal)
                    || !PathValidation.IsSafeRelativePath(relative))
                    throw new InvalidOperationException("Mod nằm ngoài thư mục game: " + source);
                if (IsOfficialGameFile(gamePath, source) || IsProtectedBackupFile(source))
                    throw new IOException("Từ chối xóa file gốc của game hoặc bản sao lưu: " + relative);
                if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) == 0)
                {
                    using var probe = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);
                }
            }
            foreach (var j in junctions)
            {
                var relative = Path.GetRelativePath(gameRoot, j);
                if (relative.StartsWith("..", StringComparison.Ordinal)
                    || !PathValidation.IsSafeRelativePath(relative))
                    throw new InvalidOperationException("Liên kết nằm ngoài thư mục game: " + j);
            }

            var deletedRelatives = new List<string>();
            foreach (var source in targets)
            {
                var relative = Path.GetRelativePath(gameRoot, source);
                var attributes = File.GetAttributes(source);
                var writable = attributes & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
                if (attributes != writable) File.SetAttributes(source, writable);
                File.Delete(source);
                deletedRelatives.Add(relative);
            }
            foreach (var j in junctions)
            {
                var relative = Path.GetRelativePath(gameRoot, j);
                DetachDirectoryJunction(j);
                deletedRelatives.Add(relative);
            }

            RemoveEmptyModDirectories(gamePath);
            LastQuarantineDirectory = null;
            var report = new ModQuarantineReport
            {
                QuarantineDirectory = "",
                MovedFiles = deletedRelatives
            };
            _log.Info("Conflict", $"Đã xóa vĩnh viễn {deletedRelatives.Count} mục mod xung đột.");
            return Result<ModQuarantineReport>.Ok(report);
        }
        catch (Exception ex)
        {
            _log.Error("Conflict", "Xóa mod xung đột thất bại: " + ex.Message, ex);
            return Result<ModQuarantineReport>.Fail("Xóa mod xung đột thất bại: " + ex.Message, ex);
        }
    }

    public Result<int> DeleteConflicts(string gamePath)
    {
        var deleted = QuarantineConflicts(gamePath);
        return deleted.Success && deleted.Value is not null
            ? Result<int>.Ok(deleted.Value.MovedFiles.Count)
            : Result<int>.Fail(deleted.Error ?? "Không thể xóa mod xung đột.");
    }

    public string? FindLatestQuarantine(string gamePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(_quarantineRoot))
                return null;
            var gameRoot = Path.GetFullPath(gamePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return Directory.EnumerateDirectories(_quarantineRoot)
                .Where(dir => !HasReparseAncestor(dir, _quarantineRoot))
                .OrderByDescending(dir => Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(dir =>
                {
                    try
                    {
                        var marker = Path.Combine(dir, "quarantine-manifest.json");
                        if (!File.Exists(marker)
                            || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
                            return false;
                        using var json = JsonDocument.Parse(File.ReadAllText(marker));
                        var j = json.RootElement;
                        return j.GetProperty("schemaVersion").GetInt32() == 1
                            && Path.GetFullPath(j.GetProperty("gamePath").GetString() ?? "")
                                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                .Equals(gameRoot, StringComparison.OrdinalIgnoreCase)
                            && j.GetProperty("files").ValueKind == JsonValueKind.Array
                            && j.GetProperty("files").GetArrayLength() > 0;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                        or JsonException or InvalidOperationException or ArgumentException
                        or KeyNotFoundException)
                    {
                        return false;
                    }
                });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            _log.Warn("Conflict", "Không thể tìm bản sao lưu: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Restore a quarantined group only to its original game. Never overwrite
    /// files another installer or mod manager has placed there since quarantine.
    /// Backup copies are retained so restore can be retried.
    /// </summary>
    public Result<int> RestoreQuarantine(string gamePath, string quarantineDirectory) =>
        RestoreQuarantineCore(gamePath, quarantineDirectory, acquireLock: true);

    // InstallAsync already holds the game lock; rollback must not acquire it again.
    private Result<int> RestoreQuarantineCore(string gamePath, string quarantineDirectory, bool acquireLock)
    {
        try
        {
            if (IsGameRunning())
                return Result<int>.Fail("Hãy đóng game và launcher trước khi khôi phục mod.");
            using var operationLock = acquireLock ? TryAcquireOperationLock(gamePath) : null;
            if (acquireLock && operationLock is null)
                return Result<int>.Fail("Có thao tác cài/gỡ khác đang chạy.");

            // Restoring a quarantined loader/PAK while R29 is mounted resurrects
            // the exact conflict that the installer just removed. Block even if
            // the R29 files are incomplete, because an activation sidecar is live.
            var activeMounts = Path.Combine(gamePath, "Client", "Saved", "Resources", "3.8.0", "Mount");
            if (File.Exists(Path.Combine(activeMounts, "Vietnamese.txt"))
                || File.Exists(Path.Combine(activeMounts, "VietnameseFonts.txt"))
                || File.Exists(Path.Combine(activeMounts, "wahuviethoa.txt"))
                || File.Exists(Path.Combine(activeMounts, "wahufont.txt"))
                || GetStatus(gamePath).Installed)
                return Result<int>.Fail("Đang có Việt hóa hoặc Mount R66 hoạt động. "
                    + "Hãy gỡ Việt hóa trước khi khôi phục mod cũ; chưa thay đổi file nào.");

            var gameRoot = Path.GetFullPath(gamePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var archiveRoot = Path.GetFullPath(_quarantineRoot)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(quarantineDirectory))
                return Result<int>.Fail("Chưa chọn vùng cách ly để khôi phục.");

            var archive = Path.GetFullPath(quarantineDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!PathValidation.IsSubPathOf(archive, archiveRoot)
                || string.Equals(archive, archiveRoot, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(archive), archiveRoot,
                    StringComparison.OrdinalIgnoreCase)
                || PathValidation.IsSubPathOf(archiveRoot, gameRoot))
                return Result<int>.Fail("Đường dẫn vùng cách ly không hợp lệ.");
            if (!Directory.Exists(archive) || HasReparseAncestor(archive, archiveRoot))
                return Result<int>.Fail("Vùng cách ly không tồn tại hoặc chứa liên kết ngoài.");

            var manifestFile = Path.Combine(archive, "quarantine-manifest.json");
            if (!File.Exists(manifestFile)
                || (File.GetAttributes(manifestFile) & FileAttributes.ReparsePoint) != 0)
                return Result<int>.Fail("Thiếu bản ghi sao lưu hợp lệ.");

            using var document = JsonDocument.Parse(File.ReadAllText(manifestFile));
            var manifest = document.RootElement;
            if (manifest.GetProperty("schemaVersion").GetInt32() != 1
                || !Path.GetFullPath(manifest.GetProperty("gamePath").GetString() ?? "")
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Equals(gameRoot, StringComparison.OrdinalIgnoreCase))
                return Result<int>.Fail("Bản sao lưu không thuộc thư mục game này.");

            var items = manifest.GetProperty("files");
            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is < 1 or > 4096)
                return Result<int>.Fail("Danh sách tệp cách ly không hợp lệ.");

            var entries = new List<(string Source, string Destination, string Hash, FileAttributes Attributes)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items.EnumerateArray())
            {
                var relative = item.GetProperty("originalPath").GetString() ?? "";
                var expected = item.GetProperty("sha256").GetString() ?? "";
                if (!names.Add(relative) || expected.Length != 64
                    || !expected.All(Uri.IsHexDigit))
                    return Result<int>.Fail("Bản ghi cách ly chứa đường dẫn hoặc SHA không hợp lệ.");

                var source = PathValidation.ResolveInsideRoot(archive, relative);
                var destination = PathValidation.ResolveInsideRoot(gameRoot, relative);
                if (HasReparseAncestor(source, archive)
                    || HasReparseAncestor(destination, gameRoot)
                    || !File.Exists(source)
                    || !ViethoaInstallMarker.Sha256(source).Equals(expected,
                        StringComparison.OrdinalIgnoreCase))
                    return Result<int>.Fail("Bản sao lưu bị thay đổi hoặc có liên kết không an toàn: "
                        + relative);
                if (Directory.Exists(destination)
                    || (File.Exists(destination)
                        && !ViethoaInstallMarker.Sha256(destination).Equals(expected,
                            StringComparison.OrdinalIgnoreCase)))
                    return Result<int>.Fail("File đích đã được thay đổi. Không ghi đè: " + relative);

                var attributes = (FileAttributes)item.GetProperty("originalAttributes").GetInt32();
                entries.Add((source, destination, expected, attributes));
            }

            var created = new List<(string Path, string Hash)>();
            try
            {
                foreach (var entry in entries)
                {
                    if (File.Exists(entry.Destination)) continue; // identical bytes verified above
                    Directory.CreateDirectory(Path.GetDirectoryName(entry.Destination)!);
                    if (HasReparseAncestor(entry.Destination, gameRoot))
                        throw new IOException("Thư mục khôi phục chứa liên kết ngoài.");
                    File.Copy(entry.Source, entry.Destination, overwrite: false);
                    created.Add((entry.Destination, entry.Hash));
                    if (!ViethoaInstallMarker.Sha256(entry.Destination).Equals(entry.Hash,
                            StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Khôi phục không khớp SHA: " + entry.Destination);
                    File.SetAttributes(entry.Destination, entry.Attributes);
                }
            }
            catch
            {
                foreach (var entry in created.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (File.Exists(entry.Path)
                            && ViethoaInstallMarker.Sha256(entry.Path).Equals(entry.Hash,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            File.SetAttributes(entry.Path, FileAttributes.Normal);
                            File.Delete(entry.Path);
                        }
                    }
                    catch { /* keep backup for manual recovery */ }
                }
                throw;
            }
            _log.Info("Conflict", $"Khôi phục {entries.Count} file từ vùng cách ly {archive}.");
            return Result<int>.Ok(entries.Count);
        }
        catch (Exception ex)
        {
            _log.Error("Conflict", "Không thể khôi phục mod cách ly: " + ex.Message, ex);
            return Result<int>.Fail("Không thể khôi phục: " + ex.Message, ex);
        }
    }

    private Result FailR29AndRestoreOldMods(string gamePath, string? quarantine, string error) =>
        Result.Fail(error);

    private static bool HasReparseAncestor(string path, string root)
    {
        var current = Path.GetFullPath(path);
        var boundary = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (PathValidation.IsSubPathOf(current, boundary))
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
            if (string.Equals(current, boundary, StringComparison.OrdinalIgnoreCase))
                break;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)) break;
            current = parent;
        }
        return false;
    }

    private IReadOnlyList<string> CollectConflictFiles(string gamePath,
        bool allowUnreadableWahuMarker = false)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddFile(string path)
        {
            if (File.Exists(path) && !IsProtectedBackupFile(path)
                && !IsOfficialGameFile(gamePath, path))
                files.Add(Path.GetFullPath(path));
        }
        void AddTree(string path)
        {
            if (!Directory.Exists(path)) return;
            foreach (var file in SafeEnumerateFiles(path)) AddFile(file);
        }

        var paks = PaksOf(gamePath);
        var mods = ModsOf(gamePath);
        var win64 = Win64Of(gamePath);
        var marker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));
        var markerValid = marker is not null;
        var legacyBundle = IsLegacyVhwuwaBundle(gamePath, marker);
        var owned = OwnedModFiles(mods);

        if (Directory.Exists(paks))
        {
            foreach (var file in Directory.EnumerateFiles(paks, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("pakchunk", StringComparison.OrdinalIgnoreCase)
                    || !ModExtensions.Contains(Path.GetExtension(file)))
                    continue;
                AddFile(file);
            }
            foreach (var dir in EnumerateModFolders(paks))
            {
                if (IsLinkedDirectory(dir)) continue;
                var isOwnDirectory = Path.GetFullPath(dir)
                    .Equals(Path.GetFullPath(mods), StringComparison.OrdinalIgnoreCase);
                foreach (var file in SafeEnumerateFiles(dir))
                {
                    var isTopLevel = Path.GetDirectoryName(file)!
                        .Equals(dir, StringComparison.OrdinalIgnoreCase);
                    var name = Path.GetFileName(file);
                    if (isOwnDirectory && isTopLevel && marker is null && IsReservedWahuModName(name)) continue;
                    if (isOwnDirectory && isTopLevel && IsLegacyVhwuwaModFile(file, legacyBundle)) continue;
                    if (isOwnDirectory && isTopLevel && markerValid && owned.Contains(name)
                        && MatchesLegacyManagedFile(marker, "mods", file)) continue;
                    AddFile(file);
                }
            }
        }

        foreach (var name in ProxyLoaders)
        {
            var installed = Path.Combine(win64, name);
            if (!File.Exists(installed)) continue;
            if (legacyBundle && name.Equals("version.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (markerValid && File.Exists(Path.Combine(LoaderDir, name))
                && MatchesLegacyManagedFile(marker, "win64", installed)) continue;
            AddFile(installed);
        }
        foreach (var name in new[] { "verorg.dll", "WuWaVH.dll" })
        {
            var installed = Path.Combine(win64, name);
            if (markerValid && File.Exists(installed)
                && !MatchesLegacyManagedFile(marker, "win64", installed))
                AddFile(installed);
        }
        foreach (var path in ResourceMountConflictFiles(gamePath))
            AddFile(path);

        foreach (var name in KnownForeignWin64Files)
            AddFile(Path.Combine(win64, name));
        foreach (var dirName in KnownForeignWin64Dirs)
            AddTree(Path.Combine(win64, dirName));

        return files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void RemoveEmptyModDirectories(string gamePath)
    {
        var paks = PaksOf(gamePath);
        if (Directory.Exists(paks))
            foreach (var dir in EnumerateModFolders(paks))
                RemoveEmptyTree(dir);
        var win64 = Win64Of(gamePath);
        foreach (var name in KnownForeignWin64Dirs)
            RemoveEmptyTree(Path.Combine(win64, name));
        var resources = R29MountedPak.ResolveResourceDir(gamePath);
        if (Directory.Exists(resources) && !IsLinkedDirectory(resources))
        {
            foreach (var dir in Directory.EnumerateDirectories(resources, "*", SearchOption.TopDirectoryOnly))
            {
                var dirName = Path.GetFileName(dir);
                if (!IsStockResourceDirName(dirName) && !IsWahuManagedResourceDirName(dirName))
                    RemoveEmptyTree(dir);
            }
        }
    }

    private static void RemoveEmptyTree(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var dir in SafeEnumerateDirectories(root).OrderByDescending(x => x.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch { /* thư mục rỗng còn lại không được làm fail install */ }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root);
            }
            catch { /* best-effort */ }
        }
        catch { /* cleanup thư mục rỗng không phải lỗi cài đặt */ }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string root)
    {
        if (IsLinkedDirectory(root)) yield break;
        foreach (var directory in new[] { root }.Concat(SafeEnumerateDirectories(root)))
        {
            string[] files;
            try { files = Directory.GetFiles(directory, "*", SearchOption.TopDirectoryOnly); }
            catch { continue; }
            foreach (var file in files) yield return file;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] children;
            try { children = Directory.GetDirectories(current, "*", SearchOption.TopDirectoryOnly); }
            catch { continue; }
            foreach (var child in children)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(child); }
                catch { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                pending.Push(child);
                yield return child;
            }
        }
    }

    /// <summary>Tìm 1 file .sig gốc trong Paks\ để làm "hạt giống" cho .sig của mod (loader chỉ cần .sig TỒN TẠI).</summary>
    private static string? FindSeedSig(string paksDir)
    {
        var prefer = Path.Combine(paksDir, "pakchunk0optional-WindowsNoEditor.sig");
        if (File.Exists(prefer)) return prefer;
        try
        {
            return SafeEnumerateFiles(paksDir)
                .FirstOrDefault(file => Path.GetExtension(file).Equals(".sig", StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    private static Exception ManagedWriteException(string action, string path, Exception inner)
    {
        if (inner is UnauthorizedAccessException)
        {
            return new UnauthorizedAccessException(
                $"Windows từ chối quyền khi {action} '{path}'.\n" +
                "👉 Hãy đóng VHWuWa, nhấp chuột phải VHWuWa.exe và chọn 'Run as administrator' (Chạy với tư cách quản trị viên), rồi thử lại. " +
                "Nếu game nằm trong Program Files, hãy bảo đảm tài khoản Windows có quyền ghi vào thư mục game.",
                inner);
        }

        return new IOException(
            $"Không thể {action} '{path}'. File có thể đang bị game, launcher hoặc chương trình khác sử dụng.\n" +
            "👉 Hãy đóng hoàn toàn Wuthering Waves/launcher rồi thử lại. Nếu vẫn lỗi, hãy chạy VHWuWa bằng quyền Administrator.",
            inner);
    }

    private static void EnsureManagedTargetAvailable(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("File đích là symbolic link/reparse point: " + path);
            // Verify locks/permissions before deleting any old mod. Do not modify bytes here.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ManagedWriteException("kiểm tra file đích trước khi dọn mod", path, ex);
        }
    }

    private static void EnsureDirectoryWritable(string directory, string label)
    {
        string? probe = null;
        try
        {
            Directory.CreateDirectory(directory);
            probe = Path.Combine(directory, ".vhwuwa-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte(0);
            File.Delete(probe);
            probe = null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException($"ghi vào {label}", directory, ex);
        }
        finally
        {
            if (probe is not null)
            {
                try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            }
        }
    }

    private static void PrepareManagedDestination(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException("chuẩn bị ghi đè file", path, ex);
        }
    }

    private static void CopyManagedFileOverwrite(string source, string destination)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            PrepareManagedDestination(destination);
            File.Copy(source, destination, overwrite: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException("ghi đè file", destination, ex);
        }
    }

    private static void MoveManagedFileOverwrite(string source, string destination)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            PrepareManagedDestination(destination);
            File.Move(source, destination, overwrite: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException("ghi đè file", destination, ex);
        }
    }

    private static void DeleteManagedFile(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            PrepareManagedDestination(path);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException("xóa file cũ", path, ex);
        }
    }

    private static void WriteSig(string? seed, string dstSig)
    {
        if (seed is not null && File.Exists(seed))
        {
            CopyManagedFileOverwrite(seed, dstSig);
            return;
        }

        try
        {
            PrepareManagedDestination(dstSig);
            File.WriteAllBytes(dstSig, Array.Empty<byte>());   // placeholder rỗng
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw ManagedWriteException("ghi đè chữ ký file", dstSig, ex);
        }
    }

    public async Task<Result> UpdateTranslationPakAsync(string gamePath, NameVariant variant,
        CancellationToken ct = default)
    {
        LastAutoDeletedConflictCount = 0;
        try
        {
            if (R29MountedPak.ReleaseRequired(AppContext.BaseDirectory)
                || R29MountedPak.PackagePresent(AppContext.BaseDirectory))
            {
                if (variant != NameVariant.English)
                    return Result.Fail("R66 hiện chỉ có bản Việt hóa giữ tên quốc tế; chưa có Hán Việt tương thích.");
                return await InstallAsync(gamePath, variant, withFont: false, ct: ct);
            }
            var staged = StagedPakInspector.Inspect(AppContext.BaseDirectory);
            if (staged.Present && !staged.CanInstallToGame)
                return Result.Fail(staged.ShaVerified
                    ? "PAK R28 chưa được game PC chấp nhận (thử nghiệm: Corrupt pak index). Không ghi vào game."
                    : staged.Message);
            var status = GetStatus(gamePath);
            if (!status.Installed)
                return Result.Fail("Chưa phát hiện bản Việt hóa do VHWuWa cài trong thư mục game này.");
            // Mod/PAK có thể cập nhật khi game đang chạy. Nếu Windows thực sự
            // khóa một DLL/file đích thì thao tác ghi file bên dưới sẽ trả đúng lỗi I/O.
            using var operationLock = TryAcquireOperationLock(gamePath);
            if (operationLock is null)
                return Result.Fail("Đang có một tiến trình VHWuWa khác cài/gỡ/cập nhật. Hãy chờ tiến trình đó hoàn tất.");
            // The install/update path removes external loaders under the same operation
            // lock, after validating package, permissions and managed destinations.

            var srcPak = variant == NameVariant.English ? EnPak : HanVietPak;
            if (!File.Exists(srcPak))
                return Result.Fail($"Không tìm thấy pak biến thể đã chọn: {Path.GetFileName(srcPak)}");

            var mods = ModsOf(gamePath);
            CleanCorruptManagedMarkerIfNeeded(mods);
            var markerPath = Path.Combine(mods, MarkerName);
            var marker = ViethoaInstallMarker.Load(markerPath);
            var legacyBundle = IsLegacyVhwuwaBundle(gamePath, marker);
            if (marker is null && !legacyBundle && !File.Exists(Path.Combine(mods, PakName)))
                return Result.Fail("Thiếu thông tin quản lý bản Việt hóa; hãy dùng nút Cài Việt hóa.");

            marker ??= new ViethoaInstallMarker
            {
                PackageVersion = "",
                Variant = variant == NameVariant.English ? "en" : "hanviet",
                Font = File.Exists(Path.Combine(mods, "WahuFont_100_P.pak")) ? "WahuFont_100_P.pak" : null
            };

            var pakDst = Path.Combine(mods, PakName);
            var paks = PaksOf(gamePath);
            var win64 = Win64Of(gamePath);

            // Preflight trước khi purge: nếu package/quyền ghi chưa sẵn sàng thì
            // tuyệt đối không đụng vào mod/runtime cũ.
            EnsureDirectoryWritable(paks, "thư mục Paks của game");
            EnsureDirectoryWritable(mods, "thư mục mod của VHWuWa");
            EnsureDirectoryWritable(win64, "thư mục Win64 của game");
            EnsureManagedTargetAvailable(pakDst);
            EnsureManagedTargetAvailable(Path.ChangeExtension(pakDst, ".sig"));
            EnsureManagedTargetAvailable(markerPath);
            foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
                EnsureManagedTargetAvailable(Path.Combine(win64, dll));
            foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
            {
                var source = Path.Combine(LoaderDir, dll);
                if (!File.Exists(source))
                    return Result.Fail("Thiếu loader canonical để cập nhật nhanh: " + source);
            }

            string? preflightFontSource = null;
            string? preflightFontName = null;
            if (!string.IsNullOrWhiteSpace(marker.Font))
            {
                var requestedFont = Path.Combine(_contentDir, "font", Path.GetFileName(marker.Font));
                preflightFontSource = File.Exists(requestedFont) ? requestedFont : FindFontPak();
                if (preflightFontSource is null)
                    return Result.Fail("Thiếu font đã cài để tự phục hồi; chưa dọn mod/file cũ.");
                preflightFontName = Path.GetFileName(preflightFontSource);
            }

            // Only accept cancellation before modifying game files.
            ct.ThrowIfCancellationRequested();
            RemoveEmptyModDirectories(gamePath);

            // Cập nhật nhanh có quyền tự chữa bản cài. Nếu mod khác đã
            // ghi đè PAK/loader hoặc chèn bundle xung đột, dọn đúng tập file
            // detector nhận diện rồi ghi lại PAK canonical của release.
            var conflicts = FindConflicts(gamePath);
            var scanError = conflicts.FirstOrDefault(x =>
                x.StartsWith("Không thể kiểm tra mod:", StringComparison.OrdinalIgnoreCase));
            if (scanError is not null)
                return Result.Fail(scanError);
            // User opted into automatic cleanup for ALL conflicting mods,
            // including their own, on each install/update. Never alter stock game files.
            var autoCleanup = AutoDeactivateConflictingMods(gamePath, includeOldWahu: false);
            if (!autoCleanup.Success)
                return autoCleanup;
            Directory.CreateDirectory(mods);

            string? repairedFontSource = preflightFontSource;
            string? repairedFontName = preflightFontName;
            await Task.Run(() =>
            {
                var seedSig = FindSeedSig(paks);

                var temp = pakDst + ".update-" + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(srcPak, temp, true);
                    if (!string.Equals(ViethoaInstallMarker.Sha256(srcPak), ViethoaInstallMarker.Sha256(temp),
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("SHA-256 của PAK tạm không khớp nguồn.");
                    MoveManagedFileOverwrite(temp, pakDst);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                }

                if (!string.Equals(ViethoaInstallMarker.Sha256(srcPak), ViethoaInstallMarker.Sha256(pakDst),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Hậu kiểm SHA-256 PAK đang hoạt động thất bại.");

                // Self-heal chữ ký PAK nếu mod cũ đã xóa/ghi đè.
                var pakSig = Path.ChangeExtension(pakDst, ".sig");
                WriteSig(seedSig, pakSig);

                // Self-heal font đang được marker quản lý. Nếu package hiện tại chỉ
                // còn một font canonical khác tên, dùng font đó và cập nhật marker.
                if (!string.IsNullOrWhiteSpace(marker.Font))
                {
                    var fontSource = repairedFontSource
                        ?? throw new InvalidOperationException("Preflight font không hợp lệ.");
                    repairedFontName ??= Path.GetFileName(fontSource);
                    var fontDst = Path.Combine(mods, repairedFontName);
                    CopyManagedFileOverwrite(fontSource, fontDst);
                    WriteSig(seedSig, Path.ChangeExtension(fontDst, ".sig"));
                    marker.Font = repairedFontName;
                    marker.Track("mods", fontDst);
                    marker.Track("mods", Path.ChangeExtension(fontDst, ".sig"));
                }

                // Self-heal loader: quick update không được để thiếu loader sau khi
                // đã dọn proxy/version.dll của mod khác.
                foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
                {
                    var source = Path.Combine(LoaderDir, dll);
                    if (!File.Exists(source))
                        throw new FileNotFoundException("Thiếu loader canonical để tự phục hồi.", source);
                    var destination = Path.Combine(win64, dll);
                    CopyManagedFileOverwrite(source, destination);
                    marker.Track("win64", destination);
                }

                marker.PackageVersion = CurrentPackageVersion();
                marker.Variant = variant == NameVariant.English ? "en" : "hanviet";
                marker.Track("mods", pakDst);
                marker.Track("mods", pakSig);
                PrepareManagedDestination(markerPath);
                marker.Save(markerPath);
            }, CancellationToken.None);

            var verifyErrors = VerifyInstallation(
                gamePath, srcPak, variant, repairedFontSource, repairedFontName);
            if (verifyErrors.Count > 0)
                return Result.Fail("Cập nhật nhanh đã ghi file nhưng hậu kiểm self-heal thất bại:\n- "
                    + string.Join("\n- ", verifyErrors));

            _log.Info("Viethoa", $"Đã cập nhật nhanh {PakName} ({variant}), tự chữa loader/font/.sig và đồng bộ marker SHA.");
            return Result.Ok();
        }
        catch (OperationCanceledException) { return Result.Fail("Đã hủy cập nhật PAK."); }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("Viethoa", "Cập nhật PAK bị Windows từ chối quyền: " + ex.Message, ex);
            return Result.Fail(ex.Message, ex);
        }
        catch (IOException ex)
        {
            _log.Error("Viethoa", "Cập nhật PAK không thể ghi đè file: " + ex.Message, ex);
            return Result.Fail(ex.Message, ex);
        }
        catch (Exception ex)
        {
            _log.Error("Viethoa", "Cập nhật PAK thất bại: " + ex.Message, ex);
            return Result.Fail("Cập nhật PAK thất bại: " + ex.Message, ex);
        }
    }

    public async Task<Result> InstallAsync(string gamePath, NameVariant variant, bool withFont,
        IProgress<InstallProgress>? progress = null, CancellationToken ct = default)
    {
        LastAutoDeletedConflictCount = 0;
        try
        {
            if (R29MountedPak.ReleaseRequired(AppContext.BaseDirectory)
                || R29MountedPak.PackagePresent(AppContext.BaseDirectory))
            {
                if (!R29MountedPak.PackageVerified(AppContext.BaseDirectory))
                    return Result.Fail("R66 thiếu gói hoặc SHA-256 sai; chưa thay đổi file game.");
                if (!File.Exists(DefaultR29FontPak))
                    return Result.Fail("Thiếu bộ font Việt đầy đủ B119; chưa thay đổi file game.");
                try { R29FontComposition.VerifyDefault(DefaultR29FontPak); }
                catch (Exception ex) { return Result.Fail("Bộ font Việt B119 không hợp lệ; chưa ghi file game: " + ex.Message); }
                // R29 mount/PAK edits must not race the game/launcher while files are in use.
                // The legacy v3.7 branch has its own compatibility behavior.
                if (EnsureGameClosedForInstall(gamePath))
                    return Result.Fail("Game Wuthering Waves đang chạy và không thể tự đóng. Hãy đóng hẳn game rồi cài/cập nhật R66.");

                using var r29Lock = TryAcquireOperationLock(gamePath);
                if (r29Lock is null)
                    return Result.Fail("Đang có thao tác cài/gỡ khác. Hãy thử lại.");
                ct.ThrowIfCancellationRequested();
                var gamePreflight = R29MountedPak.PreflightGame(AppContext.BaseDirectory, gamePath);
                if (!gamePreflight.Success)
                    return gamePreflight;

                // v3.0.25: permanently purge old WAHU-owned legacy/partial files.
                // Unrelated third-party conflicts still leave the game via SHA-verified quarantine.
                var uidBefore = R29UidMountedPak.Inspect(gamePath);
                var priorQuarantine = LastQuarantineDirectory;
                var cleanup = AutoDeactivateConflictingMods(gamePath, includeOldWahu: true);
                var newQuarantine = string.Equals(priorQuarantine, LastQuarantineDirectory,
                    StringComparison.OrdinalIgnoreCase) ? null : LastQuarantineDirectory;
                if (!cleanup.Success)
                    return FailR29AndRestoreOldMods(gamePath, newQuarantine,
                        cleanup.Error ?? "Không thể dọn mod cũ.");

                var textWasInstalled = R29MountedPak.IsInstalled(gamePath);
                var installed = await Task.Run(() =>
                    R29MountedPak.Install(AppContext.BaseDirectory, gamePath), CancellationToken.None);
                if (!installed.Success)
                    return FailR29AndRestoreOldMods(gamePath, newQuarantine,
                        installed.Error ?? "Không thể cài R66.");

                var fontInstalled = await Task.Run(() =>
                    R29FontMountedPak.EnsureForTranslationInstallAsync(gamePath, DefaultR29FontPak), CancellationToken.None);
                if (!fontInstalled.Success)
                {
                    var reason = "Đã dừng vì không cài được bộ font Việt đầy đủ B119: " + fontInstalled.Error;
                    if (!textWasInstalled)
                    {
                        var rollback = R29MountedPak.Uninstall(gamePath);
                        if (!rollback.Success)
                            reason += "\nKhông thể hoàn tác Mount R66: " + rollback.Error;
                    }
                    return FailR29AndRestoreOldMods(gamePath, newQuarantine, reason);
                }

                var uidRebuilt = await Task.Run(() => R29UidMountedPak.RebuildIfInstalled(
                    AppContext.BaseDirectory, gamePath, uidBefore), CancellationToken.None);
                if (!uidRebuilt.Success)
                    return Result.Fail("Đã cài R66 nhưng lớp UID cũ còn che bản dịch mới: " + uidRebuilt.Error);

                progress?.Report(new InstallProgress(100, "Đã cài R66 và kiểm tra bộ font tiếng Việt", 2, 2));
                return Result.Ok();
            }
            var staged = StagedPakInspector.Inspect(AppContext.BaseDirectory);
            if (staged.Present && !staged.CanInstallToGame)
                return Result.Fail(staged.ShaVerified
                    ? "PAK R28 chưa được game PC chấp nhận (thử nghiệm: Corrupt pak index). Không ghi vào game."
                    : staged.Message);
            var win64 = Win64Of(gamePath);
            if (!File.Exists(Path.Combine(win64, "Client-Win64-Shipping.exe")))
                return Result.Fail("Không thấy Client-Win64-Shipping.exe — hãy chọn đúng thư mục game (chứa Client\\).");

            var paks = PaksOf(gamePath);
            if (!Directory.Exists(paks))
                return Result.Fail("Không thấy Client\\Content\\Paks — thư mục game không hợp lệ.");

            if (EnsureGameClosedForInstall(gamePath))
                return Result.Fail("Game Wuthering Waves đang chạy. Hãy đóng hẳn game rồi cài đặt.");

            using var operationLock = TryAcquireOperationLock(gamePath);
            if (operationLock is null)
                return Result.Fail("Đang có một tiến trình VHWuWa khác cài/gỡ. Hãy chờ tiến trình đó hoàn tất.");

            // The install/update path removes external loaders under the same operation
            // lock, after validating package, permissions and managed destinations.

            var content = InspectContent();
            if (!content.Ready)
                return Result.Fail("Thiếu nội dung Việt hóa (thư mục content\\ chưa đủ pak/loader).");

            var srcPak = variant == NameVariant.English ? EnPak : HanVietPak;
            if (!File.Exists(srcPak))
                return Result.Fail($"Không tìm thấy pak biến thể đã chọn: {Path.GetFileName(srcPak)}");
            if (withFont && content.FontPak is null)
                return Result.Fail("Đã chọn cài font nhưng package hiện tại không có PAK font.");

            var mods = ModsOf(gamePath);
            // Preflight quyền ghi trước khi purge bất kỳ mod/file cũ nào.
            EnsureDirectoryWritable(paks, "thư mục Paks của game");
            EnsureDirectoryWritable(mods, "thư mục mod của VHWuWa");
            EnsureDirectoryWritable(win64, "thư mục Win64 của game");
            EnsureManagedTargetAvailable(Path.Combine(mods, PakName));
            EnsureManagedTargetAvailable(Path.Combine(mods, Path.ChangeExtension(PakName, ".sig")));
            EnsureManagedTargetAvailable(Path.Combine(mods, MarkerName));
            foreach (var loader in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
                EnsureManagedTargetAvailable(Path.Combine(win64, loader));
            if (withFont && content.FontPak is not null)
            {
                var selectedFont = Path.Combine(mods, Path.GetFileName(content.FontPak));
                EnsureManagedTargetAvailable(selectedFont);
                EnsureManagedTargetAvailable(Path.ChangeExtension(selectedFont, ".sig"));
            }

            // Only accept cancellation before modifying game files.
            ct.ThrowIfCancellationRequested();
            RemoveEmptyModDirectories(gamePath);

            var conflicts = FindConflicts(gamePath);
            var scanError = conflicts.FirstOrDefault(x =>
                x.StartsWith("Không thể kiểm tra mod:", StringComparison.OrdinalIgnoreCase));
            if (scanError is not null)
                return Result.Fail(scanError);
            var autoCleanup = AutoDeactivateConflictingMods(gamePath, includeOldWahu: false);
            if (!autoCleanup.Success)
                return autoCleanup;
            Directory.CreateDirectory(mods);

            CleanCorruptManagedMarkerIfNeeded(mods);
            var existingMarker = ViethoaInstallMarker.Load(Path.Combine(mods, MarkerName));
            var legacyBundle = IsLegacyVhwuwaBundle(gamePath, existingMarker);
            string? fontName = (withFont && content.FontPak is not null)
                ? Path.GetFileName(content.FontPak) : null;

            await Task.Run(() =>
            {
                // Quyền ghi đã được preflight trước purge. Từ đây operation phải chạy
                // đến hậu kiểm để tránh trạng thái nửa cài nếu người dùng bấm Hủy.
                // Giữ các file đích hiện tại để ghi đè trực tiếp. Chỉ xóa file managed
                // cũ không còn thuộc cấu hình mới (ví dụ font cũ khi đổi/bỏ font).
                var owned = OwnedModFiles(mods);
                var keepOwned = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    PakName,
                    Path.ChangeExtension(PakName, ".sig"),
                    MarkerName
                };
                if (fontName is not null)
                {
                    keepOwned.Add(fontName);
                    keepOwned.Add(Path.ChangeExtension(fontName, ".sig"));
                }

                foreach (var old in Directory.EnumerateFiles(mods, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(old);
                    if (owned.Contains(name) && !keepOwned.Contains(name))
                        DeleteManagedFile(old);
                }

                var seedSig = FindSeedSig(paks);

                // 1) PAK bản dịch + .sig: luôn ghi đè bản VHWuWa cũ.
                var pakDst = Path.Combine(mods, PakName);
                CopyManagedFileOverwrite(srcPak, pakDst);
                WriteSig(seedSig, Path.ChangeExtension(pakDst, ".sig"));
                progress?.Report(new InstallProgress(40, PakName, 1, fontName is null ? 2 : 3));

                // 2) Font pak + .sig: luôn ghi đè bản VHWuWa cũ.
                if (fontName is not null)
                {
                    var fontDst = Path.Combine(mods, fontName);
                    CopyManagedFileOverwrite(content.FontPak!, fontDst);
                    WriteSig(seedSig, Path.ChangeExtension(fontDst, ".sig"));
                    progress?.Report(new InstallProgress(70, fontName, 2, 3));
                }

                // 3) Loader vào Win64 (backup version.dll gốc 1 lần).
                var verOrig = Path.Combine(win64, "version.dll");
                var verBak = Path.Combine(win64, "version_goc.dll");
                var versionAlreadyManaged = existingMarker is not null
                    && File.Exists(verOrig)
                    && MatchesLegacyManagedFile(existingMarker, "win64", verOrig);
                if (File.Exists(verOrig) && !File.Exists(verBak) && !legacyBundle && !versionAlreadyManaged)
                {
                    try { File.Copy(verOrig, verBak, false); }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        throw ManagedWriteException("tạo bản sao loader gốc", verBak, ex);
                    }
                }

                foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
                {
                    var source = Path.Combine(LoaderDir, dll);
                    var destination = Path.Combine(win64, dll);
                    CopyManagedFileOverwrite(source, destination);
                }
                progress?.Report(new InstallProgress(100, "loader", fontName is null ? 2 : 3, fontName is null ? 2 : 3));

                // Marker v2 lưu SHA-256 của từng file do app quản lý. Khi mod khác
                // ghi đè đúng tên file, app sẽ cảnh báo và không xóa nhầm lúc gỡ.
                var marker = new ViethoaInstallMarker
                {
                    PackageVersion = CurrentPackageVersion(),
                    Variant = variant == NameVariant.English ? "en" : "hanviet",
                    Font = fontName
                };
                marker.Track("mods", pakDst);
                marker.Track("mods", Path.ChangeExtension(pakDst, ".sig"));
                if (fontName is not null)
                {
                    marker.Track("mods", Path.Combine(mods, fontName));
                    marker.Track("mods", Path.Combine(mods, Path.ChangeExtension(fontName, ".sig")));
                }
                foreach (var dll in new[] { "version.dll", "verorg.dll", "WuWaVH.dll" })
                    marker.Track("win64", Path.Combine(win64, dll));

                var markerPath = Path.Combine(mods, MarkerName);
                PrepareManagedDestination(markerPath);
                marker.Save(markerPath);
            }, CancellationToken.None);

            var verifyErrors = VerifyInstallation(
                gamePath, srcPak, variant, fontName is null ? null : content.FontPak, fontName);
            if (verifyErrors.Count > 0)
            {
                var detail = string.Join("\n- ", verifyErrors);
                _log.Error("Viethoa", "Hậu kiểm cài đặt thất bại:\n- " + detail);
                return Result.Fail("Cài chưa đầy đủ, hậu kiểm file thất bại:\n- " + detail
                    + "\nĐừng mở game; hãy bấm Gỡ Việt hóa rồi cài lại.");
            }
            progress?.Report(new InstallProgress(100, "Hậu kiểm dung lượng + SHA-256: đạt",
                fontName is null ? 6 : 8, fontName is null ? 6 : 8));

            _log.Info("Viethoa", $"Đã cài và hậu kiểm Việt hóa ({variant}) vào {gamePath}");
            return Result.Ok();
        }
        catch (OperationCanceledException) { return Result.Fail("Đã hủy cài đặt."); }
        catch (UnauthorizedAccessException ex)
        {
            _log.Error("Viethoa", "Cài đặt bị Windows từ chối quyền: " + ex.Message, ex);
            return Result.Fail(ex.Message, ex);
        }
        catch (IOException ex)
        {
            _log.Error("Viethoa", "Cài đặt không thể ghi đè file: " + ex.Message, ex);
            return Result.Fail(ex.Message, ex);
        }
        catch (Exception ex)
        {
            _log.Error("Viethoa", "Cài đặt thất bại: " + ex.Message, ex);
            return Result.Fail("Cài đặt thất bại: " + ex.Message, ex);
        }
    }

    public async Task<Result> UninstallAsync(string gamePath, bool forceRemoveChangedFiles = false,
        CancellationToken ct = default)
    {
        try
        {
            if (EnsureGameClosedForInstall(gamePath))
                return Result.Fail("Game Wuthering Waves đang chạy. Hãy đóng hẳn game rồi mới gỡ Việt hóa.");
            if (R29MountedPak.IsInstalled(gamePath) || R29MountedPak.IsKnownPriorInstalled(gamePath)
                || R29MountedPak.HasAnyFiles(gamePath) || R29FontMountedPak.HasAnyFiles(gamePath)
                || R29UidMountedPak.HasAnyFiles(gamePath))
            {
                using var r29Lock = TryAcquireOperationLock(gamePath);
                if (r29Lock is null)
                    return Result.Fail("Đang có thao tác cài/gỡ khác. Không xóa PAK R66.");
                var removeUid = await Task.Run(() => R29UidMountedPak.Remove(gamePath), ct);
                if (!removeUid.Success) return removeUid;
                var removeFont = await Task.Run(() => R29FontMountedPak.Remove(gamePath), ct);
                if (!removeFont.Success) return removeFont;
                return await Task.Run(() => R29MountedPak.Uninstall(gamePath), ct);
            }
            var win64 = Win64Of(gamePath);
            var modsPath = ModsOf(gamePath);
            CleanCorruptManagedMarkerIfNeeded(modsPath);
            if (!GetStatus(gamePath).Installed && !File.Exists(Path.Combine(modsPath, PakName)))
                return Result.Fail("Chưa phát hiện bản Việt hóa do VHWuWa cài trong thư mục game này.");
            if (IsGameRunning())
                return Result.Fail("Game Wuthering Waves đang chạy. Hãy đóng hẳn game rồi mới gỡ.");

            using var operationLock = TryAcquireOperationLock(gamePath);
            if (operationLock is null)
                return Result.Fail("Đang có một tiến trình VHWuWa khác cài/gỡ. Hãy chờ tiến trình đó hoàn tất.");

            var verifiedMarker = ViethoaInstallMarker.Load(Path.Combine(modsPath, MarkerName));
            if (verifiedMarker is null && !IsLegacyVhwuwaBundle(gamePath, null) && !File.Exists(Path.Combine(modsPath, PakName)))
                return Result.Fail("Không đủ bằng chứng đây là bản Việt hóa WAHU.");

            var changedFiles = FindManagedFileChanges(gamePath);
            if (changedFiles.Count > 0)
                _log.Warn("Viethoa", $"Tự động gỡ {changedFiles.Count} file do VHWuWa quản lý đã bị thay đổi.");

            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var mods = ModsOf(gamePath);
                var owned = OwnedModFiles(mods);

                foreach (var dll in new[] { "WuWaVH.dll", "verorg.dll" })
                {
                    var p = Path.Combine(win64, dll);
                    if (File.Exists(p)) DeleteManagedFile(p);
                }

                var ver = Path.Combine(win64, "version.dll");
                var verBak = Path.Combine(win64, "version_goc.dll");
                var officialVersionDll = LatestOfficialManifestContains(
                    gamePath, "Client/Binaries/Win64/version.dll");
                if (File.Exists(verBak))
                {
                    if (officialVersionDll == true)
                    {
                        CopyManagedFileOverwrite(verBak, ver);
                        DeleteManagedFile(verBak);
                    }
                    else
                    {
                        DeleteManagedFile(ver);
                    }
                }
                else
                {
                    DeleteManagedFile(ver);
                }

                DeleteManagedFile(Path.Combine(win64, "wahu_loader_log.txt"));

                if (Directory.Exists(mods))
                {
                    foreach (var file in Directory.EnumerateFiles(mods, "*", SearchOption.TopDirectoryOnly))
                    {
                        var name = Path.GetFileName(file);
                        if (owned.Contains(name) && !name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase))
                            DeleteManagedFile(file);
                    }
                    var markerPath = Path.Combine(mods, MarkerName);
                    if (File.Exists(markerPath)) DeleteManagedFile(markerPath);
                    if (!Directory.EnumerateFileSystemEntries(mods).Any()) Directory.Delete(mods);
                }
            }, ct);
            _log.Info("Viethoa", "Đã gỡ Việt hóa: " + gamePath);
            return Result.Ok();
        }
        catch (Exception ex)
        {
            _log.Error("Viethoa", "Gỡ cài đặt thất bại: " + ex.Message, ex);
            return Result.Fail("Gỡ cài đặt thất bại: " + ex.Message, ex);
        }
    }
}
