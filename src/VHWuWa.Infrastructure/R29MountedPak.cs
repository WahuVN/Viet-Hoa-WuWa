using System.Security.Cryptography;
using System.Text;
using VHWuWa.Core.Models;

namespace VHWuWa.Infrastructure;

/// <summary>
/// PC R29 loader-free game-resource mount. The archive was repacked from R28 with the
/// same KuroV12 plaintext-index/mount-point envelope as the working phone and PC 3.7
/// versions. Runtime QA on the pinned PC build showed localized login UI.
/// This installer NEVER modifies official MountLang_*.txt, stock PAKs or Win64 DLLs.
/// </summary>
public static class R29MountedPak
{
    // Historical class name is kept for upgrade compatibility; these values
    // define the CURRENT translation release shipped by the application.
    public const string Release = "R66";
    public const string ResourceVersion = "4.0.12";
    public const string ArchiveName = "Vietnamese_R66_99_P.pak";
    public const string ArchiveSha256 = "A08C46BEE6F8C41D3DFBA53CC8B503486F1C60224ED1BC3C2E83BAF8CE366368";
    public const long ArchiveBytes = 127003459;

    private static readonly HashSet<string> KnownPriorArchiveSha256 = new(StringComparer.OrdinalIgnoreCase)
    {
        "C5B22FA5D4E9A3949ADC6482789B2D9295AF05274F2F58D5648EBF832A98E5B8", // public v3.0.26
        "BE3E6CAB3E3F3494BF71EFCC316AA60BE72877F8F313B9C25323778CD48CB538", // R51
        "976C18FA63FFB90035F71351613DD521A1C1D9A17ACB55B5F8BFF5BB0F15C920", // R58
        "1BFAE13714753893349F44B9A567A91CFA4475062770E1B3DC83F21BF722921C", // R59 V12
        "6A778C1A56279932C2CFF4456B1F56A486E126AAEFAC51AF63ED52D1C89598CF", // R60 B21
        "ECA41CBB2D0F155158737F449C8A6E7B39624938C385555C8CB6B197CBAE3265", // R61
        "CAA3804C3964D974E15A943050C36D46FA007CF89B2CFA3E8158A99E3C6C62A7", // R62
        "E2AA88A53D01BADD8E2BE0AD5CD003FD3CE385D518C3195C5CC6084BB412A454", // R63 / v3.0.27
        "EF859FD0C3DB9F191EF3BFF13EFAA684EB508C06D37DBB36E31E4A6A09CADCFC", // R64 / public v3.0.28
        "8B701DDEF3D8150B97FC8A1F58F9622850FEA295B794EF800A4FF5174D361207", // R65 / public v3.0.31
    };

    private const string StagedPakName = "Vietnamese_99_P.pak";
    private const string StagedSigName = "Vietnamese_99_P.sig";
    private const string SidecarName = "Vietnamese.txt";

    public static string Source(string appDirectory) =>
        Path.Combine(appDirectory, "content", ResourceVersion, ArchiveName);

