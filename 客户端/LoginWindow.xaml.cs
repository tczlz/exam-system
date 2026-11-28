using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace ExamSystem.Client
{
    public partial class LoginWindow : Window
    {
        private bool _formatting;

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
                TxtCode.Focus();
            };
        }

        /// <summary>每 4 位自动插入分隔符，便于对照纸质/屏幕上的考试码</summary>
        private void TxtCode_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_formatting) return;
            _formatting = true;
            try
            {
                var raw = (TxtCode.Text ?? "").ToUpperInvariant().Replace("-", "").Replace(" ", "");
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < raw.Length && i < 12; i++)
                {
                    sb.Append(raw[i]);
                    if ((i + 1) % 4 == 0 && i < 11) sb.Append('-');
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
            var code = (TxtCode.Text ?? "").Trim();
            var stu = (TxtStudent.Text ?? "").Trim();
            var pwd = TxtPwd.Password;
            TxtMsg.Text = "";

            if (code.Replace("-", "").Replace(" ", "").Length != 12) { TxtMsg.Text = "考试码为 12 位字符，请核对后重试"; return; }
            if (stu.Length == 0) { TxtMsg.Text = "请输入学号"; return; }
            if (pwd.Length == 0) { TxtMsg.Text = "请输入密码"; return; }

            BtnLogin.IsEnabled = false;
            BtnLogin.Content = "正在连接考场…";
            try
            {
                var api = new ClientApi();
                await Task.Run(() => api.Connect(code, stu, pwd, Guard.MachineName));

                // 本机是否留有旧缓存需要清除
                var st = await Task.Run(() => api.GetState());
                if (ClientApi.B(st, "needsClear"))
                {
                    var removed = LocalCache.ClearAll();
                    await Task.Run(() => api.ClearReceipt(true, "登录时执行清除，删除缓存 " + removed + " 个文件"));
                }

                if (ClientApi.B(st, "submitted"))
                {
                    MessageBox.Show("你已在本场考试中交卷，无法再次进入。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var status = ClientApi.S(st, "status");
                if (status == "finished" || status == "archived" || status == "cleared")
                {
                    MessageBox.Show("本场考试已结束。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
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
                BtnLogin.IsEnabled = true;
                BtnLogin.Content = "进入考场";
            }
        }
    }
}
