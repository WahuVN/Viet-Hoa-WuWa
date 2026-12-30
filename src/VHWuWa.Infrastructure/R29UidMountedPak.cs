using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using VHWuWa.Core.Models;

namespace VHWuWa.Infrastructure;

public enum R29UidMode
{
    Hidden,
    Original,
    Custom,
}

public sealed record R29UidState(
    R29UidMode Mode,
    string CustomText,
    bool SidecarInstalled,
    string Message);

/// <summary>
/// R29 UID override sidecar mount (priority 102).
/// Default hidden UID (' ') is baked directly into the current R66 base PAK (priority 99),
/// so Hidden mode requires zero sidecar files. Original / Custom modes write only
/// VietnameseUid/{VietnameseUid_102_P.pak,.sig,receipt.json} and Mount/VietnameseUid.txt.
/// </summary>
public static class R29UidMountedPak
{
    public const string Folder = "VietnameseUid";
    public const string PakFile = "VietnameseUid_102_P.pak";
    public const string SigFile = "VietnameseUid_102_P.sig";
    public const string MountFile = "VietnameseUid.txt";
    private const string ReceiptFile = "receipt.json";

    public const string KeyHudUid = "PrefabTextItem_1341587207_Text";
    public const string KeyFriendUid = "Text_FriendMyUid_Text";
    public const string KeyUserId = "Text_UserId_Text";

    private const string EnDbRel = "Client/Content/Aki/ConfigDB/en/lang_multi_text.db";
    private const string ViDbRel = "Client/Content/Aki/ConfigDB/vi/lang_multi_text.db";

    private sealed record Receipt(int Schema, string Mode, string CustomText, string PakSha256, string SigSha256);

    private static string ResourceDir(string game) => R29MountedPak.ResolveResourceDir(game);
    private static string UidDir(string game) => Path.Combine(ResourceDir(game), Folder);
    private static string MountDir(string game) => Path.Combine(ResourceDir(game), "Mount");
    private static string Pak(string game) => Path.Combine(UidDir(game), PakFile);
    private static string Sig(string game) => Path.Combine(UidDir(game), SigFile);
    private static string Sidecar(string game) => Path.Combine(MountDir(game), MountFile);
    private static string Manifest(string game) => Path.Combine(UidDir(game), ReceiptFile);

    private static string MountText(string pakSha1, string sigSha1) =>
        "::Mount::\r\nVietnameseUid/VietnameseUid_102_P,102," +
        pakSha1 + "," + sigSha1 + ",,\r\n::Del::\r\n";

