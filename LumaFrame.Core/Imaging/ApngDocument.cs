using System.Buffers;
using System.Buffers.Binary;
using System.Collections.ObjectModel;

namespace LumaFrame.Core.Imaging;

internal sealed class ApngDocument : ImageDocument
{
    private readonly ImageSource _source;
    private readonly ApngData _data;
    private byte[]? _canvas;
    private int _next;

    private ApngDocument(ImageSource source, ApngData data, ImageMetadata metadata)
        : base(metadata, data.Frames.Select(frame => frame.Delay).ToArray())
    {
        _source = source;
        _data = data;
    }

    internal static ApngDocument? TryOpen(ImageSource source, Stream file, CancellationToken token)
    {
        var data = ApngData.Parse(file, token);
        if (data is null)
            return null;
        var details = data.Exif is { } chunk
            ? new Dictionary<string, string>(RasterMetadata.Details(ApngData.ReadExif(file, chunk, token), null), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        details["HasPoster"] = data.HasPoster ? "True" : "False";
        var metadata = new ImageMetadata(source.Path, "APNG", data.Width, data.Height, source.Length,
            data.Frames.Length, true, data.Plays, new ReadOnlyDictionary<string, string>(details));
        return new(source, data, metadata);
    }

    protected override PixelFrame ReadFrameCore(int index, int maxEdge, CancellationToken token)
    {
        using var file = _source.Read(token);
        var canvas = _canvas ??= new byte[checked(_data.Width * _data.Height * 4)];
        if (_next > index)
        {
            Array.Clear(canvas);
            _next = 0;
        }
        try
        {
            for (; _next <= index; _next++)
            {
                token.ThrowIfCancellationRequested();
                var frame = _data.Frames[_next];
                PixelFrame? result = Draw(file, canvas, frame, _next == index, maxEdge, token);
                if (result is not null)
                {
                    _next++;
                    return result;
                }
            }
        }
        catch
        {
            _canvas = null;
            _next = 0;
            throw;
        }
        throw new InvalidOperationException("The animation frame was not rendered.");
    }

    private PixelFrame? Draw(Stream file, byte[] canvas, ApngFrame frame, bool requested, int edge, CancellationToken token)
    {
        // Restore-previous frames that are not displayed cannot influence subsequent frames.
        if (!requested && frame.Disposal == 2 && _next > 0)
            return null;

        // A skipped background-disposal frame has no pixels that survive to the next frame.
        if (!requested && (frame.Disposal == 1 || (frame.Disposal == 2 && _next == 0)))
        {
            ClearRegion(canvas, frame, token);
            return null;
        }

        using var png = _data.MakePng(file, frame, token);
        var pixels = RasterDocument.DecodePng(png, frame.Width, frame.Height, token).Bgra;
        // A displayed RestorePrevious frame is drawn on a temporary canvas so the retained state
        // represents exactly the next frame's starting point.
        bool restore = frame.Disposal == 2 && _next > 0;
        byte[] destination = restore ? (byte[])canvas.Clone() : canvas;
        Apply(destination, pixels, frame, token);
        PixelFrame? result = requested ? SkiaPixels.Scale(destination, _data.Width, _data.Height, edge, token) : null;
        if (frame.Disposal == 1 || (frame.Disposal == 2 && _next == 0))
            ClearRegion(canvas, frame, token);
        return result;
    }

    private void Apply(byte[] canvas, byte[] pixels, ApngFrame frame, CancellationToken token)
    {
        int rowBytes = frame.Width * 4;
        for (int y = 0; y < frame.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = pixels.AsSpan(y * rowBytes, rowBytes);
            var output = canvas.AsSpan(((frame.Y + y) * _data.Width + frame.X) * 4, rowBytes);
            if (frame.Blend == 0)
                row.CopyTo(output);
            else
                BlendOver(row, output);
        }
    }

    private void ClearRegion(byte[] canvas, ApngFrame frame, CancellationToken token)
    {
        for (int y = 0; y < frame.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            canvas.AsSpan(((frame.Y + y) * _data.Width + frame.X) * 4, frame.Width * 4).Clear();
        }
    }

    private static void BlendOver(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        for (int i = 0; i < source.Length; i += 4)
        {
            int alpha = source[i + 3];
            if (alpha == 0)
                continue;
            if (alpha == 255 || destination[i + 3] == 0)
            {
                source.Slice(i, 4).CopyTo(destination[i..]);
                continue;
            }
            // Porter-Duff source-over on linear-light sRGB using straight-alpha terms.
            int background = destination[i + 3] * (255 - alpha);
            int foreground = alpha * 255;
            int total = foreground + background;
            for (int channel = i; channel < i + 3; channel++)
            {
                float linear = (SrgbToLinear[source[channel]] * foreground + SrgbToLinear[destination[channel]] * background) / total;
                destination[channel] = LinearToSrgb[(int)(linear * 4096f + 0.5f)];
            }
            destination[i + 3] = (byte)((total + 127) / 255);
        }
    }

    protected override void DisposeCore()
    {
        _canvas = null;
        _source.ReleaseSnapshot();
    }

    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        float v = i / 255f;
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    private static readonly byte[] LinearToSrgb = Enumerable.Range(0, 4097).Select(i =>
    {
        float v = i / 4096f;
        float srgb = v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)(srgb * 255f + 0.5f), 0, 255);
    }).ToArray();
}

