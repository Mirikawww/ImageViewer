using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LumaFrame.Core.Imaging;

namespace LumaFrame.Desktop;

public sealed partial class MainWindow
{
    private void RefreshChrome()
    {
        var ready = IsImageReady;
        var item = _index >= 0 && _index < _items.Length ? _items[_index] : null;
        TitleFilename.Text = item?.Name;
        EmptyCard.IsVisible = item is null && !FileError.IsVisible;
        Toolbar.IsVisible = StatusBar.IsVisible = !_fullscreen;
        UpdateFilmstripVisibility();
        DetailsPane.IsVisible = !_fullscreen && _settings.Current.Details && ready;
        DetailsButton.Classes.Set("selected", DetailsPane.IsVisible);
        PreviousButton.IsVisible = NextButton.IsVisible = _items.Length > 1;
        PreviousButton.IsEnabled = _index > 0;
        NextButton.IsEnabled = _index >= 0 && _index + 1 < _items.Length;
        ExitFullscreenButton.IsVisible = _fullscreen;
        Viewport.IsHitTestVisible = ready;
        RotateButton.IsEnabled = FlipButton.IsEnabled = DetailsButton.IsEnabled = ready;
        ZoomIn.IsEnabled = ZoomOut.IsEnabled = ZoomValue.IsEnabled = FitButton.IsEnabled = ready;
        FullscreenButton.IsEnabled = ready;
        SlideshowButton.IsEnabled = _items.Length > 1;
        SlideshowButton.Classes.Set("selected", _sliding);
        SlideshowIcon.Kind = _sliding ? "Pause" : "Play";
        AutomationProperties.SetName(SlideshowButton, _sliding ? "停止幻灯片" : "播放幻灯片");
        ToolTip.SetTip(SlideshowButton, _sliding ? "停止幻灯片 (F5)" : "播放幻灯片 (F5)");
        Viewport.Checkerboard = _settings.Current.Checkerboard;
        Viewport.OnePercentZoom = _settings.Current.OnePercentZoom;
        PositionText.Text = item is null || _items.Length < 2 ? null : $"{_index + 1:N0} / {_items.Length:N0}";
        UpdateZoom();
        UpdatePlayback();
        if (DetailsPane.IsVisible) PopulateDetails();
    }

    private void UpdateZoom()
    {
        ZoomValue.Content = IsImageReady ? $"{Viewport.Zoom * 100:0.#}%" : "—";
        FitButton.Classes.Set("selected", IsImageReady && Viewport.FitMode);
        FlipButton.Classes.Set("selected", IsImageReady && Viewport.FlipX);
    }

    private void UpdatePlayback()
    {
        var metadata = _source?.Metadata;
        PlaybackBar.IsVisible = IsImageReady && metadata is { FrameCount: > 1 };
        if (metadata is null) return;
        PlayPauseButton.IsVisible = metadata.Animated;
        PlayPauseIcon.Kind = _playing ? "Pause" : "Play";
        AutomationProperties.SetName(PlayPauseButton, _playing ? "暂停动画" : "播放动画");
        FrameCountText.Text = $"{(metadata.Animated ? "帧" : "页")} {_frameIndex + 1} / {metadata.FrameCount}";
        PreviousFrameButton.IsEnabled = NextFrameButton.IsEnabled = metadata.FrameCount > 1;
    }

