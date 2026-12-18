using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ImeIndicator
{
    public sealed class OverlayForm : Form
    {
        private AppSettings _settings;
        private string _displayText = "한글";
        private Color _accentColor = Color.FromArgb(56, 160, 255);
        private readonly System.Windows.Forms.Timer _holdTimer;
        private readonly System.Windows.Forms.Timer _fadeTimer;

        // 페이드용 창 전체 알파 (0~255)
        private int _alpha = 255;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst, ref Size psize, IntPtr hdcSrc, ref Point pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        public OverlayForm(AppSettings settings)
        {
            _settings = settings;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;

            _holdTimer = new System.Windows.Forms.Timer { Interval = _settings.HoldDurationMs };
            _holdTimer.Tick += (_, _) => { _holdTimer.Stop(); _fadeTimer.Start(); };

            _fadeTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _fadeTimer.Tick += (_, _) =>
            {
                _alpha -= 20;
                if (_alpha > 0) Render();
                else { _fadeTimer.Stop(); Hide(); }
            };

            ApplySettings(_settings);
        }

        public void ApplySettings(AppSettings settings)
        {
            _settings = settings;
            _settings.ClampValues();
            Size = new Size(_settings.BoxWidth, _settings.BoxHeight);
            _holdTimer.Interval = _settings.HoldDurationMs;
            if (Visible) Render();
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00080000 | 0x00000020 | 0x00000080; return cp; }
        }

        protected override bool ShowWithoutActivation => true;

        // WinForms가 숨은 소유자 창을 붙이면 소유자가 맨 위 창이 아닐 때 TOPMOST가 무시되어 다른 창 뒤에 가려짐 → 소유자 해제
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetWindowLongPtr(Handle, -8, IntPtr.Zero);
        }

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        public void ShowStatus(string text, Color accentColor)
        {
            _holdTimer.Stop();
            _fadeTimer.Stop();
            _displayText = text;
            _accentColor = accentColor;
            Location = CalculateTargetLocation();
            _alpha = 255;
            Render();
            if (!Visible) Show();
            ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE: Visible 값과 실제 상태가 어긋나도 확실히 표시
            // 나중에 뜬 다른 맨 위 창에 가려지지 않게 표시할 때마다 다시 올림
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            _holdTimer.Start();
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "ime-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} SHOW '{text}' at={Location.X},{Location.Y} visible={Visible} winVisible={IsWindowVisible(Handle)} alpha={_alpha} owner={GetWindow(Handle, 4).ToInt64():X} topmost={(GetWindowLong(Handle, -20) & 8) != 0}\n"); } catch { }
        }

        private Point CalculateTargetLocation()
        {
            if (_settings.PositionMode == IndicatorPositionMode.Custom)
                return new Point(_settings.CustomX, _settings.CustomY);

            // 커서·포커스와 무관하게 항상 메인 모니터 기준 (멀티 모니터에서 위치가 바뀌지 않도록)
            var bounds = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
            int x = bounds.Left + (bounds.Width - Width) / 2;
            int y = _settings.PositionMode switch
            {
                IndicatorPositionMode.TopCenter => bounds.Top + 40,
                IndicatorPositionMode.BottomCenter => bounds.Bottom - Height - 60,
                _ => bounds.Top + (bounds.Height - Height) / 2 - bounds.Height * _settings.VerticalOffsetPercent / 100
            };
            return new Point(x, y);
        }

        // 픽셀별 알파로 그려야 배경만 투명하고 글자는 선명하게 남음
        private void Render()
        {
            using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) Draw(g);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(memDc, hBmp);
            var dst = Location;
            var size = bmp.Size;
            var src = Point.Empty;
            var blend = new BLENDFUNCTION { SourceConstantAlpha = (byte)_alpha, AlphaFormat = 1 };
            bool ok = UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, 2);
            if (!ok) Program.Log($"UpdateLayeredWindow FAILED err={Marshal.GetLastWin32Error()}");
            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }

        private void Draw(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // ClearType은 투명 배경에서 깨짐
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            var back = _settings.GetBackColor();
            int d = Math.Min(28, Math.Max(10, Math.Min(Width, Height) / 4));
            using var path = new GraphicsPath();
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(Width - d - 1, 0, d, d, 270, 90);
            path.AddArc(Width - d - 1, Height - d - 1, d, d, 0, 90);
            path.AddArc(0, Height - d - 1, d, d, 90, 90);
            path.CloseFigure();
            using var backBrush = new SolidBrush(Color.FromArgb((int)Math.Round(_settings.BackgroundOpacity * 255), back));
            g.FillPath(backBrush, path);

            int marginX = Math.Max(20, Width / 5);
            using var barBrush = new SolidBrush(_accentColor);
            g.FillRectangle(barBrush, marginX, 12, Math.Max(20, Width - marginX * 2), 4);

            float baseSize = Math.Min(Width / 7.5f, Height / 3.4f);
            float fontSize = Math.Clamp(_displayText.Length >= 7 ? baseSize * 0.8f : baseSize, 12f, 48f);
            using var font = new Font("맑은 고딕", fontSize, FontStyle.Bold);
            // 밝은 배경에서는 검은 글씨
            bool light = back.R * 0.299 + back.G * 0.587 + back.B * 0.114 > 150;
            using var textBrush = new SolidBrush(light ? Color.Black : Color.White);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            // 배경이 투명해도 읽히도록 글자색과 반대색 외곽선
            using var textPath = new GraphicsPath();
            textPath.AddString(_displayText, font.FontFamily, (int)font.Style, g.DpiY * fontSize / 72f, new Rectangle(0, 8, Width, Height - 8), sf);
            using var outline = new Pen(light ? Color.White : Color.Black, 3f) { LineJoin = LineJoin.Round };
            g.DrawPath(outline, textPath);
            g.FillPath(textBrush, textPath);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _holdTimer.Dispose(); _fadeTimer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}