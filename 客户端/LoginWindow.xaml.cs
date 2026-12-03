using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ExamSystem.Common;

namespace ExamSystem.Client
{
    public partial class LoginWindow : Window
    {
        private bool _formatting;
        private bool _loggingIn;

        public LoginWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                var p = LocalCache.LoadProfile();
                var saved = Convert.ToString(p.ContainsKey("studentCode") ? p["studentCode"] : "");
                if (!string.IsNullOrEmpty(saved))
                {
                    TxtStudent.Text = saved;
                    ChkRemember.IsChecked = true;
                }
                else ChkRemember.IsChecked = true;
                TxtLocalIp.Text = "本机 IP：" + Guard.LocalIPv4;
                TxtCode.Focus();
            };
        }

        /// <summary>自动插入分隔符：新版 15 位按 5-5-5，旧版 12 位按 4-4-4，便于对照纸质/屏幕上的考试码</summary>
        private void TxtCode_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_formatting) return;
            _formatting = true;
            try
            {
                var raw = (TxtCode.Text ?? "").ToUpperInvariant().Replace("-", "").Replace(" ", "");
                int max = 15;
                int group = raw.Length > 12 ? 5 : 4;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < raw.Length && i < max; i++)
                {
                    sb.Append(raw[i]);
                    if ((i + 1) % group == 0 && i < raw.Length - 1) sb.Append('-');
                }
                var formatted = sb.ToString();
                if (formatted != TxtCode.Text)
                {
                    TxtCode.Text = formatted;
                    TxtCode.CaretIndex = formatted.Length;
                }
            }
            finally { _formatting = false; }
        }

        private void TxtCode_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) TxtStudent.Focus();
        }

        private void Field_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) BtnLogin_Click(null, null);
        }

        private async void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            if (_loggingIn) return;
            var code = (TxtCode.Text ?? "").Trim();
            var stu = (TxtStudent.Text ?? "").Trim();
            var pwd = TxtPwd.Password;
            TxtMsg.Text = "";

            var rawCode = code.Replace("-", "").Replace(" ", "");
            if (rawCode.Length != 15 && rawCode.Length != 12) { TxtMsg.Text = "考试码为 15 位字符（旧版 12 位也可），请核对后重试"; return; }
            if (stu.Length == 0) { TxtMsg.Text = "请输入学号"; return; }
            if (pwd.Length == 0) { TxtMsg.Text = "请输入密码"; return; }

            _loggingIn = true;
            BtnLogin.IsEnabled = false;
            BtnLogin.Content = "正在连接考场…";
            try
            {
                var api = new ClientApi();
                var conn = await TaskEx.Run(() => api.Connect(code, stu, pwd, Guard.MachineName));

                // 本机是否留有旧缓存需要清除
                var st = await TaskEx.Run(() => api.GetState());
                if (ClientApi.B(st, "needsClear"))
                {
                    var removed = LocalCache.ClearAll();
                    await TaskEx.Run(() => api.ClearReceipt(true, "登录时执行清除，删除缓存 " + removed + " 个文件"));
                }

                if (ClientApi.B(st, "submitted"))
                {
                    MessageBox.Show("你已在本次考试中交卷，无法再次进入。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var status = ClientApi.S(st, "status");
                if (status == "finished" || status == "archived" || status == "cleared")
                {
                    MessageBox.Show("本次考试已结束。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // 登录界面只显示本机 IP；第一次成功登录先留档，再进入考试。
                TxtLocalIp.Text = "本机 IP：" + Guard.LocalIPv4ForUrl(api.BaseUrl);
                TxtPwd.Password = "";
                UpdateLayout();
                await TaskEx.Delay(120);
                var initialShot = await TaskEx.Run(() => Guard.CaptureBase64("初始登录", api.StudentName, stu));
                if (!ExamSystem.Common.TextCompat.IsBlank(initialShot))
                {
                    var initialLocal = SaveLoginShot(initialShot, "初始登录", 1);
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            await TaskEx.Run(() => api.ReportLoginShot(initialShot, initialLocal ?? ""));
                            break;
                        }
                        catch { await TaskEx.Delay(1000); }
                    }
                }

                if (ClientApi.B(conn, "loginAnomaly"))
                {
                    var behaviorId = ClientApi.I(conn, "loginBehaviorId");
                    var anomalyShots = new List<object>();
                    for (int i = 1; i <= 2; i++)
                    {
                        if (i > 1) await TaskEx.Delay(400);
                        var b64 = await TaskEx.Run(() => Guard.CaptureBase64("登录异常", api.StudentName, stu));
                        if (ExamSystem.Common.TextCompat.IsBlank(b64)) continue;
                        anomalyShots.Add(new Dictionary<string, object>
                        {
                            { "base64", b64 },
                            { "clientPath", SaveLoginShot(b64, "登录异常", i) ?? "" }
                        });
                    }
                    for (int i = 0; i < 3 && anomalyShots.Count > 0; i++)
                    {
                        try { await TaskEx.Run(() => api.ReportLoginAnomalyShots(behaviorId, anomalyShots)); break; }
                        catch { await TaskEx.Delay(1000); }
                    }
                }

                if (ChkRemember.IsChecked == true)
                    LocalCache.SaveProfile(new Dictionary<string, object> { { "studentCode", stu } });
                else
                    LocalCache.SaveProfile(new Dictionary<string, object>());

                var win = new ExamWindow(api, st);
                win.Show();
                Close();
            }
            catch (Exception ex)
            {
                var msg = ex.Message ?? "连接失败";
                if (msg.EndsWith("|401")) msg = "登录状态已失效，请重新登录";
                TxtMsg.Text = msg;
            }
            finally
            {
                _loggingIn = false;
                BtnLogin.IsEnabled = true;
                BtnLogin.Content = "进入考场";
            }
        }

        private static string SaveLoginShot(string base64, string kind, int seq)
        {
            try
            {
                var dir = ExamSystem.Common.PathCompat.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ExamSystem", "登录截图", DateTime.Now.ToString("yyyyMMdd"), kind);
                Directory.CreateDirectory(dir);
                var file = ExamSystem.Common.PathCompat.Combine(dir, DateTime.Now.ToString("HHmmssfff") + "_" + seq + ".png");
                File.WriteAllBytes(file, Convert.FromBase64String(base64));
                return file;
            }
            catch { return null; }
        }
    }
}
