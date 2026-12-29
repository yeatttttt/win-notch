using WinNotch.Settings;

namespace WinNotch.Windowing;

// The overlay always remains an upright horizontal strip on the configured
// screen. It has its own anchor: ordinary dock edge/lock are never changed.
internal static class GameOverlayLayout
{
    internal const double Height=30,Radius=10,Inset=8,HorizontalPadding=20;
    internal static double WidthFor(double metricsWidth,bool recording)=>metricsWidth>0||recording?Math.Max(0,metricsWidth)+HorizontalPadding:0;

    internal static Point Origin(System.Drawing.Rectangle workArea,double windowWidth,double dpiScaleX,GameOverlayAnchor anchor)
    {
        double physicalWidth=Math.Round(windowWidth*dpiScaleX);
        double x=anchor switch
        {
            GameOverlayAnchor.TopLeft=>workArea.Left,
            GameOverlayAnchor.TopRight=>workArea.Right-physicalWidth,
            _=>workArea.Left+(workArea.Width-physicalWidth)/2
        };
        return new Point(Math.Round(x),workArea.Top);
    }

    // Align inside the transparent host. On a very narrow work area the
    // whole strip scales as a last resort; never crop or rotate its values.
    internal static Matrix Placement(double hostWidth,double stripWidth,double availableWidth,GameOverlayAnchor anchor)
    {
        stripWidth=Math.Max(0,stripWidth);double center=hostWidth/2;
        double scale=Math.Min(1,Math.Max(1,availableWidth-2*Inset)/Math.Max(1,stripWidth));
        double half=stripWidth*scale/2;
        double target=anchor switch
        {
            GameOverlayAnchor.TopLeft=>Inset+half,
            GameOverlayAnchor.TopRight=>hostWidth-Inset-half,
            _=>center
        };
        var matrix=Matrix.Identity;
        matrix.ScaleAt(scale,scale,center,Inset);
        matrix.Translate(target-center,0);
        return matrix;
    }
}
