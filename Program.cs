using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ImeIndicator
{
    internal static class Program
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        private const int VK_CAPITAL = 0x14;
        private const int VK_HANGUL = 0x15;
        private const int VK_HANJA = 0x19;

        private const int WM_IME_CONTROL = 0x0283;
        private const int IMC_GETCONVERSIONMODE = 0x0001;
        private const int IMC_GETOPENSTATUS = 0x0005;
        private const int IME_CMODE_NATIVE = 0x0001;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint ImeQueryTimeoutMs = 100;

        private static readonly LowLevelKeyboardProc Proc = HookCallback;
        private static IntPtr _hookId = IntPtr.Zero;
        private static AppSettings? _settings;
        private static FileSystemWatcher? _watcher;
        private static OverlayForm? _form;
        private static NotifyIcon? _tray;

        [STAThread]
        private static void Main()
        {
            using var mutex = new Mutex(true, "ImeIndicator_SingleInstance_Mutex", out bool createdNew);
            if (!createdNew) { MessageBox.Show("이미 실행 중입니다.", "알림"); return; }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            _settings = AppSettings.LoadOrCreateDefault();
            _form = new OverlayForm(_settings);
            _ = _form.Handle;

            SetupWatcher();
            SetupTray();
            _hookId = SetHook(Proc);

            // Windows가 시간 초과 등으로 훅을 조용히 해제할 수 있어 주기적으로, 그리고 절전 복귀·잠금 해제 때 다시 건다
            var rehookTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
            rehookTimer.Tick += (_, _) => Rehook();
            rehookTimer.Start();
            Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == Microsoft.Win32.PowerModes.Resume) Rehook(); };
            Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) => { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock) Rehook(); };

            Application.Run();

            rehookTimer.Dispose();
            UnhookWindowsHookEx(_hookId);
            _watcher?.Dispose();
            _tray?.Dispose();
            _form?.Dispose();
        }

        private static void SetupWatcher()
        {
            string? dir = Path.GetDirectoryName(AppSettings.SettingsFilePath);
            string file = Path.GetFileName(AppSettings.SettingsFilePath);
            if (string.IsNullOrEmpty(dir)) return;

            _watcher = new FileSystemWatcher(dir, file) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
            _watcher.Changed += (_, _) =>
            {
                if (_form == null || _form.IsDisposed) return;
                try { _form.BeginInvoke(() => { Thread.Sleep(50); _settings = AppSettings.LoadOrCreateDefault(_settings); _form.ApplySettings(_settings); }); }
                catch { }
            };
        }

        private static void SetupTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("테스트: 한글", null, (_, _) => _form?.ShowStatus("한글", Color.FromArgb(56, 160, 255)));
            menu.Items.Add("테스트: ENG", null, (_, _) => _form?.ShowStatus("ENG", Color.FromArgb(255, 165, 50)));
            menu.Items.Add("테스트: CAPS ON", null, (_, _) => _form?.ShowStatus("CAPS ON", Color.FromArgb(80, 210, 140)));
            menu.Items.Add("테스트: 한자", null, (_, _) => _form?.ShowStatus("한자", Color.FromArgb(185, 120, 255)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("배경색 선택...", null, (_, _) => PickBackgroundColor());
            var transparency = new ToolStripMenuItem("배경 불투명도");
            foreach (int percent in new[] { 25, 50, 75, 100 })
            {
                var item = new ToolStripMenuItem($"{percent}%") { Tag = percent };
                item.Click += (_, _) => SetBackgroundOpacity(percent);
                transparency.DropDownItems.Add(item);
            }
            transparency.DropDownOpening += (_, _) =>
            {
                foreach (ToolStripMenuItem item in transparency.DropDownItems)
                    item.Checked = (int)item.Tag! == (int)Math.Round((_settings?.BackgroundOpacity ?? 1) * 100);
            };
            menu.Items.Add(transparency);
            menu.Items.Add("설정 파일 열기", null, (_, _) => Process.Start(new ProcessStartInfo { FileName = AppSettings.SettingsFilePath, UseShellExecute = true }));
            menu.Items.Add("설정 초기화", null, (_, _) => { var d = new AppSettings(); d.Save(); _settings = d; _form?.ApplySettings(d); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("종료", null, (_, _) => Application.Exit());

            _tray = new NotifyIcon { Icon = AppIcon.Create(), ContextMenuStrip = menu, Text = "한/영·Caps·한자 표시기", Visible = true };
        }

        private static void PickBackgroundColor()
        {
            if (_settings == null) return;
            using var dlg = new ColorDialog { Color = _settings.GetBackColor(), FullOpen = true };
            if (dlg.ShowDialog() != DialogResult.OK) return;

            _settings.BackgroundColor = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            _settings.Save();
            _form?.ApplySettings(_settings);
            _form?.ShowStatus("한글", Color.FromArgb(56, 160, 255));
        }

        private static void SetBackgroundOpacity(int percent)
        {
            if (_settings == null) return;
            _settings.BackgroundOpacity = percent / 100.0;
            _settings.Save();
            _form?.ApplySettings(_settings);
            _form?.ShowStatus("한글", Color.FromArgb(56, 160, 255));
        }

        private static IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using var p = Process.GetCurrentProcess();
            return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(p.MainModule?.ModuleName ?? ""), 0);
        }

        private static void Rehook()
        {
            // 새 훅을 먼저 건 뒤 이전 훅을 해제해 빈틈을 없앰
            IntPtr fresh = SetHook(Proc);
            if (fresh == IntPtr.Zero) return;
            IntPtr old = _hookId;
            _hookId = fresh;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vk = Marshal.ReadInt32(lParam);
                if (vk == VK_HANGUL)
                {
                    // 전환이 늦게 반영되는 앱이 있어 한 번 더 읽음
                    Delay(60, ShowCurrentImeState);
                    Delay(200, ShowCurrentImeState);
                }
                else if (vk == VK_CAPITAL)
                {
                    Delay(25, () =>
                    {
                        bool on = (GetKeyState(VK_CAPITAL) & 1) != 0;
                        _form?.ShowStatus(on ? "CAPS ON" : "CAPS OFF", on ? Color.FromArgb(80, 210, 140) : Color.FromArgb(150, 155, 165));
                    });
                }
                else if (vk == VK_HANJA)
                {
                    Delay(25, () => _form?.ShowStatus("한자", Color.FromArgb(185, 120, 255)));
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static void Delay(int ms, Action act)
        {
            var t = new System.Windows.Forms.Timer { Interval = ms };
            t.Tick += (_, _) => { t.Stop(); t.Dispose(); act(); };
            t.Start();
        }

        // 기억하거나 추측하지 않고 지금 읽은 값만 표시. 조회가 안 되면 표시하지 않음
        private static void ShowCurrentImeState()
        {
            bool? kr = TryGetKoreanImeActive(GetForegroundImeWindow());
            if (kr == null) return;
            _form?.ShowStatus(kr.Value ? "한글" : "ENG", kr.Value ? Color.FromArgb(56, 160, 255) : Color.FromArgb(255, 165, 50));
        }

        private static IntPtr GetForegroundImeWindow()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return IntPtr.Zero;

            uint tid = GetWindowThreadProcessId(fg, IntPtr.Zero);
            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            IntPtr target = (GetGUIThreadInfo(tid, ref info) && info.hwndFocus != IntPtr.Zero) ? info.hwndFocus : fg;
            return ImmGetDefaultIMEWnd(target);
        }

        // 조회에 실패하면 null
        private static bool? TryGetKoreanImeActive(IntPtr ime)
        {
            if (ime == IntPtr.Zero) return null;

            IntPtr? openStatus = QueryIme(ime, IMC_GETOPENSTATUS);
            if (openStatus == null) return null;
            if (openStatus == IntPtr.Zero) return false;

            IntPtr? convMode = QueryIme(ime, IMC_GETCONVERSIONMODE);
            if (convMode == null) return null;
            return (convMode.Value.ToInt64() & IME_CMODE_NATIVE) != 0;
        }

        private static IntPtr? QueryIme(IntPtr ime, int command)
        {
            IntPtr sent = SendMessageTimeout(ime, WM_IME_CONTROL, (IntPtr)command, IntPtr.Zero, SMTO_ABORTIFHUNG, ImeQueryTimeoutMs, out IntPtr result);
            return sent == IntPtr.Zero ? null : result;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public Rectangle rcCaret; }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [DllImport("imm32.dll")] private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    }
}