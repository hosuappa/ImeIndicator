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
        private static long _lastHookTick;
        private static long _lastHangulTick;
        private static string _lastSrc = "";
        private static bool _hangulWasDown;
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

            DisableThrottling();
            _settings = AppSettings.LoadOrCreateDefault();
            _form = new OverlayForm(_settings);
            _ = _form.Handle;

            SetupWatcher();
            SetupTray();
            _hookId = SetHook(Proc);
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "ime-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} START hook={(_hookId == IntPtr.Zero ? "FAILED" : "ok")} uptime={TimeSpan.FromMilliseconds(Environment.TickCount64):hh\\:mm\\:ss}\n"); } catch { }

            // Windows가 시간 초과 등으로 훅을 조용히 해제할 수 있어 주기적으로, 그리고 절전 복귀·잠금 해제 때 다시 건다
            var rehookTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
            rehookTimer.Tick += (_, _) => Rehook();
            rehookTimer.Start();
            StartBackgroundThreads();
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
            var position = new ToolStripMenuItem("표시 위치");
            foreach (var (label, mode, offset) in new[]
            {
                ("정중앙", IndicatorPositionMode.Center, 0),
                ("살짝 위", IndicatorPositionMode.Center, 15),
                ("더 위", IndicatorPositionMode.Center, 30),
                ("화면 상단", IndicatorPositionMode.TopCenter, 0),
                ("화면 하단", IndicatorPositionMode.BottomCenter, 0),
            })
            {
                var item = new ToolStripMenuItem(label) { Tag = (mode, offset) };
                item.Click += (_, _) => SetPosition(mode, offset);
                position.DropDownItems.Add(item);
            }
            position.DropDownOpening += (_, _) =>
            {
                foreach (ToolStripMenuItem item in position.DropDownItems)
                {
                    var (mode, offset) = ((IndicatorPositionMode, int))item.Tag!;
                    item.Checked = _settings != null && _settings.PositionMode == mode
                        && (mode != IndicatorPositionMode.Center || _settings.VerticalOffsetPercent == offset);
                }
            };
            menu.Items.Add(position);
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

        private static void SetPosition(IndicatorPositionMode mode, int offsetPercent)
        {
            if (_settings == null) return;
            _settings.PositionMode = mode;
            if (mode == IndicatorPositionMode.Center) _settings.VerticalOffsetPercent = offsetPercent;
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
            if (fresh == IntPtr.Zero) { try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "ime-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} REHOOK FAILED err={Marshal.GetLastWin32Error()}\n"); } catch { } return; }
            IntPtr old = _hookId;
            _hookId = fresh;
            if (old != IntPtr.Zero) UnhookWindowsHookEx(old);
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            _lastHookTick = Environment.TickCount64;
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vk = Marshal.ReadInt32(lParam);
                if (vk == VK_HANGUL) OnHangulKey("hook");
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

        private static void OnHangulKey(string src)
        {
            // 훅과 폴링이 같은 키 입력을 중복 처리하지 않도록 거름
            long now = Environment.TickCount64;
            if (now - _lastHangulTick < 150) { Log($"KEY dup src={src}"); return; }
            _lastHangulTick = now;
            Log($"KEY src={src} hookAge={now - _lastHookTick}ms");
            _lastSrc = src;
            // 전환이 늦게 반영되는 앱이 있어 한 번 더 읽음
            Delay(60, ShowCurrentImeState);
            Delay(200, ShowCurrentImeState);
        }

        // 훅이 조용히 사라져도 동작하도록, 키 상태를 직접 읽는 보조 감지
        private static void DisableThrottling()
        {
            try
            {
                // Windows 11 효율 모드(EcoQoS)/타이머 억제 해제: 창 없는 트레이 앱은 부팅 직후 억제되어 키 감지가 멈출 수 있음
                var st = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = 1 | 4, StateMask = 0 };
                bool ok = SetProcessInformation(Process.GetCurrentProcess().Handle, 4, ref st, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
                SetPriorityClass(Process.GetCurrentProcess().Handle, 0x00008000); // ABOVE_NORMAL
                Log($"throttling off ok={ok}");
            }
            catch (Exception e) { Log("throttling off failed: " + e.Message); }
        }

        private static void StartBackgroundThreads()
        {
            // 키 상태 폴링: UI 스레드와 무관하게 돌고, 감지되면 UI 스레드로 넘김
            new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        bool down = (GetAsyncKeyState(VK_HANGUL) & 0x8000) != 0;
                        if (down && !_hangulWasDown) { try { _form?.BeginInvoke(() => OnHangulKey("poll")); } catch { } }
                        _hangulWasDown = down;
                    }
                    catch { }
                    Thread.Sleep(15);
                }
            }) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "HangulPoll" }.Start();

            // UI 스레드가 멈추면 기록 (원인 추적용)
            new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(5000);
                    long sent = Environment.TickCount64; long done = 0;
                    try { _form?.BeginInvoke(() => done = Environment.TickCount64); } catch { }
                    Thread.Sleep(2000);
                    if (done == 0) Log($"UI THREAD STALLED >2s (hookAge={Environment.TickCount64 - _lastHookTick}ms)");
                }
            }) { IsBackground = true, Name = "UiWatchdog" }.Start();
        }

        [StructLayout(LayoutKind.Sequential)] private struct PROCESS_POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessInformation(IntPtr hProcess, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int size);
        [DllImport("kernel32.dll")] private static extern bool SetPriorityClass(IntPtr hProcess, uint cls);

        internal static void Log(string msg)
        {
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "ime-debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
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
            IntPtr ime = GetForegroundImeWindow();
            bool? kr = TryGetKoreanImeActive(ime);
            LogDiag(ime, kr);
            if (kr == null) { Log("IME query null -> nothing shown"); return; }
            _form?.ShowStatus(kr.Value ? "한글" : "ENG", kr.Value ? Color.FromArgb(56, 160, 255) : Color.FromArgb(255, 165, 50));
        }

        // 진단용: 한/영 키를 누를 때마다 조회 결과를 기록 (ime-debug.log, 1MB 넘으면 초기화)
        private static void LogDiag(IntPtr ime, bool? kr)
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "ime-debug.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
                IntPtr fg = GetForegroundWindow();
                GetWindowThreadProcessId(fg, out uint pid);
                string proc = "?";
                try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                var cls = new System.Text.StringBuilder(128);
                GetClassName(fg, cls, cls.Capacity);
                IntPtr? open = ime == IntPtr.Zero ? null : QueryIme(ime, IMC_GETOPENSTATUS);
                int err1 = Marshal.GetLastWin32Error();
                IntPtr? conv = ime == IntPtr.Zero ? null : QueryIme(ime, IMC_GETCONVERSIONMODE);
                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} proc={proc} cls={cls} ime=0x{ime.ToInt64():X} open={open?.ToString() ?? "null"} conv={conv?.ToString() ?? "null"} err={err1} src={_lastSrc} result={(kr == null ? "null" : kr.Value ? "KR" : "ENG")} hookAge={(Environment.TickCount64 - _lastHookTick)}ms\n");
            }
            catch { }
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
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr lpdwProcessId);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [DllImport("imm32.dll")] private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    }
}