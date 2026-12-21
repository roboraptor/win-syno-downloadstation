using System.Drawing;
using System.IO;
using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class AppIconFactoryTests
{
    [Fact]
    public void CreateBitmap_ProducesExpectedSizeWithOrangeAndGreenPixelsAndTransparentCorner()
    {
        using Bitmap bitmap = AppIconFactory.CreateBitmap(64);

        Assert.Equal(64, bitmap.Width);
        Assert.Equal(64, bitmap.Height);
        Assert.Equal(0, bitmap.GetPixel(63, 0).A);
        Assert.Equal(0, bitmap.GetPixel(0, 63).A);

        bool hasOrange = false;
        bool hasGreen = false;

        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color c = bitmap.GetPixel(x, y);
                if (c.A < 200)
                {
                    continue;
                }

                if (c.R > 220 && c.G > 110 && c.G < 190 && c.B < 50)
                {
                    hasOrange = true;
                }

                if (c.G > 160 && c.R < 190 && c.B < 50)
                {
                    hasGreen = true;
                }
            }
        }

        Assert.True(hasOrange, "Ikona musí obsahovat oranžovou šipku.");
        Assert.True(hasGreen, "Ikona musí obsahovat zelenou šipku.");
    }

    [Fact]
    public void CreateBitmap_AllStyles_PreserveOrangeArrowAndUseExpectedForegroundColor()
    {
        using Bitmap idle = AppIconFactory.CreateBitmap(64, ForegroundArrowStyle.Idle);
        using Bitmap disconnected = AppIconFactory.CreateBitmap(64, ForegroundArrowStyle.Disconnected);
        using Bitmap downloading = AppIconFactory.CreateBitmap(64, ForegroundArrowStyle.Downloading);

        Assert.True(HasPixel(idle, c => c.R > 220 && c.G > 110 && c.G < 190 && c.B < 50), "Idle musí mít oranžovou šipku.");
        Assert.True(HasPixel(idle, c => c.G > 160 && c.R < 190 && c.B < 50), "Idle musí mít zelenou šipku.");

        Assert.True(HasPixel(disconnected, c => c.R > 220 && c.G > 110 && c.G < 190 && c.B < 50), "Disconnected musí mít oranžovou šipku.");
        Assert.True(HasPixel(disconnected, c => c.R > 190 && c.G < 100 && c.B < 100), "Disconnected musí mít červenou šipku.");

        Assert.True(HasPixel(downloading, c => c.R > 220 && c.G > 110 && c.G < 190 && c.B < 50), "Downloading musí mít oranžovou šipku.");
        Assert.True(HasPixel(downloading, c => c.B > 180 && c.R < 90), "Downloading musí mít modrou šipku.");
    }

    [Fact]
    public void CreateBitmap_DownloadingMidFrame_WrapsBlueArrowFromBottomToTop()
    {
        using Bitmap mid = AppIconFactory.CreateBitmap(64, ForegroundArrowStyle.Downloading, animationProgress: 0.35f);

        bool blueNearTop = HasPixelInRows(mid, 0, 12, c => c.B > 180 && c.R < 90);
        bool blueNearBottom = HasPixelInRows(mid, 52, 63, c => c.B > 180 && c.R < 90);

        Assert.True(blueNearTop, "Modrá šipka se musí vracet shora.");
        Assert.True(blueNearBottom, "Modrá šipka musí vyjíždět dolů.");
    }

    [Fact]
    public void CreateDownloadingAnimationFrames_ReturnsValidIcons()
    {
        Icon[] frames = AppIconFactory.CreateDownloadingAnimationFrames(32, 16);
        try
        {
            Assert.Equal(16, frames.Length);
            Assert.All(frames, frame =>
            {
                Assert.NotNull(frame);
                Assert.Equal(32, frame.Width);
                Assert.Equal(32, frame.Height);
            });
        }
        finally
        {
            foreach (Icon frame in frames)
            {
                frame.Dispose();
            }
        }
    }

    [Fact]
    public void CreateTrayIcon_ReturnsValidIcon()
    {
        using Icon icon = AppIconFactory.CreateTrayIcon(32);

        Assert.Equal(32, icon.Width);
        Assert.Equal(32, icon.Height);
    }

    private static bool HasPixel(Bitmap bitmap, Func<Color, bool> predicate)
    {
        return HasPixelInRows(bitmap, 0, bitmap.Height - 1, predicate);
    }

    private static bool HasPixelInRows(Bitmap bitmap, int startRow, int endRow, Func<Color, bool> predicate)
    {
        for (int y = startRow; y <= endRow; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                Color c = bitmap.GetPixel(x, y);
                if (c.A >= 200 && predicate(c))
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Fact]
    public void WriteMultiSizeIco_WritesValidIcoHeaderAndFrameCount()
    {
        using var stream = new MemoryStream();
        AppIconFactory.WriteMultiSizeIco(stream, 16, 32, 48, 256);

        byte[] bytes = stream.ToArray();
        Assert.True(bytes.Length > 100);
        Assert.Equal(0, bytes[0]);
        Assert.Equal(0, bytes[1]);
        Assert.Equal(1, bytes[2]);
        Assert.Equal(0, bytes[3]);
        Assert.Equal(4, bytes[4]);
        Assert.Equal(0, bytes[5]);
    }

    [Theory]
    [InlineData(null, "Synology Download Station")]
    [InlineData("Krátký text", "Krátký text")]
    public void FormatTooltip_HandlesNullAndShortText(string? input, string expected)
    {
        Assert.Equal(expected, TrayIconService.FormatTooltip(input));
    }

    [Fact]
    public void FormatTooltip_TruncatesAt127Characters()
    {
        string longText = new('A', 200);

        string formatted = TrayIconService.FormatTooltip(longText);

        Assert.Equal(127, TrayIconService.MaxTooltipLength);
        Assert.Equal(TrayIconService.MaxTooltipLength, formatted.Length);
        Assert.EndsWith("...", formatted);
    }
}
