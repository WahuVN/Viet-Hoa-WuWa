using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VHWuWa.Core.Models;

namespace VHWuWa.Infrastructure;

/// <summary>
/// R29 font PAK mount. Owns only VietnameseFonts/{VietnameseFonts_100_P.pak,.sig,receipt.json}
/// and Mount/VietnameseFonts.txt. Never enumerates or modifies stock MountOption_Pack_*,
/// MountLauncher, other font mods, or the translation's Vietnamese sidecar.
/// </summary>
public static class R29FontMountedPak
{
    private const string Folder = "VietnameseFonts";
    private const string PakFile = "VietnameseFonts_100_P.pak";
    private const string SigFile = "VietnameseFonts_100_P.sig";
    private const string MountFile = "VietnameseFonts.txt";
    private const string ReceiptFile = "receipt.json";

    private sealed record Receipt(int Schema, string SourceName, string PakSha256, string SigSha256);

    private static string ResourceDir(string game) => R29MountedPak.ResolveResourceDir(game);

    private static void MakeWritable(string path)
    {
        if (!File.Exists(path) || IsLink(path)) return;
        var attrs = File.GetAttributes(path);
        var clean = attrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        if (clean != attrs) File.SetAttributes(path, clean);
    }

    private static string FontDir(string game) => Path.Combine(ResourceDir(game), Folder);
    private static string MountDir(string game) => Path.Combine(ResourceDir(game), "Mount");
    private static string Pak(string game) => Path.Combine(FontDir(game), PakFile);
    private static string Sig(string game) => Path.Combine(FontDir(game), SigFile);
    private static string Sidecar(string game) => Path.Combine(MountDir(game), MountFile);
    private static string Manifest(string game) => Path.Combine(FontDir(game), ReceiptFile);

