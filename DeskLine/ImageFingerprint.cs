using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskLine;

/// <summary>
/// One visual identity for image files AND clipboard bitmaps.
/// Hash decoded BGRA pixels and dimensions, not PNG/JPEG container bytes:
/// file metadata and different encoding paths must not create duplicate cards.
/// </summary>
internal static class ImageFingerprint
{
    private const string Prefix = "PIXEL-V1:";

    public static bool IsPixelFingerprint(string? fingerprint) =>
        fingerprint is not null && fingerprint.StartsWith(Prefix, StringComparison.Ordinal);

    public static string FromEncodedBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(stream,
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("图片没有可读取的帧。");
        return FromBitmap(decoder.Frames[0]);
    }

    public static string FromFile(string path) => FromEncodedBytes(File.ReadAllBytes(path));

    public static string FromBitmap(BitmapSource bitmap)
    {
        if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            throw new InvalidDataException("图片尺寸无效。");

        // Clipboard.GetImage() usually returns DIB; file screenshots are PNGs.
        // Converting both to the same pixel format removes the encoding difference.
        BitmapSource normalized = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        int stride = checked(bitmap.PixelWidth * 4);
        byte[] pixels = new byte[checked(stride * bitmap.PixelHeight)];
        normalized.CopyPixels(pixels, stride, 0);

        Span<byte> dimensions = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(dimensions[..4], bitmap.PixelWidth);
        BinaryPrimitives.WriteInt32LittleEndian(dimensions[4..], bitmap.PixelHeight);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(dimensions);
        hasher.AppendData(pixels);
        return Prefix + Convert.ToHexString(hasher.GetHashAndReset());
    }
}
