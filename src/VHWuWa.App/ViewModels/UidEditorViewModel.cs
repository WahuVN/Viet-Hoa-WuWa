using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VHWuWa.App.Services;
using VHWuWa.Core.Abstractions;
using VHWuWa.Core.Models;
using VHWuWa.Infrastructure;

namespace VHWuWa.App.ViewModels;

public partial class UidEditorViewModel : PakEditorViewModelBase
{
    public ObservableCollection<EditableMatrixRow> Items { get; } = [];
    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private string _customUid = "";
    private string _originalUid = "";

    private bool IsR29Mode => R29MountedPak.PackagePresent(AppContext.BaseDirectory);
    public bool CanEditUid => IsR29Mode || CanEditBuild;
    public bool IsUidDirty => !string.Equals((CustomUid ?? "").Trim(), (_originalUid ?? "").Trim(), StringComparison.Ordinal);
    public int DirtyCount => Items.Count(item => item.IsDirty);

    partial void OnCustomUidChanged(string value) => OnPropertyChanged(nameof(IsUidDirty));

    private readonly ISettingsService _uidSettings;

    public UidEditorViewModel(PakEditorBridge bridge, IViethoaInstaller installer,
        ISettingsService settings) : base(bridge, installer, settings)
    {
        _uidSettings = settings;
    }

