using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;

namespace IdCardScanner.Infrastructure.Imaging;

public sealed record DemoPerson(string Name, string Id, string Initials, string City, string Accent, string Bg, string Code);

/// <summary>
/// Clearly labelled fictional fixture. Generates real PNG card images (ID-1 at 300 DPI:
/// 1011 x 638 px) so the whole workflow, SQLite persistence and PDF export can be used
/// without a scanner. Demo cards always carry a "Demo" flag and fictional names.
/// </summary>
public static class DemoFixture
{
    public const string DemoJobId = "DEMO-4CARD";
    public const int ImageWidth = 1011;
    public const int ImageHeight = 638;

    public static readonly DemoPerson[] People =
    {
        new("AMINA BENALI",  "DEMO-2048-731", "AB", "TLEMCEN",        "#4F8A8B", "#EAF4F3", "4821 7304 1186"),
        new("KARIM MANSOUR", "DEMO-5831-206", "KM", "ORAN",           "#6C8C5A", "#EEF5E8", "5831 2069 4420"),
        new("SARA BOUAZZA",  "DEMO-9172-445", "SB", "ALGIERS",        "#7C74B8", "#F0EEF9", "9172 4451 0836"),
        new("NABIL KHELLAF", "DEMO-3605-912", "NK", "SIDI BEL ABBES", "#A36B7E", "#F9EEF1", "3605 9127 6502")
    };

    /// <summary>Backs are intentionally shuffled so the suggested pairs need manual correction.</summary>
    public static readonly int[] BackOrder = { 2, 0, 3, 1 };

    public static Job Create(string jobDir, int layout, string? createdAt = null, string? updatedAt = null)
    {
        var now = DateTime.UtcNow.ToString("O");
        var job = new Job
        {
            Id = DemoJobId,
            Count = People.Length,
            Mode = "batch",
            IsDemo = true,
            Layout = JobWorkflow.Layouts.Contains(layout) ? layout : 10,
            CreatedAt = createdAt ?? now,
            UpdatedAt = updatedAt ?? now
        };

        var frontDir = Path.Combine(jobDir, "cards", "fronts");
        var backDir = Path.Combine(jobDir, "cards", "backs");
        Directory.CreateDirectory(frontDir);
        Directory.CreateDirectory(backDir);
        Directory.CreateDirectory(Path.Combine(jobDir, "exports"));

        for (var i = 0; i < People.Length; i++)
        {
            var person = People[i];
            var uid = "F" + (i + 1);
            var rel = $"cards/fronts/{uid}.png";
            var thumbRel = $"thumbs/fronts/{uid}.jpg";
            DrawFront(Path.Combine(jobDir, rel), person);
            Thumbnailer.Create(Path.Combine(jobDir, rel), Path.Combine(jobDir, thumbRel));
            job.Fronts.Add(new Card
            {
                Uid = uid,
                Side = "front",
                Num = i + 1,
                Image = rel,
                Thumb = thumbRel,
                Label = person.Name,
                Sub = person.Id + " · " + person.City,
                Demo = true,
                X = 0.06 + (i % 2) * 0.46,
                Y = 0.08 + (i / 2) * 0.47,
                W = 0.40,
                H = 0.32
            });
        }

        for (var slot = 0; slot < BackOrder.Length; slot++)
        {
            var personIdx = BackOrder[slot];
            var person = People[personIdx];
            var uid = "B" + (slot + 5);
            var rel = $"cards/backs/{uid}.png";
            var thumbRel = $"thumbs/backs/{uid}.jpg";
            DrawBack(Path.Combine(jobDir, rel), person);
            Thumbnailer.Create(Path.Combine(jobDir, rel), Path.Combine(jobDir, thumbRel));
            job.Backs.Add(new Card
            {
                Uid = uid,
                Side = "back",
                Num = slot + 1,
                Image = rel,
                Thumb = thumbRel,
                Label = person.Name,
                Sub = person.Id + " · " + person.City,
                Demo = true,
                X = 0.08 + (slot % 2) * 0.46,
                Y = 0.10 + (slot / 2) * 0.47,
                W = 0.40,
                H = 0.32
            });
        }

        // Position-based suggestions: front i with back i. Intentionally wrong for demo backs.
        for (var i = 0; i < People.Length; i++)
        {
            var id = "P" + (i + 1);
            job.Pairs.Add(new Pair { Id = id, Front = job.Fronts[i].Uid, Back = job.Backs[i].Uid, Locked = false, Suggested = true });
            job.Qty[id] = 1;
        }

        return job;
    }

    private static Color Hex(string hex) => ColorTranslator.FromHtml(hex);
    private static Color Darken(Color c, float amount) => Color.FromArgb(
        c.A,
        (int)Math.Max(0, c.R * (1 - amount)),
        (int)Math.Max(0, c.G * (1 - amount)),
        (int)Math.Max(0, c.B * (1 - amount)));

    private static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        var d = r * 2;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void FillRounded(Graphics g, Brush brush, float x, float y, float w, float h, float r)
    {
        using var path = RoundedRect(x, y, w, h, r);
        g.FillPath(brush, path);
    }

    private static void DrawRounded(Graphics g, Pen pen, float x, float y, float w, float h, float r)
    {
        using var path = RoundedRect(x, y, w, h, r);
        g.DrawPath(pen, path);
    }

