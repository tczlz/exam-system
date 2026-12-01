using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace ExamSystem.ServerManager
{
    internal static class Program
    {
        private static System.Threading.Mutex _mutex;

        [STAThread]
        private static void Main()
        {
            bool created;
            _mutex = new System.Threading.Mutex(true, "Global\\ExamSystem.ServerManager", out created);
            if (!created)
            {
                MessageBox.Show("服务器管理窗口已经打开，请在任务栏中切换。", "考试系统服务器",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    internal sealed class MainForm : Form
    {
        private const string ServerProcessName = "ExamSystem.Server";

        private readonly string _appDir;
        private readonly string _serverExe;
        private readonly string _configPath;
        private readonly string _outLog;
        private readonly string _errLog;
        private readonly Timer _timer;

        private readonly Label _dot;
        private readonly Label _status;
        private readonly Label _statusDetail;
        private readonly Label _address;
        private readonly Label _meta;
        private readonly Label _check;
        private readonly Button _btnStart;
        private readonly Button _btnStop;

        private Process _cmdProcess;
        private bool _starting;
        private DateTime _startDeadline;
        private DateTime? _runningSince;
        private int _port = 8080;
        private string _serverIp = "";

        public MainForm()
        {
            _appDir = AppDomain.CurrentDomain.BaseDirectory;
            _serverExe = Path.Combine(_appDir, "ExamSystem.Server.exe");
            _configPath = Path.Combine(_appDir, "config.json");
            _outLog = Path.Combine(_appDir, "server.out.log");
            _errLog = Path.Combine(_appDir, "server.err.log");
            LoadSettings();

            Text = "考试系统服务器";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            ClientSize = new Size(560, 400);
            BackColor = Color.FromArgb(244, 247, 251);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
            AutoScaleMode = AutoScaleMode.Dpi;

            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 82,
                BackColor = Color.White,
                Padding = new Padding(18, 14, 18, 10)
            };
            Controls.Add(header);

            var iconBox = new PictureBox
            {
                Location = new Point(18, 16),
                Size = new Size(48, 48),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent
            };
            try
            {
                using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"))
                {
                    if (stream != null)
                    {
                        using (var appIcon = new Icon(stream, 64, 64))
                            iconBox.Image = appIcon.ToBitmap();
                    }
                }
            }
            catch { }
            if (iconBox.Image == null)
            {
                try
                {
                    var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (appIcon != null) iconBox.Image = appIcon.ToBitmap();
                }
                catch { }
            }
            header.Controls.Add(iconBox);

            var title = new Label
            {
                Text = "考试系统服务器",
                Location = new Point(80, 16),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold, GraphicsUnit.Point, 134),
                ForeColor = Color.FromArgb(28, 45, 66)
            };
            header.Controls.Add(title);

            var subtitle = new Label
            {
                Text = "启动、停止服务并查看运行状态",
                Location = new Point(82, 50),
                AutoSize = true,
                ForeColor = Color.FromArgb(118, 132, 148)
            };
            header.Controls.Add(subtitle);

            var card = new Panel
            {
                Location = new Point(20, 98),
                Size = new Size(520, 156),
                BackColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            Controls.Add(card);

            _dot = new Label
            {
                Text = "●",
                Location = new Point(16, 14),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Regular, GraphicsUnit.Point, 134),
                ForeColor = Color.FromArgb(144, 156, 170)
            };
            card.Controls.Add(_dot);

            _status = new Label
            {
                Text = "未启动",
                Location = new Point(46, 12),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Bold, GraphicsUnit.Point, 134),
                ForeColor = Color.FromArgb(28, 45, 66)
            };
            card.Controls.Add(_status);

            _statusDetail = new Label
            {
                Text = "点击下方“启动服务器”开始运行。",
                Location = new Point(48, 46),
                Size = new Size(452, 24),
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(108, 123, 140)
            };
            card.Controls.Add(_statusDetail);

            var line = new Panel
            {
                Location = new Point(16, 78),
                Size = new Size(486, 1),
                BackColor = Color.FromArgb(233, 238, 245)
            };
            card.Controls.Add(line);

            _address = new Label
            {
                Text = "",
                Location = new Point(18, 92),
                Size = new Size(480, 24),
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(46, 63, 83)
            };
            card.Controls.Add(_address);

            _meta = new Label
            {
                Text = "进程：—    运行时长：—",
                Location = new Point(18, 120),
                Size = new Size(360, 22),
                ForeColor = Color.FromArgb(118, 132, 148)
            };
            card.Controls.Add(_meta);

            _check = new Label
            {
                Text = "最近检查：—",
                Location = new Point(380, 120),
                Size = new Size(120, 22),
                TextAlign = ContentAlignment.TopRight,
                ForeColor = Color.FromArgb(148, 160, 174)
            };
            card.Controls.Add(_check);

            _btnStart = new Button
            {
                Text = "启动服务器",
                Location = new Point(20, 274),
                Size = new Size(156, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 150, 86),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point, 134),
                Cursor = Cursors.Hand
            };
            _btnStart.FlatAppearance.BorderSize = 0;
            _btnStart.UseVisualStyleBackColor = false;
            _btnStart.Click += (s, e) => StartServer();
            Controls.Add(_btnStart);

            _btnStop = new Button
            {
                Text = "停止服务器",
                Location = new Point(188, 274),
                Size = new Size(156, 42),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(196, 62, 62),
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point, 134),
                Cursor = Cursors.Hand
            };
            _btnStop.FlatAppearance.BorderSize = 1;
            _btnStop.FlatAppearance.BorderColor = Color.FromArgb(214, 105, 105);
            _btnStop.UseVisualStyleBackColor = false;
            _btnStop.Click += (s, e) => StopServer();
            Controls.Add(_btnStop);

            var footer = new Label
            {
                Text = "关闭窗口不会停止服务器。日志：server.out.log / server.err.log",
                Location = new Point(22, 334),
                Size = new Size(516, 24),
                ForeColor = Color.FromArgb(132, 145, 160)
            };
            Controls.Add(footer);

            var version = new Label
            {
                Text = "版本号：β 1.0.0",
                Location = new Point(404, 362),
                Size = new Size(136, 20),
                TextAlign = ContentAlignment.TopRight,
                ForeColor = Color.FromArgb(160, 172, 184)
            };
            Controls.Add(version);

            _address.Text = BuildAddressText();
            SetButtonState(false, false);

            _timer = new Timer { Interval = 1000 };
            _timer.Tick += (s, e) => RefreshStatus();
            Shown += (s, e) =>
            {
                RefreshStatus();
                _timer.Start();
            };
            FormClosing += (s, e) => _timer.Stop();
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_configPath)) return;
                var text = File.ReadAllText(_configPath);
                var portMatch = Regex.Match(text, "\"Port\"\\s*:\\s*(\\d+)");
                if (portMatch.Success)
                {
                    int port;
                    if (int.TryParse(portMatch.Groups[1].Value, out port) && port > 0 && port <= 65535)
                        _port = port;
                }
                var ipMatch = Regex.Match(text, "\"ServerIp\"\\s*:\\s*\"([^\"]*)\"");
                if (ipMatch.Success) _serverIp = ipMatch.Groups[1].Value.Trim();
            }
            catch { }
            if (string.IsNullOrEmpty(_serverIp)) _serverIp = GetLocalIPv4();
        }

        private static string GetLocalIPv4()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(addr.Address))
                            return addr.Address.ToString();
                    }
                }
            }
            catch { }
            return "localhost";
        }

        private string BuildAddressText()
        {
            return "教师端：http://" + (_serverIp == "localhost" ? "localhost" : _serverIp) + ":" + _port + "/";
        }

        private Process FindServerProcess()
        {
            foreach (var p in Process.GetProcessesByName(ServerProcessName))
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(p.MainModule.FileName), Path.GetFullPath(_serverExe),
                        StringComparison.OrdinalIgnoreCase))
                        return p;
                }
                catch { }
                p.Dispose();
            }
            return null;
        }

        private bool IsPortListening()
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                    .Any(ep => ep.Port == _port);
            }
            catch { return false; }
        }

        private bool CheckHealth()
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + _port + "/");
                req.Proxy = null;
                req.Method = "GET";
                req.Timeout = 1200;
                req.ReadWriteTimeout = 1200;
                req.KeepAlive = false;
                req.UserAgent = "ExamSystem.ServerManager";
                using (var resp = (HttpWebResponse)req.GetResponse())
                    return (int)resp.StatusCode == 200;
            }
            catch { return false; }
        }

        private void RefreshStatus()
        {
            if (IsDisposed) return;
            Process server = null;
            try
            {
                server = FindServerProcess();
                bool portListening = false;
                int pid = 0;
                DateTime? started = null;
                if (server != null)
                {
                    try { pid = server.Id; } catch { }
                    try { started = server.StartTime; } catch { }
                }
                else
                {
                    portListening = IsPortListening();
                }

                if (server != null)
                {
                    bool healthy = CheckHealth();
                    if (healthy)
                    {
                        _starting = false;
                        if (_runningSince == null) _runningSince = started ?? DateTime.Now;
                        SetRunning(pid);
                    }
                    else if (_starting && DateTime.Now < _startDeadline)
                    {
                        SetStarting("正在启动，等待服务响应…");
                    }
                    else
                    {
                        _starting = false;
                        SetError("运行异常", "进程在运行，但教师端无法访问。请查看 server.err.log。");
                    }
                    SetButtonState(false, true);
                }
                else
                {
                    _runningSince = null;
                    if (_starting && DateTime.Now < _startDeadline)
                    {
                        if (_cmdProcess != null && _cmdProcess.HasExited)
                        {
                            _starting = false;
                            SetError("启动失败", "服务进程未能启动，请查看 server.err.log。");
                        }
                        else
                        {
                            SetStarting("正在启动，等待服务进程就绪…");
                        }
                    }
                    else if (_starting)
                    {
                        _starting = false;
                        SetError("启动失败", "启动超时。请查看 server.err.log。");
                    }
                    else if (portListening)
                    {
                        SetError("端口被占用", "端口 " + _port + " 已被其他程序占用，服务器无法启动。");
                    }
                    else
                    {
                        SetStopped();
                    }
                    SetButtonState(!_starting && !portListening, false);
                }
            }
            finally
            {
                if (server != null) server.Dispose();
                _check.Text = "最近检查：" + DateTime.Now.ToString("HH:mm:ss");
            }
        }

        private void SetRunning(int pid)
        {
            SetStatus("运行中", Color.FromArgb(30, 150, 85), "服务已启动，教师端可以正常访问。");
            _address.Text = BuildAddressText();
            var uptime = _runningSince == null ? "" : FormatUptime(DateTime.Now - _runningSince.Value);
            _meta.Text = "进程：" + pid + "    运行时长：" + uptime;
        }

        private void SetStarting(string detail)
        {
            SetStatus("正在启动…", Color.FromArgb(214, 145, 32), detail);
            _address.Text = BuildAddressText();
            _meta.Text = "进程：—    运行时长：—";
        }

        private void SetStopped()
        {
            SetStatus("未启动", Color.FromArgb(144, 156, 170), "点击下方“启动服务器”开始运行。");
            _address.Text = BuildAddressText();
            _meta.Text = "进程：—    运行时长：—";
        }

        private void SetError(string title, string detail)
        {
            SetStatus(title, Color.FromArgb(205, 58, 58), detail);
            _address.Text = BuildAddressText();
            _meta.Text = "进程：—    运行时长：—";
        }

        private void SetStatus(string text, Color color, string detail)
        {
            _status.Text = text;
            _status.ForeColor = color;
            _dot.ForeColor = color;
            _statusDetail.Text = detail;
        }

        private static string FormatUptime(TimeSpan span)
        {
            if (span.TotalHours >= 1)
                return ((int)span.TotalHours) + "小时" + span.Minutes + "分";
            if (span.TotalMinutes >= 1)
                return ((int)span.TotalMinutes) + "分" + span.Seconds + "秒";
            return Math.Max(0, span.Seconds) + "秒";
        }

        private void SetButtonState(bool canStart, bool canStop)
        {
            _btnStart.Enabled = canStart;
            _btnStart.BackColor = canStart ? Color.FromArgb(34, 150, 86) : Color.FromArgb(222, 228, 236);
            _btnStart.ForeColor = canStart ? Color.White : Color.FromArgb(145, 157, 172);
            _btnStart.Cursor = canStart ? Cursors.Hand : Cursors.Default;

            _btnStop.Enabled = canStop;
            _btnStop.BackColor = canStop ? Color.White : Color.FromArgb(239, 243, 248);
            _btnStop.ForeColor = canStop ? Color.FromArgb(196, 62, 62) : Color.FromArgb(158, 169, 182);
            _btnStop.FlatAppearance.BorderColor = canStop
                ? Color.FromArgb(214, 105, 105)
                : Color.FromArgb(205, 214, 225);
            _btnStop.Cursor = canStop ? Cursors.Hand : Cursors.Default;
        }

        private void StartServer()
        {
            if (!File.Exists(_serverExe))
            {
                SetError("启动失败", "找不到服务端程序：" + _serverExe);
                return;
            }
            if (!File.Exists(_configPath))
            {
                SetError("启动失败", "找不到配置文件：" + _configPath);
                return;
            }
            using (var existing = FindServerProcess())
            {
                if (existing != null)
                {
                    RefreshStatus();
                    return;
                }
            }
            if (IsPortListening())
            {
                SetError("端口被占用", "端口 " + _port + " 已被其他程序占用，服务器无法启动。");
                return;
            }

            try
            {
                _starting = true;
                _startDeadline = DateTime.Now.AddSeconds(30);
                _runningSince = null;
                SetStarting("正在启动，初始化数据库并监听端口…");
                SetButtonState(false, true);
                _cmdProcess = StartHiddenServer();
            }
            catch (Exception ex)
            {
                _starting = false;
                SetError("启动失败", ex.Message);
                SetButtonState(true, false);
            }
        }

        private Process StartHiddenServer()
        {
            var comspec = Environment.GetEnvironmentVariable("ComSpec");
            if (string.IsNullOrEmpty(comspec)) comspec = "cmd.exe";
            var args = string.Format("/d /s /c \"\"{0}\" > \"{1}\" 2> \"{2}\"\"",
                _serverExe, _outLog, _errLog);
            var psi = new ProcessStartInfo(comspec, args)
            {
                WorkingDirectory = _appDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            return Process.Start(psi);
        }

        private void StopServer()
        {
            using (var server = FindServerProcess())
            {
                if (server == null && (_cmdProcess == null || _cmdProcess.HasExited))
                {
                    RefreshStatus();
                    return;
                }
            }

            var confirm = MessageBox.Show(this,
                "停止服务器会中断正在进行的考试和考生连接。\n\n确定要停止吗？",
                "停止服务器", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes) return;

            try
            {
                SetStatus("正在停止…", Color.FromArgb(214, 145, 32), "正在关闭服务进程…");
                SetButtonState(false, false);

                var server = FindServerProcess();
                if (server != null)
                {
                    try
                    {
                        server.Kill();
                        server.WaitForExit(5000);
                    }
                    finally { server.Dispose(); }
                }
                if (_cmdProcess != null && !_cmdProcess.HasExited)
                {
                    try { _cmdProcess.Kill(); } catch { }
                }
                _cmdProcess = null;
                _starting = false;
                _runningSince = null;
                System.Threading.Thread.Sleep(300);
                RefreshStatus();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "停止服务器失败：" + ex.Message, "考试系统服务器",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                RefreshStatus();
            }
        }
    }
}
