using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

internal static class ImageCodec
{
    internal const string TooLarge = "Размер изображения превышает 64 мегапикселя.";
    private const long MaximumPixels = 64_000_000;

    public static (byte[] Png, byte[] Thumbnail, string PixelHash) Encode(BitmapSource original) =>
        Encode(original, out _);

    internal static (byte[] Png, byte[] Thumbnail, string PixelHash) Encode(BitmapSource original, out byte[] pixels)
    {
        if ((long)original.PixelWidth * original.PixelHeight > MaximumPixels)
            throw new InvalidDataException(TooLarge);

        var converted = new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        var stride = checked(converted.PixelWidth * 4);
        pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        using var hash = StartPixelHash(converted);
        hash.AppendData(pixels);
        string pixelHash = Convert.ToHexStringLower(hash.GetHashAndReset());
        var normalized = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96,
            PixelFormats.Bgra32, null, pixels, stride);
        var ratio = Math.Min(1, 480.0 / Math.Max(normalized.PixelWidth, normalized.PixelHeight));
        var scaleX = Math.Max(ratio, 1.0 / normalized.PixelWidth);
        var scaleY = Math.Max(ratio, 1.0 / normalized.PixelHeight);
        var preview = ratio < 1 ? new TransformedBitmap(normalized, new ScaleTransform(scaleX, scaleY)) : normalized;
        return (EncodePng(normalized), EncodePng(preview), pixelHash);
    }

    // Two little-endian Int32 dimensions followed by straight BGRA rows, no padding.
    // Neither DPI, metadata nor the PNG encoder participates in pixel identity.
    private static IncrementalHash StartPixelHash(BitmapSource image)
    {
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, image.PixelWidth);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], image.PixelHeight);
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(size);
        return hash;
    }

    internal static string HashStoredPixels(Stream input)
    {
        byte[]? buffer = null;
        return ReadStoredPixels(input, null, ref buffer, out _, CancellationToken.None)!;
    }

    // Compare normalized rows directly during migration. A difference excludes
    // this candidate, but only a complete read can establish pixel identity.
    internal static string? ReadStoredPixels(Stream input, byte[]? expected, ref byte[]? buffer,
        out (int Offset, byte Value)? difference, CancellationToken stop)
    {
        difference = null;
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder is not PngBitmapDecoder || decoder.Frames.Count == 0) throw new InvalidDataException();
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > MaximumPixels) throw new InvalidDataException(TooLarge);
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        using var hash = StartPixelHash(converted);
        int stride = checked(converted.PixelWidth * 4);
        int rows = Math.Min(converted.PixelHeight, Math.Max(1, 256 * 1024 / stride));
        if (expected != null && expected.Length != (long)stride * converted.PixelHeight) return null;
        if (buffer == null || buffer.Length < rows * stride) buffer = new byte[rows * stride];
        for (int y = 0; y < converted.PixelHeight; y += rows)
        {
            stop.ThrowIfCancellationRequested();
            int height = Math.Min(rows, converted.PixelHeight - y);
            converted.CopyPixels(new Int32Rect(0, y, converted.PixelWidth, height), buffer, stride, 0);
            if (expected != null)
            {
                int offset = y * stride;
                int same = buffer.AsSpan(0, height * stride).CommonPrefixLength(expected.AsSpan(offset));
                if (same < height * stride)
                {
                    difference = (offset + same, buffer[same]);
                    return null;
                }
            }
            hash.AppendData(buffer, 0, height * stride);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    public static BitmapSource ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadChecked(stream);
    }

    // Apply the file-import pixel budget before decoding a PNG from the clipboard.
    private static BitmapSource ReadChecked(Stream stream)
    {
        if (!stream.CanSeek)
        {
            // Some clipboard providers expose a forward-only stream. Bound the
            // encoded buffer as well as the decoded pixel count.
            using var copy = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (copy.Length + read > 64L * 1024 * 1024)
                    throw new InvalidDataException("Слишком большой поток PNG.");
                copy.Write(chunk, 0, read);
            }
            copy.Position = 0;
            return ReadChecked(copy);
        }
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new InvalidDataException();
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > MaximumPixels)
            throw new InvalidDataException(TooLarge);
        int orientation = ReadOrientation(frame);
        stream.Position = 0;
        var decoded = Decode(stream);
        if (orientation == 1) return decoded;
        var transform = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity
        };
        var oriented = new TransformedBitmap(decoded, new MatrixTransform(transform));
        oriented.Freeze();
        return oriented;
    }

    private static int ReadOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is not BitmapMetadata metadata) return 1;
            var query = frame.Decoder switch
            {
                JpegBitmapDecoder => "/app1/ifd/{ushort=274}",
                TiffBitmapDecoder => "/ifd/{ushort=274}",
                _ => "System.Photo.Orientation"
            };
            return metadata.GetQuery(query) switch
            {
                ushort value when value is >= 1 and <= 8 => value,
                uint value when value is >= 1 and <= 8 => (int)value,
                int value when value is >= 1 and <= 8 => value,
                _ => 1
            };
        }
        catch (Exception ex) when (PreviewError(ex)) { return 1; }
    }

    public static BitmapSource Load(string path, int width = 0)
    {
        using var input = File.OpenRead(path);
        return Decode(input, width);
    }

    private static bool PreviewError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        NotSupportedException or InvalidOperationException or ArgumentException or ExternalException or
        OverflowException or FileFormatException or InvalidDataException;

    private static BitmapSource? TryPreview(string path, int width, bool tall)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var input = File.OpenRead(path);
            return Decode(input, width, tall);
        }
        catch (Exception ex) when (PreviewError(ex)) { return null; }
    }

    internal static bool HasReadablePreview(string path) => TryPreview(path, 64, false) != null;

    // Always regenerate at gallery resolution, even when the first request came from the taskbar.
    internal static BitmapSource? ReadPreview(LibraryStore store, ReferenceEntry entry, int edge = 480)
    {
        var length = Math.Max(entry.Width, entry.Height);
        bool tall = entry.Height > entry.Width;
        var preview = TryPreview(store.Thumbnail(entry.Id), length > edge ? edge : 0, tall);
        if (preview != null) return preview;
        try
        {
            var image = LoadSmallOriginal(store.Original(entry.Id));
            try { store.CacheRecoveredPreview(entry.Id, EncodePng(image)); }
            catch (Exception ex) when (PreviewError(ex)) { }
            var size = Math.Max(image.PixelWidth, image.PixelHeight);
            if (size <= edge) return image;
            var ratio = (double)edge / size;
            var small = new TransformedBitmap(image, new ScaleTransform(
                Math.Max(ratio, 1.0 / image.PixelWidth), Math.Max(ratio, 1.0 / image.PixelHeight)));
            small.Freeze();
            return small;
        }
        catch (Exception ex) when (PreviewError(ex)) { AppErrors.Record(ex); return null; }
    }

    internal static BitmapSource AnalysisImage(string original, string thumbnail) =>
        TryPreview(thumbnail, 0, false) ?? LoadSmallOriginal(original);

    private static BitmapSource LoadSmallOriginal(string original)
    {
        if (File.GetAttributes(original).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        using var stream = File.OpenRead(original);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0) throw new FileFormatException();
        var frame = decoder.Frames[0];
        bool tall = frame.PixelHeight > frame.PixelWidth;
        var length = Math.Max(frame.PixelHeight, frame.PixelWidth);
        stream.Position = 0;
        return Decode(stream, length > 480 ? 480 : 0, tall);
    }

    private static BitmapSource Decode(Stream stream, int width = 0, bool tall = false)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (tall && width > 0) bitmap.DecodePixelHeight = width;
        else if (width > 0) bitmap.DecodePixelWidth = width;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    public static bool ClipboardHasImage()
    {
        try { return Clipboard.ContainsImage() || Clipboard.ContainsData("PNG"); }
        catch (ExternalException) { return false; }
    }

    public static async Task<BitmapSource?> ReadClipboardAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var data = Clipboard.GetDataObject();
                if (data is null) return null;
                if (data.GetDataPresent("PNG", autoConvert: false))
                {
                    try
                    {
                        if (data.GetData("PNG", autoConvert: false) is Stream stream)
                        {
                            using (stream)
                            {
                                if (stream.CanSeek) stream.Position = 0;
                                return ReadChecked(stream);
                            }
                        }
                        if (data.GetData("PNG", autoConvert: false) is byte[] bytes)
                        {
                            using var input = new MemoryStream(bytes, writable: false);
                            return ReadChecked(input);
                        }
                    }
                    catch (Exception ex) when (ex is NotSupportedException or FileFormatException) { }
                }

                var image = Clipboard.GetImage();
                image?.Freeze();
                return image;
            }
            catch (ExternalException) when (attempt < 5) { await Task.Delay(35); }
        }
    }

    public static async Task WriteClipboardAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        using var bitmapInput = new MemoryStream(bytes, writable: false);
        var bitmap = Decode(bitmapInput);
        using var png = new MemoryStream(bytes, writable: false);
        var data = new DataObject();
        data.SetData("PNG", png, autoConvert: false);
        data.SetImage(bitmap);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException) when (attempt < 5) { await Task.Delay(35); }
        }
    }
}