internal sealed class ApngData
{
    private const uint Ihdr = 0x49484452, Idat = 0x49444154, Iend = 0x49454e44;
    private const uint Actl = 0x6163544c, Fctl = 0x6663544c, Fdat = 0x66644154, ExifChunk = 0x65584966;
    private const int MaxFramePngBytes = 128 * 1024 * 1024;
    internal static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    private readonly byte[] _header;
    private readonly PngChunk[] _shared;
    private readonly int _sharedBytes;

    private ApngData(byte[] header, PngChunk[] shared, ApngFrame[] frames,
        int width, int height, int plays, bool hasPoster, PngChunk? exif)
    {
        _header = header;
        _shared = shared;
        _sharedBytes = shared.Sum(chunk => chunk.Length + 12);
        Frames = frames;
        Width = width;
        Height = height;
        Plays = plays;
        HasPoster = hasPoster;
        Exif = exif;
    }

    internal int Width { get; }
    internal int Height { get; }
    internal int Plays { get; }
    internal bool HasPoster { get; }
    internal PngChunk? Exif { get; }
    internal ApngFrame[] Frames { get; }

    // Index controls and data offsets without reading compressed pixels. A normal PNG exits at its
    // first IDAT. For APNG, each frame is reconstructed as a PNG with the same global color chunks.
    internal static ApngData? Parse(Stream input, CancellationToken token)
    {
        Span<byte> chunkHeader = stackalloc byte[8];
        input.Position = Signature.Length;
        var headerChunk = ReadChunk(input, chunkHeader);
        if (headerChunk.Type != Ihdr || headerChunk.Length != 13)
            throw Invalid("missing IHDR");
        byte[] header = new byte[13];
        ReadControl(input, headerChunk, header);
        long width = BinaryPrimitives.ReadUInt32BigEndian(header);
        long height = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        DecodeLimits.Dimensions(width, height);

        var shared = new List<PngChunk>();
        var frames = new List<ApngFrame>();
        ApngFrame? current = null;
        PngChunk? exif = null;
        int declaredCount = 0;
        int plays = 0;
        int sharedBytes = 0;
        bool defaultSeen = false;
        bool defaultClosed = false;
        bool defaultIncluded = false;
        uint sequence = 0;
        Span<byte> control = stackalloc byte[26];
        for (int chunks = 0; chunks < 262_144; chunks++)
        {
            token.ThrowIfCancellationRequested();
            var chunk = ReadChunk(input, chunkHeader);
            if (defaultSeen && chunk.Type != Idat)
                defaultClosed = true;
            switch (chunk.Type)
            {
                case Actl:
                    if (chunk.Length != 8 || declaredCount != 0 || defaultSeen)
                        throw Invalid("invalid acTL chunk");
                    var animation = control[..8];
                    ReadControl(input, chunk, animation);
                    declaredCount = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(animation), int.MaxValue);
                    DecodeLimits.Frames(declaredCount);
                    DecodeLimits.Dimensions(width, height, DecodeLimits.MaxAnimationPixels);
                    plays = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(animation[4..]), int.MaxValue);
                    break;
                case Fctl:
                    if (declaredCount == 0 || frames.Count >= declaredCount || chunk.Length != 26 ||
                        (current is not null && current.Chunks.Count == 0))
                        throw Invalid("invalid fcTL chunk");
                    ReadControl(input, chunk, control);
                    CheckSequence(control, ref sequence);
                    var frameWidth = BinaryPrimitives.ReadUInt32BigEndian(control[4..]);
                    var frameHeight = BinaryPrimitives.ReadUInt32BigEndian(control[8..]);
                    var x = BinaryPrimitives.ReadUInt32BigEndian(control[12..]);
                    var y = BinaryPrimitives.ReadUInt32BigEndian(control[16..]);
                    if (frameWidth == 0 || frameHeight == 0 || x + (long)frameWidth > width || y + (long)frameHeight > height ||
                        control[24] > 2 || control[25] > 1)
                        throw Invalid("frame bounds, disposal, or blend mode are invalid");
                    if (!defaultSeen)
                    {
                        if (frames.Count != 0 || x != 0 || y != 0 || frameWidth != width || frameHeight != height)
                            throw Invalid("the default frame must cover the whole canvas");
                        defaultIncluded = true;
                    }
                    int numerator = BinaryPrimitives.ReadUInt16BigEndian(control[20..]);
                    int denominator = BinaryPrimitives.ReadUInt16BigEndian(control[22..]);
                    if (denominator == 0)
                        denominator = 100;
                    int delay = (numerator * 1000 + denominator / 2) / denominator;
                    current = new((int)frameWidth, (int)frameHeight, (int)x, (int)y, delay, control[24], control[25]);
                    frames.Add(current);
                    break;
                case Idat:
                    if (declaredCount == 0)
                        return null;
                    if (defaultClosed)
                        throw Invalid("nonconsecutive default PNG data");
                    defaultSeen = true;
                    current?.Add(chunk);
                    break;
                case Fdat:
                    if (!defaultSeen || current is null || chunk.Length < 4 || (defaultIncluded && frames.Count == 1))
                        throw Invalid("frame data without matching frame control");
                    input.ReadExactly(control[..4]);
                    CheckSequence(control, ref sequence);
                    current.Add(chunk);
                    break;
                case Iend:
                    if (chunk.Length != 0 || !defaultSeen || frames.Count != declaredCount || current is null || current.Chunks.Count == 0)
                        throw Invalid("incomplete animation");
                    ReadControl(input, chunk, Span<byte>.Empty);
                    return new(header, shared.ToArray(), frames.ToArray(), (int)width, (int)height, plays, !defaultIncluded, exif);
                case ExifChunk:
                    if (chunk.Length is > 0 and <= 16 * 1024 * 1024)
                        exif ??= chunk;
                    break;
                case Ihdr:
                    throw Invalid("duplicate IHDR chunk");
                default:
                    if (!defaultSeen && IsSharedColorChunk(chunk.Type))
                    {
                        if (chunk.Length > 16 * 1024 * 1024 - sharedBytes - 12)
                            throw Invalid("color metadata exceeds 16 MiB");
                        sharedBytes += chunk.Length + 12;
                        shared.Add(chunk);
                    }
                    else if ((chunk.Type & 0x20000000) == 0)
                    {
                        throw Invalid("unrecognized critical PNG chunk");
                    }
                    break;
            }
            input.Position = chunk.End;
        }
        throw Invalid("too many PNG chunks");
    }

    internal static byte[]? ReadExif(Stream input, PngChunk chunk, CancellationToken token)
    {
        byte[] data = GC.AllocateUninitializedArray<byte>(chunk.Length);
        input.Position = chunk.Offset;
        for (int start = 0; start < data.Length; start += 128 * 1024)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(data.AsSpan(start, Math.Min(128 * 1024, data.Length - start)));
        }
        Span<byte> trailer = stackalloc byte[4];
        input.ReadExactly(trailer);
        uint crc = Crc.Update(Crc.Update(uint.MaxValue, "eXIf"u8), data);
        return BinaryPrimitives.ReadUInt32BigEndian(trailer) == ~crc ? data : null;
    }

    internal MemoryStream MakePng(Stream input, ApngFrame frame, CancellationToken token)
    {
        int size = checked(45 + _sharedBytes + frame.PngBytes);
        if (size > MaxFramePngBytes)
            throw Invalid("compressed frame exceeds 128 MiB");
        var output = new MemoryStream(size);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            output.Write(Signature);
            Span<byte> header = stackalloc byte[13];
            _header.CopyTo(header);
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)frame.Width);
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)frame.Height);
            WriteChunk(output, Ihdr, header);
            foreach (var chunk in _shared)
                CopyChunk(input, output, chunk, buffer, token);
            foreach (var chunk in frame.Chunks)
                CopyChunk(input, output, chunk, buffer, token);
            WriteChunk(output, Iend, ReadOnlySpan<byte>.Empty);
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsSharedColorChunk(uint type) => type is
        0x504c5445 or 0x74524e53 or 0x67414d41 or 0x6348524d or 0x69434350 or
        0x73524742 or 0x63494350 or 0x73424954 or 0x70485973; // PLTE, tRNS, gAMA, cHRM, iCCP, sRGB, cICP, sBIT, pHYs

    private static PngChunk ReadChunk(Stream input, Span<byte> header)
    {
        if (input.Length - input.Position < 12)
            throw Invalid("truncated PNG chunk");
        input.ReadExactly(header);
        uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length > input.Length - input.Position - 4)
            throw Invalid("truncated PNG chunk data");
        return new(BinaryPrimitives.ReadUInt32BigEndian(header[4..]), input.Position, (int)length);
    }

    private static void CheckSequence(ReadOnlySpan<byte> data, ref uint sequence)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != sequence++)
            throw Invalid("animation chunk sequence is out of order");
    }

    private static void ReadControl(Stream input, PngChunk chunk, Span<byte> data)
    {
        input.ReadExactly(data);
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(word, chunk.Type);
        uint crc = Crc.Update(Crc.Update(uint.MaxValue, word), data);
        VerifyCrc(input, word, crc);
    }

    private static void WriteChunk(Stream output, uint type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        WriteHeader(output, header, type, data.Length);
        output.Write(data);
        WriteCrc(output, header[..4], Crc.Update(Crc.Update(uint.MaxValue, header[4..]), data));
    }

    private static void CopyChunk(Stream input, Stream output, PngChunk chunk, byte[] buffer, CancellationToken token)
    {
        input.Position = chunk.Offset;
        Span<byte> header = stackalloc byte[8];
        bool frameData = chunk.Type == Fdat;
        int remaining = chunk.Length - (frameData ? 4 : 0);
        WriteHeader(output, header, frameData ? Idat : chunk.Type, remaining);
        uint crc = Crc.Update(uint.MaxValue, header[4..]);
        uint inputCrc = 0;
        if (frameData)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header[4..], Fdat);
            input.ReadExactly(header[..4]);
            inputCrc = Crc.Update(Crc.Update(uint.MaxValue, header[4..]), header[..4]);
        }
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var part = buffer.AsSpan(0, Math.Min(buffer.Length, remaining));
            input.ReadExactly(part);
            output.Write(part);
            crc = Crc.Update(crc, part);
            if (frameData)
                inputCrc = Crc.Update(inputCrc, part);
            remaining -= part.Length;
        }
        VerifyCrc(input, header[..4], frameData ? inputCrc : crc);
        WriteCrc(output, header[..4], crc);
    }

    private static void VerifyCrc(Stream input, Span<byte> buffer, uint crc)
    {
        input.ReadExactly(buffer);
        if (BinaryPrimitives.ReadUInt32BigEndian(buffer) != ~crc)
            throw Invalid("PNG chunk checksum mismatch");
    }

    private static void WriteHeader(Stream output, Span<byte> header, uint type, int length)
    {
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)length);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], type);
        output.Write(header);
    }

    private static void WriteCrc(Stream output, Span<byte> buffer, uint crc)
    {
        BinaryPrimitives.WriteUInt32BigEndian(buffer, ~crc);
        output.Write(buffer);
    }

    private static InvalidDataException Invalid(string reason) => new($"Invalid PNG/APNG data: {reason}.");

    private static class Crc
    {
        private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
        {
            uint value = (uint)i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ 0xedb88320 : value >> 1;
            return value;
        }).ToArray();

        internal static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (byte b in data)
                crc = (crc >> 8) ^ Table[(crc ^ b) & 255];
            return crc;
        }
    }
}

internal sealed record ApngFrame(int Width, int Height, int X, int Y, int Delay, byte Disposal, byte Blend)
{
    internal List<PngChunk> Chunks { get; } = [];
    internal int PngBytes { get; private set; }

    internal void Add(PngChunk chunk)
    {
        Chunks.Add(chunk);
        PngBytes = checked(PngBytes + chunk.Length + 12);
    }
}

internal readonly record struct PngChunk(uint Type, long Offset, int Length)
{
    internal long End => Offset + Length + 4;
}
