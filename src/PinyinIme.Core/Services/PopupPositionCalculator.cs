namespace PinyinIme.Core.Services;

public readonly record struct RectDip(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

public readonly record struct SizeDip(double Width, double Height);

public readonly record struct PointDip(double X, double Y);

public static class PopupPositionCalculator
{
    public static PointDip ComputeWindowTopLeft(
        RectDip caretDip,
        SizeDip popupSize,
        RectDip monitorWorkAreaDip,
        double verticalGap = 6.0)
    {
        var y = caretDip.Bottom + verticalGap;
        if (y + popupSize.Height > monitorWorkAreaDip.Bottom)
        {
            y = caretDip.Top - verticalGap - popupSize.Height;
        }

        var maxY = Math.Max(monitorWorkAreaDip.Top, monitorWorkAreaDip.Bottom - popupSize.Height);
        y = Math.Clamp(y, monitorWorkAreaDip.Top, maxY);

        var x = caretDip.Left;
        var maxX = Math.Max(monitorWorkAreaDip.Left, monitorWorkAreaDip.Right - popupSize.Width);
        x = Math.Clamp(x, monitorWorkAreaDip.Left, maxX);

        return new PointDip(x, y);
    }
}
