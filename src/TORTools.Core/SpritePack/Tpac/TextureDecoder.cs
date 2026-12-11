using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace TORTools.Core.SpritePack.Tpac;

/// <summary>
/// Decodes a <see cref="TpacAsset"/> Texture into a flat RGBA8 byte buffer
/// (row-major, no padding). Mirrors the write-side <c>BcEncoder</c> but in
/// reverse: pick the <see cref="TpacGuids.TexPixels"/> segment, LZ4-inflate
/// via <c>SegmentPayload.Decode</c>, slice off mip 0, decode through
/// <c>BCnEncoder.Net</c>.
/// </summary>
public static class TextureDecoder
{
    /// <summary>Formats observed in vanilla Bannerlord UI atlases we support.</summary>
    public static readonly IReadOnlyCollection<string> SupportedFormats = new[]
    {
        "BC7", "DXT5", "BC3", "DXT1", "BC1", "BC4",
        "R8G8B8A8_UNORM", "B8G8R8A8_UNORM", "R8_UNORM",
    };

    /// <summary>
    /// Decodes <paramref name="asset"/>'s top mip into RGBA8 bytes. Throws
    /// if the asset is not a Texture, has no pixel segment, or uses a
    /// pixel format we don't model. <paramref name="width"/> and
    /// <paramref name="height"/> come straight from
    /// <see cref="TextureMetadata"/>.
    /// </summary>
    public static byte[] DecodeToRgba8(TpacAsset asset, out int width, out int height)
    {
        if (asset.TypeGuid != TpacGuids.Texture)
            throw new InvalidDataException($"asset '{asset.Name}' is not a Texture (type {asset.TypeGuid}).");
        var tex = asset.Texture
            ?? throw new InvalidDataException($"asset '{asset.Name}' has no decoded texture metadata.");

        width = (int)tex.Width;
        height = (int)tex.Height;

        var pixelSeg = asset.Segments.FirstOrDefault(s => s.TypeGuid == TpacGuids.TexPixels)
            ?? throw new InvalidDataException($"asset '{asset.Name}' has no TexPixels segment.");
        var raw = SegmentPayload.Decode(pixelSeg);

        var format = (tex.Format ?? string.Empty).Trim().ToUpperInvariant();
        var mip0Length = Mip0ByteLength(format, width, height);
        if (raw.Length < mip0Length)
            throw new InvalidDataException(
                $"asset '{asset.Name}': pixel payload is {raw.Length} bytes, expected ≥{mip0Length} for {format} {width}x{height}.");

        // Multi-mip payloads concatenate every mip; we only care about mip 0 (full-res).
        var mip0 = raw.Length == mip0Length ? raw : raw.AsSpan(0, mip0Length).ToArray();

        return format switch
        {
            "BC7" => DecodeBlock(mip0, width, height, CompressionFormat.Bc7),
            "DXT5" or "BC3" => DecodeBlock(mip0, width, height, CompressionFormat.Bc3),
            "DXT1" or "BC1" => DecodeBlock(mip0, width, height, CompressionFormat.Bc1),
            "BC4" => DecodeBlock(mip0, width, height, CompressionFormat.Bc4),
            "R8G8B8A8_UNORM" => mip0,
            "B8G8R8A8_UNORM" => SwapBr(mip0),
            "R8_UNORM" => ExpandR8ToRgba8(mip0),
            _ => throw new NotSupportedException(
                $"asset '{asset.Name}': pixel format '{tex.Format}' is not supported for extraction."),
        };
    }

    /// <summary>
    /// Expected byte length of mip 0 for the given format + dimensions. Block
    /// formats round up to the nearest 4x4 block; linear formats are just
    /// <c>width * height * bpp</c>. Used to peel mip 0 off a multi-mip
    /// concatenated payload without having to walk the whole mip chain.
    /// </summary>
    public static int Mip0ByteLength(string format, int width, int height)
    {
        var bw = (width + 3) / 4;
        var bh = (height + 3) / 4;
        return format switch
        {
            "BC7" or "DXT5" or "BC3" => bw * bh * 16,
            "DXT1" or "BC1" or "BC4" => bw * bh * 8,
            "R8G8B8A8_UNORM" or "B8G8R8A8_UNORM" => width * height * 4,
            "R8_UNORM" => width * height,
            _ => throw new NotSupportedException($"pixel format '{format}' is not supported for extraction."),
        };
    }

    static byte[] DecodeBlock(byte[] mip, int width, int height, CompressionFormat format)
    {
        var decoder = new BcDecoder();
        var pixels = decoder.DecodeRaw(mip, width, height, format);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var o = i * 4;
            rgba[o] = pixels[i].r;
            rgba[o + 1] = pixels[i].g;
            rgba[o + 2] = pixels[i].b;
            rgba[o + 3] = pixels[i].a;
        }
        return rgba;
    }

    static byte[] SwapBr(byte[] bgra)
    {
        var rgba = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            rgba[i]     = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = bgra[i + 3];
        }
        return rgba;
    }

    static byte[] ExpandR8ToRgba8(byte[] r8)
    {
        var rgba = new byte[r8.Length * 4];
        for (var i = 0; i < r8.Length; i++)
        {
            var v = r8[i];
            var o = i * 4;
            rgba[o] = v;
            rgba[o + 1] = v;
            rgba[o + 2] = v;
            rgba[o + 3] = 255;
        }
        return rgba;
    }
}
