using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ExamSystem.Server
{
    internal static class NativeBootstrap
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        internal static void Prepare()
        {
            string arch = IntPtr.Size == 8 ? "x64" : "x86";
            string resource = arch == "x64"
                ? "native.x64.SQLite.Interop.dll"
                : "native.x86.SQLite.Interop.dll";

            string baseDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string nativeDir = ExamSystem.Common.PathCompat.Combine(baseDir, arch);
            try
            {
                Directory.CreateDirectory(nativeDir);
                Extract(resource, ExamSystem.Common.PathCompat.Combine(nativeDir, "SQLite.Interop.dll"));
                nativeDir = Path.GetFullPath(nativeDir);
            }
            catch
            {
                nativeDir = ExamSystem.Common.PathCompat.Combine(Path.GetTempPath(), "ExamSystemNative", arch);
                Directory.CreateDirectory(nativeDir);
                Extract(resource, ExamSystem.Common.PathCompat.Combine(nativeDir, "SQLite.Interop.dll"));
            }
            SetDllDirectory(nativeDir);
        }

        private static void Extract(string resource, string target)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidOperationException("缺少本机组件：" + resource);
                if (File.Exists(target) && new FileInfo(target).Length == stream.Length) return;
                string temp = target + ".tmp";
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    stream.CopyTo(file);
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
            }
        }
    }
}
