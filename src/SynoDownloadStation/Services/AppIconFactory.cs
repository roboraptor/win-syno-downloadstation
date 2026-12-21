using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynoDownloadStation.Services;

public enum ForegroundArrowStyle
{
    Idle,
    Disconnected,
    Downloading
}

public static class AppIconFactory
{
    private const float WrapDistanceRatio = 1.15f;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Bitmap CreateBitmap(int size, float orangeOffsetY = 0f, float greenOffsetY = 0f)
    {
        return CreateBitmapCore(size, ForegroundArrowStyle.Idle, orangeOffsetY, greenOffsetY, wrapForeground: false);
    }

    public static Bitmap CreateBitmap(int size, ForegroundArrowStyle style, float animationProgress = 0f)
    {
        float normProgress = ((animationProgress % 1f) + 1f) % 1f;
        float foregroundOffsetY = style == ForegroundArrowStyle.Downloading
            ? normProgress * WrapDistanceRatio
            : 0f;

        return CreateBitmapCore(
            size,
            style,
            orangeOffsetY: 0f,
            foregroundOffsetY: foregroundOffsetY,
            wrapForeground: style == ForegroundArrowStyle.Downloading && normProgress > 0.001f);
    }

    private static Bitmap CreateBitmapCore(
        int size,
        ForegroundArrowStyle style,
        float orangeOffsetY,
        float foregroundOffsetY,
        bool wrapForeground)
    {
        if (size <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Velikost ikony musí být kladná.");
        }

        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.Clear(System.Drawing.Color.Transparent);

        float s = size;

        // Back-left orange arrow (always static so the app stays recognizable as Download Station)
        RectangleF orangeBounds = new(
            x: s * 0.04f,
            y: s * (0.04f + orangeOffsetY),
            width: s * 0.62f,
            height: s * 0.87f);

        using (GraphicsPath orangePath = BuildRoundedDownArrowPath(orangeBounds, stemWidthRatio: 0.56f, headHeightRatio: 0.43f, cornerRatio: 0.08f))
        {
            using (GraphicsPath orangeShadow = (GraphicsPath)orangePath.Clone())
            {
                using var shadowShift = new System.Drawing.Drawing2D.Matrix();
                shadowShift.Translate(0f, s * 0.018f);
                orangeShadow.Transform(shadowShift);
                using var shadowBrush = new SolidBrush(System.Drawing.Color.FromArgb(45, 0, 0, 0));
                g.FillPath(shadowBrush, orangeShadow);
            }

            using var orangeBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new PointF(orangeBounds.Left, orangeBounds.Top),
                new PointF(orangeBounds.Left, orangeBounds.Bottom),
                System.Drawing.Color.FromArgb(255, 255, 174, 0),
                System.Drawing.Color.FromArgb(255, 232, 118, 0));
            g.FillPath(orangeBrush, orangePath);

            if (size >= 32)
            {
                using var orangeHighlightPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(95, 255, 240, 190), Math.Max(0.8f, s * 0.008f));
                orangeHighlightPen.LineJoin = LineJoin.Round;
                g.DrawPath(orangeHighlightPen, orangePath);
            }
        }

        // Front-right dynamic status arrow (exits bottom & re-enters top seamlessly when Downloading)
        (System.Drawing.Color topColor, System.Drawing.Color bottomColor, System.Drawing.Color highlightColor) = GetForegroundColors(style);

        DrawForegroundArrow(g, size, 0.24f + foregroundOffsetY, topColor, bottomColor, highlightColor);
        if (wrapForeground)
        {
            DrawForegroundArrow(g, size, 0.24f + foregroundOffsetY - WrapDistanceRatio, topColor, bottomColor, highlightColor);
        }

        return bitmap;
    }

    private static (System.Drawing.Color Top, System.Drawing.Color Bottom, System.Drawing.Color Highlight) GetForegroundColors(ForegroundArrowStyle style)
    {
        return style switch
        {
            ForegroundArrowStyle.Disconnected => (
                System.Drawing.Color.FromArgb(255, 255, 82, 82),
                System.Drawing.Color.FromArgb(255, 198, 40, 40),
                System.Drawing.Color.FromArgb(110, 255, 205, 210)),
            ForegroundArrowStyle.Downloading => (
                System.Drawing.Color.FromArgb(255, 56, 189, 248),
                System.Drawing.Color.FromArgb(255, 2, 101, 194),
                System.Drawing.Color.FromArgb(115, 186, 230, 253)),
            _ => (
                System.Drawing.Color.FromArgb(255, 168, 234, 0),
                System.Drawing.Color.FromArgb(255, 73, 181, 0),
                System.Drawing.Color.FromArgb(105, 240, 255, 195))
        };
    }

    private static void DrawForegroundArrow(
        Graphics g,
        int size,
        float normalizedTopY,
        System.Drawing.Color topColor,
        System.Drawing.Color bottomColor,
        System.Drawing.Color highlightColor)
    {
        float s = size;
        RectangleF bounds = new(
            x: s * 0.36f,
            y: s * normalizedTopY,
            width: s * 0.60f,
            height: s * 0.72f);

        using GraphicsPath arrowPath = BuildRoundedDownArrowPath(bounds, stemWidthRatio: 0.56f, headHeightRatio: 0.44f, cornerRatio: 0.08f);

        // Soft separation shadow over the orange arrow so overlap stays crisp even at 16x16
        for (int layer = 3; layer >= 1; layer--)
        {
            using var shadowPath = (GraphicsPath)arrowPath.Clone();
            using var shift = new System.Drawing.Drawing2D.Matrix();
            shift.Translate(-s * 0.008f * layer, s * 0.010f * layer);
            shadowPath.Transform(shift);
            using var shadowBrush = new SolidBrush(System.Drawing.Color.FromArgb(28 * (4 - layer) / 2, 0, 0, 0));
            g.FillPath(shadowBrush, shadowPath);
        }

        using var fillBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new PointF(bounds.Left, bounds.Top),
            new PointF(bounds.Left, bounds.Bottom),
            topColor,
            bottomColor);
        g.FillPath(fillBrush, arrowPath);

        if (size >= 32)
        {
            using var highlightPen = new System.Drawing.Pen(highlightColor, Math.Max(0.8f, s * 0.008f));
            highlightPen.LineJoin = LineJoin.Round;
            g.DrawPath(highlightPen, arrowPath);
        }
    }

    public static Icon CreateTrayIcon(int size = 32, ForegroundArrowStyle style = ForegroundArrowStyle.Idle, float animationProgress = 0f)
    {
        using Bitmap bitmap = CreateBitmap(size, style, animationProgress);
        IntPtr hIcon = bitmap.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public static Icon[] CreateDownloadingAnimationFrames(int size = 32, int frameCount = 16)
    {
        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "Počet snímků musí být kladný.");
        }

        var frames = new Icon[frameCount];
        try
        {
            for (int i = 0; i < frameCount; i++)
            {
                frames[i] = CreateTrayIcon(size, ForegroundArrowStyle.Downloading, (float)i / frameCount);
            }

            return frames;
        }
        catch
        {
            foreach (Icon frame in frames)
            {
                frame?.Dispose();
            }

            throw;
        }
    }

    public static ImageSource CreateWindowIconSource(int size = 64)
    {
        using Bitmap bitmap = CreateBitmap(size, ForegroundArrowStyle.Idle);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        stream.Position = 0;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static void WriteMultiSizeIco(Stream output, params int[] sizes)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (sizes is null || sizes.Length == 0)
        {
            sizes = new[] { 16, 32, 48, 256 };
        }

        var pngFrames = new List<(int Size, byte[] Bytes)>(sizes.Length);
        foreach (int size in sizes)
        {
            using Bitmap bmp = CreateBitmap(size, ForegroundArrowStyle.Idle);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            pngFrames.Add((size, ms.ToArray()));
        }

        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0); // Reserved
        writer.Write((ushort)1); // Type: 1 = icon
        writer.Write((ushort)pngFrames.Count);

        int offset = 6 + (16 * pngFrames.Count);
        foreach ((int size, byte[] bytes) in pngFrames)
        {
            writer.Write((byte)(size >= 256 ? 0 : size)); // Width
            writer.Write((byte)(size >= 256 ? 0 : size)); // Height
            writer.Write((byte)0);                        // Color count
            writer.Write((byte)0);                        // Reserved
            writer.Write((ushort)1);                      // Color planes
            writer.Write((ushort)32);                     // Bits per pixel
            writer.Write((uint)bytes.Length);             // Image data size
            writer.Write((uint)offset);                   // Image data offset
            offset += bytes.Length;
        }

        foreach ((_, byte[] bytes) in pngFrames)
        {
            writer.Write(bytes);
        }

        writer.Flush();
    }

    private static GraphicsPath BuildRoundedDownArrowPath(
        RectangleF bounds,
        float stemWidthRatio,
        float headHeightRatio,
        float cornerRatio)
    {
        float cx = bounds.Left + (bounds.Width / 2f);
        float stemHalf = (bounds.Width * stemWidthRatio) / 2f;
        float headTop = bounds.Bottom - (bounds.Height * headHeightRatio);

        PointF[] vertices =
        {
            new(cx - stemHalf, bounds.Top),
            new(cx + stemHalf, bounds.Top),
            new(cx + stemHalf, headTop),
            new(bounds.Right, headTop),
            new(cx, bounds.Bottom),
            new(bounds.Left, headTop),
            new(cx - stemHalf, headTop)
        };

        float radius = Math.Min(bounds.Width, bounds.Height) * cornerRatio;
        return CreateRoundedPolygon(vertices, radius);
    }

    private static GraphicsPath CreateRoundedPolygon(PointF[] points, float radius)
    {
        var path = new GraphicsPath();
        int count = points.Length;

        for (int i = 0; i < count; i++)
        {
            PointF prev = points[(i - 1 + count) % count];
            PointF curr = points[i];
            PointF next = points[(i + 1) % count];

            PointF v1 = new(prev.X - curr.X, prev.Y - curr.Y);
            PointF v2 = new(next.X - curr.X, next.Y - curr.Y);

            float len1 = MathF.Sqrt((v1.X * v1.X) + (v1.Y * v1.Y));
            float len2 = MathF.Sqrt((v2.X * v2.X) + (v2.Y * v2.Y));

            float r = Math.Min(radius, Math.Min(len1, len2) * 0.42f);

            PointF p1 = new(curr.X + ((v1.X / len1) * r), curr.Y + ((v1.Y / len1) * r));
            PointF p2 = new(curr.X + ((v2.X / len2) * r), curr.Y + ((v2.Y / len2) * r));

            if (i == 0)
            {
                path.StartFigure();
            }

            path.AddLine(p1, p1);
            PointF c1 = new(p1.X + ((curr.X - p1.X) * 0.66f), p1.Y + ((curr.Y - p1.Y) * 0.66f));
            PointF c2 = new(p2.X + ((curr.X - p2.X) * 0.66f), p2.Y + ((curr.Y - p2.Y) * 0.66f));
            path.AddBezier(p1, c1, c2, p2);
        }

        path.CloseFigure();
        return path;
    }
}