    private void PopulateDetails()
    {
        if (_source?.Metadata is not { } metadata) return;
        var rows = DetailsItems.Children;
        rows.Clear();
        rows.Add(new TextBlock
        {
            Text = Path.GetFileName(metadata.Path), FontSize = 15, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 3)
        });
        AddDetail("格式", metadata.Format.ToUpperInvariant());
        var (width, height) = _source.Dimensions(_frameIndex);
        AddDetail("分辨率", $"{width:N0} × {height:N0} 像素");
        AddDetail("文件大小", DisplayBytes(metadata.FileBytes));
        if (metadata.FrameCount > 1)
            AddDetail(metadata.Animated ? "动画帧数" : "页数", metadata.FrameCount.ToString("N0"));
        if (_index >= 0 && _index < _items.Length && _items[_index].Modified != DateTime.MinValue)
            AddDetail("修改时间", _items[_index].Modified.ToString("yyyy-MM-dd HH:mm"));
        foreach (var (name, value) in metadata.Details.OrderBy(field => MetadataPriority(field.Key)))
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            var label = name.ToLowerInvariant() switch
            {
                "make" or "manufacturer" => "制造商",
                "model" or "camera" => "相机",
                "lensmodel" or "lens" => "镜头",
                "datetimeoriginal" or "captured" or "taken" => "拍摄时间",
                "exposuretime" or "exposure" => "快门",
                "fnumber" or "aperture" => "光圈",
                "iso" or "isospeed" or "isospeedratings" or "photographicsensitivity" => "ISO",
                "lensmake" => "镜头制造商",
                "datetime" => "文件记录时间",
                "datetimedigitized" => "数字化时间",
                "offsettimeoriginal" => "拍摄时区",
                "offsettimedigitized" => "数字化时区",
                "offsettime" => "记录时区",
                "artist" => "作者",
                "copyright" => "版权",
                "software" => "软件",
                "imagedescription" => "描述",
                "exposurebiasvalue" => "曝光补偿",
                "exposureprogram" => "曝光程序",
                "meteringmode" => "测光模式",
                "focallengthin35mmfilm" => "35 mm 等效焦距",
                "whitebalance" => "白平衡",
                "flash" => "闪光灯",
                "gpslatitude" => "纬度",
                "gpslongitude" => "经度",
                "gpslatituderef" => "纬度方向",
                "gpslongituderef" => "经度方向",
                "gpsaltitude" => "海拔",
                "gpsaltituderef" => "海拔基准",
                "focallength" => "焦距",
                "colorspace" or "colorprofile" or "icc" => "色彩配置",
                "orientation" => "原始方向",
                "hasposter" => "独立封面",
                _ => name
            };
            AddDetail(label, value.Length > 512 ? value[..512] + "…" : value);
        }
        AddDetail("位置", Path.GetDirectoryName(metadata.Path) ?? metadata.Path, wrap: true);

        void AddDetail(string label, string value, bool wrap = false)
        {
            var overview = new StackPanel { Spacing = 4 };
            var heading = new TextBlock { Text = label, FontSize = 11 };
            heading.Classes.Add("muted");
            var content = new SelectableTextBlock
            {
                Text = value, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = wrap ? 4 : 1
            };
            ToolTip.SetTip(content, value);
            overview.Children.Add(heading);
            overview.Children.Add(content);
            rows.Add(overview);
        }
    }

    private static int MetadataPriority(string key) => key switch
    {
        "DateTimeOriginal" => 0, "Make" => 1, "Model" => 2, "LensModel" => 3,
        "ExposureTime" => 4, "FNumber" => 5, "ISOSpeedRatings" or "PhotographicSensitivity" or "ISOSpeed" => 6,
        "FocalLength" => 7, "ColorProfile" => 8, _ => 9
    };

    private static string DisplayBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes:N0} B";
        if (bytes < 1_048_576) return $"{bytes / 1024d:0.##} KB";
        if (bytes < 1_073_741_824) return $"{bytes / 1_048_576d:0.##} MB";
        return $"{bytes / 1_073_741_824d:0.##} GB";
    }

    private void ToggleDetails()
    {
        if (!IsImageReady || _fullscreen) return;
        _settings.Current.Details = !_settings.Current.Details;
        RefreshChrome();
        if (!_settings.Current.Details) Viewport.Focus();
    }

    private void ToggleFilmstrip()
    {
        if (_items.Length < 2 || _fullscreen) return;
        _settings.Current.Filmstrip = !_settings.Current.Filmstrip;
        RefreshChrome();
        UpdateFilmSelection();
    }

    private void ToggleOnePercentZoom()
    {
        _settings.Current.OnePercentZoom = !_settings.Current.OnePercentZoom;
        Viewport.OnePercentZoom = _settings.Current.OnePercentZoom;
        _settings.Save();
    }

    private ScrollViewer? FilmScroller() => FilmList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    private void ScrollFilm(int direction)
    {
        if (FilmScroller() is { } scroller)
            scroller.Offset = new Vector(scroller.Offset.X + direction * Math.Max(150, FilmList.Bounds.Width * 0.76), 0);
    }

    private void OnFilmWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y == 0 || FilmScroller() is not { } scroller) return;
        scroller.Offset = new Vector(scroller.Offset.X - e.Delta.Y * 88, 0);
        e.Handled = true;
    }

    private void UpdateFilmstripVisibility()
    {
        var hasSiblings = _items.Length > 1;
        FilmBand.IsVisible = !_fullscreen && _settings.Current.Filmstrip && hasSiblings;
        FilmToggle.IsVisible = hasSiblings;
        FilmToggle.Classes.Set("selected", _settings.Current.Filmstrip && hasSiblings);
    }

    private void UpdateCaptionButtons()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeWindowIcon.Kind = maximized ? "CaptionRestore" : "CaptionMaximize";
        var label = maximized ? "还原窗口" : "最大化窗口";
        AutomationProperties.SetName(MaximizeWindowButton, label);
        ToolTip.SetTip(MaximizeWindowButton, label);
    }

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized
        ? WindowState.Normal : WindowState.Maximized;

    private void SwitchFullscreen()
    {
        if (_fullscreen)
        {
            _fullscreen = false;
            WindowState = _previousWindowState;
        }
        else
        {
            if (!IsImageReady) return;
            _previousWindowState = WindowState;
            _fullscreen = true;
            WindowState = WindowState.FullScreen;
        }
        RefreshChrome();
        UpdateFilmSelection();
        Viewport.Focus();
    }

    private void Rotate(int turns) { if (IsImageReady) Viewport.Rotate(turns); }
    private void Mirror() { if (IsImageReady) Viewport.Mirror(); }

    private void ToggleSlide()
    {
        if (_sliding) { StopSlide(); return; }
        if (_items.Length < 2) return;
        _sliding = true;
        ScheduleSlide();
        RefreshChrome();
        Toast("幻灯片已开始，按 F5 或 Esc 停止。");
    }

    private void ScheduleSlide()
    {
        _slideTimer.Stop();
        _slideTimer.Interval = TimeSpan.FromSeconds(_settings.Current.SlideSeconds);
        _slideTimer.Start();
    }

    private void StopSlide()
    {
        if (!_sliding) return;
        _sliding = false;
        _slideTimer.Stop();
        RefreshChrome();
    }

    private void ToggleAnimation()
    {
        if (_source?.Metadata is not { Animated: true } metadata) return;
        _playing = !_playing;
        _animationTimer.Stop();
        if (_playing)
        {
            if (_frameIndex == metadata.FrameCount - 1) _plays = 0;
            ScheduleAnimation();
        }
        UpdatePlayback();
    }

    private void ScheduleAnimation()
    {
        if (!_playing || _source is not { } source) return;
        _animationTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(source.Delay(_frameIndex), 20, 600_000));
        _animationTimer.Start();
    }

    private async Task AdvanceAnimationAsync()
    {
        if (!_playing || _source is not { } source) return;
        if (_modal || WindowState == WindowState.Minimized) { ScheduleAnimation(); return; }
        var next = _frameIndex + 1;
        if (next >= source.Metadata.FrameCount)
        {
            _plays++;
            if (source.Metadata.LoopCount > 0 && _plays >= source.Metadata.LoopCount)
            {
                _playing = false;
                UpdatePlayback();
                return;
            }
            next = 0;
        }
        var rendered = await DisplayFrameAsync(next, Math.Min(PreviewEdge(), 2000), reset: false, showFailure: true);
        if (_source != source) return;
        if (!rendered && !_frameLoading) { _playing = false; UpdatePlayback(); }
        ScheduleAnimation();
    }

    private void ChangeFrame(int direction)
    {
        if (_source?.Metadata is not { FrameCount: > 1 } metadata || _frameLoading) return;
        _playing = false;
        _animationTimer.Stop();
        _plays = 0;
        UpdatePlayback();
        var next = (_frameIndex + direction + metadata.FrameCount) % metadata.FrameCount;
        _ = DisplayFrameAsync(next, metadata.Animated ? Math.Min(PreviewEdge(), 2000) : PreviewEdge(),
            reset: !metadata.Animated, showFailure: true);
    }

    private void Toast(string message, bool error = false)
    {
        if (_closing) return;
        ToastText.Text = message;
        if (error) ToastText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Error"));
        else ToastText.ClearValue(TextBlock.ForegroundProperty);
        ToastBorder.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static string FriendlyError(Exception ex) => ex switch
    {
        FileNotFoundException or DirectoryNotFoundException => "文件已移动、被删除，或暂时不可用。",
        UnauthorizedAccessException => "无法访问文件，请检查权限。",
        OutOfMemoryException => "图片所需的内存超过了可用额度。",
        InvalidDataException => "图片已损坏、格式不受支持，或超出安全解码限制。",
        IOException => "无法读取或写入文件。请检查路径和占用状态。",
        ArgumentException => "文件名或路径无效。",
        _ => "处理这张图片时出错。可以重试或继续查看其他图片。"
    };
}


