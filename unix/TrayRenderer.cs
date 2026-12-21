// Draws the tray icon like the Windows version: big digits, coloured level bar underneath.

using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ControllerBattery
{
    static class TrayRenderer
    {
        const double Size = 64; // panels scale it down

        static Color LevelColor(Reading r, int pct)
        {
            if (r.State == ChargeState.Charging) return Color.FromRgb(64, 169, 255);
            if (pct >= 50 || r.State == ChargeState.Full) return Color.FromRgb(70, 200, 105);
            return pct >= 20 ? Color.FromRgb(255, 170, 30) : Color.FromRgb(255, 72, 60);
        }

        public static WindowIcon Render(Reading r, bool light)
        {
            using var bmp = Draw(r, light);
            using var ms = new MemoryStream();
            bmp.Save(ms, new PngBitmapEncoderOptions());
            ms.Position = 0;
            return new WindowIcon(ms);
        }

        public static RenderTargetBitmap Draw(Reading r, bool light)
        {
            var bmp = new RenderTargetBitmap(new PixelSize((int)Size, (int)Size));
            using var g = bmp.CreateDrawingContext();
            Color fg = light ? Color.FromRgb(25, 25, 25) : Colors.White;
            var track = new SolidColorBrush(fg, light ? 0.22 : 0.3);
            int pct = r == null ? -1 : r.EffectivePercent;
            const double barH = Size / 5.5, barY = Size - barH;
            var area = new Rect(0, 0, Size, barY - Size / 16);

            g.DrawRectangle(track, null, new Rect(0, barY, Size, barH), barH / 2, barH / 2);
            if (pct < 0)
            {
                DrawText(g, area, r == null ? "–" : "?", new SolidColorBrush(fg, 0.55));
                return bmp;
            }
            var level = new SolidColorBrush(LevelColor(r, pct));
            g.DrawRectangle(level, null, new Rect(0, barY, Math.Max(barH, Size * pct / 100), barH), barH / 2, barH / 2);

            IBrush ink = pct < 20 && !r.PluggedIn ? level : new SolidColorBrush(fg);
            if (r.Percent < 0) DrawBars(g, area, r.Level, ink, track);
            else if (pct >= 100) DrawCheck(g, area, r.State == ChargeState.Charging ? level : ink);
            else DrawText(g, area, pct.ToString(CultureInfo.InvariantCulture), ink);
            return bmp;
        }

        static Geometry Glyphs(string s)
        {
            var face = new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
            return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 100, Brushes.Black).BuildGeometry(new Point());
        }

        // Scaled from the real glyph outline so the digits fill the area; "–" and "?" stay digit-sized.
        static void DrawText(DrawingContext g, Rect area, string s, IBrush brush)
        {
            Geometry text = Glyphs(s);
            if (text == null || text.Bounds.Width <= 0) return;
            Rect b = text.Bounds;
            double boxH = Math.Max(Glyphs("0").Bounds.Height, b.Height);
            double sy = area.Height / boxH, sx = Math.Min(sy, area.Width / b.Width);
            sy = Math.Min(sy, sx * 1.35); // wide fonts: condense a little instead of getting tiny
            var m = Matrix.CreateTranslation(-b.X, -b.Y) * Matrix.CreateScale(sx, sy)
                * Matrix.CreateTranslation(area.X + (area.Width - b.Width * sx) / 2, area.Y + (area.Height - b.Height * sy) / 2);
            using (g.PushTransform(m)) g.DrawGeometry(brush, null, text);
        }

        static void DrawCheck(DrawingContext g, Rect a, IBrush brush)
        {
            double w = a.Height / 4.5, h = a.Height - w, x = (a.Width - h * 1.35) / 2, y = a.Y + w / 2;
            var pen = new Pen(brush, w, null, PenLineCap.Round, PenLineJoin.Round);
            var line = new PolylineGeometry(new[] { new Point(x, y + h * 0.55), new Point(x + h * 0.45, y + h), new Point(x + h * 1.35, y) }, false);
            g.DrawGeometry(null, pen, line);
        }

        static void DrawBars(DrawingContext g, Rect a, int level, IBrush on, IBrush off)
        {
            double gap = a.Width / 10, w = (a.Width - 2 * gap) / 3;
            for (int i = 0; i < 3; i++)
            {
                double h = a.Height * (0.45 + 0.275 * i);
                g.FillRectangle(i < level ? on : off, new Rect(a.X + i * (w + gap), a.Bottom - h, w, h));
            }
        }
    }
}
