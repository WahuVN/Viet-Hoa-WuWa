using System.IO;
using Microsoft.Data.Sqlite;
using VHWuWa.Infrastructure;
using Xunit;

namespace VHWuWa.Infrastructure.Tests;

public sealed class R29UidMountedPakTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VHWuWa.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("VHWuWa.sln not found.");
    }

    private static Dictionary<string, string> ReadUidRowsFromV12(string v12Pak, string relDb)
    {
        var extracted = PakV12Converter.ExtractEntriesFromV12(v12Pak, new[] { relDb });
        var tmp = Path.Combine(Path.GetTempPath(), "uid_check_" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            File.WriteAllBytes(tmp, extracted[relDb]);
            using var conn = new SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False");
            conn.Open();
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in new[] { R29UidMountedPak.KeyHudUid, R29UidMountedPak.KeyFriendUid, R29UidMountedPak.KeyUserId })
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Content FROM MultiText WHERE Id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                result[id] = cmd.ExecuteScalar()?.ToString() ?? "";
            }
            return result;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void RebuildIfInstalled_ReplacesStaleLayer_KeepsMode_AndDropsUnusableLayer()
    {
        var repo = RepoRoot();
        var gameRoot = Path.Combine(Path.GetTempPath(), "VHWuWa_UidRebuild_" + Guid.NewGuid().ToString("N"));
        try
        {
            var res = Path.Combine(gameRoot, "Client", "Saved", "Resources", "4.0.0");
            Directory.CreateDirectory(Path.Combine(res, "Mount"));
            Assert.True(R29UidMountedPak.RebuildIfInstalled(repo, gameRoot, R29UidMountedPak.Inspect(gameRoot)).Success);
            Assert.False(R29UidMountedPak.HasAnyFiles(gameRoot));

            Assert.True(R29UidMountedPak.Apply(repo, gameRoot, R29UidMode.Custom, "WAHU-VN").Success);
            var before = R29UidMountedPak.Inspect(gameRoot);
            var uidPak = Path.Combine(res, "VietnameseUid", "VietnameseUid_102_P.pak");
            File.WriteAllText(uidPak, "stale payload of the previous release");

            Assert.True(R29UidMountedPak.RebuildIfInstalled(repo, gameRoot, before).Success);
            var after = R29UidMountedPak.Inspect(gameRoot);
            Assert.True(after.SidecarInstalled);
            Assert.Equal("WAHU-VN", after.CustomText);
            Assert.Equal("WAHU-VN", ReadUidRowsFromV12(uidPak,
                "Client/Content/Aki/ConfigDB/en/lang_multi_text.db")[R29UidMountedPak.KeyHudUid]);

            File.WriteAllText(uidPak, "damaged");
            Assert.True(R29UidMountedPak.RebuildIfInstalled(repo, gameRoot, R29UidMountedPak.Inspect(gameRoot)).Success);
            Assert.False(R29UidMountedPak.HasAnyFiles(gameRoot));
        }
        finally
        {
            try { if (Directory.Exists(gameRoot)) Directory.Delete(gameRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void R29UidMountedPak_DefaultHidden_Custom_Original_And_RestoreHidden_RoundTrip()
    {
        var repo = RepoRoot();
        var basePak = R29MountedPak.Source(repo);
        Assert.True(R29MountedPak.PackageVerified(repo), "Shipped R66 PAK must verify cleanly.");

        // 1. Verify base R66 PAK hides all 3 UID keys by default
        var baseEn = ReadUidRowsFromV12(basePak, "Client/Content/Aki/ConfigDB/en/lang_multi_text.db");
        Assert.Equal(" ", baseEn[R29UidMountedPak.KeyHudUid]);
        Assert.Equal(" ", baseEn[R29UidMountedPak.KeyFriendUid]);
        Assert.Equal(" ", baseEn[R29UidMountedPak.KeyUserId]);

        var gameRoot = Path.Combine(Path.GetTempPath(), "VHWuWa_UidTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(gameRoot, "Client", "Saved", "Resources", "3.8.0", "Mount"));

            // Initial state is Hidden
            var initial = R29UidMountedPak.Inspect(gameRoot);
            Assert.Equal(R29UidMode.Hidden, initial.Mode);
            Assert.False(initial.SidecarInstalled);

            // 2. Apply Custom UID nickname
            var customRes = R29UidMountedPak.Apply(repo, gameRoot, R29UidMode.Custom, "WAHU-VN");
            Assert.True(customRes.Success, customRes.Error);
            var afterCustom = R29UidMountedPak.Inspect(gameRoot);
            Assert.Equal(R29UidMode.Custom, afterCustom.Mode);
            Assert.Equal("WAHU-VN", afterCustom.CustomText);
            Assert.True(afterCustom.SidecarInstalled);

            var uidPak = Path.Combine(gameRoot, "Client", "Saved", "Resources", "3.8.0", "VietnameseUid", "VietnameseUid_102_P.pak");
            var customEn = ReadUidRowsFromV12(uidPak, "Client/Content/Aki/ConfigDB/en/lang_multi_text.db");
            Assert.Equal("WAHU-VN", customEn[R29UidMountedPak.KeyHudUid]);
            Assert.Equal("WAHU-VN", customEn[R29UidMountedPak.KeyFriendUid]);
            Assert.Equal("WAHU-VN", customEn[R29UidMountedPak.KeyUserId]);

            // 3. Apply Original UID
            var origRes = R29UidMountedPak.Apply(repo, gameRoot, R29UidMode.Original);
            Assert.True(origRes.Success, origRes.Error);
            var afterOrig = R29UidMountedPak.Inspect(gameRoot);
            Assert.Equal(R29UidMode.Original, afterOrig.Mode);
            Assert.True(afterOrig.SidecarInstalled);

            var origEn = ReadUidRowsFromV12(uidPak, "Client/Content/Aki/ConfigDB/en/lang_multi_text.db");
            Assert.Equal("UID:00000000000", origEn[R29UidMountedPak.KeyHudUid]);
            Assert.Equal("UID: {0}", origEn[R29UidMountedPak.KeyFriendUid]);
            Assert.Equal("UID: {0}", origEn[R29UidMountedPak.KeyUserId]);

            // 4. Restore Hidden UID -> sidecar cleanly removed
            var hideRes = R29UidMountedPak.Apply(repo, gameRoot, R29UidMode.Hidden);
            Assert.True(hideRes.Success, hideRes.Error);
            var afterHide = R29UidMountedPak.Inspect(gameRoot);
            Assert.Equal(R29UidMode.Hidden, afterHide.Mode);
            Assert.False(afterHide.SidecarInstalled);
            Assert.False(R29UidMountedPak.HasAnyFiles(gameRoot));
        }
        finally
        {
            try { if (Directory.Exists(gameRoot)) Directory.Delete(gameRoot, recursive: true); } catch { }
        }
    }
}
