using System.Diagnostics;
using System.Security.Cryptography;
using VHWuWa.Infrastructure;

if (args.Length < 1) throw new ArgumentException("repo path");
var repo = Path.GetFullPath(args[0]);
var baseFont = Path.Combine(repo, R29FontComposition.DefaultRelativePath);
var raw = Path.Combine(repo, "Fonts", "Lexend-660.ttf");
var repak = Path.Combine(repo, "tools", "repak.exe");
void Check(bool ok, string name, string? error = null)
{
    if (!ok) throw new Exception(name + ": " + error);
    Console.WriteLine("PASS " + name);
}
if (args.Length == 3 && args[1] == "--derive")
{
    if (File.Exists(args[2])) throw new IOException("Refuse overwrite");
    var before = R29FontComposition.ReadFaces(baseFont);
    await R29FontComposition.BuildAsync(baseFont, File.ReadAllBytes(raw), repak, args[2]);
    var after = R29FontComposition.ReadFaces(args[2]);
    Check(after.Count == 10 && before.Where(f => f.Key != R29FontComposition.MainFace).All(f => after[f.Key].SequenceEqual(f.Value)), "B119_OTHER_NINE_EXACT");
    Check(after[R29FontComposition.MainFace].SequenceEqual(File.ReadAllBytes(raw)), "LEXEND_660_PAYLOAD_EXACT");
    Console.WriteLine("DERIVED_SHA256=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[2]))).ToLowerInvariant());
    return;
}
var app = AppContext.BaseDirectory;
var temp = Path.Combine(Path.GetTempPath(), "VHWuWa_FontQA_" + Guid.NewGuid().ToString("N"));
var game = Path.Combine(temp, "game");
var res = Path.Combine(game, "Client", "Saved", "Resources", "3.8.0");
var textPak = Path.Combine(res, "Vietnamese", "Vietnamese_99_P.pak");
var fontPak = Path.Combine(res, "VietnameseFonts", "VietnameseFonts_100_P.pak");
var official = Path.Combine(res, "Mount", "MountLang_en.txt");
var sig = Path.Combine(res, "Lang_en", "Base", "pakchunk10-WindowsNoEditor_P.sig");
var exe = Path.Combine(game, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe");
var foreign = Path.Combine(res, "OtherMod", "Foreign.pak");
foreach (var p in new[] { official, sig, exe, foreign }) Directory.CreateDirectory(Path.GetDirectoryName(p)!);
File.WriteAllText(official, "::Mount::\r\n");
File.WriteAllBytes(sig, [10, 20, 30, 40, 50]);
File.WriteAllBytes(exe, [1, 3, 3, 7]);
File.WriteAllText(foreign, "foreign immutable");
try
{
    var defaultPak = R29FontComposition.VerifyDefault(R29FontComposition.DefaultPath);
    var original = R29FontComposition.ReadFaces(defaultPak);
    Check(original.Count == 10, "DEFAULT_10_FACES");
    Check(original[R29FontComposition.MainFace].SequenceEqual(File.ReadAllBytes(raw)), "DEFAULT_660");
    var installed = R29MountedPak.Install(app, game);
    Check(installed.Success && R29MountedPak.IsInstalled(game), "TEXT_MOUNT_FIXTURE", installed.Error);
    var textHash = SHA256.HashData(File.ReadAllBytes(textPak));
    var svc = new FontService(null!, null!, () => false);
    var result = await svc.RestoreDefaultAsync(game);
    Check(result.Success && R29FontMountedPak.IsInstalled(game), "RESTORE_DEFAULT_SERVICE", result.Error);
    Check(File.ReadAllBytes(fontPak).SequenceEqual(File.ReadAllBytes(defaultPak)), "DEFAULT_COPY_EXACT");
    var running = new FontService(null!, null!, () => true);
    var protectedFont = SHA256.HashData(File.ReadAllBytes(fontPak));
    var blocked = await running.RestoreDefaultAsync(game);
    Check(!blocked.Success && protectedFont.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))), "RUNNING_GAME_RESTORE_BLOCKED");
    blocked = await running.RemoveFontPaksAsync(game);
    Check(!blocked.Success && protectedFont.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))), "RUNNING_GAME_REMOVE_BLOCKED");
    if (ViethoaInstaller.DetectGameRunning())
    {
        var productionGuard = new FontService(null!, null!);
        blocked = await productionGuard.RestoreDefaultAsync(game);
        Check(!blocked.Success && protectedFont.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))), "ACTUAL_LAUNCHER_GUARD_BLOCKED");
    }
    if (args.Length == 2 && args[1] == "--preserve-only")
    {
        var installer = new ViethoaInstaller(new PreserveQaLog(), quarantineRoot: Path.Combine(temp, "quarantine"), isGameRunning: () => false);
        var donorPath = Path.Combine(repo, "Fonts", "Verdana_100_P.pak");
        result = await svc.ApplyFontPakAsync(game, donorPath);
        Check(result.Success, "CUSTOM_INITIAL", result.Error);
        var customHash = SHA256.HashData(File.ReadAllBytes(fontPak));
        var receiptPath = Path.Combine(Path.GetDirectoryName(fontPak)!, "receipt.json");
        var receiptHash = SHA256.HashData(File.ReadAllBytes(receiptPath));
        result = await installer.InstallAsync(game, VHWuWa.Core.Models.NameVariant.English, true);
        Check(result.Success, "REINSTALL_SUCCESS", result.Error);
        Check(customHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))) &&
            receiptHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(receiptPath))), "REINSTALL_PRESERVES_CUSTOM_EXACT");
        result = await installer.UpdateTranslationPakAsync(game, VHWuWa.Core.Models.NameVariant.English);
        Check(result.Success, "UPDATE_SUCCESS", result.Error);
        Check(customHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))) &&
            receiptHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(receiptPath))), "UPDATE_PRESERVES_CUSTOM_EXACT");
        result = R29FontMountedPak.Install(game, donorPath);
        Check(result.Success && R29FontComposition.ReadFaces(fontPak).Count == 1, "LEGACY_SINGLE_FACE_FIXTURE", result.Error);
        result = await installer.InstallAsync(game, VHWuWa.Core.Models.NameVariant.English, true);
        Check(result.Success, "LEGACY_MIGRATION_SUCCESS", result.Error);
        Check(customHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPak))) ||
            (R29FontComposition.ReadFaces(fontPak).Count == 10 &&
             R29FontComposition.ReadFaces(fontPak)[R29FontComposition.MainFace].SequenceEqual(R29FontComposition.ReadFaces(donorPath)[R29FontComposition.MainFace])),
             "LEGACY_MIGRATION_KEEPS_FACE");
        var merged = R29FontComposition.ReadFaces(fontPak);
        Check(merged.Count == 10 && original.Where(f => f.Key != R29FontComposition.MainFace).All(f => merged[f.Key].SequenceEqual(f.Value)), "LEGACY_MIGRATION_NINE_FACES_EXACT");
        result = await svc.RemoveFontPaksAsync(game);
        Check(result.Success && !File.Exists(fontPak), "REMOVE_FONT_FIXTURE", result.Error);
        result = await installer.UpdateTranslationPakAsync(game, VHWuWa.Core.Models.NameVariant.English);
        Check(result.Success && File.ReadAllBytes(fontPak).SequenceEqual(File.ReadAllBytes(defaultPak)), "MISSING_FONT_SELF_HEAL", result.Error);
        Check(SHA256.HashData(File.ReadAllBytes(textPak)).SequenceEqual(textHash), "TEXT_PAK_EXACT");
        Console.WriteLine("PRESERVE_FONT_QA_COMPLETE");
        return;
    }

    var verdana = Path.Combine(repo, "Fonts", "Verdana_100_P.pak");
    var donor = R29FontComposition.ReadFaces(verdana)[R29FontComposition.MainFace];
    var sw = Stopwatch.StartNew();
    result = await svc.ApplyFontPakAsync(game, verdana);
    Check(result.Success, "STATIC_LIBRARY_APPLY_SERVICE", result.Error);
    var custom = R29FontComposition.ReadFaces(fontPak);
    Check(custom.Count == 10 && original.Where(f => f.Key != R29FontComposition.MainFace).All(f => custom[f.Key].SequenceEqual(f.Value)), "STATIC_OTHER_NINE_EXACT");
    Check(custom[R29FontComposition.MainFace].SequenceEqual(donor), "STATIC_DONOR_EXACT");
    Console.WriteLine("STATIC_APPLY_MS=" + sw.ElapsedMilliseconds);
    var compiler = Path.Combine(repo, "tools", "font-weight-instance.exe");
    var instance = Path.Combine(temp, "Lexend-675.ttf");
    var psi = new ProcessStartInfo(compiler) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { Path.Combine(repo, "Fonts", "Lexend-Variable.ttf"), instance, "675" }) psi.ArgumentList.Add(arg);
    using (var p = Process.Start(psi)!)
    {
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        Check(p.ExitCode == 0 && File.Exists(instance), "PACKAGED_VARIABLE_COMPILER_675", await stderr);
        Console.WriteLine(await stdout);
    }
    sw.Restart();
    result = await svc.BuildAndApplyCustomFontAsync(game, instance);
    Check(result.Success, "VARIABLE_APPLY_SERVICE", result.Error);
    custom = R29FontComposition.ReadFaces(fontPak);
    Check(custom.Count == 10 && original.Where(f => f.Key != R29FontComposition.MainFace).All(f => custom[f.Key].SequenceEqual(f.Value)), "VARIABLE_OTHER_NINE_EXACT");
    Check(custom[R29FontComposition.MainFace].SequenceEqual(File.ReadAllBytes(instance)), "VARIABLE_DONOR_EXACT");
    Console.WriteLine("VARIABLE_APPLY_MS=" + sw.ElapsedMilliseconds);
    var png = new FontPreviewService().RenderPreview(instance, "Tiếng Việt: Trời sáng, biển rộng.", 30);
    Check(png is { Length: > 100 } && png[0] == 0x89 && png[1] == 0x50, "EXACT_FONT_PREVIEW_PNG");
    foreach (var family in new[] { "Cascadia-Code-Regular", "Cascadia-Mono-Regular", "Segoe-UI-Variable", "Sitka-Text", "Sitka-Text-Italic" })
    {
        var libPak = Path.Combine(repo, "Fonts", family + "_100_P.pak");
        var previousFontHash = SHA256.HashData(File.ReadAllBytes(fontPak));
        result = await svc.ApplyFontPakAsync(game, libPak);
        if (family == "Segoe-UI-Variable")
        {
            Check(!result.Success && SHA256.HashData(File.ReadAllBytes(fontPak)).SequenceEqual(previousFontHash),
                "KNOWN_BROKEN_SEGOE_FAIL_CLOSED", result.Error);
            Console.WriteLine("SEGMENTED_UNSUPPORTED_FONT=" + result.Error);
            continue;
        }
        Check(result.Success, "STATICIZE_AND_INSTALL_" + family, result.Error);
        var faces = R29FontComposition.ReadFaces(fontPak);
        Check(faces.Count == 10 && original.Where(f => f.Key != R29FontComposition.MainFace).All(f => faces[f.Key].SequenceEqual(f.Value)), "PRESERVE_FALLBACKS_" + family);
        var payload = faces[R29FontComposition.MainFace];
        var facePath = Path.Combine(temp, family + ".font");
        File.WriteAllBytes(facePath, payload);
        var verify = new ProcessStartInfo(compiler) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        verify.ArgumentList.Add("--verify"); verify.ArgumentList.Add(facePath);
        using var v = Process.Start(verify)!;
        var vo = v.StandardOutput.ReadToEndAsync(); var ve = v.StandardError.ReadToEndAsync();
        await v.WaitForExitAsync();
        Check(v.ExitCode == 0, "INSTALLED_REAL_INK_" + family, await ve);
        Console.WriteLine(await vo);
    }
    if (args.Length >= 2 && File.Exists(args[1]))
    {
        var beforeInk = SHA256.HashData(File.ReadAllBytes(fontPak));
        result = await svc.BuildAndApplyCustomFontAsync(game, args[1]);
        Check(!result.Success && SHA256.HashData(File.ReadAllBytes(fontPak)).SequenceEqual(beforeInk), "EMPTY_GLYPH_REJECTED_NO_GAME_WRITE", result.Error);
    }
    var corrupt = Path.Combine(temp, "invalid.ttf");
    File.WriteAllText(corrupt, "bad font");
    var beforeBad = SHA256.HashData(File.ReadAllBytes(fontPak));
    result = await svc.BuildAndApplyCustomFontAsync(game, corrupt);
    Check(!result.Success && SHA256.HashData(File.ReadAllBytes(fontPak)).SequenceEqual(beforeBad), "INVALID_FONT_PRESERVES_INSTALLED");

    var winTtc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "cambria.ttc");
    if (File.Exists(winTtc))
    {
        var ttcPreview = new FontPreviewService().RenderPreview(winTtc, "Tiếng Việt: Ă Â Đ Ê Ô Ơ Ư", 28);
        Check(ttcPreview is { Length: > 100 } && ttcPreview[0] == 0x89, "TTC_PREVIEW_RENDER_PNG");
        result = await svc.BuildAndApplyCustomFontAsync(game, winTtc);
        Check(result.Success, "TTC_EXTRACT_AND_APPLY_SERVICE", result.Error);
        var ttcFaces = R29FontComposition.ReadFaces(fontPak);
        Check(ttcFaces.Count == 10 && original.Where(f => f.Key != R29FontComposition.MainFace).All(f => ttcFaces[f.Key].SequenceEqual(f.Value)), "TTC_PRESERVE_NINE_FALLBACKS");
    }

    result = await svc.RemoveFontPaksAsync(game);
    Check(result.Success && !File.Exists(fontPak), "REMOVE_SERVICE", result.Error);
    result = await svc.RestoreDefaultAsync(game);
    Check(result.Success && File.ReadAllBytes(fontPak).SequenceEqual(File.ReadAllBytes(defaultPak)), "RESTORE_AFTER_REMOVE", result.Error);
    Check(SHA256.HashData(File.ReadAllBytes(textPak)).SequenceEqual(textHash) && File.ReadAllText(foreign) == "foreign immutable" && File.ReadAllText(official) == "::Mount::\r\n", "TEXT_AND_OTHER_MODS_UNCHANGED");
    Console.WriteLine("FONT_QA_COMPLETE");
}
finally { try { Directory.Delete(temp, true); } catch { } }

sealed class PreserveQaLog : VHWuWa.Core.Abstractions.ILogService
{
    public string LogDirectory => Path.GetTempPath();
    public void Info(string operation, string message) { }
    public void Warn(string operation, string message) { }
    public void Error(string operation, string message, Exception? ex = null) { }
    public IReadOnlyList<VHWuWa.Core.Models.LogEntry> ReadRecent(int max = 500, string? levelFilter = null,
        string? search = null) => Array.Empty<VHWuWa.Core.Models.LogEntry>();
    public void Clear() { }
}
