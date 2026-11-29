using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;

namespace ExamSystem.Server
{
    /// <summary>
    /// 归档数据统一使用数字命名的加密压缩包。密码固定在服务器代码中，不允许配置或修改。
    /// 压缩包本身名称为 1，包内条目名称也只使用数字。
    /// </summary>
    internal static class ArchiveStorage
    {
        internal const string PackageName = "1";

        internal static string PackagePath(string dir)
        {
            return Path.Combine(dir, PackageName);
        }

        internal static bool HasPackage(string dir)
        {
            return !string.IsNullOrEmpty(dir) && File.Exists(PackagePath(dir));
        }

        internal static void WritePackage(string dir, List<ArchiveBlob> blobs)
        {
            Directory.CreateDirectory(dir);
            var path = PackagePath(dir);
            if (File.Exists(path))
            {
                try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
                File.Delete(path);
            }

            using (var fs = File.Create(path))
            using (var zip = new ZipOutputStream(fs))
            {
                zip.Password = ArchiveAccess.Password;
                zip.SetLevel(9);
                zip.IsStreamOwner = true;
                foreach (var b in blobs)
                {
                    if (!ArchiveAccess.IsDigits(b.Name)) throw new InvalidOperationException("压缩包条目必须使用数字命名");
                    var entry = new ZipEntry(b.Name);
                    entry.DateTime = DateTime.Now;
                    entry.Size = b.Bytes.Length;
                    zip.PutNextEntry(entry);
                    zip.Write(b.Bytes, 0, b.Bytes.Length);
                    zip.CloseEntry();
                }
                zip.Finish();
            }
            try { File.SetAttributes(path, FileAttributes.ReadOnly); } catch { }
        }

        internal static byte[] ReadEntry(string packagePath, string name)
        {
            if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath) || !ArchiveAccess.IsDigits(name)) return null;
            using (var zip = new ZipFile(packagePath))
            {
                zip.Password = ArchiveAccess.Password;
                var entry = zip.GetEntry(name);
                if (entry == null || !entry.IsFile) return null;
                using (var s = zip.GetInputStream(entry))
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        internal static List<Dictionary<string, object>> ListEntries(string packagePath, int limit = 3000)
        {
            var list = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(packagePath) || !File.Exists(packagePath)) return list;
            using (var zip = new ZipFile(packagePath))
            {
                zip.Password = ArchiveAccess.Password;
                foreach (ZipEntry entry in zip)
                {
                    if (entry == null || !entry.IsFile) continue;
                    var bytes = ReadEntry(packagePath, entry.Name);
                    list.Add(new Dictionary<string, object>
                    {
                        { "Name", entry.Name },
                        { "Size", entry.Size < 0 ? (bytes == null ? 0 : bytes.Length) : entry.Size },
                        { "Modified", entry.DateTime.ToString("yyyy-MM-dd HH:mm:ss") },
                        { "Preview", bytes != null && LooksText(bytes) }
                    });
                    if (list.Count >= limit) break;
                }
            }
            return list;
        }

        internal static string Sha256Hex(byte[] data)
        {
            if (data == null) data = new byte[0];
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(data);
                var sb = new StringBuilder(64);
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        internal static bool LooksText(byte[] data)
        {
            if (data == null || data.Length == 0) return true;
            if (data.Length > 4 * 1024 * 1024) return false;
            int sample = Math.Min(data.Length, 4096);
            for (int i = 0; i < sample; i++)
            {
                if (data[i] == 0) return false;
            }
            return true;
        }
    }

    internal class ArchiveBlob
    {
        public string Name;
        public byte[] Bytes;

        public ArchiveBlob(string name, byte[] bytes)
        {
            Name = name;
            Bytes = bytes;
        }
    }
}
