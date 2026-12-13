using System.Diagnostics;
using VHWuWa.Infrastructure;
using Xunit;

namespace VHWuWa.Infrastructure.Tests;

[CollectionDefinition("GameProcessCloseSerial", DisableParallelization = true)]
public sealed class GameProcessCloseSerialCollection { }

[Collection("GameProcessCloseSerial")]
public sealed class GameProcessCloseServiceTests
{
    [Fact]
    public void InspectAndForceClose_OnlyExactSelectedGameClientPath()
    {
        if (!OperatingSystem.IsWindows()) return;

        var root = Path.Combine(Path.GetTempPath(), "vhwuwa-close-" + Guid.NewGuid().ToString("N"));
        var win64 = Path.Combine(root, "Client", "Binaries", "Win64");
        Directory.CreateDirectory(win64);

        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "ping.exe");
        var target = Path.Combine(win64, "Client-Win64-Shipping.exe");
        File.Copy(source, target, overwrite: false);

        Process? process = null;
        try
        {
            var psi = new ProcessStartInfo(target)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("127.0.0.1");
            psi.ArgumentList.Add("-t");
            process = Process.Start(psi);
            Assert.NotNull(process);
            Thread.Sleep(400);

            var inspect = GameProcessCloseService.Inspect(root);
            Assert.True(inspect.Matched >= 1);
            Assert.True(inspect.Remaining >= 1);

            var forced = GameProcessCloseService.ForceCloseConfirmed(root);
            Assert.True(forced.Closed >= 1);
            Assert.Equal(0, forced.Remaining);
            Assert.Equal(0, forced.Failures);
            Assert.True(process!.WaitForExit(5_000));
        }
        finally
        {
            try
            {
                if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            }
            catch { }
            process?.Dispose();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
