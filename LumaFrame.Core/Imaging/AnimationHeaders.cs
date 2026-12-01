using System.Buffers.Binary;

namespace LumaFrame.Core.Imaging;

internal static class AnimationHeaders
{
    internal static void BoundGif(Stream input, bool firstOnly, CancellationToken token)
    {
        input.Position = 0;
        Span<byte> header = stackalloc byte[13];
        Read(input, header, "GIF");
        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        DecodeLimits.Dimensions(width, height);
        if ((header[10] & 0x80) != 0)
            Skip(input, 6 << (header[10] & 7), input.Length, "GIF color table");
        if (firstOnly)
            return;

        int frames = 0;
        int blocks = 0;
        Span<byte> descriptor = stackalloc byte[9];
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            switch (input.ReadByte())
            {
                case 0x3b: // Trailer
                    return;
                case 0x00: // Padding tolerated by GIF readers.
                    CountGifBlock(ref blocks);
                    continue;
                case 0x21: // Extension label, then the same sub-block structure as image data.
                    Skip(input, 1, input.Length, "GIF extension");
                    break;
                case 0x2c:
                    DecodeLimits.Frames(++frames);
                    if (frames == 2)
                        DecodeLimits.Dimensions(width, height, DecodeLimits.MaxAnimationPixels);
                    Read(input, descriptor, "GIF frame");
                    DecodeLimits.Dimensions(BinaryPrimitives.ReadUInt16LittleEndian(descriptor[4..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(descriptor[6..]));
                    if ((descriptor[8] & 0x80) != 0)
                        Skip(input, 6 << (descriptor[8] & 7), input.Length, "GIF color table");
                    Skip(input, 1, input.Length, "GIF LZW data");
                    break;
                default:
                    throw new InvalidDataException("The GIF contains an invalid block marker.");
            }
            while (true)
            {
                CountGifBlock(ref blocks);
                token.ThrowIfCancellationRequested();
                int length = input.ReadByte();
                if (length < 0)
                    throw new InvalidDataException("The GIF contains a truncated data block.");
                if (length == 0)
                    break;
                Skip(input, length, input.Length, "GIF data");
            }
        }
    }

    internal static IReadOnlyDictionary<string, string> BoundWebP(Stream input, bool includeMetadata, CancellationToken token)
    {
        input.Position = 0;
        Span<byte> header = stackalloc byte[12];
        Read(input, header, "WebP");
        long end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (end < input.Position || end > input.Length)
            throw new InvalidDataException("The WebP RIFF container is truncated.");

        const int maxProfileBytes = 16 * 1024 * 1024;
        byte[]? exif = null;
        byte[]? icc = null;
        int frameCount = 0;
        int chunks = 0;
        while (input.Position < end)
        {
            token.ThrowIfCancellationRequested();
            if (++chunks > 65_536 || end - input.Position < 8)
                throw new InvalidDataException("The WebP chunk structure is invalid or exceeds the chunk limit.");
            Read(input, header[..8], "WebP chunk");
            long length = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            long paddedLength = length + (length & 1);
            if (end - input.Position < paddedLength)
                throw new InvalidDataException("The WebP contains a truncated chunk.");

            if (header[..4].SequenceEqual("ANMF"u8))
                DecodeLimits.Frames(++frameCount);
            long next = input.Position + paddedLength;
            if (includeMetadata && length is > 0 and <= maxProfileBytes)
            {
                if (exif is null && header[..4].SequenceEqual("EXIF"u8))
                    exif = ReadProfile(input, (int)length, token);
                if (icc is null && header[..4].SequenceEqual("ICCP"u8))
                    icc = ReadProfile(input, (int)length, token);
            }
            input.Position = next;
        }
        return RasterMetadata.Details(exif, icc);
    }

    private static byte[] ReadProfile(Stream input, int length, CancellationToken token)
    {
        byte[] data = GC.AllocateUninitializedArray<byte>(length);
        for (int start = 0; start < data.Length; start += 128 * 1024)
        {
            token.ThrowIfCancellationRequested();
            Read(input, data.AsSpan(start, Math.Min(128 * 1024, data.Length - start)), "WebP color or EXIF profile");
        }
        return data;
    }

    private static void Read(Stream input, Span<byte> bytes, string part)
    {
        if (input.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length)
            throw new InvalidDataException($"The {part} is truncated.");
    }

    private static void Skip(Stream input, int length, long end, string part)
    {
        if (end - input.Position < length)
            throw new InvalidDataException($"The {part} is truncated.");
        input.Position += length;
    }

    private static void CountGifBlock(ref int count)
    {
        if (++count > 4_194_304)
            throw new InvalidDataException("The GIF contains too many data blocks.");
    }
}
