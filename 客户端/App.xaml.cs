using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ExamSystem.Client
{
    public partial class App : Application
    {
        private Mutex _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            // 同一台机器只允许一个客户端实例，防止一人多端
            _instanceMutex = new Mutex(true, "Global\\ExamSystemClient_SingleInstance", out bool created);
            if (!created)
            {
                MessageBox.Show("考试端已在运行，请勿重复打开。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += (s, ex) =>
            {
                MessageBox.Show("程序遇到错误：" + ex.ExceptionObject, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            };
            DispatcherUnhandledException += (s, ex) =>
            {
                try
                {
                    string lp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "examclient_err.txt");
                    System.IO.File.AppendAllText(lp, DateTime.Now.ToString("HH:mm:ss.fff") + " " + ex.Exception.ToString() + "\r\n\r\n");
                }
                catch { }
                MessageBox.Show("操作失败：" + ex.Exception.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                ex.Handled = true;
            };
            base.OnStartup(e);
        }
    }
}