    public static string ResolveResourceDir(string gameRoot)
    {
        var resourcesRoot = Path.Combine(gameRoot, "Client", "Saved", "Resources");
        try
        {
            if (Directory.Exists(resourcesRoot))
            {
                Version? bestPopulated = null;
                string? bestPopulatedPath = null;
                Version? bestAny = null;
                string? bestAnyPath = null;
                foreach (var dir in Directory.EnumerateDirectories(resourcesRoot, "*", SearchOption.TopDirectoryOnly))
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    var name = Path.GetFileName(dir);
                    if (!Version.TryParse(name, out var ver)) continue;
                    var hasStock = Directory.Exists(Path.Combine(dir, "Mount"))
                        || Directory.Exists(Path.Combine(dir, "Resource"))
                        || Directory.Exists(Path.Combine(dir, "ResManifest"))
                        || Directory.EnumerateDirectories(dir, "Lang_*", SearchOption.TopDirectoryOnly).Any();
                    if (hasStock && (bestPopulated is null || ver > bestPopulated))
                    {
                        bestPopulated = ver;
                        bestPopulatedPath = dir;
                    }
                    if (bestAny is null || ver > bestAny)
                    {
                        bestAny = ver;
                        bestAnyPath = dir;
                    }
                }
                if (bestPopulatedPath is not null) return bestPopulatedPath;
                if (bestAnyPath is not null) return bestAnyPath;
            }
        }
        catch { }
        return Path.Combine(resourcesRoot, "3.8.0");
    }

    private static string GameResourceDir(string gameRoot) => ResolveResourceDir(gameRoot);

    private static string MountDir(string gameRoot) =>
        Path.Combine(GameResourceDir(gameRoot), "Mount");

    private static string DestinationDir(string gameRoot) =>
        Path.Combine(GameResourceDir(gameRoot), "Vietnamese");

    private static string DestinationPak(string gameRoot) =>
        Path.Combine(DestinationDir(gameRoot), StagedPakName);

    private static string DestinationSig(string gameRoot) =>
        Path.Combine(DestinationDir(gameRoot), StagedSigName);

    private static string DestinationMount(string gameRoot) =>
        Path.Combine(MountDir(gameRoot), SidecarName);

    /// <summary>
    /// Finds the English-language SIG in either a numbered patch directory or
    /// Lang_en/Base (used by full installs without incremental language patches).
    /// </summary>
    public static string? StockSig(string gameRoot)
    {
        var langEn = Path.Combine(GameResourceDir(gameRoot), "Lang_en");
        if (!Directory.Exists(langEn)) return MountedLanguageFallbackSig(gameRoot);
        string? latest = null;
        string? baseSig = null;
        Version? latestVersion = null;
        foreach (var dir in Directory.EnumerateDirectories(langEn, "*", SearchOption.TopDirectoryOnly))
        {
            var candidate = Path.Combine(dir, "pakchunk10-WindowsNoEditor_P.sig");
            if (!File.Exists(candidate) || new FileInfo(candidate).Length == 0) continue;
            var name = Path.GetFileName(dir);
            if (name.Equals("Base", StringComparison.OrdinalIgnoreCase))
            {
                baseSig = candidate;
                continue;
            }
            if (!Version.TryParse(name, out var version)) continue;
            if (latestVersion is null || version.CompareTo(latestVersion) > 0)
            {
                latest = candidate;
                latestVersion = version;
            }
        }
        if (latest is not null) return latest;
        var rootSig = Path.Combine(langEn, "pakchunk10-WindowsNoEditor_P.sig");
        return baseSig ?? (File.Exists(rootSig) && new FileInfo(rootSig).Length > 0
            ? rootSig : MountedLanguageFallbackSig(gameRoot));
    }

    /// <summary>
    /// Steam users can have only JA/KR/ZH voice resources. When EN SIG is
    /// absent, accept an existing language SIG only if the official
    /// MountLang_*.txt explicitly binds its exact relative PAK path and SHA-1.
    /// Never fabricate a SIG, use arbitrary RoleVoice signatures, or change
    /// any stock MountLang file.
    /// </summary>
    private static string? MountedLanguageFallbackSig(string gameRoot)
    {
        try
        {
            var resources = GameResourceDir(gameRoot);
            var mounts = MountDir(gameRoot);
            if (!Directory.Exists(mounts)) return null;

            foreach (var mountFile in Directory.EnumerateFiles(mounts, "MountLang_*.txt")
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var language = Path.GetFileNameWithoutExtension(mountFile);
                if (!language.StartsWith("MountLang_", StringComparison.OrdinalIgnoreCase))
                    continue;
                var suffix = language["MountLang_".Length..];
                if (suffix.Length is < 2 or > 8 ||
                    !suffix.All(c => char.IsAsciiLetter(c) || c == '_'))
                    continue;
                var langFolder = "Lang_" + suffix;
                var langRoot = Path.GetFullPath(Path.Combine(resources, langFolder));
                if (!Directory.Exists(langRoot)) continue;
                if (HasReparsePoint(mountFile) || HasReparsePoint(langRoot)) continue;

                var content = File.ReadAllLines(mountFile);
                if (!content.Any(x => x.Trim() == "::Mount::")) continue;
                foreach (var line in content.AsEnumerable().Reverse())
                {
                    var fields = line.Split(',');
                    if (fields.Length < 4) continue;
                    var mountPath = fields[0].Trim().Replace('/', Path.DirectorySeparatorChar);
                    if (!mountPath.StartsWith(langFolder + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    if (!System.Text.RegularExpressions.Regex.IsMatch(
                            mountPath,
                            @"^Lang_[A-Za-z_]{2,8}\\(?:Base|[0-9]+(?:\.[0-9]+)*)\\pakchunk[0-9]+-WindowsNoEditor(?:_P)?$",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        continue;
                    var expectedSha1 = fields[3].Trim();
                    if (expectedSha1.Length != 40 ||
                        !expectedSha1.All(Uri.IsHexDigit)) continue;
                    var signature = Path.GetFullPath(Path.Combine(resources, mountPath + ".sig"));
                    if (!signature.StartsWith(langRoot + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(signature) || HasReparsePoint(signature) ||
                        new FileInfo(signature).Length == 0) continue;
                    if (Sha(signature, HashAlgorithmName.SHA1)
                        .Equals(expectedSha1, StringComparison.OrdinalIgnoreCase))
                        return signature;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or InvalidDataException)
        {
            return null;
        }
        return null;
    }

    private static string OfficialMount(string gameRoot) =>
        Path.Combine(MountDir(gameRoot), "MountLang_en.txt");

    private static bool HasReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }

    private static string Sha(string path, HashAlgorithmName algorithm)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(algorithm == HashAlgorithmName.SHA1
            ? SHA1.HashData(input)
            : SHA256.HashData(input));
    }

    private static bool ShaMatches(string path, string expected) =>
        File.Exists(path) && Sha(path, HashAlgorithmName.SHA256)
            .Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static string SidecarText(string pakSha1, string sigSha1) =>
        "::Mount::\r\nVietnamese/Vietnamese_99_P,99,"
        + pakSha1 + "," + sigSha1 + ",,\r\n::Del::\r\n";

    public static bool PackagePresent(string appDirectory) => File.Exists(Source(appDirectory));

    /// <summary>
    /// All releases since 3.0.19 using R29 must never fall back to stale 3.7 loader/PAK files
    /// left behind by the 3.0.18 in-place updater if R29 content is missing.
    /// The release marker is also shipped with the final ZIP.
    /// </summary>
    public static bool VersionRequiresR29(Version? version) =>
        version is { Major: 3 } && (version.Minor > 0 || (version.Minor == 0 && version.Build >= 19));

    public static bool ReleaseRequired(string appDirectory)
    {
        if (File.Exists(Path.Combine(appDirectory, "content", "r66-release.json")))
            return true;
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.GetName();
        return string.Equals(entry?.Name, "VHWuWa", StringComparison.OrdinalIgnoreCase)
            && VersionRequiresR29(entry?.Version);
    }

    public static bool PackageVerified(string appDirectory)
    {
        try
        {
            var file = Source(appDirectory);
            return File.Exists(file) && new FileInfo(file).Length == ArchiveBytes
                && ShaMatches(file, ArchiveSha256)
                && PakV12Converter.TryVerifyV12(file, out _);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }


    public static bool HasAnyFiles(string gameRoot)
    {
        try
        {
            return File.Exists(DestinationMount(gameRoot))
                || File.Exists(DestinationPak(gameRoot))
                || File.Exists(DestinationSig(gameRoot))
                || Directory.Exists(DestinationDir(gameRoot));
        }
        catch { return false; }
    }

    public static bool IsInstalled(string gameRoot)
    {
        try
        {
            var pak = DestinationPak(gameRoot);
            var sig = DestinationSig(gameRoot);
            var sidecar = DestinationMount(gameRoot);
            if (!File.Exists(pak) || !File.Exists(sig) || !File.Exists(sidecar)
                || new FileInfo(pak).Length != ArchiveBytes
                || !ShaMatches(pak, ArchiveSha256)
                || !PakV12Converter.TryVerifyV12(pak, out _)) return false;
            var expected = SidecarText(Sha(pak, HashAlgorithmName.SHA1),
                Sha(sig, HashAlgorithmName.SHA1));
            return string.Equals(File.ReadAllText(sidecar, Encoding.UTF8), expected,
                StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }


    private static void PrepareForOverwrite(string path)
    {
        if (!File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Không ghi đè liên kết/reparse point: " + path);
        var cleaned = attributes
            & ~FileAttributes.ReadOnly
            & ~FileAttributes.Hidden
            & ~FileAttributes.System;
        if (cleaned != attributes) File.SetAttributes(path, cleaned);
    }

    private static bool HasUnsafeAncestor(string path, string gameRoot)
    {
        var root = Path.GetFullPath(gameRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Path.GetFullPath(path);
        while (current.StartsWith(root + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase)
               || current.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.Exists(current) || Directory.Exists(current))
                && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
            if (current.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)) break;
            current = parent;
        }
        return false;
    }

    // Read-only preflight before auto-cleanup: a missing stock SIG or invalid
    // game path must never cause the installer to remove existing mods first.
    public static Result PreflightGame(string appDirectory, string gameRoot)
    {
        try
        {
            if (!PackageVerified(appDirectory))
                return Result.Fail("R66 thiếu gói hoặc SHA-256 sai; chưa dọn mod.");
            // Custom R29 uses its own empty sidecar SIG. Runtime QA on 3.8.15 proved
            // Kuro V12 + placeholder SIG is mounted, while copying an unrelated stock
            // language SIG is unnecessary and can make provenance ambiguous.
            if (new[] { DestinationDir(gameRoot), MountDir(gameRoot) }
                .Any(p => HasUnsafeAncestor(p, gameRoot)))
                return Result.Fail("Đường dẫn tài nguyên chứa liên kết ngoài; chưa dọn mod.");
            return Result.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidDataException)
        {
            return Result.Fail("Không kiểm tra được tài nguyên game: " + ex.Message, ex);
        }
    }

    public static Result Install(string appDirectory, string gameRoot)
    {
        var staged = new List<string>();
        var old = new List<(string Destination, string Backup)>();
        var installed = new List<string>();
        try
        {
            if (!PackageVerified(appDirectory))
                return Result.Fail("R66 thiếu gói hoặc SHA-256 sai. Không thay đổi file game.");
            var pak = DestinationPak(gameRoot);
            var sig = DestinationSig(gameRoot);
            var sidecar = DestinationMount(gameRoot);
            var destinations = new[] { pak, sig, sidecar };
            if (destinations.Any(p => HasUnsafeAncestor(p, gameRoot)))
                return Result.Fail("Thư mục Việt hóa chứa liên kết ngoài; từ chối ghi đè.");

            // Clean any blocking directory or stale/foreign file at our managed paths and overwrite cleanly.
            foreach (var target in new[] { DestinationDir(gameRoot), MountDir(gameRoot) })
            {
                if (File.Exists(target) && !HasReparsePoint(target))
                {
                    PrepareForOverwrite(target);
                    File.Delete(target);
                }
            }
            Directory.CreateDirectory(DestinationDir(gameRoot));
            Directory.CreateDirectory(MountDir(gameRoot));
            foreach (var target in destinations)
            {
                if (Directory.Exists(target) && !HasReparsePoint(target))
                    Directory.Delete(target, recursive: true);
            }

            var suffix = ".wahu-" + Guid.NewGuid().ToString("N");
            var stagePaths = destinations.Select(p => p + suffix + ".new").ToArray();
            staged.AddRange(stagePaths);
            File.Copy(Source(appDirectory), stagePaths[0], overwrite: true);
            File.WriteAllBytes(stagePaths[1], Array.Empty<byte>());

            if (!ShaMatches(stagePaths[0], ArchiveSha256))
                throw new IOException("PAK R66 tạm không khớp SHA-256.");
            if (!PakV12Converter.TryVerifyV12(stagePaths[0], out var v12Error))
                throw new IOException("PAK R66 tạm không phải Kuro V12 hợp lệ: " + v12Error);
            File.WriteAllText(stagePaths[2],
                SidecarText(Sha(stagePaths[0], HashAlgorithmName.SHA1),
                    Sha(stagePaths[1], HashAlgorithmName.SHA1)),
                new UTF8Encoding(false));

            // Stage fully first; strip attributes and move any existing files aside before replacing.
            for (var i = 0; i < destinations.Length; i++)
            {
                if (!File.Exists(destinations[i])) continue;
                PrepareForOverwrite(destinations[i]);
                var backup = destinations[i] + suffix + ".old";
                File.Move(destinations[i], backup, overwrite: true);
                old.Add((destinations[i], backup));
            }
            for (var i = 0; i < destinations.Length; i++)
            {
                File.Move(stagePaths[i], destinations[i]);
                installed.Add(destinations[i]);
            }
            if (!IsInstalled(gameRoot))
                throw new IOException("Kiểm tra bản dịch sau khi cài không khớp SHA.");

            // Delete backups and any leftover staging/temp artifacts inside Vietnamese/.
            foreach (var (_, backup) in old)
                try { if (File.Exists(backup)) File.Delete(backup); } catch { }
            try
            {
                var managedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { StagedPakName, StagedSigName };
                foreach (var extra in Directory.EnumerateFiles(DestinationDir(gameRoot), "*", SearchOption.AllDirectories))
                {
                    if (!managedNames.Contains(Path.GetFileName(extra)) && !HasReparsePoint(extra))
                    {
                        PrepareForOverwrite(extra);
                        File.Delete(extra);
                    }
                }
            }
            catch { }
            return Result.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidDataException)
        {
            foreach (var file in installed.AsEnumerable().Reverse())
                try { if (File.Exists(file)) File.Delete(file); } catch { }
            foreach (var (destination, backup) in old.AsEnumerable().Reverse())
                try
                {
                    if (File.Exists(backup) && !File.Exists(destination))
                        File.Move(backup, destination);
                }
                catch { /* leave .old file for recovery; do not overwrite any file */ }
            return Result.Fail("Cài PAK R66 thất bại, đã thử khôi phục: " + ex.Message, ex);
        }
        finally
        {
            foreach (var file in staged)
                try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    public static bool IsKnownPriorInstalled(string gameRoot)
    {
        try
        {
            if (IsInstalled(gameRoot)) return false;
            var pak = DestinationPak(gameRoot);
            var sig = DestinationSig(gameRoot);
            var sidecar = DestinationMount(gameRoot);
            if (!File.Exists(pak) || !File.Exists(sig) || !File.Exists(sidecar)) return false;
            if (new[] { pak, sig, sidecar }.Any(p => HasUnsafeAncestor(p, gameRoot))) return false;
            var pakSha256 = Sha(pak, HashAlgorithmName.SHA256);
            if (!KnownPriorArchiveSha256.Contains(pakSha256)) return false;
            var expected = SidecarText(Sha(pak, HashAlgorithmName.SHA1),
                Sha(sig, HashAlgorithmName.SHA1));
            return string.Equals(File.ReadAllText(sidecar, Encoding.UTF8), expected,
                StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static Result Uninstall(string gameRoot)
    {
        try
        {
            var mount = DestinationMount(gameRoot);
            var pak = DestinationPak(gameRoot);
            var sig = DestinationSig(gameRoot);
            var modDir = DestinationDir(gameRoot);
            if (new[] { mount, pak, sig, modDir }.Any(p => HasUnsafeAncestor(p, gameRoot)))
                return Result.Fail("Thư mục Việt hóa chứa liên kết ngoài; từ chối xóa.");
            if (!File.Exists(mount) && !File.Exists(pak) && !File.Exists(sig) && !Directory.Exists(modDir))
                return Result.Ok();

            var officialMount = OfficialMount(gameRoot);
            var originalHash = File.Exists(officialMount)
                ? Sha(officialMount, HashAlgorithmName.SHA256) : null;

            // Remove sidecar first, then clean all files inside Vietnamese/.
            if (File.Exists(mount)) { PrepareForOverwrite(mount); File.Delete(mount); }
            if (File.Exists(sig)) { PrepareForOverwrite(sig); File.Delete(sig); }
            if (File.Exists(pak)) { PrepareForOverwrite(pak); File.Delete(pak); }
            if (Directory.Exists(modDir) && !HasReparsePoint(modDir))
            {
                foreach (var extra in Directory.EnumerateFiles(modDir, "*", SearchOption.AllDirectories))
                {
                    if (!HasReparsePoint(extra)) { PrepareForOverwrite(extra); File.Delete(extra); }
                }
                if (!Directory.EnumerateFileSystemEntries(modDir).Any()) Directory.Delete(modDir);
            }
            if (originalHash is not null && !ShaMatches(officialMount, originalHash))
                return Result.Fail("Mount gốc bị thay đổi ngoài phạm vi gỡ R66; hãy kiểm tra game.");
            return Result.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidDataException)
        {
            return Result.Fail("Không thể gỡ PAK R66: " + ex.Message, ex);
        }
    }
}