    private static void DrawCentered(Graphics g, string text, Font font, Brush brush, RectangleF rect)
    {
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, brush, rect, sf);
    }

    private static void DrawDemoBadge(Graphics g, Color accent)
    {
        const float w = 112, h = 42, x = ImageWidth - w - 46, y = ImageHeight - h - 38;
        using var bg = new SolidBrush(Color.FromArgb(205, 255, 255, 255));
        FillRounded(g, bg, x, y, w, h, 10);
        using var pen = new Pen(Color.FromArgb(120, accent), 2.5f);
        DrawRounded(g, pen, x, y, w, h, 10);
        using var font = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Darken(accent, 0.25f));
        DrawCentered(g, "DEMO", font, brush, new RectangleF(x, y, w, h));
    }

    private static Graphics CreateCanvas(string path, Color topLeft, Color bottomRight, Color borderColor, out Bitmap bmp)
    {
        bmp = new Bitmap(ImageWidth, ImageHeight, PixelFormat.Format32bppArgb);
        var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, ImageWidth, ImageHeight), topLeft, bottomRight, 35f))
            g.FillRectangle(bg, 0, 0, ImageWidth, ImageHeight);
        using var border = new Pen(borderColor, 4f);
        DrawRounded(g, border, 4, 4, ImageWidth - 8, ImageHeight - 8, 30);
        return g;
    }

    private static void SaveCanvas(Graphics g, Bitmap bmp, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bmp.Save(path, ImageFormat.Png);
        }
        finally
        {
            g.Dispose();
            bmp.Dispose();
        }
    }

    public static void DrawFront(string path, DemoPerson p)
    {
        var accent = Hex(p.Accent);
        var g = CreateCanvas(path, Hex(p.Bg), Color.White, Color.FromArgb(203, 198, 190), out var bmp);
        try
        {
            // Photo panel with initials
            using (var photo = new LinearGradientBrush(new Rectangle(70, 124, 250, 380), accent, Darken(accent, 0.28f), 90f))
                FillRounded(g, photo, 70, 124, 250, 380, 24);
            using (var initialsFont = new Font("Segoe UI", 94, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var white = new SolidBrush(Color.White))
                DrawCentered(g, p.Initials, initialsFont, white, new RectangleF(70, 124, 250, 380));

            // Name, ID number, accent rule, city
            using (var nameFont = new Font("Segoe UI", 46, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var dark = new SolidBrush(Color.FromArgb(51, 49, 46)))
                g.DrawString(p.Name, nameFont, dark, 372, 146);

            using (var idFont = new Font("Consolas", 30, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var gray = new SolidBrush(Color.FromArgb(87, 83, 77)))
                g.DrawString(p.Id, idFont, gray, 374, 222);

            using (var bar = new SolidBrush(Color.FromArgb(181, 174, 164)))
                FillRounded(g, bar, 374, 296, 320, 12, 6);
            using (var accentBar = new SolidBrush(accent))
                FillRounded(g, accentBar, 374, 296, 190, 12, 6);

            using (var cityFont = new Font("Segoe UI", 33, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var cityBrush = new SolidBrush(Color.FromArgb(92, 87, 80)))
                g.DrawString(p.City, cityFont, cityBrush, 374, 344);

            using (var subFont = new Font("Segoe UI", 21, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subBrush = new SolidBrush(Color.FromArgb(133, 125, 115)))
                g.DrawString("FICTIONAL EXAMPLE CARD · FRONT", subFont, subBrush, 374, 420);

            using (var accentBrush = new SolidBrush(accent))
                FillRounded(g, accentBrush, 374, 468, 64, 8, 4);

            DrawDemoBadge(g, accent);
        }
        finally { SaveCanvas(g, bmp, path); }
    }

    public static void DrawBack(string path, DemoPerson p)
    {
        var accent = Hex(p.Accent);
        var g = CreateCanvas(path, Hex(p.Bg), Color.FromArgb(236, 234, 229), Color.FromArgb(203, 198, 190), out var bmp);
        try
        {
            using (var titleFont = new Font("Segoe UI", 34, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var dark = new SolidBrush(Color.FromArgb(69, 65, 60)))
                g.DrawString("DEMO IDENTITY CARD · BACK", titleFont, dark, 70, 78);

            // Magnetic-stripe style band
            using (var band = new LinearGradientBrush(new Rectangle(70, 152, ImageWidth - 140, 96), accent, Color.FromArgb(58, 54, 50), 0f))
                FillRounded(g, band, 70, 152, ImageWidth - 140, 96, 8);

            using (var line = new SolidBrush(Color.FromArgb(181, 174, 164)))
            {
                FillRounded(g, line, 70, 304, 700, 20, 8);
                FillRounded(g, line, 70, 350, 520, 20, 8);
            }

            using (var codeFont = new Font("Consolas", 46, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var codeBrush = new SolidBrush(Color.FromArgb(51, 48, 44)))
                g.DrawString(p.Code, codeFont, codeBrush, 70, 432);

            using (var subFont = new Font("Segoe UI", 21, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subBrush = new SolidBrush(Color.FromArgb(133, 125, 115)))
                g.DrawString("FICTIONAL EXAMPLE · NO REAL PERSONAL DATA", subFont, subBrush, 70, 530);

            DrawDemoBadge(g, accent);
        }
        finally { SaveCanvas(g, bmp, path); }
    }
}
