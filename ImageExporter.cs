using System.IO;
using ImageMagick;

namespace Qinglan;

public static class ImageExporter
{
    public static Task ExportAsync(string sourcePath, string destinationPath, int rotationDegrees = 0, int quality = 90, CancellationToken token = default)
    {
        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            sourcePath = Path.GetFullPath(sourcePath);
            destinationPath = Path.GetFullPath(destinationPath);
            var info = new MagickImageInfo(sourcePath);
            if ((ulong)info.Width * info.Height > 200_000_000)
                throw new InvalidDataException("图片超过 2 亿像素上限，无法导出。");

            var settings = new MagickReadSettings { FrameIndex = 0, FrameCount = 1 };
            using var image = new MagickImage(sourcePath, settings);
            token.ThrowIfCancellationRequested();

            image.AutoOrient();
            int rot = ((rotationDegrees % 360) + 360) % 360;
            if (rot != 0) image.Rotate(rot);

            if (image.GetColorProfile() is { } profile)
            {
                try { image.TransformColorSpace(profile, ColorProfiles.SRGB); }
                catch { image.ColorSpace = ColorSpace.sRGB; }
            }
            else
            {
                image.ColorSpace = ColorSpace.sRGB;
            }

            string ext = Path.GetExtension(destinationPath).ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg" or ".bmp")
            {
                image.BackgroundColor = MagickColors.White;
                image.Alpha(AlphaOption.Remove);
            }

            MagickFormat format = ext switch
            {
                ".jpg" or ".jpeg" => MagickFormat.Jpeg,
                ".webp" => MagickFormat.WebP,
                ".bmp" => MagickFormat.Bmp,
                _ => MagickFormat.Png
            };
            if (format is MagickFormat.Jpeg or MagickFormat.WebP)
                image.Quality = (uint)Math.Clamp(quality, 1, 100);

            image.Strip();
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            string temp = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                image.Write(temp, format);
                token.ThrowIfCancellationRequested();
                File.Move(temp, destinationPath, true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }, token);
    }
}
