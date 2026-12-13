using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using VHWuWa.App.Services;
using VHWuWa.App.ViewModels;
using VHWuWa.App.Views;
using VHWuWa.Core.Abstractions;
using VHWuWa.Core.Services;
using VHWuWa.Infrastructure;
using Wpf.Ui.Appearance;

namespace VHWuWa.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    public static IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (GameExitWatchdog.IsWatchdogInvocation(e.Args))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = GameExitWatchdog.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\VHWuWa.UI", out var firstUiInstance);
        if (!firstUiInstance)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            MessageBox.Show(
                "WuWa Việt Hóa đang mở ở cửa sổ khác. Hãy dùng cửa sổ đó để cài hoặc gỡ bản dịch.",
                "WuWa Việt Hóa", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var services = new ServiceCollection();
        var configDir = Path.Combine(AppContext.BaseDirectory, "Config");
        services.AddVhwInfrastructure(configDir);

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<InstallViewModel>();
        services.AddSingleton<CharacterNamesViewModel>();
        services.AddSingleton<TermsEditorViewModel>();
        services.AddSingleton<UidEditorViewModel>();
        services.AddSingleton<FontViewModel>();
        services.AddSingleton<GraphicsViewModel>();
        services.AddSingleton<GuideViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<PakEditorBridge>();

        // Pages
        services.AddSingleton<HomePage>();
        services.AddSingleton<CharacterNamesPage>();
        services.AddSingleton<TermsEditorPage>();
        services.AddSingleton<UidEditorPage>();
        services.AddSingleton<FontPage>();
        services.AddSingleton<GraphicsPage>();
        services.AddSingleton<GuidePage>();
        services.AddSingleton<SettingsPage>();

        services.AddSingleton<MainWindow>();
        Services = services.BuildServiceProvider();

        // Bắt lỗi UI chưa xử lý (không crash im lặng)
        DispatcherUnhandledException += OnUnhandledException;

        ApplyTheme(Services.GetRequiredService<ISettingsService>().Settings.Theme);
        var mainWindow = Services.GetRequiredService<MainWindow>();
        ApplyWindowIcon(mainWindow);
        // Updater health must not depend on ContentRendered. On some machines heavy
        // media/render initialization can delay that event long enough for an older updater
        // to roll back a perfectly healthy new process. Loaded proves the window and WPF
        // dispatcher are alive; the updater still waits 1.5 s and verifies the process stays up.
        mainWindow.Loaded += (_, _) =>
        {
            // Health must be the first update-side effect so old public updaters can commit
            // the small bridge package before any large R65 asset is downloaded.
            CompleteUpdateStartup(e.Args);
            if (!e.Args.Contains("--ui-qa-preview", StringComparer.OrdinalIgnoreCase))
                _ = CompleteReleaseBootstrapAsync(mainWindow, e.Args);
        };

        mainWindow.ContentRendered += (_, _) =>
        {
            // Keep non-essential migration after the first render so it can never block the
            // update health handshake.
            if (!e.Args.Contains("--ui-qa-preview", StringComparer.OrdinalIgnoreCase))
                _ = Task.Run(MigrateVerifiedLegacyContent);
        };
        mainWindow.Show();
        // UI preview keeps the user's current desktop shortcut untouched.
        if (!e.Args.Contains("--ui-qa-preview", StringComparer.OrdinalIgnoreCase))
            EnsureDesktopShortcut();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }

    public static void ApplyTheme(string theme)
    {
        var t = theme.Equals("Light", StringComparison.OrdinalIgnoreCase)
            ? ApplicationTheme.Light
            : ApplicationTheme.Dark;
        ApplicationThemeManager.Apply(t);

        // Shared WAHU UI Kit palette: keep control templates loaded from Dark,
        // and overlay only color tokens for Light when selected.
        var merged = Current.Resources.MergedDictionaries;
        var existingLight = merged.FirstOrDefault(d =>
            d.Source?.OriginalString.EndsWith("Wahu.Light.xaml",
                StringComparison.OrdinalIgnoreCase) == true);
        if (t == ApplicationTheme.Light)
        {
            if (existingLight is null)
                merged.Add(new ResourceDictionary
                {
                    Source = new Uri("/Styles/Wahu.Light.xaml", UriKind.Relative)
                });
        }
        else if (existingLight is not null)
        {
            merged.Remove(existingLight);
        }

        // Fluent controls use the Windows system accent by default (often bright blue).
        // Keep radio buttons, sliders, focus and progress in the same neutral palette
        // as the PC interface. This changes only presentation, not control behavior.
        var wahuAccent = t == ApplicationTheme.Dark
            ? Color.FromRgb(0x9F, 0xD6, 0xDF)
            : Color.FromRgb(0x35, 0x7D, 0x91);
        ApplicationAccentColorManager.Apply(wahuAccent, t, false);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("Đã xảy ra lỗi không mong muốn:\n" + e.Exception.Message,
            "WuWa Việt Hóa", MessageBoxButton.OK, MessageBoxImage.Error);
        try { Services.GetService<ILogService>()?.Error("UI", e.Exception.Message, e.Exception); } catch { }
        e.Handled = true;
    }

    private static void ApplyWindowIcon(Window window)
    {
        // FluentWindow đôi lúc không nạp URI ICO từ XAML khi chạy single-file,
        // khiến icon taskbar/Task Manager rơi về biểu tượng WPF trắng. Gán frame
        // đã cache trực tiếp lúc startup để Windows nhận đúng HICON của cửa sổ.
        var iconUri = new Uri("pack://application:,,,/Assets/app-logo-transparent.ico", UriKind.Absolute);
        window.Icon = BitmapFrame.Create(iconUri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private static void MigrateVerifiedLegacyContent()
    {
        try
        {
            var dir = AppContext.BaseDirectory;
            if (!R29MountedPak.ReleaseRequired(dir) || !R29MountedPak.PackageVerified(dir))
                return;
            var qaBackupOverride = Environment.GetEnvironmentVariable("VHWUWA_QA_BACKUP_DIRECTORY");
            var backupDir = string.IsNullOrWhiteSpace(qaBackupOverride)
                ? Path.Combine(AppPaths.AppData, "Backups", "legacy-release-content")
                : qaBackupOverride;
            var result = LegacyReleaseAssetMigration.BackupAndDeactivate(
                dir, backupDir, verifiedR29: true);
            if (result.BackedUp > 0 || result.UnknownPreserved > 0 || result.Errors.Count > 0)
            {
                Services.GetService<ILogService>()?.Info(
                    "Update", $"R29 migration: {result.BackedUp} old assets backed up; "
                        + $"{result.UnknownPreserved} modified assets preserved; "
                        + $"{result.Errors.Count} errors.");
                foreach (var error in result.Errors)
                    Services.GetService<ILogService>()?.Warn("Update", error);
            }
        }
        catch (Exception ex)
        {
            try { Services.GetService<ILogService>()?.Warn(
                "Update", "R29 migration skipped: " + ex.Message); } catch { }
        }
    }

    private static async Task CompleteReleaseBootstrapAsync(Window mainWindow, string[] args)
    {
        if (!ReleaseAssetBootstrapper.NeedsBootstrapQuick(AppContext.BaseDirectory)) return;

        try
        {
            Services.GetService<ILogService>()?.Info(
                "Update", "Đang hoàn tất bridge v3.0.31: R65 PAK + updater đầy đủ.");

            var result = await ReleaseAssetBootstrapper.EnsureAsync(AppContext.BaseDirectory);
            if (!result.Success)
            {
                Services.GetService<ILogService>()?.Warn(
                    "Update", "Bootstrap R65 chưa hoàn tất: " + result.Message);
                WahuDialog.Show(
                    "Ứng dụng đã lên v3.0.31 nhưng chưa tải xong dữ liệu R65/updater đầy đủ.\n\n"
                    + result.Message
                    + "\n\nHãy kiểm tra mạng rồi mở lại ứng dụng; hệ thống sẽ tự tiếp tục và không xóa dữ liệu cũ không xác minh.",
                    "WuWa Việt Hóa — Chưa hoàn tất cập nhật",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Services.GetService<ILogService>()?.Info("Update", result.Message);
            if (!result.Changed) return;

            // The old updater normally exits shortly after seeing health. Waiting here avoids
            // restarting the completed app while that old transaction is still committing.
            await WaitForUpdateParentExitAsync(args, TimeSpan.FromMinutes(3));

            var executable = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "VHWuWa.exe");
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory
            };
            Process.Start(startInfo);
            Current.Shutdown();
        }
        catch (Exception ex)
        {
            try { Services.GetService<ILogService>()?.Warn("Update", "Bootstrap R65 lỗi: " + ex.Message); }
            catch { }
        }
    }

    private static async Task WaitForUpdateParentExitAsync(string[] args, TimeSpan timeout)
    {
        var options = ParseArguments(args);
        if (!options.TryGetValue("update-updater-pid", out var pidText)
            || !int.TryParse(pidText, out var pid) || pid <= 0) return;

        try
        {
            using var updater = Process.GetProcessById(pid);
            if (options.TryGetValue("update-updater-start-ticks", out var ticksText)
                && long.TryParse(ticksText, out var expectedTicks)
                && updater.StartTime.ToUniversalTime().Ticks != expectedTicks)
                return;

            using var cts = new CancellationTokenSource(timeout);
            await updater.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Do not kill an updater from the new app. It owns rollback/commit state.
        }
        catch (ArgumentException)
        {
            // Updater already exited.
        }
        catch (InvalidOperationException)
        {
            // Updater exited while inspected.
        }
    }

    private static void CompleteUpdateStartup(string[] args)
    {
        try
        {
            var options = ParseArguments(args);
            var cleanupDirectory = ValidateUpdateCleanupDirectory(
                options.GetValueOrDefault("update-cleanup-dir"));

            if (options.TryGetValue("update-health-file", out var healthFile)
                && options.TryGetValue("update-expected-version", out var expectedVersion)
                && cleanupDirectory is not null)
            {
                var normalizedHealthFile = Path.GetFullPath(healthFile);
                if (!VHWuWa.Core.Services.PathValidation.IsSubPathOf(
                        normalizedHealthFile, cleanupDirectory))
                    throw new InvalidDataException("Đường dẫn health-check không hợp lệ.");

                var actualVersion = NormalizeVersion(
                    Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? string.Empty);
                if (!string.Equals(actualVersion, NormalizeVersion(expectedVersion),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"App khởi động sai phiên bản: cần {expectedVersion}, thực tế {actualVersion}.");

                Directory.CreateDirectory(cleanupDirectory);
                File.WriteAllText(normalizedHealthFile, actualVersion);
            }

            if (cleanupDirectory is not null)
            {
                var updaterPid = options.TryGetValue("update-updater-pid", out var pidText)
                                 && int.TryParse(pidText, out var parsedPid)
                    ? parsedPid
                    : 0;
                var updaterStartTicks = options.TryGetValue("update-updater-start-ticks", out var ticksText)
                                        && long.TryParse(ticksText, out var parsedTicks)
                    ? parsedTicks
                    : 0;
                _ = Task.Run(() => CleanupUpdateDirectory(
                    cleanupDirectory, updaterPid, updaterStartTicks));
            }
        }
        catch
        {
            // Không ghi health file: updater sẽ tự rollback. Không làm app crash thêm.
        }
    }

    private static void EnsureDesktopShortcut()
    {
        try
        {
            _ = DesktopShortcutService.EnsureCreated();
        }
        catch (Exception ex)
        {
            try
            {
                Services.GetService<ILogService>()?.Warn(
                    "Shortcut", "Không tạo được shortcut Desktop: " + ex.Message);
            }
            catch
            {
                // Shortcut chỉ là tiện ích; tuyệt đối không làm app khởi động thất bại.
            }
        }
    }

    private static Dictionary<string, string> ParseArguments(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            var key = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[++i]
                : "true";
            result[key] = value;
        }

        return result;
    }

    private static string? ValidateUpdateCleanupDirectory(string? path) =>
        ApplicationUpdateStaging.ValidateCleanupDirectory(path);
    private static void CleanupUpdateDirectory(
        string directory,
        int updaterPid,
        long updaterStartTicks)
    {
        if (updaterPid > 0)
        {
            try
            {
                using var updater = Process.GetProcessById(updaterPid);
                if (updaterStartTicks <= 0
                    || updater.StartTime.ToUniversalTime().Ticks == updaterStartTicks)
                    updater.WaitForExit(120_000);
            }
            catch
            {
                // Updater đã thoát.
            }
        }

        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(500);
            }
        }
    }

    private static string NormalizeVersion(string version)
    {
        if (!Version.TryParse(version, out var parsed)) return version.Trim();
        return new Version(parsed.Major, Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build)).ToString();
    }
}
