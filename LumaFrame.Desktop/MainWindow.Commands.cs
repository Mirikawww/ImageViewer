using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LumaFrame.Core.Imaging;
using LumaFrame.Desktop.Platform;

namespace LumaFrame.Desktop;

public sealed partial class MainWindow
{
    private static readonly FilePickerFileType[] OpenFormats =
    [
        new("图片文件") { Patterns = ImageDecoder.Extensions.Select(x => "*" + x).ToArray() },
        FilePickerFileTypes.All
    ];
    private static readonly FilePickerFileType[] ExportFormats =
    [
        new("PNG 图片") { Patterns = ["*.png"] },
        new("JPEG 图片") { Patterns = ["*.jpg", "*.jpeg"] },
        new("WebP 图片") { Patterns = ["*.webp"] }
    ];

    private async Task PickFiles()
    {
        if (_modal) return;
        _modal = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开图片", AllowMultiple = true, FileTypeFilter = OpenFormats,
                SuggestedStartLocation = await GetFolderLocation()
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length > 0) await OpenPathsAsync(paths);
        }
        catch (Exception ex) { Toast(FriendlyError(ex), error: true); }
        finally { _modal = false; }
    }

    private async Task PickFolder()
    {
        if (_modal) return;
        _modal = true;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "打开图片文件夹", AllowMultiple = false, SuggestedStartLocation = await GetFolderLocation()
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) await OpenPathsAsync([path]);
        }
        catch (Exception ex) { Toast(FriendlyError(ex), error: true); }
        finally { _modal = false; }
    }

    private async Task<IStorageFolder?> GetFolderLocation()
    {
        if (CurrentPath is not { } current || Path.GetDirectoryName(current) is not { } directory) return null;
        try { return await StorageProvider.TryGetFolderFromPathAsync(directory); }
        catch (Exception ex) when (IsFileError(ex)) { return null; }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
        e.DragEffects = paths.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (paths.Length > 0) await OpenPathsAsync(paths);
    }

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        var modifiers = e.KeyModifiers;
        if (e.Source is SelectableTextBlock && modifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.C) return;
        var handled = true;
        if (modifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.O: _ = PickFiles(); break;
                case Key.C: _ = CopyImage(); break;
                case Key.S: _ = ExportImage(); break;
                default: handled = false; break;
            }
        }
        else if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            switch (e.Key)
            {
                case Key.O: _ = PickFolder(); break;
                case Key.C: _ = CopyPath(); break;
                default: handled = false; break;
            }
        }
        else if (modifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            switch (e.Key)
            {
                case Key.Escape when _sliding || _fullscreen || DetailsPane.IsVisible:
                    if (_sliding) StopSlide();
                    if (_fullscreen) SwitchFullscreen();
                    else if (DetailsPane.IsVisible) ToggleDetails();
                    break;
                case Key.F2: _ = RenameImage(); break;
                case Key.F4: _ = RefreshFolder(); break;
                case Key.F5: ToggleSlide(); break;
                case Key.F11: SwitchFullscreen(); break;
                case Key.Home: NavigateTo(0); break;
                case Key.End: NavigateTo(_items.Length - 1); break;
                case Key.Left when e.Source is not SelectableTextBlock: Navigate(-1); break;
                case Key.Right when e.Source is not SelectableTextBlock: Navigate(1); break;
                case Key.PageUp: ChangeFrame(-1); break;
                case Key.PageDown: ChangeFrame(1); break;
                case Key.Space when e.Source is not Button and not SelectableTextBlock:
                    if (_source?.Metadata.Animated == true) ToggleAnimation();
                    else handled = false;
                    break;
                case Key.I: ToggleDetails(); break;
                case Key.T: ToggleFilmstrip(); break;
                case Key.R: Rotate(modifiers == KeyModifiers.Shift ? -1 : 1); break;
                case Key.H: Mirror(); break;
                case Key.D0 or Key.NumPad0 when IsImageReady: Viewport.Fit(); break;
                case Key.D1 or Key.NumPad1 when IsImageReady: Viewport.ActualSize(); break;
                case Key.Add or Key.OemPlus when IsImageReady: Viewport.ZoomStep(1); break;
                case Key.Subtract or Key.OemMinus when IsImageReady: Viewport.ZoomStep(-1); break;
                case Key.Delete when modifiers == KeyModifiers.None: _ = RecycleImage(); break;
                default: handled = false; break;
            }
        }
        else handled = false;
        if (handled) e.Handled = true;
    }

    private void OpenRecents()
    {
        var entries = _settings.Current.Recents.Select(path => Command(Path.GetFileName(path).Replace("_", "__"),
            () => _ = OpenPathsAsync([path]), tooltip: path)).Cast<Control>().ToList();
        if (entries.Count == 0) entries.Add(Command("暂无最近打开的图片", null, enabled: false));
        else
        {
            entries.Add(new Separator());
            entries.Add(Command("清空最近打开", () => { _settings.Current.Recents.Clear(); _settings.Save(); }));
        }
        ShowMenu(RecentButton, entries);
    }

    private void OpenMenu()
    {
        var ready = IsImageReady;
        var hasPath = CurrentPath is not null && !_loading;
        var entries = new List<Control>
        {
            Command("另存当前画面…", () => _ = ExportImage(), "Ctrl+S", ready && !_exporting),
            Command("复制当前画面", () => _ = CopyImage(), "Ctrl+C", ready && !_exporting),
            Command("复制文件路径", () => _ = CopyPath(), "Ctrl+Shift+C", hasPath),
            Command("在文件资源管理器中显示", RevealImage, enabled: hasPath),
            new Separator(),
            Submenu("排序方式", [
                Radio("文件名", _settings.Current.Sort == FolderSort.Name, () => SortFolder(FolderSort.Name)),
                Radio("修改时间", _settings.Current.Sort == FolderSort.Modified, () => SortFolder(FolderSort.Modified)),
                Radio("文件大小", _settings.Current.Sort == FolderSort.Size, () => SortFolder(FolderSort.Size)),
                new Separator(),
                Check("降序", _settings.Current.ReverseSort, () => { _settings.Current.ReverseSort = !_settings.Current.ReverseSort; SortFolder(_settings.Current.Sort); })]),
            Submenu("查看", [
                Check("显示缩略图", _settings.Current.Filmstrip, ToggleFilmstrip, _items.Length > 1),
                Check("加载所在文件夹", _settings.Current.LoadFolder, ToggleLoadFolder),
                Check("显示透明棋盘格", _settings.Current.Checkerboard, ToggleCheckerboard),
                Check("更精细的缩放", _settings.Current.OnePercentZoom, ToggleOnePercentZoom),
                Check("自动播放动图", _settings.Current.AutoPlay, ToggleAutoPlay),
                Command("向左旋转", () => Rotate(-1), "Shift+R", ready),
                Command("还原旋转和翻转", Viewport.ResetTransform, enabled: ready),
                Submenu("幻灯片间隔", new[] { 2, 4, 6, 10 }.Select(seconds =>
                    Radio($"{seconds} 秒", _settings.Current.SlideSeconds == seconds, () => SetSlideSeconds(seconds))))]),
            Submenu("外观", [Radio("跟随系统", _settings.Current.Theme == ThemeChoice.System, () => SetTheme(ThemeChoice.System)),
                Radio("浅色", _settings.Current.Theme == ThemeChoice.Light, () => SetTheme(ThemeChoice.Light)),
                Radio("深色", _settings.Current.Theme == ThemeChoice.Dark, () => SetTheme(ThemeChoice.Dark))]),
            new Separator(),
            Command("刷新文件夹", () => _ = RefreshFolder(), "F4", hasPath),
            Command("重命名…", () => _ = RenameImage(), "F2", hasPath),
            Command("移到回收站…", () => _ = RecycleImage(), "Delete", hasPath),
            new Separator(),
            Command("快捷键", () => _ = ShowHelp()),
            Command("关于", () => _ = ShowAbout())
        };
        ShowMenu(MoreButton, entries);
    }

    private void OpenImageMenu(Control target, bool mouse)
    {
        var ready = IsImageReady;
        ShowMenu(target,
        [
            Command("适应窗口", Viewport.Fit, "0", ready),
            Command("实际大小", Viewport.ActualSize, "1", ready),
            Command("向右旋转", () => Rotate(1), "R", ready),
            Command("水平翻转", Mirror, "H", ready),
            new Separator(),
            Command("复制当前画面", () => _ = CopyImage(), "Ctrl+C", ready && !_exporting),
            Command("另存当前画面…", () => _ = ExportImage(), "Ctrl+S", ready && !_exporting),
            Command("在文件资源管理器中显示", RevealImage, enabled: CurrentPath is not null),
            Command(_fullscreen ? "退出全屏" : "全屏", SwitchFullscreen, "F11", ready)
        ], mouse);
    }

    private static void ShowMenu(Control target, IEnumerable<Control> entries, bool mouse = false)
    {
        var menu = new ContextMenu { Placement = mouse ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedRight };
        foreach (var item in entries) menu.Items.Add(item);
        menu.Open(target);
    }

    private static MenuItem Command(string text, Action? action, string? shortcut = null, bool enabled = true, string? tooltip = null)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        if (shortcut is not null) item.InputGesture = KeyGesture.Parse(shortcut);
        if (tooltip is not null) ToolTip.SetTip(item, tooltip);
        if (action is not null) item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Submenu(string text, IEnumerable<Control> children)
    {
        var menu = new MenuItem { Header = text };
        foreach (var child in children) menu.Items.Add(child);
        return menu;
    }

    private static MenuItem Check(string text, bool value, Action action, bool enabled = true)
    {
        var item = Command(text, action, enabled: enabled);
        item.ToggleType = MenuItemToggleType.CheckBox;
        item.IsChecked = value;
        return item;
    }

    private static MenuItem Radio(string text, bool value, Action action)
    {
        var item = Command(text, action);
        item.ToggleType = MenuItemToggleType.Radio;
        item.IsChecked = value;
        return item;
    }

    private void SortFolder(FolderSort sort)
    {
        var path = CurrentPath;
        _settings.Current.Sort = sort;
        if (_items.Length == 0) { _settings.Save(); return; }
        SetFolder(ImageFolder.Order(_items, sort, _settings.Current.ReverseSort));
        _index = Array.FindIndex(_items, item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, path));
        RefreshChrome();
        UpdateFilmSelection();
        _settings.Save();
    }

    private void ToggleCheckerboard()
    {
        _settings.Current.Checkerboard = !_settings.Current.Checkerboard;
        RefreshChrome();
        _settings.Save();
    }

    private void ToggleLoadFolder()
    {
        _settings.Current.LoadFolder = !_settings.Current.LoadFolder;
        _settings.Save();
    }

    private void ToggleAutoPlay()
    {
        _settings.Current.AutoPlay = !_settings.Current.AutoPlay;
        if (_source?.Metadata.Animated == true && _playing != _settings.Current.AutoPlay) ToggleAnimation();
        _settings.Save();
    }

    private void SetTheme(ThemeChoice theme)
    {
        _settings.Current.Theme = theme;
        var variant = theme.Variant();
        if (Application.Current is { } app) app.RequestedThemeVariant = variant;
        RequestedThemeVariant = variant;
        _settings.Save();
    }

    private void SetSlideSeconds(int seconds)
    {
        _settings.Current.SlideSeconds = seconds;
        if (_sliding) ScheduleSlide();
        _settings.Save();
    }
}