    private static string Sha(string file, bool sha1 = false)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(sha1 ? SHA1.HashData(stream) : SHA256.HashData(stream));
    }

    private static string MountText(string pakSha1, string sigSha1) =>
        "::Mount::\r\nVietnameseFonts/VietnameseFonts_100_P,100," +
        pakSha1 + "," + sigSha1 + ",,\r\n::Del::\r\n";

    private static bool IsLink(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return true; }
    }

    private static bool PathsSafe(string game)
    {
        foreach (var path in new[] { game, Path.Combine(game, "Client"),
                     Path.Combine(game, "Client", "Saved"),
                     ResourceDir(game), MountDir(game), FontDir(game),
                     Pak(game), Sig(game), Sidecar(game), Manifest(game) })
            if (IsLink(path)) return false;
        return true;
    }

    private static Receipt? VerifiedReceipt(string game)
    {
        try
        {
            if (!PathsSafe(game) || !File.Exists(Manifest(game))
                || !File.Exists(Pak(game)) || !File.Exists(Sig(game))
                || !File.Exists(Sidecar(game))) return null;

            var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(Manifest(game)));
            if (receipt is null || receipt.Schema != 1
                || string.IsNullOrWhiteSpace(receipt.SourceName)
                || receipt.SourceName != Path.GetFileName(receipt.SourceName)
                || !receipt.SourceName.EndsWith("_100_P.pak", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!Sha(Pak(game)).Equals(receipt.PakSha256, StringComparison.OrdinalIgnoreCase)
                || !Sha(Sig(game)).Equals(receipt.SigSha256, StringComparison.OrdinalIgnoreCase))
                return null;

            var expected = MountText(Sha(Pak(game), sha1: true), Sha(Sig(game), sha1: true));
            return File.ReadAllText(Sidecar(game), Encoding.UTF8) == expected
                ? receipt : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or InvalidDataException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static bool HasAnyFiles(string game)
    {
        try
        {
            return File.Exists(Pak(game))
                || File.Exists(Sig(game))
                || File.Exists(Sidecar(game))
                || File.Exists(Manifest(game))
                || Directory.Exists(FontDir(game));
        }
        catch { return false; }
    }

    public static bool IsInstalled(string game) => VerifiedReceipt(game) is not null;
    public static string? CurrentFontPak(string game) => VerifiedReceipt(game)?.SourceName;

    /// <summary>Called by the translation installer under its per-game operation lock.</summary>
    internal static async Task<Result> EnsureForTranslationInstallAsync(string game, string defaultPak)
    {
        string? work = null;
        try
        {
            var current = VerifiedReceipt(game);
            // First install, missing managed font, or an earlier default B119 package:
            // install the newly verified default (Lexend 660).
            if (current is null || current.SourceName.Equals(Path.GetFileName(defaultPak), StringComparison.OrdinalIgnoreCase)
                || current.SourceName.Equals("Vietnamese-MultiFont-B119_100_P.pak", StringComparison.OrdinalIgnoreCase))
                return Install(game, defaultPak);

            var baseline = R29FontComposition.ReadFaces(defaultPak);
            var selected = R29FontComposition.ReadFaces(Pak(game));
            if (!selected.TryGetValue(R29FontComposition.MainFace, out var main))
                return Install(game, defaultPak);

            // Current ten-face packs keep their exact bytes if all fallback faces
            // match the new baseline. If custom font rebuild fails for any reason,
            // overwrite cleanly with default B119 rather than aborting translation install.
            var prepared = await R29FontComposition.PrepareGameFontAsync(main).ConfigureAwait(false);
            if (selected.Count == baseline.Count && main.AsSpan().SequenceEqual(prepared)
                && baseline.Where(f => f.Key != R29FontComposition.MainFace)
                    .All(f => selected.TryGetValue(f.Key, out var data) && data.AsSpan().SequenceEqual(f.Value)))
                return Result.Ok();

            work = Path.Combine(Path.GetTempPath(), "VHWuWa_FontPreserve_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            var output = Path.Combine(work, current.SourceName);
            var repak = Path.Combine(AppContext.BaseDirectory, "tools", "repak.exe");
            await R29FontComposition.BuildAsync(defaultPak, prepared, repak, output).ConfigureAwait(false);
            return Install(game, output);
        }
        catch
        {
            return Install(game, defaultPak);
        }
        finally { if (work is not null) try { Directory.Delete(work, true); } catch { } }
    }
    public static Result Install(string game, string fontPakPath) =>
        InstallCore(game, fontPakPath);

    private static Result InstallCore(string game, string fontPakPath)
    {
        var staged = new List<string>();
        var movedOld = new List<(string Original, string Backup)>();
        var installedNew = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(fontPakPath) || !File.Exists(fontPakPath))
                return Result.Fail("Không tìm thấy gói font PAK.");
            var sourceName = Path.GetFileName(fontPakPath);
            if (!sourceName.EndsWith("_100_P.pak", StringComparison.OrdinalIgnoreCase)
                || sourceName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return Result.Fail("Chọn đúng gói font *_100_P.pak.");
            if (new FileInfo(fontPakPath).Length > 64L * 1024 * 1024)
                return Result.Fail("PAK font vượt giới hạn an toàn 64 MiB.");
            if (!PakV12Converter.TryVerifyV12(fontPakPath, out var verifyError))
                return Result.Fail("PAK font không hợp lệ: " + verifyError);
            if (!PathsSafe(game)) return Result.Fail("Đường dẫn game chứa liên kết ngoài; không thể cài an toàn.");

            var paths = new[] { Pak(game), Sig(game), Manifest(game), Sidecar(game) };
            var sourceSha = Sha(fontPakPath);
            var current = VerifiedReceipt(game);
            if (current is not null
                && sourceSha.Equals(current.PakSha256, StringComparison.OrdinalIgnoreCase))
                return Result.Ok();

            foreach (var dirTarget in new[] { FontDir(game), MountDir(game) })
            {
                if (File.Exists(dirTarget) && !IsLink(dirTarget))
                {
                    MakeWritable(dirTarget);
                    File.Delete(dirTarget);
                }
            }
            Directory.CreateDirectory(FontDir(game));
            Directory.CreateDirectory(MountDir(game));
            foreach (var p in paths)
            {
                if (Directory.Exists(p) && !IsLink(p))
                    Directory.Delete(p, recursive: true);
            }

            var suffix = ".wahu-" + Guid.NewGuid().ToString("N");
            var stagePaths = paths.Select(p => p + suffix + ".new").ToArray();
            staged.AddRange(stagePaths);
            File.Copy(fontPakPath, stagePaths[0], overwrite: true);
            if (!Sha(stagePaths[0]).Equals(sourceSha, StringComparison.OrdinalIgnoreCase))
                throw new IOException("PAK font copy không trùng SHA-256.");
            File.WriteAllBytes(stagePaths[1], Array.Empty<byte>());
            var sigSha = Sha(stagePaths[1]);
            var receipt = new Receipt(1, sourceName, sourceSha, sigSha);
            File.WriteAllText(stagePaths[2], JsonSerializer.Serialize(receipt), new UTF8Encoding(false));
            File.WriteAllText(stagePaths[3],
                MountText(Sha(stagePaths[0], true), Sha(stagePaths[1], true)),
                new UTF8Encoding(false));

            for (var i = 0; i < paths.Length; i++)
            {
                if (File.Exists(paths[i]))
                {
                    MakeWritable(paths[i]);
                    var backup = paths[i] + suffix + ".old";
                    File.Move(paths[i], backup, overwrite: true);
                    movedOld.Add((paths[i], backup));
                }
            }
            for (var i = 0; i < paths.Length; i++)
            {
                File.Move(stagePaths[i], paths[i]);
                installedNew.Add(paths[i]);
            }

            if (VerifiedReceipt(game)?.SourceName != sourceName)
                throw new IOException("Font Mount hậu kiểm SHA-256 thất bại.");
            foreach (var (_, backup) in movedOld)
                if (File.Exists(backup)) File.Delete(backup);
            try
            {
                var managed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { PakFile, SigFile, ReceiptFile };
                foreach (var extra in Directory.EnumerateFiles(FontDir(game), "*", SearchOption.AllDirectories))
                {
                    if (!managed.Contains(Path.GetFileName(extra)) && !IsLink(extra))
                    {
                        MakeWritable(extra);
                        File.Delete(extra);
                    }
                }
            }
            catch { }
            movedOld.Clear();
            installedNew.Clear();
            return Result.Ok();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or ArgumentException or InvalidDataException)
        {
            foreach (var path in installedNew)
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            foreach (var (original, backup) in movedOld.AsEnumerable().Reverse())
                try { if (File.Exists(backup) && !File.Exists(original)) File.Move(backup, original); } catch { }
            return Result.Fail("Cài font R65 thất bại: " + e.Message, e);
        }
        finally
        {
            foreach (var file in staged)
                try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    public static Result Remove(string game)
    {
        try
        {
            if (!PathsSafe(game))
                return Result.Fail("Đường dẫn game chứa liên kết ngoài; không thể gỡ an toàn.");
            if (!File.Exists(Pak(game)) && !File.Exists(Sig(game))
                && !File.Exists(Sidecar(game)) && !File.Exists(Manifest(game))
                && !Directory.Exists(FontDir(game)))
                return Result.Ok(); // Font game mặc định, không cần gỡ.

            foreach (var p in new[] { Sidecar(game), Pak(game), Sig(game), Manifest(game) })
            {
                if (File.Exists(p)) { MakeWritable(p); File.Delete(p); }
            }
            if (Directory.Exists(FontDir(game)) && !IsLink(FontDir(game)))
            {
                foreach (var extra in Directory.EnumerateFiles(FontDir(game), "*", SearchOption.AllDirectories))
                {
                    if (!IsLink(extra)) { MakeWritable(extra); File.Delete(extra); }
                }
                if (!Directory.EnumerateFileSystemEntries(FontDir(game)).Any())
                    Directory.Delete(FontDir(game));
            }
            return Result.Ok();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Result.Fail("Không thể gỡ font R65: " + e.Message, e);
        }
    }
}
