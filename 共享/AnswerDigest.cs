using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace ExamSystem.Common
{
    /// <summary>客户端/服务端共用的作答摘要算法，用于三方校验</summary>
    public static class AnswerDigest
    {
        public static string Sha256(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(64);
                foreach (var b in bytes) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string ItemHash(int questionId, string answer) => Sha256(questionId + "|" + (answer ?? "").Trim());

        /// <summary>逐题摘要按题号排序后拼成整体摘要</summary>
        public static string Digest(IEnumerable<KeyValuePair<int, string>> itemHashes)
        {
            var list = new List<KeyValuePair<int, string>>(itemHashes);
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            var sb = new StringBuilder();
            foreach (var kv in list) sb.Append(kv.Key).Append(':').Append(kv.Value).Append(';');
            return Sha256(sb.ToString());
        }
    }
}
