using System.Buffers.Binary;
using System.IO.Compression;

namespace IndustrialFrontier.SE2.LedgerDriver;

/// <summary>Size and luma statistics of one captured frame. A black frame has mean and variance near 0.</summary>
internal sealed record LedgerPngStats(int Width, int Height, double Mean, double Variance, double MinLuma, double MaxLuma)
{
    public const int MaxSide = 8192;
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>
    /// Decodes a non-interlaced 8-bit RGB or RGBA PNG (what the engine screenshot writes) with the
    /// runtime's zlib only. Returns null and a reason for anything else; never throws.
    /// </summary>
    public static LedgerPngStats? TryCompute(ReadOnlySpan<byte> png, out string? reason)
    {
        try { return Compute(png, out reason); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException)
        {
            reason = ex.GetType().Name;
            return null;
        }
    }

    private static LedgerPngStats? Compute(ReadOnlySpan<byte> png, out string? reason)
    {
        reason = null;
        if (png.Length < 33 || !png[..8].SequenceEqual(Signature)) { reason = "NotPng"; return null; }
        int width = 0, height = 0, channels = 0;
        using var idat = new MemoryStream();
        for (var offset = 8; offset + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[offset..]);
            if (length < 0 || offset + 12 + (long)length > png.Length) { reason = "Truncated"; return null; }
            var type = png.Slice(offset + 4, 4);
            var data = png.Slice(offset + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                var (depth, color, interlace) = (data[8], data[9], data[12]);
                channels = color switch { 2 => 3, 6 => 4, _ => 0 };
                if (depth != 8 || channels == 0 || interlace != 0) { reason = $"Unsupported(depth {depth}, color {color}, interlace {interlace})"; return null; }
                if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide) { reason = "Size"; return null; }
            }
            else if (type.SequenceEqual("IDAT"u8)) idat.Write(data);
            else if (type.SequenceEqual("IEND"u8)) break;
            offset += 12 + length;
        }
        if (channels == 0) { reason = "NoHeader"; return null; }

        var stride = width * channels;
        var raw = new byte[(long)(stride + 1) * height];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress))
        {
            var read = 0;
            while (read < raw.Length)
            {
                var n = z.Read(raw, read, raw.Length - read);
                if (n == 0) { reason = "ShortImageData"; return null; }
                read += n;
            }
        }

        var previous = new byte[stride];
        var line = new byte[stride];
        double sum = 0, sumSquares = 0, min = double.MaxValue, max = double.MinValue;
        for (var y = 0; y < height; y++)
        {
            var start = y * (stride + 1);
            var filter = raw[start];
            Buffer.BlockCopy(raw, start + 1, line, 0, stride);
            for (var i = 0; i < stride; i++)
            {
                int left = i >= channels ? line[i - channels] : 0, up = previous[i], upLeft = i >= channels ? previous[i - channels] : 0;
                line[i] = (byte)(line[i] + filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException("Unknown PNG filter.")
                });
            }
            for (var x = 0; x < stride; x += channels)
            {
                var luma = 0.299 * line[x] + 0.587 * line[x + 1] + 0.114 * line[x + 2];
                sum += luma;
                sumSquares += luma * luma;
                if (luma < min) min = luma;
                if (luma > max) max = luma;
            }
            (previous, line) = (line, previous);
        }
        var count = (double)width * height;
        var mean = sum / count;
        var variance = Math.Max(0, sumSquares / count - mean * mean);
        return new(width, height, Math.Round(mean, 3), Math.Round(variance, 3), Math.Round(min, 3), Math.Round(max, 3));
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
