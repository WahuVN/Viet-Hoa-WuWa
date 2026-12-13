using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using VHWuWa.App.Services;
using VHWuWa.Core.Abstractions;
using VHWuWa.Core.Models;
using VHWuWa.Infrastructure;

namespace VHWuWa.App.ViewModels;

public partial class FontViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IFontService _fonts;
    private readonly IFontPreviewService _preview;

    [ObservableProperty] private string _message = "Chọn font bên dưới rồi bấm 'Áp dụng vào game'.";
    [ObservableProperty] private string _currentFont = "Mặc định";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _sampleText = "Gió lướt qua Hoàng Long, ánh trăng phủ lên hành trình phía trước.";
    [ObservableProperty] private ImageSource? _previewImage;
    [ObservableProperty] private string _previewMessage = "Chọn một font để xem trước.";
    [ObservableProperty] private int _previewFontSize = 30;
    [ObservableProperty] private int _fontWeight = 660;
    [ObservableProperty] private int _minimumFontWeight = 100;
    [ObservableProperty] private int _maximumFontWeight = 900;
    [ObservableProperty] private bool _canAdjustFontWeight;
    [ObservableProperty] private string _weightHelp = "Để chỉnh độ đậm liên tục, chọn Lexend Variable.";

    private string? _lastFontPath;
    private string? _customFontPath;
    [ObservableProperty] private bool _hasCustomFontSelected;

    public string WeightLabel => $"Độ đậm {FontWeight}";
    public string PreviewFontSizeLabel => $"{PreviewFontSize} px";
    public bool CanApplyToGame { get; private set; }
    public bool CanEditFont => !Busy;

    public string CustomFontName => string.IsNullOrWhiteSpace(_customFontPath)
        ? ""
        : Path.GetFileName(_customFontPath);

    public bool CanApplySelectedFont =>
        CanApplyToGame && !Busy &&
        (HasCustomFontSelected
            ? (!string.IsNullOrWhiteSpace(_customFontPath) && File.Exists(_customFontPath))
            : (SelectedLibraryFont is not null && !IsUnsupportedLibraryFont(SelectedLibraryFont)));

    public bool CanApplyLibraryFont =>
        CanApplyToGame && !Busy && SelectedLibraryFont is not null && !HasCustomFontSelected && !IsUnsupportedLibraryFont(SelectedLibraryFont);

    public string SelectedFontSummary
    {
        get
        {
            if (HasCustomFontSelected && !string.IsNullOrWhiteSpace(_customFontPath))
            {
                return CanAdjustFontWeight
                    ? $"Tệp từ máy: {CustomFontName} · Độ đậm {FontWeight}"
                    : $"Tệp từ máy: {CustomFontName}";
            }
            if (SelectedLibraryFont is not null)
            {
                return CanAdjustFontWeight
                    ? $"Thư viện: {SelectedLibraryFont.Name} · Độ đậm {FontWeight}"
                    : $"Thư viện: {SelectedLibraryFont.Name}";
            }
            return "Chưa chọn font";
        }
    }

    public string PrimaryApplyText
    {
        get
        {
            if (HasCustomFontSelected) return "Áp dụng font máy vào game";
            if (SelectedLibraryFont is null) return "Chọn font để áp dụng";
            if (IsUnsupportedLibraryFont(SelectedLibraryFont)) return "Chưa hỗ trợ";
            if (CanAdjustFontWeight || IsFontDownloaded) return "Áp dụng vào game";
            return "Tải & áp dụng vào game";
        }
    }

    private static bool IsUnsupportedLibraryFont(FontLibraryItem? item) =>
        item?.Pak.Equals("Segoe-UI-Variable_100_P.pak", StringComparison.OrdinalIgnoreCase) == true;

    private void NotifySelectionStateChanged()
    {
        OnPropertyChanged(nameof(CanEditFont));
        OnPropertyChanged(nameof(CanApplyLibraryFont));
        OnPropertyChanged(nameof(CanApplySelectedFont));
        OnPropertyChanged(nameof(CustomFontName));
        OnPropertyChanged(nameof(SelectedFontSummary));
        OnPropertyChanged(nameof(PrimaryApplyText));
    }

    partial void OnBusyChanged(bool value) => NotifySelectionStateChanged();
    partial void OnHasCustomFontSelectedChanged(bool value) => NotifySelectionStateChanged();

    private readonly List<FontLibraryItem> _allFonts = new();
    public ObservableCollection<FontLibraryItem> Library { get; } = new();
    [ObservableProperty] private FontLibraryItem? _selectedLibraryFont;
    [ObservableProperty] private string _libraryMessage = "";
    [ObservableProperty] private string _searchText = "";

    private static string FontDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    public FontViewModel(ISettingsService settings, IFontService fonts, IFontPreviewService preview)
    {
        _settings = settings;
        _fonts = fonts;
        _preview = preview;
        LoadLibrary();
    }

    private void LoadLibrary()
    {
        _allFonts.Clear();
        Library.Clear();
        var catalog = Path.Combine(FontDir, "fonts.json");
        if (!File.Exists(catalog))
        {
            LibraryMessage = "Không tìm thấy thư viện font.";
            return;
        }
        try
        {
            using var fs = File.OpenRead(catalog);
            var doc = System.Text.Json.JsonDocument.Parse(fs);
            foreach (var e in doc.RootElement.GetProperty("fonts").EnumerateArray())
            {
                var item = new FontLibraryItem(
                    e.GetProperty("name").GetString() ?? "",
                    e.TryGetProperty("pak", out var p) ? p.GetString() ?? "" : "",
                    e.TryGetProperty("src", out var s) ? s.GetString() ?? "" : "",
                    e.TryGetProperty("sizeKb", out var k) ? k.GetDouble() : 0);
                if (IsUnsupportedLibraryFont(item)) continue;
                _allFonts.Add(item);
                Library.Add(item);
            }
            SelectedLibraryFont = Library.FirstOrDefault(f => f.Name == "Lexend Variable" && File.Exists(ResolveSource(f.Src)))
                ?? Library.FirstOrDefault(f => f.Name == "Verdana")
                ?? Library.FirstOrDefault();
            LibraryMessage = $"{Library.Count} font sẵn sàng";
        }
        catch (Exception ex)
        {
            LibraryMessage = "Không đọc được thư viện: " + VHWuWa.Core.Services.ErrorFormatter.Humanize(null, ex);
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var term = SearchText.Trim().ToLowerInvariant();
        var previous = SelectedLibraryFont;
        var keepCustom = HasCustomFontSelected;
        var savedCustomPath = _customFontPath;
        Library.Clear();
        foreach (var font in _allFonts)
        {
            if (string.IsNullOrWhiteSpace(term) || font.Name.ToLowerInvariant().Contains(term))
                Library.Add(font);
        }
        var next = previous != null && Library.Contains(previous) ? previous : Library.FirstOrDefault();
        if (keepCustom && !string.IsNullOrWhiteSpace(savedCustomPath))
        {
            _suppressCustomClearOnLibraryChange = true;
            try { SelectedLibraryFont = next; }
            finally { _suppressCustomClearOnLibraryChange = false; }
        }
        else
        {
            SelectedLibraryFont = next;
        }
        LibraryMessage = string.IsNullOrWhiteSpace(term)
            ? $"{_allFonts.Count} font sẵn sàng"
            : $"{Library.Count}/{_allFonts.Count} kết quả";
    }

    public void OnActivated() => RefreshStatus(true);

    private void RefreshStatus(bool resetMessage)
    {
        var path = _settings.Settings.GamePath;
        var gameFound = !string.IsNullOrWhiteSpace(path)
            && File.Exists(Path.Combine(path, "Client", "Binaries", "Win64", "Client-Win64-Shipping.exe"));
        var r29Mode = R29MountedPak.ReleaseRequired(AppContext.BaseDirectory)
            || R29MountedPak.PackagePresent(AppContext.BaseDirectory);
        var r29Installed = gameFound && R29MountedPak.IsInstalled(path);
        CanApplyToGame = gameFound;
        OnPropertyChanged(nameof(CanApplyToGame));
        NotifySelectionStateChanged();

        if (gameFound && r29Mode)
        {
            var fontPak = _fonts.CurrentFontPak(path);
            CurrentFont = fontPak is not null ? FormatCurrentFont(fontPak)
                : (r29Installed ? "Font gốc của game" : "Chưa cài font");
            if (resetMessage)
                Message = "Chọn font trong thư viện hoặc tệp từ máy rồi bấm 'Áp dụng vào game'.";
            return;
        }
        if (!CanApplyToGame)
        {
            CurrentFont = "Chưa chọn thư mục game";
            if (resetMessage)
                Message = "Chưa chọn thư mục game PC (vẫn có thể thử và xem trước font).";
            return;
        }
        var pak = _fonts.CurrentFontPak(path);
        CurrentFont = pak ?? "Mặc định";
        if (Message.StartsWith("Chưa chọn thư mục game", StringComparison.Ordinal))
            Message = "Sẵn sàng.";
    }

    private static string FormatCurrentFont(string? pak)
    {
        if (string.IsNullOrWhiteSpace(pak)) return "Font gốc của game";
        if (pak.Equals("VietnameseFonts_B119_100_P.pak", StringComparison.OrdinalIgnoreCase))
            return "Lexend 660 · Chuẩn B119";
        return System.Text.RegularExpressions.Regex.Replace(
            Path.GetFileNameWithoutExtension(pak).Replace("_100_P", ""),
            @"_[0-9A-Fa-f]{20}$",
            "").Replace('_', ' ');
    }

    [RelayCommand]
    private async Task ApplySelectedFontAsync()
    {
        if (Busy) return;
        if (HasCustomFontSelected)
            await ApplyCustomFontAsync();
        else
            await ApplyLibraryFontAsync();
    }

    [RelayCommand]
    private void BrowseCustomFont()
    {
        if (Busy) return;
        PreviewFont();
    }

    [RelayCommand]
    private void UseLibraryFont()
    {
        if (Busy) return;
        _customFontPath = null;
        HasCustomFontSelected = false;
        RefreshSelectedLibraryPreview();
        if (SelectedLibraryFont is not null)
            Message = $"Đã chuyển về font thư viện '{SelectedLibraryFont.Name}'. Bấm 'Áp dụng vào game' để cài.";
        NotifySelectionStateChanged();
    }

    // Legacy command alias preserved for compatibility.
    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (Busy) return;
        PreviewFont();
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (Busy || !CanApplyToGame) return;
        Busy = true;
        Message = "Đang khôi phục bộ font chuẩn B119…";
        try
        {
            var r = await _fonts.RestoreDefaultAsync(_settings.Settings.GamePath);
            Message = r.Success ? "✅ Đã khôi phục font chuẩn tiếng Việt (Lexend 660 · B119)." : "❌ " + r.Error;
            LibraryMessage = Message;
        }
        finally
        {
            Busy = false;
            RefreshStatus(false);
        }
    }

    [RelayCommand]
    private void PreviewFont()
    {
        if (Busy) return;
        var dlg = new OpenFileDialog
        {
            Title = "Chọn tệp font từ máy (.ttf, .otf, .ttc)",
            Filter = "Font chữ (*.ttf;*.otf;*.ttc)|*.ttf;*.otf;*.ttc|Tất cả (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        _customFontPath = dlg.FileName;
        RenderPreview(dlg.FileName, isCustom: true);
        Message = $"Đã chọn tệp '{CustomFontName}'. Kiểm tra khung xem trước rồi bấm 'Áp dụng font máy vào game'.";
        NotifySelectionStateChanged();
    }

    private CancellationTokenSource? _previewRefreshCts;
    private bool _switchingFont;
    private bool _suppressCustomClearOnLibraryChange;

    private static string ResolveSource(string src)
        => Path.IsPathRooted(src) ? src : Path.Combine(FontDir, src);

    // Preview the exact face from the packaged PAK, falling back to local source path only if needed.
    private static string ResolveLibrarySource(FontLibraryItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Pak))
        {
            var raw = ResolveSource(item.Src);
            return File.Exists(raw) ? raw : "";
        }
        var pak = Path.Combine(FontDir, Path.GetFileName(item.Pak));
        if (File.Exists(pak))
        {
            var faces = R29FontComposition.ReadFaces(pak);
            if (faces.Count != 1 || !faces.TryGetValue(R29FontComposition.MainFace, out var face))
                throw new InvalidDataException("Gói font thư viện không hợp lệ.");
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(face))[..20];
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VHWuWa", "FontSources");
            Directory.CreateDirectory(dir);
            var extension = face.AsSpan(0, 4).SequenceEqual("OTTO"u8) ? ".otf" : ".ttf";
            var name = Path.GetFileNameWithoutExtension(item.Pak).Replace("_100_P", "");
            var path = Path.Combine(dir, name + "_" + hash + extension);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(face))
            {
                var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllBytes(stage, face); File.Move(stage, path, true); }
                finally { if (File.Exists(stage)) File.Delete(stage); }
            }
            return path;
        }
        if (!string.IsNullOrWhiteSpace(item.Src))
        {
            var fallbackSrc = ResolveSource(item.Src);
            if (File.Exists(fallbackSrc)) return fallbackSrc;
        }
        return "";
    }

    private int _defaultWeight = 660;
    public string WeightResetLabel => _defaultWeight.ToString();

    private void RenderPreview(string fontPath, bool isCustom = false)
    {
        _previewRefreshCts?.Cancel();
        _switchingFont = true;
        try
        {
            _lastFontPath = fontPath;
            HasCustomFontSelected = isCustom && File.Exists(fontPath);
            var isTtc = fontPath.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase);
            var info = FontWeightTools.Inspect(fontPath);
            CanAdjustFontWeight = info.IsVariable;
            MinimumFontWeight = info.IsVariable ? info.Minimum : info.Default;
            MaximumFontWeight = info.IsVariable ? info.Maximum : info.Default;
            WeightHelp = info.IsVariable
                ? $"Font biến thiên ({info.Minimum}–{info.Maximum}). Kéo thanh trượt hoặc bấm − / + để chỉnh độ đậm."
                : isTtc
                    ? "Bộ font TTC sẽ tự động tách mặt chữ hỗ trợ tiếng Việt khi cài vào game."
                    : $"Font tĩnh · độ đậm mặc định {info.Default}. Muốn tự kéo độ đậm nét chữ, bấm 'Chọn Lexend Variable'.";
            _defaultWeight = info.IsVariable && Path.GetFileName(fontPath).StartsWith("Lexend", StringComparison.OrdinalIgnoreCase)
                ? Math.Clamp(660, info.Minimum, info.Maximum) : info.Default;
            OnPropertyChanged(nameof(WeightResetLabel));
            FontWeight = _defaultWeight;
        }
        finally { _switchingFont = false; }
        NotifySelectionStateChanged();
        RequestPreviewRefresh();
    }

    private void RequestPreviewRefresh()
    {
        if (_switchingFont || string.IsNullOrWhiteSpace(_lastFontPath)) return;
        _previewRefreshCts?.Cancel();
        var next = new CancellationTokenSource();
        _previewRefreshCts = next;
        var source = _lastFontPath;
        var weight = FontWeight;
        var size = PreviewFontSize;
        var sample = SampleText;
        var variable = CanAdjustFontWeight;
        PreviewMessage = variable ? $"Độ đậm {weight} · đang tạo xem trước…" : "Đang tạo xem trước…";
        _ = RefreshPreviewAfterDelayAsync(next, source, weight, size, sample, variable);
    }

    partial void OnFontWeightChanged(int value)
    {
        OnPropertyChanged(nameof(WeightLabel));
        OnPropertyChanged(nameof(SelectedFontSummary));
        if (CanAdjustFontWeight) RequestPreviewRefresh();
    }

    partial void OnPreviewFontSizeChanged(int value)
    {
        OnPropertyChanged(nameof(PreviewFontSizeLabel));
        RequestPreviewRefresh();
    }

    [RelayCommand]
    private void ResetFontWeight() => FontWeight = Math.Clamp(_defaultWeight, MinimumFontWeight, MaximumFontWeight);

    [RelayCommand]
    private void DecreaseFontWeight() => FontWeight = Math.Max(MinimumFontWeight, FontWeight - 5);

    [RelayCommand]
    private void IncreaseFontWeight() => FontWeight = Math.Min(MaximumFontWeight, FontWeight + 5);

    private async Task RefreshPreviewAfterDelayAsync(CancellationTokenSource request,
        string source, int weight, int size, string sample, bool variable)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(variable ? 110 : 55, token);
            var result = await Task.Run(async () =>
            {
                var actual = variable ? await FontWeightTools.InstantiateAsync(source, weight, token) : source;
                token.ThrowIfCancellationRequested();
                var png = _preview.RenderPreview(actual, sample, size);
                if (png is null) return null;
                using var ms = new MemoryStream(png);
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                return img;
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_previewRefreshCts, request)) return;
            PreviewImage = result;
            var displayName = Path.GetFileName(source);
            PreviewMessage = result is null ? "Không đọc được tệp font đã chọn."
                : variable ? $"Xem thử: {displayName} · Độ đậm {weight} · cỡ xem thử {size} px"
                : $"Xem thử: {displayName} · cỡ xem thử {size} px";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(_previewRefreshCts, request))
            {
                PreviewImage = null;
                PreviewMessage = "Không tạo được bản xem trước: " +
                    VHWuWa.Core.Services.ErrorFormatter.Humanize(null, ex);
            }
        }
        finally
        {
            if (ReferenceEquals(_previewRefreshCts, request)) _previewRefreshCts = null;
            request.Dispose();
        }
    }

    [RelayCommand]
    private void SelectVariableFont()
    {
        var match = _allFonts.FirstOrDefault(f => f.Name == "Lexend Variable"
            && File.Exists(ResolveSource(f.Src))
            && FontWeightTools.Inspect(ResolveSource(f.Src)).IsVariable);
        if (match is null)
        {
            WeightHelp = "Không tìm thấy Lexend Variable. Hãy kiểm tra thư mục Fonts.";
            return;
        }
        _customFontPath = null;
        HasCustomFontSelected = false;
        if (!Library.Contains(match)) SearchText = "";
        if (SelectedLibraryFont == match)
            RefreshSelectedLibraryPreview();
        else
            SelectedLibraryFont = match;
        Message = "Đã chọn Lexend Variable — kéo thanh Độ đậm rồi bấm 'Áp dụng vào game'.";
        NotifySelectionStateChanged();
    }

    [RelayCommand]
    private void IncreasePreviewSize() => PreviewFontSize = Math.Min(72, PreviewFontSize + 2);

    [RelayCommand]
    private void DecreasePreviewSize() => PreviewFontSize = Math.Max(12, PreviewFontSize - 2);

    [RelayCommand]
    private void ResetPreviewSize() => PreviewFontSize = 30;

    [RelayCommand]
    private async Task ApplyCustomFontAsync()
    {
        if (Busy || !HasCustomFontSelected) return;
        var path = _settings.Settings.GamePath;
        if (!CanApplyToGame)
        {
            Message = "Chưa chọn thư mục game PC. Hãy chọn thư mục game ở Trang chủ trước khi áp dụng font.";
            return;
        }
        var targetFont = _customFontPath ?? _lastFontPath;
        if (string.IsNullOrWhiteSpace(targetFont) || !File.Exists(targetFont))
        {
            Message = "Hãy bấm 'Chọn tệp từ máy' để chọn file font (.ttf / .otf / .ttc) trước.";
            return;
        }

        Busy = true;
        var fileName = Path.GetFileName(targetFont);
        Message = $"Đang kiểm tra dấu tiếng Việt, đóng gói V12 và cài '{fileName}' vào game…";
        try
        {
            var chosenWeight = FontWeight;
            var effectiveFont = CanAdjustFontWeight
                ? await FontWeightTools.InstantiateAsync(targetFont, chosenWeight)
                : targetFont;
            var r = await _fonts.BuildAndApplyCustomFontAsync(path, effectiveFont);
            Message = r.Success
                ? (CanAdjustFontWeight
                    ? $"✅ Đã cài font '{fileName}' (độ đậm {chosenWeight}) vào game!"
                    : $"✅ Đã cài font '{fileName}' vào game!")
                : "❌ " + r.Error;
            LibraryMessage = Message;
        }
        catch (Exception ex)
        {
            Message = "❌ " + VHWuWa.Core.Services.ErrorFormatter.Humanize(null, ex);
            LibraryMessage = Message;
        }
        finally
        {
            Busy = false;
            RefreshStatus(false);
        }
    }

    partial void OnSampleTextChanged(string value) => RequestPreviewRefresh();

    [ObservableProperty] private bool _isFontDownloaded = true;
    [ObservableProperty] private bool _showDownloadButton;
    [ObservableProperty] private string _applyButtonText = "Áp dụng";
    [ObservableProperty] private string _downloadButtonText = "Tải font";

    partial void OnIsFontDownloadedChanged(bool value) => NotifySelectionStateChanged();

    private static readonly System.Net.Http.HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };

    private static async Task<bool> DownloadFontPakAsync(string pakFileName, string destinationPath)
    {
        var urls = new[]
        {
            $"https://raw.githubusercontent.com/WahuVN/Viet-Hoa-WuWa/main/Fonts/{Uri.EscapeDataString(pakFileName)}"
        };

        foreach (var url in urls)
        {
            try
            {
                using var res = await _http.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                if (res.IsSuccessStatusCode)
                {
                    var dir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var tempFile = destinationPath + ".tmp";
                    using (var s = await res.Content.ReadAsStreamAsync())
                    using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await s.CopyToAsync(fs);
                    }
                    if (File.Exists(destinationPath)) File.Delete(destinationPath);
                    File.Move(tempFile, destinationPath);
                    return true;
                }
            }
            catch { }
        }
        return false;
    }

    partial void OnSelectedLibraryFontChanged(FontLibraryItem? value)
    {
        if (!_suppressCustomClearOnLibraryChange && value is not null)
        {
            _customFontPath = null;
            HasCustomFontSelected = false;
        }
        if (!HasCustomFontSelected)
            RefreshSelectedLibraryPreview();
        NotifySelectionStateChanged();
    }

    private void RefreshSelectedLibraryPreview()
    {
        var value = SelectedLibraryFont;
        if (IsUnsupportedLibraryFont(value))
        {
            _previewRefreshCts?.Cancel();
            _lastFontPath = null;
            CanAdjustFontWeight = false;
            ShowDownloadButton = false;
            PreviewImage = null;
            ApplyButtonText = "Chưa hỗ trợ";
            LibraryMessage = "Segoe UI Variable không tương thích. Hãy chọn Segoe UI tĩnh.";
            PreviewMessage = LibraryMessage;
            WeightHelp = "Không thể tạo font tĩnh an toàn từ gói này.";
            return;
        }
        if (value is null)
        {
            _previewRefreshCts?.Cancel();
            _lastFontPath = null;
            CanAdjustFontWeight = false;
            PreviewImage = null;
            PreviewMessage = "Không có font được chọn.";
            ShowDownloadButton = false;
            return;
        }
        try
        {
            var source = ResolveLibrarySource(value);
            if (!string.IsNullOrWhiteSpace(source))
                RenderPreview(source, isCustom: false);
            else
            {
                _previewRefreshCts?.Cancel();
                _lastFontPath = null;
                CanAdjustFontWeight = false;
                PreviewImage = null;
                PreviewMessage = "Bấm 'Tải & áp dụng' để tải gói font này về máy.";
            }
        }
        catch (Exception ex)
        {
            _previewRefreshCts?.Cancel();
            _lastFontPath = null;
            CanAdjustFontWeight = false;
            PreviewImage = null;
            PreviewMessage = "Không đọc được gói font: " + ex.Message;
        }

        if (CanAdjustFontWeight)
        {
            IsFontDownloaded = true;
            ShowDownloadButton = false;
            ApplyButtonText = "Áp dụng";
            LibraryMessage = $"Font biến thiên · {value.Name}";
            return;
        }

        var pak = Path.Combine(FontDir, value.Pak);
        IsFontDownloaded = File.Exists(pak);
        ShowDownloadButton = !IsFontDownloaded;

        if (IsFontDownloaded)
        {
            ApplyButtonText = "Áp dụng";
            LibraryMessage = $"Sẵn sàng cài ngay · {value.Name}";
        }
        else
        {
            ApplyButtonText = "Tải & áp dụng";
            DownloadButtonText = $"Tải · {value.SizeKb:0} KB";
            LibraryMessage = $"Chưa có sẵn cục bộ · {value.Name}";
        }
    }

    [RelayCommand]
    private async Task DownloadFontOnlyAsync()
    {
        if (Busy || HasCustomFontSelected) return;
        if (SelectedLibraryFont is null || CanAdjustFontWeight) return;
        var pak = Path.Combine(FontDir, SelectedLibraryFont.Pak);
        if (File.Exists(pak))
        {
            IsFontDownloaded = true;
            ShowDownloadButton = false;
            ApplyButtonText = "Áp dụng";
            LibraryMessage = $"Sẵn sàng cài ngay · {SelectedLibraryFont.Name}";
            RefreshSelectedLibraryPreview();
            return;
        }

        Busy = true;
        LibraryMessage = $"Đang tải {SelectedLibraryFont.Name}…";
        Message = LibraryMessage;
        try
        {
            var ok = await DownloadFontPakAsync(SelectedLibraryFont.Pak, pak);
            if (ok && File.Exists(pak))
            {
                IsFontDownloaded = true;
                ShowDownloadButton = false;
                ApplyButtonText = "Áp dụng";
                LibraryMessage = $"✅ Đã tải {SelectedLibraryFont.Name}.";
                Message = LibraryMessage;
                RefreshSelectedLibraryPreview();
            }
            else
            {
                LibraryMessage = $"❌ Không thể tải font '{SelectedLibraryFont.Name}'. Kiểm tra mạng hoặc chọn tệp từ máy.";
                Message = LibraryMessage;
            }
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyLibraryFontAsync()
    {
        if (!CanApplyToGame || Busy) return;
        if (HasCustomFontSelected)
        {
            await ApplyCustomFontAsync();
            return;
        }
        var path = _settings.Settings.GamePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            Message = "Chưa chọn thư mục game PC.";
            LibraryMessage = Message;
            return;
        }
        if (SelectedLibraryFont is null)
        {
            Message = "Hãy chọn 1 font trong danh sách.";
            LibraryMessage = Message;
            return;
        }
        var selected = SelectedLibraryFont;
        var sourcePath = _lastFontPath;
        var variable = FontWeightTools.Inspect(sourcePath).IsVariable;
        var weight = FontWeight;
        var pak = Path.Combine(FontDir, selected.Pak);
        Busy = true;
        Message = $"Đang áp dụng font '{selected.Name}' vào game…";
        try
        {
            if (string.IsNullOrWhiteSpace(selected.Pak) && !variable)
            {
                Message = "❌ Không tìm thấy font Variable nguồn; kiểm tra Fonts/Lexend-Variable.ttf.";
                LibraryMessage = Message;
                return;
            }
            if (variable)
            {
                var source = sourcePath ?? throw new InvalidDataException("Thiếu nguồn font biến thiên.");
                var generated = await FontWeightTools.InstantiateAsync(source, weight);
                var result = await _fonts.BuildAndApplyCustomFontAsync(path, generated);
                Message = result.Success
                    ? $"✅ Đã áp dụng '{selected.Name}' (độ đậm {weight}) vào game!"
                    : "❌ " + result.Error;
                LibraryMessage = Message;
                return;
            }
            if (!File.Exists(pak))
            {
                LibraryMessage = $"Đang tải {selected.Name}…";
                Message = LibraryMessage;
                var ok = await DownloadFontPakAsync(selected.Pak, pak);
                if (!ok || !File.Exists(pak))
                {
                    // Offline fallback: if the local Windows font source exists, build directly from it!
                    var localFallback = !string.IsNullOrWhiteSpace(selected.Src) ? ResolveSource(selected.Src) : "";
                    if (!string.IsNullOrWhiteSpace(localFallback) && File.Exists(localFallback))
                    {
                        var fallbackRes = await _fonts.BuildAndApplyCustomFontAsync(path, localFallback);
                        Message = fallbackRes.Success
                            ? $"✅ Đã tạo & áp dụng '{selected.Name}' trực tiếp từ máy!"
                            : "❌ " + fallbackRes.Error;
                        LibraryMessage = Message;
                        return;
                    }
                    Message = $"❌ Không thể tải gói font '{selected.Name}'. Vui lòng kiểm tra kết nối mạng.";
                    LibraryMessage = Message;
                    return;
                }
                IsFontDownloaded = true;
                ShowDownloadButton = false;
                ApplyButtonText = "Áp dụng";
            }

            var r = await _fonts.ApplyFontPakAsync(path, pak);
            Message = r.Success
                ? $"✅ Đã áp dụng font '{selected.Name}' vào game!"
                : (r.Error?.StartsWith("❌") == true ? r.Error : "❌ " + r.Error);
            LibraryMessage = Message;
        }
        catch (Exception ex)
        {
            Message = "❌ " + VHWuWa.Core.Services.ErrorFormatter.Humanize(null, ex);
            LibraryMessage = Message;
        }
        finally
        {
            Busy = false;
            RefreshStatus(false);
        }
    }

    [RelayCommand]
    private async Task RemoveFontAsync()
    {
        if (Busy || !CanApplyToGame) return;
        if (WahuDialog.Show(
                "Gỡ bộ font tiếng Việt sẽ trả về font gốc của game (một số chữ tiếng Việt có thể bị lệch dấu). Bạn vẫn muốn gỡ?",
                "Gỡ về font gốc game",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning,
                System.Windows.MessageBoxResult.No,
                "Gỡ font",
                "Giữ lại") != System.Windows.MessageBoxResult.Yes)
            return;
        var path = _settings.Settings.GamePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            Message = "Chưa chọn thư mục game.";
            LibraryMessage = Message;
            return;
        }
        Busy = true;
        try
        {
            var r = await _fonts.RemoveFontPaksAsync(path);
            Message = r.Success
                ? "✅ Đã gỡ gói font tùy chỉnh, quay về font gốc của game."
                : (r.Error?.StartsWith("❌") == true ? r.Error : "❌ " + r.Error);
            LibraryMessage = Message;
        }
        catch (Exception ex)
        {
            Message = "❌ " + VHWuWa.Core.Services.ErrorFormatter.Humanize(null, ex);
            LibraryMessage = Message;
        }
        finally
        {
            Busy = false;
            RefreshStatus(false);
        }
    }
}

/// <summary>1 mục trong thư viện font (Fonts/fonts.json).</summary>
public sealed record FontLibraryItem(string Name, string Pak, string Src, double SizeKb)
{
    public string Display => SizeKb > 0 ? $"{Name}  ·  {SizeKb:0} KB" : Name;
}