    public async Task LoadAsync(bool force = false)
    {
        if (Loaded && !force) return;
        await RunAsync("Đang đọc thiết lập UID…", async () =>
        {
            if (IsR29Mode)
            {
                var uidState = await Task.Run(() => R29UidMountedPak.Inspect(_uidSettings.Settings.GamePath));
                _originalUid = uidState.CustomText;
                CustomUid = uidState.CustomText;
                OnPropertyChanged(nameof(IsUidDirty));
                OnPropertyChanged(nameof(CanEditUid));
                try
                {
                    var matrix = ReadMatrix(await Bridge.RequestAsync(new { command = "matrix", category = "uid" }));
                    Items.Clear();
                    foreach (var dto in matrix.Items)
                    {
                        var row = new EditableMatrixRow
                        {
                            Id = dto.Id, Cn = dto.Cn, En = dto.En,
                            DefaultName = dto.DefaultName, DefaultVi = dto.DefaultVi, DefaultHv = dto.DefaultHv,
                            Vi = dto.Vi, Hv = dto.Hv, Element = dto.Element
                        };
                        row.AcceptCurrent();
                        row.PropertyChanged += RowChanged;
                        Items.Add(row);
                    }
                    OnPropertyChanged(nameof(DirtyCount));
                }
                catch { }
                Loaded = true;
                Status = uidState.Message;
                return;
            }

            try
            {
                var uidResponse = await Bridge.RequestAsync(new { command = "get-uid" });
                var uidVal = uidResponse["uid_text"]?.GetValue<string>() ?? "";
                _originalUid = uidVal;
                CustomUid = uidVal;
                OnPropertyChanged(nameof(IsUidDirty));
            }
            catch { }

            var legacyMatrix = ReadMatrix(await Bridge.RequestAsync(new { command = "matrix", category = "uid" }));
            Items.Clear();
            foreach (var dto in legacyMatrix.Items)
            {
                var row = new EditableMatrixRow
                {
                    Id = dto.Id, Cn = dto.Cn, En = dto.En,
                    DefaultName = dto.DefaultName, DefaultVi = dto.DefaultVi, DefaultHv = dto.DefaultHv,
                    Vi = dto.Vi, Hv = dto.Hv, Element = dto.Element
                };
                row.AcceptCurrent();
                row.PropertyChanged += RowChanged;
                Items.Add(row);
            }
            OnPropertyChanged(nameof(DirtyCount));
            Loaded = true;
            Status = string.IsNullOrWhiteSpace(CustomUid)
                ? "UID đang ẩn."
                : $"Tên đang dùng: {CustomUid}";
        });
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditableMatrixRow.IsDirty)) OnPropertyChanged(nameof(DirtyCount));
    }

    private static void EnsureGameNotRunningForUid()
    {
        if (Process.GetProcessesByName("Client-Win64-Shipping").Length > 0)
            throw new InvalidOperationException("Game Wuthering Waves đang chạy. Hãy đóng hẳn game rồi áp dụng UID.");
    }

    [RelayCommand]
    private async Task SaveUidAsync()
    {
        var text = (CustomUid ?? "").Trim();
        if (IsR29Mode)
        {
            await RunAsync(string.IsNullOrWhiteSpace(text)
                ? "Đang bật Ẩn UID (mặc định)…"
                : $"Đang đặt tên UID “{text}” và áp dụng vào game…", async () =>
            {
                EnsureGameNotRunningForUid();
                var game = _uidSettings.Settings.GamePath;
                var mode = string.IsNullOrWhiteSpace(text) ? R29UidMode.Hidden : R29UidMode.Custom;
                var result = await Task.Run(() => R29UidMountedPak.Apply(AppContext.BaseDirectory, game, mode, text));
                if (!result.Success) throw new InvalidOperationException(result.Error);
                _originalUid = text;
                CustomUid = text;
                OnPropertyChanged(nameof(IsUidDirty));
                Status = string.IsNullOrWhiteSpace(text)
                    ? "Đã ẩn UID (mặc định)."
                    : $"Đã thay UID bằng “{text}” trong game.";
            });
            return;
        }

        await RunAsync(string.IsNullOrWhiteSpace(text)
            ? "Đang ẩn UID và tạo PAK…"
            : "Đang lưu UID và tạo PAK…", async () =>
        {
            await Bridge.RequestAsync(new { command = "save-uid", uid_text = text });
            _originalUid = text;
            CustomUid = text;
            OnPropertyChanged(nameof(IsUidDirty));
            UpdateInstallPrompt(true, true, true);
            Status = string.IsNullOrWhiteSpace(text)
                ? "Đã ẩn UID. PAK đã sẵn sàng."
                : "Đã lưu tên UID. PAK đã sẵn sàng.";
            
            Loaded = false;
            await LoadAsync(true);
        });
    }

    [RelayCommand]
    private async Task ResetUidAsync()
    {
        if (IsR29Mode)
        {
            await RunAsync("Đang bật Ẩn UID (mặc định)…", async () =>
            {
                EnsureGameNotRunningForUid();
                var result = await Task.Run(() => R29UidMountedPak.Apply(
                    AppContext.BaseDirectory, _uidSettings.Settings.GamePath, R29UidMode.Hidden));
                if (!result.Success) throw new InvalidOperationException(result.Error);
                CustomUid = "";
                _originalUid = "";
                OnPropertyChanged(nameof(IsUidDirty));
                Status = "Đã ẩn UID (mặc định).";
            });
            return;
        }

        await RunAsync("Đang ẩn UID và tạo PAK…", async () =>
        {
            await Bridge.RequestAsync(new { command = "reset-uid" });
            CustomUid = "";
            _originalUid = "";
            OnPropertyChanged(nameof(IsUidDirty));
            UpdateInstallPrompt(true, true, true);
            Status = "Đã ẩn UID. PAK đã sẵn sàng.";
            Loaded = false;
            await LoadAsync(true);
        });
    }

    [RelayCommand]
    private async Task ShowOriginalUidAsync()
    {
        if (!IsR29Mode)
        {
            Status = "Chức năng Hiện UID gốc áp dụng cho bản R65.";
            return;
        }
        await RunAsync("Đang bật hiện UID gốc trong game…", async () =>
        {
            EnsureGameNotRunningForUid();
            var result = await Task.Run(() => R29UidMountedPak.Apply(
                AppContext.BaseDirectory, _uidSettings.Settings.GamePath, R29UidMode.Original));
            if (!result.Success) throw new InvalidOperationException(result.Error);
            CustomUid = "";
            _originalUid = "";
            OnPropertyChanged(nameof(IsUidDirty));
            Status = "Đã bật hiện UID gốc trong game.";
        });
    }

    [RelayCommand]
    private async Task SaveBuildAsync()
    {
        var changed = Items.Where(item => item.IsDirty).ToList();
        var uidChanged = IsUidDirty;
        if (changed.Count == 0 && !uidChanged)
        {
            Status = "Chưa có thay đổi nào cần lưu.";
            return;
        }

        await RunAsync("Đang lưu bảng UID và tạo PAK…", async () =>
        {
            var req = new Dictionary<string, object>
            {
                ["command"] = "save-build",
                ["category"] = "uid",
                ["items"] = changed.Select(ToPayload).ToArray(),
                ["modes"] = new[] { "vi", "hv" }
            };
            if (uidChanged)
            {
                req["uid_text"] = (CustomUid ?? "").Trim();
            }
            await Bridge.RequestAsync(req);
            foreach (var item in changed) item.AcceptCurrent();
            if (uidChanged)
            {
                _originalUid = (CustomUid ?? "").Trim();
                OnPropertyChanged(nameof(IsUidDirty));
            }
            OnPropertyChanged(nameof(DirtyCount));
            UpdateInstallPrompt(true, true, true);
            Status = "Đã lưu bảng UID. PAK đã sẵn sàng.";
        });
    }
}
