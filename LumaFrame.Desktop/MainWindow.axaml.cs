using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LumaFrame.Core.Imaging;

namespace LumaFrame.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly PreferencesStore _settings;
    private readonly ImageDecoder _decoder = new();
    private readonly SemaphoreSlim _loader = new(1);
    private readonly Thumbnails _thumbnails;
    private readonly Dictionary<Control, ThumbItem> _containers = [];
    private readonly DispatcherTimer _animationTimer = new();
    private readonly DispatcherTimer _qualityTimer = new() { Interval = TimeSpan.FromMilliseconds(190) };
    private readonly DispatcherTimer _slideTimer = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private FolderItem[] _items = [];
    private ThumbItem[] _thumbItems = [];
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _loadCancellation;
    private CancellationTokenSource? _frameCancellation;
    private DecodedSource? _source;
    private Bitmap? _shown;
    private int _index = -1;
    private int _frameIndex;
    private int _shownEdge;
    private int _plays;
    private bool _explicitSet;
    private bool _selecting;
    private bool _loading;
    private bool _frameLoading;
    private bool _playing;
    private bool _sliding;
    private bool _closing;
    private bool _modal;
    private bool _exporting;
    private bool _fullscreen;
    private WindowState _previousWindowState;
    private double _normalWidth;
    private double _normalHeight;
    private string[] _startupPaths;

    public MainWindow() : this(new PreferencesStore(), []) { }

    public MainWindow(PreferencesStore settings, string[] startupPaths)
    {
        _settings = settings;
        _startupPaths = startupPaths;
        _normalWidth = Width = settings.Current.Width;
        _normalHeight = Height = settings.Current.Height;
        if (settings.Current.Maximized) WindowState = WindowState.Maximized;
        InitializeComponent();
        Width = _normalWidth;
        Height = _normalHeight;
        RequestedThemeVariant = settings.Current.Theme.Variant();
        _thumbnails = new(_decoder);
        BindEvents();
        BindBackdrop();
        RefreshChrome();
    }

    public string? CurrentPath => _index >= 0 && _index < _items.Length ? _items[_index].Path : null;
    public bool IsImageReady => _shown is not null && _source is not null;

    private void BindEvents()
    {
        Opened += async (_, _) =>
        {
            Viewport.Focus();
            if (_startupPaths.Length == 0) return;
            var paths = _startupPaths;
            _startupPaths = [];
            await OpenPathsAsync(paths);
        };
        Closed += (_, _) => ShutDown();
        SizeChanged += (_, _) =>
        {
            if (!_fullscreen && WindowState == WindowState.Normal)
            {
                _normalWidth = Width;
                _normalHeight = Height;
            }
            ScheduleQuality();
        };
        UpdateCaptionButtons();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == ActualTransparencyLevelProperty || change.Property == WindowStateProperty)
                UpdateBackdropStyle();
            if (change.Property != WindowStateProperty) return;
            UpdateCaptionButtons();
            if (_fullscreen && WindowState != WindowState.FullScreen)
            {
                _fullscreen = false;
                RefreshChrome();
            }
        };
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        OpenFileButton.Click += async (_, _) => await PickFiles();
        EmptyOpenButton.Click += async (_, _) => await PickFiles();
        OpenFolderButton.Click += async (_, _) => await PickFolder();
        RecentButton.Click += (_, _) => OpenRecents();
        MinimizeWindowButton.Click += (_, _) => WindowState = WindowState.Minimized;
        MaximizeWindowButton.Click += (_, _) => ToggleMaximize();
        CloseWindowButton.Click += (_, _) => Close();
        MoreButton.Click += (_, _) => OpenMenu();
        RotateButton.Click += (_, _) => Rotate(1);
        FlipButton.Click += (_, _) => Mirror();
        SlideshowButton.Click += (_, _) => ToggleSlide();
        FullscreenButton.Click += (_, _) => SwitchFullscreen();
        ExitFullscreenButton.Click += (_, _) => SwitchFullscreen();
        DetailsButton.Click += (_, _) => ToggleDetails();
        CloseDetailsButton.Click += (_, _) => ToggleDetails();
        PreviousButton.Click += (_, _) => Navigate(-1);
        NextButton.Click += (_, _) => Navigate(1);
        RetryButton.Click += (_, _) => _ = LoadAsync(_index);
        FitButton.Click += (_, _) => Viewport.Fit();
        ZoomValue.Click += (_, _) => Viewport.ActualSize();
        ZoomOut.Click += (_, _) => Viewport.ZoomStep(-1);
        ZoomIn.Click += (_, _) => Viewport.ZoomStep(1);
        FilmToggle.Click += (_, _) => ToggleFilmstrip();
        PlayPauseButton.Click += (_, _) => ToggleAnimation();
        PreviousFrameButton.Click += (_, _) => ChangeFrame(-1);
        NextFrameButton.Click += (_, _) => ChangeFrame(1);
        FilmScrollBack.Click += (_, _) => ScrollFilm(-1);
        FilmScrollForward.Click += (_, _) => ScrollFilm(1);
        FilmList.AddHandler(PointerWheelChangedEvent, OnFilmWheel, RoutingStrategies.Tunnel);
        FilmList.SelectionChanged += (_, _) =>
        {
            if (!_selecting && FilmList.SelectedIndex >= 0 && FilmList.SelectedIndex != _index)
                _ = LoadAsync(FilmList.SelectedIndex);
        };
        FilmList.ContainerPrepared += (_, e) =>
        {
            if (e.Index < 0 || e.Index >= _thumbItems.Length) return;
            var item = _thumbItems[e.Index];
            _containers[e.Container] = item;
            _thumbnails.Request(item);
        };
        FilmList.ContainerClearing += (_, e) =>
        {
            if (_containers.Remove(e.Container, out var item)) _thumbnails.Unprepare(item);
        };
        Viewport.ViewChanged += (_, _) =>
        {
            UpdateZoom();
            ScheduleQuality();
        };
        Viewport.FullScreenRequested += (_, _) => SwitchFullscreen();
        Stage.ContextRequested += (_, e) =>
        {
            if (!IsImageReady) return;
            OpenImageMenu(Stage, true);
            e.Handled = true;
        };
        _animationTimer.Tick += async (_, _) =>
        {
            _animationTimer.Stop();
            await AdvanceAnimationAsync();
        };
        _qualityTimer.Tick += async (_, _) =>
        {
            _qualityTimer.Stop();
            await ImproveQualityAsync();
        };
        _slideTimer.Tick += (_, _) =>
        {
            if (!_sliding || _loading || _modal || _items.Length < 2) return;
            _ = LoadAsync((_index + 1) % _items.Length);
        };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBorder.IsVisible = false; };
    }

    public async Task OpenPathsAsync(string[] paths)
    {
        if (paths.Length == 0 || _closing) return;
        Cancel(ref _scanCancellation);
        using var scan = new CancellationTokenSource();
        _scanCancellation = scan;
        var token = scan.Token;
        var sort = _settings.Current.Sort;
        var reverse = _settings.Current.ReverseSort;
        var busy = ShowBusyAfterDelay("正在读取文件夹…", token);
        try
        {
            var immediatePath = ImmediateTargetPath(paths);
            if (immediatePath is not null && paths.Length == 1 && !_settings.Current.LoadFolder)
            {
                StopSlide();
                _explicitSet = false;
                SetFolder([FolderItem.FromPath(immediatePath)]);
                _index = 0;
                RefreshChrome();
                await LoadAsync(0, remember: true);
                return;
            }
            Task loadTask;
            var firstItem = new TaskCompletionSource<FolderItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            var scanTask = Task.Run(() => ImageFolder.Scan(paths, sort, reverse, token,
                item => firstItem.TrySetResult(item)), token);
            if (immediatePath is not null)
            {
                StopSlide();
                _explicitSet = paths.Length > 1;
                SetFolder([FolderItem.FromPath(immediatePath)]);
                _index = 0;
                RefreshChrome();
                loadTask = LoadAsync(0, remember: true);
            }
            else
            {
                loadTask = Task.CompletedTask;
                if (await Task.WhenAny(scanTask, firstItem.Task) == firstItem.Task &&
                    !token.IsCancellationRequested && !_closing)
                {
                    var first = await firstItem.Task;
                    StopSlide();
                    _explicitSet = false;
                    SetFolder([first]);
                    _index = 0;
                    RefreshChrome();
                    loadTask = LoadAsync(0, remember: true);
                }
            }

            var result = await scanTask;
            if (token.IsCancellationRequested || _closing) return;
            if (result.Items.Length == 0)
            {
                await loadTask;
                Toast("这个文件夹里没有可打开的图片。", error: true);
                return;
            }
            StopSlide();
            _explicitSet = result.ExplicitSet;
            var currentPath = CurrentPath;
            SetFolder(result.Items);
            _index = currentPath is null
                ? result.Index
                : Array.FindIndex(_items, item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, currentPath));
            if (_index < 0) _index = result.Index;
            UpdateFilmSelection();
            RefreshChrome();
            var selectedPath = result.Items[result.Index].Path;
            if (currentPath is null || !StringComparer.OrdinalIgnoreCase.Equals(currentPath, selectedPath))
                await LoadAsync(result.Index, remember: true);
            else
                await loadTask;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (IsFileError(ex)) { Toast(FriendlyError(ex), error: true); }
        finally
        {
            if (_scanCancellation == scan)
            {
                _scanCancellation = null;
                if (!_loading) BusyChip.IsVisible = false;
            }
            await scan.CancelAsync();
            await busy;
        }
    }

    private static string? ImmediateTargetPath(string[] paths)
    {
        if (paths.Length == 0) return null;
        var path = Path.GetFullPath(paths[0]);
        return File.Exists(path) ? path : null;
    }

    private void SetFolder(FolderItem[] items)
    {
        _selecting = true;
        try
        {
            FilmList.ItemsSource = null;
            _containers.Clear();
            _thumbnails.Dispose();
            _items = items;
            _thumbItems = items.Select(f => new ThumbItem(f.Path, f.Name)).ToArray();
            FilmList.ItemsSource = _thumbItems;
        }
        finally { _selecting = false; }
    }

    private async Task LoadAsync(int index, bool remember = false)
    {
        if (_closing || index < 0 || index >= _items.Length) return;
        if (_sliding) _slideTimer.Stop();
        Cancel(ref _loadCancellation);
        using var loading = new CancellationTokenSource();
        _loadCancellation = loading;
        var token = loading.Token;
        _thumbnails.SetPriorityLoad(true);
        RetireSource(keepDisplay: true);
        _index = index;
        UpdateFilmSelection();
        _loading = true;
        FileError.IsVisible = false;
        BusyChip.IsVisible = false;
        RefreshChrome();
        var path = _items[index].Path;
        using var spinner = CancellationTokenSource.CreateLinkedTokenSource(token);
        _ = ShowBusyAfterDelay("正在打开图片…", spinner.Token);
        DecodedSource? opened = null;
        try
        {
            await _loader.WaitAsync(token);
            PixelFrame pixels;
            try
            {
                var edge = PreviewEdge();
                (opened, pixels) = await Task.Run(() =>
                {
                    var document = _decoder.Open(path, token);
                    try
                    {
                        var first = document.ReadFrame(0, document.Metadata.Animated ? Math.Min(edge, 2000) : edge, token);
                        return (new DecodedSource(document), first);
                    }
                    catch { document.Dispose(); throw; }
                }, token);
            }
            finally { _loader.Release(); }
            if (token.IsCancellationRequested || _closing) return;
            _source = opened;
            opened = null;
            _frameIndex = 0;
            _plays = 0;
            Present(pixels, reset: true);
            if (remember) { _settings.Remember(path); _settings.Save(); }
            _playing = _source.Metadata.Animated && _settings.Current.AutoPlay;
            if (_playing) ScheduleAnimation();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || _closing) return;
            RetireSource();
            FileErrorText.Text = FriendlyError(ex);
            FileError.IsVisible = true;
        }
        finally
        {
            opened?.Retire();
            spinner.Cancel();
            if (_loadCancellation == loading)
            {
                _loadCancellation = null;
                _loading = false;
                BusyChip.IsVisible = false;
                RefreshChrome();
                if (_sliding) ScheduleSlide();
            }
            _thumbnails.SetPriorityLoad(false);
        }
    }

    private async Task ShowBusyAfterDelay(string hint, CancellationToken token)
    {
        try { await Task.Delay(160, token); }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || _closing) return;
        BusyText.Text = hint;
        BusyChip.IsVisible = true;
    }

    private int PreviewEdge()
    {
        var bounds = Viewport.Bounds;
        return (int)Math.Clamp(Math.Max(bounds.Width, bounds.Height) * RenderScaling * 1.35, 1200, 3000);
    }

    private void Present(PixelFrame pixels, bool reset)
    {
        if (_source is null) return;
        var bitmap = BitmapPixels.Create(pixels);
        var old = _shown;
        _shown = bitmap;
        _shownEdge = Math.Max(pixels.Width, pixels.Height);
        var (width, height) = _source.Dimensions(_frameIndex);
        Viewport.SetFrame(bitmap, width, height, reset);
        old?.Dispose();
    }

    private void RetireSource(bool keepDisplay = false)
    {
        _animationTimer.Stop();
        _qualityTimer.Stop();
        Cancel(ref _frameCancellation);
        _frameLoading = _playing = false;
        _source?.Retire();
        _source = null;
        if (keepDisplay) return;
        Viewport.SetFrame(null, 0, 0, true);
        _shown?.Dispose();
        _shown = null;
        _shownEdge = 0;
        _frameIndex = 0;
    }

    private void ScheduleQuality()
    {
        if (_closing || _loading || _source is null || _shown is null || _source.Metadata.Animated) return;
        _qualityTimer.Stop();
        _qualityTimer.Start();
    }

    private async Task ImproveQualityAsync()
    {
        if (_source is not { } source || _frameLoading || source.Metadata.Animated || _shown is null) return;
        var (width, height) = source.Dimensions(_frameIndex);
        var max = Math.Max(width, height);
        var target = Math.Min(max, (int)Math.Clamp(Math.Ceiling(max * Viewport.Zoom * 1.28), 1, 9000));
        if (target <= _shownEdge * 1.11) return;
        await DisplayFrameAsync(_frameIndex, target, reset: false, showFailure: false);
    }

    private async Task<bool> DisplayFrameAsync(int index, int edge, bool reset, bool showFailure)
    {
        if (_source is not { } source) return false;
        Cancel(ref _frameCancellation);
        using var cancellation = new CancellationTokenSource();
        _frameCancellation = cancellation;
        var token = cancellation.Token;
        _frameLoading = true;
        try
        {
            var next = await source.ReadAsync(index, edge, token);
            if (token.IsCancellationRequested || _source != source || _closing) return false;
            _frameIndex = index;
            Present(next, reset);
            if (reset && DetailsPane.IsVisible) PopulateDetails();
            UpdatePlayback();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex)
        {
            if (showFailure && !token.IsCancellationRequested && !_closing) Toast(FriendlyError(ex), error: true);
            return false;
        }
        finally
        {
            if (_frameCancellation == cancellation) { _frameLoading = false; _frameCancellation = null; }
        }
    }

    private void Navigate(int delta) => NavigateTo(_index + delta);
    private void NavigateTo(int index)
    {
        if (_items.Length > 0 && index >= 0 && index < _items.Length && index != _index) _ = LoadAsync(index);
    }

    private void UpdateFilmSelection()
    {
        _selecting = true;
        try { FilmList.SelectedIndex = _index; }
        finally { _selecting = false; }
        if (FilmBand.IsVisible && _index >= 0 && _index < _thumbItems.Length)
            FilmList.ScrollIntoView(_thumbItems[_index]);
    }

    private void ShutDown()
    {
        _closing = true;
        Cancel(ref _scanCancellation);
        Cancel(ref _loadCancellation);
        RetireSource();
        _thumbnails.Dispose();
        _slideTimer.Stop();
        _toastTimer.Stop();
        _settings.Current.Width = _normalWidth;
        _settings.Current.Height = _normalHeight;
        _settings.Current.Maximized = (_fullscreen ? _previousWindowState : WindowState) == WindowState.Maximized;
        _settings.Save();
    }

    private static void Cancel(ref CancellationTokenSource? cancellation)
    {
        var old = cancellation;
        cancellation = null;
        if (old is null) return;
        old.Cancel();

    }
}