    private static string Sha(string file, bool sha1 = false)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(sha1 ? SHA1.HashData(stream) : SHA256.HashData(stream));
    }

    private static bool IsLink(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch { return true; }
    }

    private static void MakeWritable(string path)
    {
        if (!File.Exists(path) || IsLink(path)) return;
        var attrs = File.GetAttributes(path);
        var clean = attrs & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
        if (clean != attrs) File.SetAttributes(path, clean);
    }

    private static bool PathsSafe(string game)
    {
        foreach (var path in new[]
                 {
                     game, Path.Combine(game, "Client"), Path.Combine(game, "Client", "Saved"),
                     ResourceDir(game), MountDir(game), UidDir(game),
                     Pak(game), Sig(game), Sidecar(game), Manifest(game),
                 })
        {
            if (IsLink(path)) return false;
        }
        return true;
    }

    public static bool HasAnyFiles(string gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return false;
        try
        {
            return File.Exists(Pak(gameRoot))
                || File.Exists(Sig(gameRoot))
                || File.Exists(Sidecar(gameRoot))
                || File.Exists(Manifest(gameRoot))
                || Directory.Exists(UidDir(gameRoot));
        }
        catch { return false; }
    }

    public static R29UidState Inspect(string? gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            return new R29UidState(R29UidMode.Hidden, "", false, "UID đang ẩn mặc định trong gói R66. Chọn thư mục game ở Trang chủ để tùy chỉnh.");
        try
        {
            if (!PathsSafe(gameRoot))
                return new R29UidState(R29UidMode.Hidden, "", false, "Đường dẫn tài nguyên game không an toàn.");

            if (!File.Exists(Pak(gameRoot)) && !File.Exists(Sidecar(gameRoot)))
                return new R29UidState(R29UidMode.Hidden, "", false, "UID đang ẩn (mặc định).");

            if (!File.Exists(Pak(gameRoot)) || !File.Exists(Sig(gameRoot))
                || !File.Exists(Sidecar(gameRoot)) || !File.Exists(Manifest(gameRoot)))
                return new R29UidState(R29UidMode.Hidden, "", false, "Lớp tùy chỉnh UID chưa đầy đủ; bấm Ẩn UID hoặc Lưu lại để làm sạch.");

            var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(Manifest(gameRoot), Encoding.UTF8));
            if (receipt is null || receipt.Schema != 1)
                return new R29UidState(R29UidMode.Hidden, "", false, "Tệp nhận diện UID không hợp lệ.");

            var pakSha256 = Sha(Pak(gameRoot));
            var sigSha256 = Sha(Sig(gameRoot));
            var expectedMount = MountText(Sha(Pak(gameRoot), sha1: true), Sha(Sig(gameRoot), sha1: true));
            var actualMount = File.ReadAllText(Sidecar(gameRoot), Encoding.UTF8);
            if (!pakSha256.Equals(receipt.PakSha256, StringComparison.OrdinalIgnoreCase)
                || !sigSha256.Equals(receipt.SigSha256, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(actualMount, expectedMount, StringComparison.Ordinal))
                return new R29UidState(R29UidMode.Hidden, "", false, "Lớp tùy chỉnh UID bị lệch SHA; bấm áp dụng lại.");

            if (string.Equals(receipt.Mode, "Original", StringComparison.OrdinalIgnoreCase))
                return new R29UidState(R29UidMode.Original, "", true, "Đang hiện UID gốc trong game.");
            if (string.Equals(receipt.Mode, "Custom", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(receipt.CustomText))
                return new R29UidState(R29UidMode.Custom, receipt.CustomText, true, $"Đang thay UID bằng: {receipt.CustomText}");

            return new R29UidState(R29UidMode.Hidden, "", false, "UID đang ẩn (mặc định).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new R29UidState(R29UidMode.Hidden, "", false, "Không đọc được trạng thái UID: " + ex.Message);
        }
    }

    /// <summary>
    /// The UID layer carries a full copy of MultiText and outranks the translation PAK, so an
    /// existing layer must be rebuilt from the bundled PAK whenever the translation is (re)installed.
    /// If it cannot be rebuilt it is removed: a hidden UID is safer than the previous release's text.
    /// </summary>
    public static Result RebuildIfInstalled(string appDirectory, string gameRoot, R29UidState before)
    {
        if (!before.SidecarInstalled && !HasAnyFiles(gameRoot)) return Result.Ok();
        if (before.SidecarInstalled
            && Apply(appDirectory, gameRoot, before.Mode, before.CustomText).Success)
            return Result.Ok();
        return Remove(gameRoot);
    }

    public static Result Remove(string gameRoot)
    {
        if (string.IsNullOrWhiteSpace(gameRoot)) return Result.Ok();
        try
        {
            if (!PathsSafe(gameRoot))
                return Result.Fail("Đường dẫn UID chứa liên kết ngoài; từ chối xóa.");
            foreach (var file in new[] { Sidecar(gameRoot), Pak(gameRoot), Sig(gameRoot), Manifest(gameRoot) })
            {
                if (!File.Exists(file)) continue;
                MakeWritable(file);
                File.Delete(file);
            }
            if (Directory.Exists(UidDir(gameRoot)) && !Directory.EnumerateFileSystemEntries(UidDir(gameRoot)).Any())
                Directory.Delete(UidDir(gameRoot));
            return Result.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Fail("Không gỡ được lớp tùy chỉnh UID: " + ex.Message, ex);
        }
    }

    public static Result Apply(string appDirectory, string gameRoot, R29UidMode mode, string? customText = null)
    {
        if (string.IsNullOrWhiteSpace(gameRoot) || !Directory.Exists(gameRoot))
            return Result.Fail("Chưa chọn thư mục game hợp lệ ở Trang chủ.");
        if (!PathsSafe(gameRoot))
            return Result.Fail("Đường dẫn tài nguyên game chứa liên kết ngoài; từ chối ghi đè.");

        if (mode == R29UidMode.Hidden)
            return Remove(gameRoot);

        var cleanedCustom = (customText ?? string.Empty).Replace("\r", "").Replace("\n", " ").Trim();
        if (mode == R29UidMode.Custom)
        {
            if (cleanedCustom.Length == 0)
                return Remove(gameRoot);
            if (cleanedCustom.Length > 40)
                return Result.Fail("Tên thay thế UID tối đa 40 ký tự.");
        }

        if (!R29MountedPak.PackageVerified(appDirectory))
            return Result.Fail("Thiếu gói nền R66 hợp lệ trong thư mục ứng dụng.");

        var repak = Path.Combine(appDirectory, "tools", "repak.exe");
        if (!File.Exists(repak))
            return Result.Fail("Thiếu công cụ repak.exe trong thư mục tools.");

        var tempRoot = Path.Combine(Path.GetTempPath(), "VHWuWa_Uid_" + Guid.NewGuid().ToString("N"));
        try
        {
            var stageRoot = Path.Combine(tempRoot, "stage");
            var entries = PakV12Converter.ExtractEntriesFromV12(
                R29MountedPak.Source(appDirectory),
                new[] { EnDbRel, ViDbRel });

            var (hudVal, friendVal, userVal) = mode == R29UidMode.Original
                ? ("UID:00000000000", "UID: {0}", "UID: {0}")
                : (cleanedCustom, cleanedCustom, cleanedCustom);

            foreach (var rel in new[] { EnDbRel, ViDbRel })
            {
                var dbPath = Path.Combine(stageRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
                File.WriteAllBytes(dbPath, entries[rel]);
                PatchUidRows(dbPath, hudVal, friendVal, userVal);
            }

            var v11Pak = Path.Combine(tempRoot, "uid.v11.pak");
            var v12Pak = Path.Combine(tempRoot, PakFile);
            RunRepakPack(repak, stageRoot, v11Pak);
            PakV12Converter.ConvertV11ToV12(v11Pak, v12Pak);
            if (!PakV12Converter.TryVerifyV12(v12Pak, out var v12Error))
                return Result.Fail("PAK UID V12 không hợp lệ: " + v12Error);

            Directory.CreateDirectory(UidDir(gameRoot));
            Directory.CreateDirectory(MountDir(gameRoot));

            var suffix = ".wahu-" + Guid.NewGuid().ToString("N");
            var stagePak = Pak(gameRoot) + suffix;
            var stageSig = Sig(gameRoot) + suffix;
            var stageMount = Sidecar(gameRoot) + suffix;
            var stageReceipt = Manifest(gameRoot) + suffix;

            File.Copy(v12Pak, stagePak, overwrite: true);
            File.WriteAllBytes(stageSig, Array.Empty<byte>());
            var pakSha1 = Sha(stagePak, sha1: true);
            var sigSha1 = Sha(stageSig, sha1: true);
            var pakSha256 = Sha(stagePak);
            var sigSha256 = Sha(stageSig);

            File.WriteAllText(stageMount, MountText(pakSha1, sigSha1), new UTF8Encoding(false));
            var receipt = new Receipt(
                1,
                mode == R29UidMode.Original ? "Original" : "Custom",
                mode == R29UidMode.Custom ? cleanedCustom : "",
                pakSha256,
                sigSha256);
            File.WriteAllText(stageReceipt, JsonSerializer.Serialize(receipt), new UTF8Encoding(false));

            ReplaceAtomic(stagePak, Pak(gameRoot));
            ReplaceAtomic(stageSig, Sig(gameRoot));
            ReplaceAtomic(stageReceipt, Manifest(gameRoot));
            ReplaceAtomic(stageMount, Sidecar(gameRoot));

            var verified = Inspect(gameRoot);
            if (!verified.SidecarInstalled)
                return Result.Fail("Xác minh lớp tùy chỉnh UID sau khi ghi thất bại.");
            return Result.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or SqliteException)
        {
            return Result.Fail("Không áp dụng được tùy chỉnh UID: " + ex.Message, ex);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void PatchUidRows(string dbPath, string hudVal, string friendVal, string userVal)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;";
            pragma.ExecuteNonQuery();
        }
        using (var tx = conn.BeginTransaction())
        {
            UpdateRow(conn, tx, KeyHudUid, hudVal);
            UpdateRow(conn, tx, KeyFriendUid, friendVal);
            UpdateRow(conn, tx, KeyUserId, userVal);
            tx.Commit();
        }
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check;";
            var status = check.ExecuteScalar()?.ToString();
            if (!string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SQLite integrity_check thất bại sau khi sửa UID: " + status);
        }
        conn.Close();
        SqliteConnection.ClearAllPools();
    }

    private static void UpdateRow(SqliteConnection conn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE MultiText SET Content = $val WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$val", value);
        cmd.Parameters.AddWithValue("$id", key);
        var affected = cmd.ExecuteNonQuery();
        if (affected != 1)
            throw new InvalidDataException($"Không tìm thấy key UID bắt buộc trong DB: {key}");
    }

    private static void RunRepakPack(string repakPath, string stageRoot, string outV11Path)
    {
        var psi = new ProcessStartInfo
        {
            FileName = repakPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("pack");
        psi.ArgumentList.Add("--version");
        psi.ArgumentList.Add("V11");
        psi.ArgumentList.Add("--mount-point");
        psi.ArgumentList.Add("../../../");
        psi.ArgumentList.Add(stageRoot);
        psi.ArgumentList.Add(outV11Path);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Không chạy được repak.exe.");
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !File.Exists(outV11Path))
            throw new InvalidOperationException("repak pack thất bại: " + err.Trim());
    }

    private static void ReplaceAtomic(string source, string destination)
    {
        if (File.Exists(destination)) MakeWritable(destination);
        File.Move(source, destination, overwrite: true);
    }
}
