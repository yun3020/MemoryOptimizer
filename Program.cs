using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MemoryOptimizer
{
    internal static class Program
    {
        // ---------- 结构体 ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege;
        }

        // ---------- P/Invoke ----------
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("ntdll.dll", SetLastError = true)]
        private static extern int NtSetSystemInformation(
            int SystemInformationClass,
            ref int SystemInformation,
            int SystemInformationLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(
            IntPtr ProcessHandle,
            uint DesiredAccess,
            out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(
            string lpSystemName,
            string lpName,
            out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr TokenHandle,
            bool DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState,
            int BufferLength,
            IntPtr PreviousState,
            IntPtr ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(
            uint dwDesiredAccess,
            bool bInheritHandle,
            int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(
            IntPtr hProcess,
            IntPtr dwMinimumWorkingSetSize,
            IntPtr dwMaximumWorkingSetSize);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        // ---------- 常量 ----------
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_SET_QUOTA = 0x0100;

        private const int SystemMemoryListInformation = 80;
        private const int MemoryEmptyWorkingSets = 2;
        private const int MemoryFlushModifiedList = 3;
        private const int MemoryPurgeStandbyList = 4;

        [STAThread]
        private static void Main(string[] args)
        {
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--memory", StringComparison.OrdinalIgnoreCase))
                {
                    RunSilent();
                    return;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        private static void RunSilent()
        {
            OptimizeResult result = DoOptimize();
            string line = string.Format(
                "{0} | 模式: {1} | 可用内存: {2} -> {3}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                result.Method,
                FormatBytes(result.Before),
                FormatBytes(result.After));

            try
            {
                string logPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "MemoryOptimize.log");
                System.IO.File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // 写日志失败不影响静默优化本身
            }
        }

        internal static OptimizeResult DoOptimize()
        {
            ulong before = GetAvailablePhys();
            bool admin = EnablePrivilege("SeProfileSingleProcessPrivilege");

            if (admin)
            {
                // 管理员模式：清空所有进程工作集、刷新已修改列表、清空待机内存
                EnablePrivilege("SeIncreaseQuotaPrivilege");

                int command = MemoryEmptyWorkingSets;
                NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));

                command = MemoryFlushModifiedList;
                NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));

                command = MemoryPurgeStandbyList;
                NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
            }
            else
            {
                // 非管理员模式：仅清理当前用户可访问进程的工作集
                foreach (Process process in Process.GetProcesses())
                {
                    TrimWorkingSet(process.Id);
                }
            }

            ulong after = GetAvailablePhys();
            return new OptimizeResult
            {
                Before = before,
                After = after,
                Method = admin
                    ? "管理员模式：清空工作集 + 刷新已修改列表 + 清除待机内存"
                    : "普通模式：清理本用户进程工作集（如需更彻底请以管理员身份运行）"
            };
        }

        private static void TrimWorkingSet(int processId)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(
                    PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA,
                    false,
                    processId);
                if (handle != IntPtr.Zero)
                {
                    IntPtr minusOne = new IntPtr(-1);
                    SetProcessWorkingSetSize(handle, minusOne, minusOne);
                }
            }
            catch
            {
                // 无权限或进程已退出时忽略
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }
        }

        private static bool EnablePrivilege(string privilegeName)
        {
            IntPtr token;
            if (!OpenProcessToken(
                GetCurrentProcess(),
                TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES,
                out token))
            {
                return false;
            }

            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid))
                {
                    return false;
                }

                TOKEN_PRIVILEGES newState = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privilege = new LUID_AND_ATTRIBUTES
                    {
                        Luid = luid,
                        Attributes = SE_PRIVILEGE_ENABLED
                    }
                };

                bool ok = AdjustTokenPrivileges(
                    token,
                    false,
                    ref newState,
                    0,
                    IntPtr.Zero,
                    IntPtr.Zero);

                // AdjustTokenPrivileges 可能返回 true 但特权未真正生效
                return ok && Marshal.GetLastWin32Error() == 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }

        internal static void GetMemoryStatus(
            out ulong total,
            out ulong available,
            out ulong used)
        {
            MEMORYSTATUSEX status = new MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX))
            };
            GlobalMemoryStatusEx(ref status);
            total = status.ullTotalPhys;
            available = status.ullAvailPhys;
            used = total > available ? total - available : 0;
        }

        internal static ulong GetAvailablePhys()
        {
            ulong total;
            ulong available;
            ulong used;
            GetMemoryStatus(out total, out available, out used);
            return available;
        }

        internal static string FormatBytes(ulong bytes)
        {
            return string.Format("{0:0.00} GB", bytes / 1024.0 / 1024.0 / 1024.0);
        }
    }

    internal struct OptimizeResult
    {
        public ulong Before;
        public ulong After;
        public string Method;
    }

    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(245, 246, 248);
        public static readonly Color Panel = Color.White;
        public static readonly Color Border = Color.FromArgb(226, 229, 234);
        public static readonly Color TextPrimary = Color.FromArgb(47, 53, 66);
        public static readonly Color TextSecondary = Color.FromArgb(138, 144, 154);
        public static readonly Color Accent = Color.FromArgb(74, 144, 217);
        public static readonly Color AccentHover = Color.FromArgb(95, 160, 228);
        public static readonly Color AccentDown = Color.FromArgb(58, 122, 196);
        public static readonly Color BarTrack = Color.FromArgb(231, 234, 239);
        public static readonly Color BarFill = Color.FromArgb(74, 144, 217);
    }

    internal static class Gfx
    {
        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            float d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            radius = d / 2F;

            GraphicsPath path = new GraphicsPath();
            if (radius <= 0)
            {
                path.AddRectangle(rect);
                path.CloseFigure();
                return path;
            }

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class MemoryBar : Control
    {
        private double _percent;

        public MemoryBar()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            Height = 10;
        }

        public void SetMemory(ulong total, ulong used)
        {
            _percent = total > 0 ? (double)used / total : 0;
            _percent = Math.Max(0, Math.Min(1, _percent));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF rect = new RectangleF(0.5F, 0.5F, Width - 1F, Height - 1F);
            float radius = Height / 2F;

            using (GraphicsPath track = Gfx.RoundedRect(rect, radius))
            using (SolidBrush trackBrush = new SolidBrush(Theme.BarTrack))
                g.FillPath(trackBrush, track);

            int fillWidth = (int)Math.Round((Width - 2) * _percent);
            if (fillWidth > 1)
            {
                RectangleF fillRect = new RectangleF(1, 1, fillWidth, Height - 2);
                using (GraphicsPath fillPath = Gfx.RoundedRect(fillRect, radius))
                using (SolidBrush fillBrush = new SolidBrush(Theme.BarFill))
                    g.FillPath(fillBrush, fillPath);
            }
        }
    }

    internal sealed class ModernButton : Control
    {
        private bool _hover;
        private bool _down;

        public ModernButton()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Regular);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _down = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _down = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color fill;
            if (!Enabled)
            {
                fill = Color.FromArgb(196, 201, 208);
            }
            else if (_down)
            {
                fill = Theme.AccentDown;
            }
            else if (_hover)
            {
                fill = Theme.AccentHover;
            }
            else
            {
                fill = Theme.Accent;
            }

            RectangleF rect = new RectangleF(0.5F, 0.5F, Width - 1F, Height - 1F);
            using (GraphicsPath path = Gfx.RoundedRect(rect, 5))
            using (SolidBrush brush = new SolidBrush(fill))
                g.FillPath(brush, path);

            Color textColor = Enabled ? Color.White : Color.FromArgb(250, 250, 250);
            TextRenderer.DrawText(
                g, Text, Font, ClientRectangle, textColor,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding);
        }
    }

    internal sealed class ThresholdMonitor
    {
        internal void ResetThreshold() { triggered = false; }
        private bool triggered;
        private const int CooldownMinutes = 10;
        private static readonly TimeSpan Duration = TimeSpan.FromMinutes(CooldownMinutes);
        private TimeSpan Remaining
        {
            get { return cooldown.IsRunning ? Duration - cooldown.Elapsed : TimeSpan.Zero; }
        }

        public string Status(bool enabled)
        {
            if (!enabled) return "任一达标即优化一次，回落后可再次触发，冷却 " + CooldownMinutes + " 分钟";
            int seconds = (int)Math.Ceiling(Remaining.TotalSeconds);
            if (seconds > 0)
                return string.Format("冷却剩余 {0:00}:{1:00}  ·  {2}", seconds / 60, seconds % 60,
                    triggered ? "等待两项均回落" : "冷却结束后按当前占用判断");
            return triggered ? "已触发  ·  等待两项均回落后重新监测" : "监测中  ·  任一项达标即优化一次";
        }
        private readonly Stopwatch cooldown = new Stopwatch();

        public void RecordCleanup()
        {
            cooldown.Restart();
        }

        public bool Check(ulong used, ulong total, decimal gb, decimal percent)
        {
            if (total == 0 || used > total) return false;
            bool high = used >= gb * 1073741824m || used * 100m >= total * percent;
            if (!high)
            {
                triggered = false;
                return false;
            }
            if (triggered || Remaining > TimeSpan.Zero)
                return false;
            triggered = true;
            return true;
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly MemoryBar _memoryBar;
        private readonly Label _memoryDetailLabel;
        private readonly Label _resultLabel;
        private readonly ModernButton _optimizeButton;
        private readonly CheckBox _autoCheck;
        private readonly NumericUpDown _intervalInput;
        private readonly Label _statusLabel;
        private readonly Timer _autoTimer;
        private readonly Timer _memoryTimer;

        private readonly Label _thresholdHint = new Label
        {
            TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.TextSecondary,
            Font = new Font("Microsoft YaHei UI", 9F),
            Location = new Point(10, 187), Size = new Size(400, 24)
        };
        private readonly ThresholdMonitor _monitor = new ThresholdMonitor();
        private readonly CheckBox _threshold = new CheckBox();
        private readonly NumericUpDown _gb = new NumericUpDown();
        private readonly NumericUpDown _percent = new NumericUpDown();

        public MainForm()
        {
            Text = "内存优化器";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(420, 298);
            BackColor = Theme.Background;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Microsoft YaHei UI", 10F);

            _memoryBar = new MemoryBar
            {
                Location = new Point(24, 22),
                Size = new Size(372, 10),
                BackColor = Theme.Background
            };

            _memoryDetailLabel = new Label
            {
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(24, 38),
                Size = new Size(372, 22),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.Background
            };

            _optimizeButton = new ModernButton
            {
                Text = "内存优化",
                Location = new Point(110, 72),
                Size = new Size(200, 40)
            };
            _optimizeButton.Click += OnOptimizeClick;

            _autoCheck = new CheckBox
            {
                Text = "定时优化：每",
                AutoSize = false,
                Location = new Point(0, 124),
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.Background
            };
            _autoCheck.CheckedChanged += OnAutoCheckedChanged;

            _intervalInput = new NumericUpDown
            {
                Size = new Size(60, 26),
                Minimum = 1,
                Maximum = 1440,
                Value = 30,
                BackColor = Color.White,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle
            };
            _intervalInput.ValueChanged += OnIntervalChanged;

            int minutesWidth = TextRenderer.MeasureText("分钟", Font).Width;
            Label minutesLabel = new Label
            {
                Text = "分钟",
                AutoSize = false,
                Size = new Size(minutesWidth, 24),
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.Background
            };

            int checkWidth = TextRenderer.MeasureText(_autoCheck.Text, _autoCheck.Font).Width + 24;
            _autoCheck.Size = new Size(checkWidth, 24);
            int groupWidth = checkWidth + 8 + _intervalInput.Width + 8 + minutesWidth;
            int startX = (ClientSize.Width - groupWidth) / 2;
            _autoCheck.Location = new Point(startX, 124);
            _intervalInput.Location = new Point(_autoCheck.Right + 8, 121);
            minutesLabel.Location = new Point(_intervalInput.Right + 8, 124);

            _threshold.Text = "占用达到";
            _threshold.AutoSize = true;
            _threshold.Location = new Point(47, 159);
            _gb.SetBounds(142, 156, 70, 26);
            _gb.Maximum = 65536;
            _gb.Minimum = 0.1m;
            _gb.DecimalPlaces = 1;
            _gb.Increment = 0.5m;
            _gb.Value = 14;
            _percent.SetBounds(272, 156, 60, 26);
            _percent.Minimum = 1;
            _percent.Maximum = 100;
            _percent.Value = 90;
            _threshold.CheckedChanged += delegate
            {
                _monitor.ResetThreshold();
                _thresholdHint.Text = _monitor.Status(_threshold.Checked);
                _gb.Enabled = _percent.Enabled = !_threshold.Checked;
            };
            Controls.AddRange(new Control[] {
                _threshold, _gb, _percent,
                new Label { Text = "GB 或", AutoSize = true, Location = new Point(218, 159) },
                new Label { Text = "%", AutoSize = true, Location = new Point(338, 159) },
                _thresholdHint
            });

            _statusLabel = new Label
            {
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(24, 218),
                Size = new Size(372, 20),
                Font = new Font("Microsoft YaHei UI", 9F),
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.Background,
                Text = "定时优化未开启"
            };

            _resultLabel = new Label
            {
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(24, 242),
                Size = new Size(372, 46),
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.Background,
                Text = "点击按钮即可释放内存。\n以管理员身份运行效果更好。"
            };

            _autoTimer = new Timer();
            _autoTimer.Tick += OnAutoTick;

            _memoryTimer = new Timer { Interval = 1000 };
            _memoryTimer.Tick += OnMemoryTimerTick;

            Controls.Add(_memoryBar);
            Controls.Add(_memoryDetailLabel);
            Controls.Add(_optimizeButton);
            Controls.Add(_autoCheck);
            Controls.Add(_intervalInput);
            Controls.Add(minutesLabel);
            Controls.Add(_statusLabel);
            Controls.Add(_resultLabel);

            RefreshMemoryDisplay();
            _memoryTimer.Start();
        }

        private void OnMemoryTimerTick(object sender, EventArgs e)
        {
            RefreshMemoryDisplay(true);
        }

        private void RefreshMemoryDisplay(bool checkThreshold = false)
        {
            ulong total;
            ulong available;
            ulong used;
            Program.GetMemoryStatus(out total, out available, out used);
            _memoryBar.SetMemory(total, used);

            double percent = total > 0 ? (double)used / total * 100 : 0;
            _memoryDetailLabel.Text = string.Format(
                "已用 {0} / 共 {1}  ·  可用 {2}  ·  {3:0.0}%",
                Program.FormatBytes(used),
                Program.FormatBytes(total),
                Program.FormatBytes(available),
                percent);
            _thresholdHint.Text = _threshold.Checked && (total == 0 || used > total)
                ? "暂时无法读取内存，正在重试" : _monitor.Status(_threshold.Checked);
            if (checkThreshold && _threshold.Checked &&
                _monitor.Check(used, total, _gb.Value, _percent.Value))
                RunOptimize("占用达标");
        }

        private void OnAutoCheckedChanged(object sender, EventArgs e)
        {
            if (_autoCheck.Checked)
            {
                _intervalInput.Enabled = false;
                ApplyAutoInterval();
                _autoTimer.Start();
                _statusLabel.Text = string.Format(
                    "定时优化已开启，每 {0} 分钟运行一次",
                    (int)_intervalInput.Value);
            }
            else
            {
                _autoTimer.Stop();
                _intervalInput.Enabled = true;
                _statusLabel.Text = "定时优化未开启";
            }
        }

        private void OnIntervalChanged(object sender, EventArgs e)
        {
            if (_autoCheck.Checked)
            {
                ApplyAutoInterval();
                _statusLabel.Text = string.Format(
                    "定时优化已开启，每 {0} 分钟运行一次",
                    (int)_intervalInput.Value);
            }
        }

        private void ApplyAutoInterval()
        {
            _autoTimer.Interval = (int)_intervalInput.Value * 60 * 1000;
        }

        private void OnAutoTick(object sender, EventArgs e)
        {
            RunOptimize("上次定时优化");
        }

        private void OnOptimizeClick(object sender, EventArgs e)
        {
            RunOptimize("手动优化");
        }

        private void RunOptimize(string source)
        {
            _optimizeButton.Enabled = false;
            _resultLabel.Text = "正在优化，请稍候…";
            _resultLabel.Refresh();

            OptimizeResult result = Program.DoOptimize();
            _monitor.RecordCleanup();
            if (source == "占用达标" && _autoTimer.Enabled)
            {
                _autoTimer.Stop();
                _autoTimer.Start();
            }

            RefreshMemoryDisplay();
            _resultLabel.Text = string.Format(
                "{0}（{1}）\n可用内存：{2} -> {3}",
                result.Method,
                source,
                Program.FormatBytes(result.Before),
                Program.FormatBytes(result.After));
            _statusLabel.Text = string.Format("上次运行：{0}", DateTime.Now.ToString("HH:mm:ss"));
            _optimizeButton.Enabled = true;
        }
    }
}
