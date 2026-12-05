using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ImageMagick;

namespace Qinglan;

public sealed record PhotoExifInfo(
    string? DateTaken = null,
    string? Camera = null,
    string? Lens = null,
    string? Exposure = null,
    string? ColorProfile = null,
    string? Gps = null)
{
    public bool HasAny =>
        DateTaken != null || Camera != null || Lens != null ||
        Exposure != null || ColorProfile != null || Gps != null;
}

public static class PhotoMetadataReader
{
    private const int MaxCacheEntries = 64;
    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, PhotoExifInfo Value)>> CacheMap = new(StringComparer.Ordinal);
    private static readonly LinkedList<(string Key, PhotoExifInfo Value)> CacheOrder = new();

    public static Task<PhotoExifInfo> ReadAsync(PhotoItem item, CancellationToken token = default)
    {
        string key = AppPaths.Key(item, 0);
        lock (CacheGate)
        {
            if (CacheMap.TryGetValue(key, out var node))
            {
                CacheOrder.Remove(node);
                CacheOrder.AddFirst(node);
                return Task.FromResult(node.Value.Value);
            }
        }

        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var info = Read(item.Path);
            token.ThrowIfCancellationRequested();
            lock (CacheGate)
            {
                if (!CacheMap.ContainsKey(key))
                {
                    var node = CacheOrder.AddFirst((key, info));
                    CacheMap[key] = node;
                    while (CacheOrder.Count > MaxCacheEntries && CacheOrder.Last is { } last)
                    {
                        CacheMap.Remove(last.Value.Key);
                        CacheOrder.RemoveLast();
                    }
                }
            }
            return info;
        }, token);
    }

    public static PhotoExifInfo Read(string path)
    {
        try
        {
            using var image = new MagickImage();
            image.Ping(path);
            var exif = image.GetExifProfile();
            var colorProfile = ReadColorProfile(image, exif);

            if (exif == null)
                return new PhotoExifInfo(ColorProfile: colorProfile);

            string? dateTaken = FormatDateTaken(
                CleanText(exif.GetValue(ExifTag.DateTimeOriginal)?.Value) ??
                CleanText(exif.GetValue(ExifTag.DateTimeDigitized)?.Value));

            string? make = CleanText(exif.GetValue(ExifTag.Make)?.Value);
            string? model = CleanText(exif.GetValue(ExifTag.Model)?.Value);
            string? camera = CombineMakeAndModel(make, model);

            string? lensMake = CleanText(exif.GetValue(ExifTag.LensMake)?.Value);
            string? lensModel = CleanText(exif.GetValue(ExifTag.LensModel)?.Value);
            string? lens = CombineMakeAndModel(lensMake, lensModel);

            string? exposure = FormatExposure(exif);
            string? gps = FormatGps(exif);

            return new PhotoExifInfo(dateTaken, camera, lens, exposure, colorProfile, gps);
        }
        catch
        {
            return new PhotoExifInfo();
        }
    }

    private static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string cleaned = value.Replace("\0", "").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string? CombineMakeAndModel(string? make, string? model)
    {
        if (make == null) return model;
        if (model == null) return make;
        return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
    }

    private static string? FormatDateTaken(string? raw)
    {
        if (raw == null) return null;
        if (DateTime.TryParseExact(raw, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        return raw;
    }

    private static string? FormatExposure(IExifProfile exif)
    {
        var parts = new List<string>(4);

        var focal = exif.GetValue(ExifTag.FocalLength)?.Value;
        var focal35 = exif.GetValue(ExifTag.FocalLengthIn35mmFilm)?.Value;
        if (focal.HasValue && focal.Value.Denominator != 0)
        {
            double mm = focal.Value.ToDouble();
            if (mm > 0)
            {
                string focalText = $"{mm:0.#}mm";
                if (focal35.HasValue && focal35.Value > 0 && Math.Abs(focal35.Value - mm) >= 1)
                    focalText += $" (等效 {focal35.Value}mm)";
                parts.Add(focalText);
            }
        }
        else if (focal35.HasValue && focal35.Value > 0)
        {
            parts.Add($"等效 {focal35.Value}mm");
        }

        var fNumber = exif.GetValue(ExifTag.FNumber)?.Value;
        if (fNumber.HasValue && fNumber.Value.Denominator != 0)
        {
            double f = fNumber.Value.ToDouble();
            if (f > 0) parts.Add($"f/{f:0.#}");
        }

        var exposureTime = exif.GetValue(ExifTag.ExposureTime)?.Value;
        if (exposureTime.HasValue && exposureTime.Value.Denominator != 0)
        {
            double sec = exposureTime.Value.ToDouble();
            if (sec > 0)
            {
                if (sec < 1)
                {
                    double reciprocal = 1.0 / sec;
                    parts.Add(reciprocal >= 2 ? $"1/{Math.Round(reciprocal):0}s" : $"{sec:0.##}s");
                }
                else
                {
                    parts.Add($"{sec:0.##}s");
                }
            }
        }

        var isoArray = exif.GetValue(ExifTag.ISOSpeedRatings)?.Value;
        ushort? iso = isoArray is { Length: > 0 } ? isoArray[0] : null;
        if (iso.HasValue && iso.Value > 0)
            parts.Add($"ISO {iso.Value}");

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private static string? FormatGps(IExifProfile exif)
    {
        var lat = exif.GetValue(ExifTag.GPSLatitude)?.Value;
        var lon = exif.GetValue(ExifTag.GPSLongitude)?.Value;
        if (lat is not { Length: 3 } || lon is not { Length: 3 }) return null;

        double? latDeg = ToDecimalDegrees(lat);
        double? lonDeg = ToDecimalDegrees(lon);
        if (!latDeg.HasValue || !lonDeg.HasValue) return null;

        string latRef = CleanText(exif.GetValue(ExifTag.GPSLatitudeRef)?.Value)?.ToUpperInvariant() ?? "";
        string lonRef = CleanText(exif.GetValue(ExifTag.GPSLongitudeRef)?.Value)?.ToUpperInvariant() ?? "";
        string latSuffix = string.IsNullOrEmpty(latRef) ? "" : " " + latRef;
        string lonSuffix = string.IsNullOrEmpty(lonRef) ? "" : " " + lonRef;

        return $"{latDeg.Value.ToString("0.0000", CultureInfo.InvariantCulture)}°{latSuffix}, {lonDeg.Value.ToString("0.0000", CultureInfo.InvariantCulture)}°{lonSuffix}";
    }

    private static double? ToDecimalDegrees(Rational[] dms)
    {
        if (dms[0].Denominator == 0 || dms[1].Denominator == 0 || dms[2].Denominator == 0) return null;
        double value = dms[0].ToDouble() + dms[1].ToDouble() / 60.0 + dms[2].ToDouble() / 3600.0;
        return double.IsFinite(value) ? value : null;
    }

    private static string? ReadColorProfile(MagickImage image, IExifProfile? exif)
    {
        var icc = image.GetColorProfile();
        if (icc != null)
        {
            byte[] bytes = icc.ToByteArray();
            string? desc = ExtractIccDescription(bytes);
            return string.IsNullOrWhiteSpace(desc) ? "内嵌 ICC" : desc;
        }

        var colorSpace = exif?.GetValue(ExifTag.ColorSpace)?.Value;
        return colorSpace == 1 ? "sRGB" : null;
    }

    private static string? ExtractIccDescription(byte[] data)
    {
        // ICC header is 128 bytes followed by 4-byte tag count and 12-byte tag entries.
        if (data.Length < 132) return null;
        int tagCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(128, 4));
        if (tagCount < 0 || tagCount > 256 || 132 + tagCount * 12 > data.Length) return null;

        for (int i = 0; i < tagCount; i++)
        {
            int entryOffset = 132 + i * 12;
            uint sig = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entryOffset, 4));
            if (sig != 0x64657363) continue; // 'desc'

            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entryOffset + 4, 4));
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(entryOffset + 8, 4));
            if (offset < 128 || size < 12 || offset + size > data.Length) return null;

            uint typeSig = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
            if (typeSig == 0x64657363 && size >= 12) // ASCII 'desc'
            {
                int strLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 8, 4));
                if (strLen <= 0 || offset + 12 + strLen > data.Length) return null;
                return CleanText(Encoding.ASCII.GetString(data, offset + 12, strLen));
            }
            if (typeSig == 0x6D6C7563 && size >= 28) // 'mluc'
            {
                int recordCount = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 8, 4));
                if (recordCount <= 0 || offset + 28 > data.Length) return null;
                int strLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 20, 4));
                int strOff = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 24, 4));
                if (strLen <= 0 || strOff < 16 || offset + strOff + strLen > data.Length) return null;
                return CleanText(Encoding.BigEndianUnicode.GetString(data, offset + strOff, strLen));
            }
        }
        return null;
    }
}
