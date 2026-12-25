using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace IdCardScanner.Infrastructure.Imaging;

/// <summary>
/// Small JPEG thumbnails for grids, pairing cards and quantity rows.
/// The UI never loads full-resolution crops into a list — only the inspect
/// dialog and the PDF exporter read the full PNG.
/// </summary>
public static class Thumbnailer
{
    public const int DefaultWidth = 320;
    public const long JpegQuality = 86;

    /// <summary>Creates (or replaces) a JPEG thumbnail at destPath from sourcePath.</summary>
    public static void Create(string sourcePath, string destPath, int width = DefaultWidth)
    {
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // Copy into memory first so the source file is not locked while we resize it.
        using var src = LoadUnlocked(sourcePath);
        var height = Math.Max(1, (int)Math.Round(width * src.Height / (double)src.Width));
        using var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, width, height));
        }

        var codec = Array.Find(ImageCodecInfo.GetImageEncoders(), e => e.MimeType == "image/jpeg")
                    ?? throw new InvalidOperationException("No JPEG encoder is available.");
        using var encParams = new EncoderParameters(1);
        encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
        var tmp = destPath + ".tmp";
        bmp.Save(tmp, codec, encParams);
        File.Move(tmp, destPath, overwrite: true);
    }

    /// <summary>Reads an image file into memory so the file handle is released immediately.</summary>
    public static Image LoadUnlocked(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        return new Bitmap(img);
    }
}
