using System.Runtime.InteropServices;
using LumaFrame.Core.Imaging;

namespace LumaFrame.Desktop;

internal sealed record FolderItem(string Path, string Name, long Bytes, DateTime Modified)
{
    public static FolderItem FromPath(string path)
    {
        var file = new FileInfo(path);
        return new(file.FullName, file.Name, file.Exists ? file.Length : 0,
            file.Exists ? file.LastWriteTime : DateTime.MinValue);
    }
}

internal sealed record ImageFolder(FolderItem[] Items, int Index, bool ExplicitSet)
{
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Lazy<HashSet<string>> Extensions = new(() => new(ImageDecoder.Extensions, PathComparer));

    public static ImageFolder Scan(string[] inputs, FolderSort sort, bool reverse, CancellationToken token,
        Action<FolderItem>? firstItemFound = null)
    {
        if (inputs.Length == 0) return new([], -1, false);
        var selection = Path.GetFullPath(inputs[0]);
        var explicitSet = inputs.Length > 1;
        var isDirectory = !explicitSet && Directory.Exists(selection);
        var fromDisk = explicitSet ? inputs.Select(Path.GetFullPath) : Directory.EnumerateFiles(
            isDirectory ? selection : Path.GetDirectoryName(selection)!);

        var set = new HashSet<string>(PathComparer);
        var items = new List<FolderItem>();
        foreach (var path in fromDisk)
        {
            token.ThrowIfCancellationRequested();
            if (!Extensions.Value.Contains(Path.GetExtension(path)) || !set.Add(path)) continue;
            try
            {
                var item = FolderItem.FromPath(path);
                items.Add(item);
                if (items.Count == 1) firstItemFound?.Invoke(item);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (!explicitSet && !isDirectory && set.Add(selection)) items.Add(FolderItem.FromPath(selection));
        var indexPath = isDirectory ? null : selection;
        var ordered = Order(items, sort, reverse);
        var index = Array.FindIndex(ordered, item => PathComparer.Equals(item.Path, indexPath));
        return new(ordered, ordered.Length == 0 ? -1 : Math.Max(index, 0), explicitSet);
    }

    public static FolderItem[] Order(IEnumerable<FolderItem> items, FolderSort sort, bool reverse)
    {
        var natural = Comparer<string>.Create((left, right) => OperatingSystem.IsWindows()
            ? StrCmpLogicalW(left, right) : StringComparer.OrdinalIgnoreCase.Compare(left, right));
        var sorted = sort switch
        {
            FolderSort.Modified => items.OrderBy(x => x.Modified).ThenBy(x => x.Name, natural),
            FolderSort.Size => items.OrderBy(x => x.Bytes).ThenBy(x => x.Name, natural),
            _ => items.OrderBy(x => x.Name, natural)
        };
        var stable = sorted.ThenBy(x => x.Path, PathComparer);
        return (reverse ? stable.Reverse() : stable).ToArray();
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string? left, string? right);
}
