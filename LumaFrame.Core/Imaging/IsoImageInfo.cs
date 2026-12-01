using System.Buffers.Binary;

namespace LumaFrame.Core.Imaging;

internal static class IsoImageInfo
{
    internal static ImageKind? Detect(Stream stream)
    {
        if (!TryReadBox(stream, stream.Length, out var fileType) || fileType.Type != Code("ftyp"u8) ||
            fileType.Length < 8 || fileType.Length > 4096)
            return null;

        Span<byte> brands = stackalloc byte[(int)fileType.Length];
        stream.ReadExactly(brands);
        var major = Brand(brands[..4]);
        if (major == ImageKind.Avif)
            return major;

        var other = major;
        for (int offset = 8; offset + 4 <= brands.Length; offset += 4)
        {
            var compatible = Brand(brands.Slice(offset, 4));
            if (compatible == ImageKind.Avif)
                return compatible;
            other ??= compatible;
        }
        return other;
    }

    // ImageMagick exposes sample delays, but does not expose track edit-list repetition.
    // AVIF and HEIF store it as the repeating edit flag plus total/edit duration in movie timescale.
    internal static int? SequenceLoopCount(Stream stream, CancellationToken token)
    {
        var movie = Find(stream, new Box(0, 0, stream.Length), "moov"u8, token);
        if (movie is null)
            return null;

        Box? videoTrack = null;
        Span<byte> handlerType = stackalloc byte[4];
        int trackCount = 0;
        stream.Position = movie.Value.Start;
        while (TryReadBox(stream, movie.Value.End, out var track))
        {
            token.ThrowIfCancellationRequested();
            if (++trackCount > 65_536)
                throw new InvalidDataException("The image container contains too many tracks.");
            if (track.Type == Code("trak"u8) && Find(stream, track, "mdia"u8, token) is { } media &&
                Find(stream, media, "hdlr"u8, token) is { Length: >= 12 } handler)
            {
                stream.Position = handler.Start + 8;
                stream.ReadExactly(handlerType);
                if (handlerType.SequenceEqual("pict"u8))
                    return LoopCount(stream, track, token);
                if (handlerType.SequenceEqual("vide"u8))
                    videoTrack ??= track;
            }
            stream.Position = track.End;
        }
        return videoTrack is { } video ? LoopCount(stream, video, token) : null;
    }

    private static int LoopCount(Stream stream, Box track, CancellationToken token)
    {
        if (Find(stream, track, "edts"u8, token) is not { } edits ||
            Find(stream, edits, "elst"u8, token) is not { Length: >= 12 } list)
            return 1;

        Span<byte> edit = stackalloc byte[(int)Math.Min(list.Length, 16)];
        stream.ReadExactly(edit);
        if ((edit[3] & 1) == 0 || BinaryPrimitives.ReadUInt32BigEndian(edit[4..]) == 0)
            return 1;
        if (edit[0] > 1 || (edit[0] == 1 && edit.Length < 16))
            throw new InvalidDataException("The image sequence has an invalid edit list.");

        ulong segment = edit[0] == 0 ? BinaryPrimitives.ReadUInt32BigEndian(edit[8..]) : BinaryPrimitives.ReadUInt64BigEndian(edit[8..]);
        if (Find(stream, track, "tkhd"u8, token) is not { Length: >= 24 } header || segment == 0)
            throw new InvalidDataException("The repeating image sequence has no valid track duration.");
        Span<byte> timing = stackalloc byte[(int)Math.Min(header.Length, 36)];
        stream.ReadExactly(timing);
        ulong duration = timing[0] switch
        {
            0 => BinaryPrimitives.ReadUInt32BigEndian(timing[20..]),
            1 when timing.Length >= 36 => BinaryPrimitives.ReadUInt64BigEndian(timing[28..]),
            _ => throw new InvalidDataException("The image sequence has an invalid track header.")
        };
        if (duration == (timing[0] == 0 ? uint.MaxValue : ulong.MaxValue))
            return 0;
        if (duration == 0)
            throw new InvalidDataException("The image sequence has zero track duration.");
        ulong plays = duration / segment + (duration % segment == 0 ? 0UL : 1UL);
        return (int)Math.Min(plays, int.MaxValue);
    }

    private static Box? Find(Stream stream, Box parent, ReadOnlySpan<byte> type, CancellationToken token)
    {
        uint expected = Code(type);
        stream.Position = parent.Start;
        int count = 0;
        while (TryReadBox(stream, parent.End, out var child))
        {
            token.ThrowIfCancellationRequested();
            if (++count > 65_536)
                throw new InvalidDataException("The image container contains too many boxes.");
            if (child.Type == expected)
                return child;
            stream.Position = child.End;
        }
        return null;
    }

    private static bool TryReadBox(Stream stream, long end, out Box box)
    {
        box = default;
        long start = stream.Position;
        if (end - start < 8)
            return false;
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
        uint type = Code(header[4..]);
        if (size == 1)
        {
            if (end - stream.Position < 8)
                return false;
            stream.ReadExactly(header);
            size = BinaryPrimitives.ReadUInt64BigEndian(header);
        }
        if (size == 0)
            size = (ulong)(end - start);
        if (size < (ulong)(stream.Position - start) || size > (ulong)(end - start))
            return false;
        box = new(type, stream.Position, start + (long)size);
        return true;
    }

    private static ImageKind? Brand(ReadOnlySpan<byte> brand) => brand switch
    {
        _ when brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8) => ImageKind.Avif,
        _ when brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("hevc"u8) ||
               brand.SequenceEqual("hevx"u8) || brand.SequenceEqual("heim"u8) || brand.SequenceEqual("heis"u8) ||
               brand.SequenceEqual("hevm"u8) || brand.SequenceEqual("hevs"u8) => ImageKind.Heic,
        _ when brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("msf1"u8) || brand.SequenceEqual("heif"u8) => ImageKind.Heif,
        _ => null,
    };

    private static uint Code(ReadOnlySpan<byte> type) => BinaryPrimitives.ReadUInt32BigEndian(type);

    private readonly record struct Box(uint Type, long Start, long End)
    {
        internal long Length => End - Start;
    }
}
