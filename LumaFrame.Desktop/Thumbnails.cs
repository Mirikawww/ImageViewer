using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LumaFrame.Core.Imaging;

namespace LumaFrame.Desktop;

public sealed class ThumbItem(string path, string name) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public bool HasImage => Image is not null;
    private Bitmap? _image;
    public Bitmap? Image
    {
        get => _image;
        internal set
        {
            if (_image == value) return;
            _image?.Dispose();
            _image = value;
            OnChanged();
            OnChanged(nameof(HasImage));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}

internal sealed class Thumbnails(ImageDecoder decoder) : IDisposable
{
    private const int CacheSize = 100;
    private readonly SemaphoreSlim _worker = new(2);
    private readonly Dictionary<ThumbItem, CancellationTokenSource> _pending = [];
    private readonly Dictionary<ThumbItem, LinkedListNode<ThumbItem>> _cache = [];
    private readonly LinkedList<ThumbItem> _lru = [];
    private readonly HashSet<ThumbItem> _failed = [];
    private readonly HashSet<ThumbItem> _deferred = [];
    private int _priorityLoads;

    public void SetPriorityLoad(bool active)
    {
        if (active)
        {
            _priorityLoads++;
            return;
        }

        if (_priorityLoads == 0 || --_priorityLoads != 0) return;
        var deferred = _deferred.ToArray();
        _deferred.Clear();
        foreach (var item in deferred) Request(item);
    }

    public async void Request(ThumbItem item)
    {
        if (_priorityLoads > 0)
        {
            _deferred.Add(item);
            return;
        }
        if (_cache.Remove(item, out var existing))
        {
            _lru.Remove(existing);
            _cache[item] = _lru.AddFirst(item);
            return;
        }
        if (_failed.Contains(item) || _pending.ContainsKey(item)) return;
        using var source = new CancellationTokenSource();
        var token = source.Token;
        _pending.Add(item, source);
        try
        {
            await _worker.WaitAsync(token);
            PixelFrame pixels;
            try { pixels = await Task.Run(() => decoder.Thumbnail(item.Path, 176, token), token); }
            finally { _worker.Release(); }
            if (token.IsCancellationRequested) return;
            item.Image = BitmapPixels.Create(pixels);
            _cache.Add(item, _lru.AddFirst(item));
            if (_cache.Count > CacheSize && _lru.Last is { } tail)
            {
                _lru.RemoveLast();
                _cache.Remove(tail.Value);
                tail.Value.Image = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!token.IsCancellationRequested) _failed.Add(item); }
        finally
        {
            if (_pending.TryGetValue(item, out var current) && current == source) _pending.Remove(item);
        }
    }

    public void Unprepare(ThumbItem item)
    {
        if (_pending.Remove(item, out var source)) source.Cancel();
    }

    public void Dispose()
    {
        _priorityLoads = 0;
        _deferred.Clear();
        foreach (var source in _pending.Values.ToArray()) source.Cancel();
        _pending.Clear();
        foreach (var item in _lru) item.Image = null;
        _lru.Clear();
        _cache.Clear();
        _failed.Clear();
    }
}
