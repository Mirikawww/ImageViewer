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
    private async Task CopyPath()
    {
        if (CurrentPath is not { } path || Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(path); Toast("已复制文件路径"); }
        catch (Exception) { Toast("暂时无法访问剪贴板。", error: true); }
    }

    private async Task CopyImage()
    {
        if (_modal || _exporting || _source is not { } source || Clipboard is not { } clipboard) return;
        _exporting = true;
        var frame = _frameIndex;
        var turns = Viewport.QuarterTurns;
        var flip = Viewport.FlipX;
        try
        {
            var pixels = await ReadTransformed(source, frame, turns, flip);
            if (_source != source || _closing) return;
            using var bitmap = BitmapPixels.Create(pixels);
            var item = new DataTransferItem();
            item.SetBitmap(bitmap);
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
            await clipboard.FlushAsync();
            Toast("已复制到剪贴板");
        }
        catch (Exception ex) { if (!_closing) Toast(FriendlyError(ex), error: true); }
        finally { _exporting = false; }
    }

    private async Task ExportImage()
    {
        if (_modal || _exporting || _source is not { } source || CurrentPath is not { } current) return;
        _modal = true;
        _exporting = true;
        var frame = _frameIndex;
        var turns = Viewport.QuarterTurns;
        var flip = Viewport.FlipX;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "另存当前画面", DefaultExtension = "png", ShowOverwritePrompt = true,
                SuggestedFileName = Path.GetFileNameWithoutExtension(current) + " - 副本.png",
                SuggestedStartLocation = await GetFolderLocation(), FileTypeChoices = ExportFormats
            });
            if (file?.TryGetLocalPath() is not { } output || _closing || _source != source) return;
            output = Path.GetFullPath(output);
            if (StringComparer.OrdinalIgnoreCase.Equals(current, output))
            {
                Toast("请选择其他文件名，以保留原图。", error: true);
                return;
            }
            var pixels = await ReadTransformed(source, frame, turns, flip);
            if (_closing) return;
            await Task.Run(() => BitmapPixels.Save(pixels, output));
            Toast("已保存 " + Path.GetFileName(output));
        }
        catch (Exception ex) { if (!_closing) Toast(FriendlyError(ex), error: true); }
        finally { _modal = _exporting = false; }
    }

    private static async Task<PixelFrame> ReadTransformed(DecodedSource source, int index, int turns, bool flip)
    {
        var original = await source.ReadAsync(index, 0, CancellationToken.None);
        return await Task.Run(() => BitmapPixels.Transform(original, turns, flip, CancellationToken.None));
    }

    private void RevealImage()
    {
        if (CurrentPath is not { } path) return;
        try { ShellActions.Reveal(path); }
        catch (Exception ex) { Toast(FriendlyError(ex), error: true); }
    }

    private async Task RenameImage()
    {
        if (_modal || _loading || _exporting || CurrentPath is not { } original) return;
        var input = new TextBox
        {
            Text = Path.GetFileNameWithoutExtension(original), MinWidth = 290, MaxLength = 245,
            PlaceholderText = "输入新文件名"
        };
        Avalonia.Automation.AutomationProperties.SetName(input, "新文件名");
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        error.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Error"));
        var ext = Path.GetExtension(original);
        var description = SmallText($"保留扩展名 {ext}");
        var body = new StackPanel { Spacing = 8, Children = { input, description, error } };
        var dialog = CreateDialog("重命名图片", body, "重命名", "取消", out var yes);
        yes.IsDefault = true;
        yes.Click += async (_, _) =>
        {
            var requested = input.Text?.Trim() ?? string.Empty;
            if (!ValidName(requested) || requested.Length + ext.Length > 255)
            {
                error.Text = "请输入有效的文件名，并确保名称长度不超过 255 个字符。";
                error.IsVisible = true;
                return;
            }
            var result = Path.Combine(Path.GetDirectoryName(original)!, requested + ext);
            if (string.Equals(result, original, StringComparison.Ordinal)) { dialog.Close(); return; }
            yes.IsEnabled = false;
            try
            {
                await Task.Run(() => File.Move(original, result));
                if (_closing) return;
                UpdateAfterFileChange(original, result);
                dialog.Close();
                Toast("已重命名");
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                error.Text = File.Exists(result) ? "同一文件夹中已有重名的文件。" : FriendlyError(ex);
                error.IsVisible = true;
                yes.IsEnabled = true;
            }
        };
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        await RunDialog(dialog);
    }

    private async Task RecycleImage()
    {
        if (_modal || _loading || _exporting || CurrentPath is not { } path) return;
        var question = SmallText(Path.GetFileName(path));
        question.TextWrapping = TextWrapping.Wrap;
        var dialog = CreateDialog("将这张图片移到回收站？", question, "移到回收站", "取消", out var yes);
        yes.Click += async (_, _) =>
        {
            yes.IsEnabled = false;
            try
            {
                await Task.Run(() => ShellActions.Recycle(path));
                dialog.Close();
                if (_closing) return;
                UpdateAfterFileChange(path, null);
                Toast("已移到回收站");
            }
            catch (Exception ex)
            {
                dialog.Close();
                Toast(ex is IOException ? ex.Message : FriendlyError(ex), error: true);
            }
        };
        await RunDialog(dialog);
    }

    private void UpdateAfterFileChange(string original, string? replacement)
    {
        var previous = _index;
        var candidates = _items.Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x.Path, original)).ToList();
        _settings.Current.Recents.RemoveAll(p => StringComparer.OrdinalIgnoreCase.Equals(p, original));
        if (replacement is not null) candidates.Add(FolderItem.FromPath(replacement));
        SetFolder(ImageFolder.Order(candidates, _settings.Current.Sort, _settings.Current.ReverseSort));
        if (replacement is not null) _index = Array.FindIndex(_items, x => StringComparer.OrdinalIgnoreCase.Equals(replacement, x.Path));
        else _index = Math.Min(previous, _items.Length - 1);
        _settings.Save();
        if (_index >= 0) { _ = LoadAsync(_index, remember: replacement is not null); return; }
        RetireSource();
        StopSlide();
        FileError.IsVisible = false;
        RefreshChrome();
    }

    private async Task RefreshFolder()
    {
        if (_loading || _modal || CurrentPath is not { } path) return;
        await OpenPathsAsync(_explicitSet ? [path, .. _items.Select(x => x.Path).Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x, path))] : [path]);
    }

    private static bool ValidName(string value)
    {
        if (value.Length == 0 || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.EndsWith('.')) return false;
        var root = value.Split('.')[0].ToUpperInvariant();
        return root is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(root.Length == 4 && (root.StartsWith("COM", StringComparison.Ordinal) || root.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(root[3]));
    }

    private async Task ShowHelp()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowSpacing = 8 };
        var shortcuts = new (string Command, string Key)[] {
            ("打开图片 / 文件夹", "Ctrl+O / Ctrl+Shift+O"), ("上一张 / 下一张", "← / →"),
            ("第一张 / 最后一张", "Home / End"), ("缩放，拖动平移", "滚轮或 +/−，拖动"),
            ("适应窗口 / 实际大小", "0 / 1"), ("向右 / 向左旋转，水平翻转", "R / Shift+R，H"),
            ("动图播放或暂停，切换帧 / 页", "空格，Page Up / Down"), ("缩略图 / 详情", "T / I"),
            ("全屏 / 幻灯片", "F11 / F5"), ("复制画面 / 另存画面", "Ctrl+C / Ctrl+S"),
            ("刷新、重命名、移到回收站", "F4，F2，Delete")
        };
        for (var i = 0; i < shortcuts.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var (label, key) = shortcuts[i];
            var a = new TextBlock { Text = label, Margin = new Thickness(0, 0, 12, 0) };
            var b = SmallText(key);
            Grid.SetRow(a, i);
            Grid.SetRow(b, i);
            Grid.SetColumn(b, 1);
            grid.Children.Add(a);
            grid.Children.Add(b);
        }
        var dialog = CreateDialog("快捷键", grid, "关闭", null, out var done);
        done.Click += (_, _) => dialog.Close();
        await RunDialog(dialog);
    }

    private async Task ShowAbout()
    {
        var types = new TextBlock
        {
            Text = "JPEG、PNG、APNG、GIF、WebP、AVIF、HEIC / HEIF、BMP、TIFF、ICO、SVG",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 350
        };
        var body = new StackPanel { Spacing = 10, Children = { SmallText($"版本 {App.DisplayVersion}"), types } };
        var dialog = CreateDialog(App.DisplayName, body, "关闭", null, out var done);
        done.Click += (_, _) => dialog.Close();
        await RunDialog(dialog);
    }

    private static TextBlock SmallText(string value)
    {
        var block = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        block.Classes.Add("muted");
        return block;
    }

    private Window CreateDialog(string title, Control body, string accept, string? cancel, out Button acceptButton)
    {
        var window = new Window
        {
            Title = App.DisplayName, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            ShowInTaskbar = false, SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 376, MaxWidth = 550, MaxHeight = 640, RequestedThemeVariant = RequestedThemeVariant
        };
        acceptButton = new Button { Content = accept, MinWidth = 66 };
        acceptButton.Classes.Add("tool");
        acceptButton.Classes.Add("primary");
        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        if (cancel is not null)
        {
            var leave = new Button { Content = cancel, IsCancel = true, MinWidth = 58 };
            leave.Classes.Add("tool");
            leave.Click += (_, _) => window.Close();
            actions.Children.Add(leave);
            window.Opened += (_, _) => leave.Focus();
        }
        actions.Children.Add(acceptButton);
        var stack = new StackPanel { Spacing = 16, Margin = new Thickness(23, 19, 23, 21) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(body);
        stack.Children.Add(actions);
        window.Content = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        return window;
    }

    private async Task RunDialog(Window dialog)
    {
        if (_modal) return;
        _modal = true;
        try { await dialog.ShowDialog(this); }
        finally { _modal = false; Viewport.Focus(); }
    }
}


