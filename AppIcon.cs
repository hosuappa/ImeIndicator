using System.Drawing.Drawing2D;

namespace ImeIndicator
{
    internal static class AppIcon
    {
        // 파란 라운드 사각형에 흰 "한"
        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float d = size * 0.44f;
            using var box = new GraphicsPath();
            box.AddArc(0, 0, d, d, 180, 90);
            box.AddArc(size - d, 0, d, d, 270, 90);
            box.AddArc(size - d, size - d, d, d, 0, 90);
            box.AddArc(0, size - d, d, d, 90, 90);
            box.CloseFigure();
            using var fill = new LinearGradientBrush(new Rectangle(0, 0, size, size), Color.FromArgb(64, 170, 255), Color.FromArgb(30, 90, 235), 60f);
            g.FillPath(fill, box);

            // 글꼴 여백에 상관없이 글자 윤곽을 아이콘에 꽉 차게 맞춤
            using var glyph = new GraphicsPath();
            using var family = new FontFamily("맑은 고딕");
            glyph.AddString("한", family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
            var b = glyph.GetBounds();
            float scale = size * 0.74f / Math.Max(b.Width, b.Height);
            using var m = new Matrix();
            m.Translate(size / 2f, size / 2f);
            m.Scale(scale, scale);
            m.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
            glyph.Transform(m);
            g.FillPath(Brushes.White, glyph);
            return bmp;
        }

        public static Icon Create()
        {
            using var bmp = Draw(32);
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}
