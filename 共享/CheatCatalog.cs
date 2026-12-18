using System;
using System.Collections.Generic;

namespace ExamSystem.Common
{
    /// <summary>
    /// 异常/作弊监控项目录。服务端保存选项、客户端按选项启停监控，共用同一份键名和分类，
    /// 避免两端各自维护一份中文类型字符串导致对不上。
    /// </summary>
    public static class CheatCatalog
    {
        public const string Browser = "browser";
        public const string Word = "word";
        public const string Excel = "excel";
        public const string Ppt = "ppt";
        public const string Pdf = "pdf";
        public const string Text = "text";
        public const string Usb = "usb";
        public const string Remote = "remote";
        public const string Chat = "chat";
        public const string Vm = "vm";
        public const string Ai = "ai";
        public const string Exit = "exit";
        public const string Account = "account";

        /// <summary>空选项列表的哨兵，用来区分“未设置（默认全选）”和“监考老师明确一个都不选”。</summary>
        public const string None = "none";

        public sealed class Item
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public string Group { get; set; }

            public Item(string key, string label, string group)
            {
                Key = key;
                Label = label;
                Group = group;
            }
        }

        private static readonly Item[] Items =
        {
            new Item(Browser, "打开浏览器", "作弊类"),
            new Item(Word, "打开 Word / WPS 文档", "作弊类"),
            new Item(Excel, "打开 Excel / WPS 表格", "作弊类"),
            new Item(Ppt, "打开 PPT / WPS 演示", "作弊类"),
            new Item(Pdf, "打开 PDF 阅读器", "作弊类"),
            new Item(Text, "打开文本编辑器", "作弊类"),
            new Item(Usb, "使用 USB 存储器", "作弊类"),
            new Item(Remote, "运行远程控制软件", "作弊类"),
            new Item(Chat, "运行通讯软件", "作弊类"),
            new Item(Vm, "运行虚拟机", "作弊类"),
            new Item(Ai, "运行人工智能客户端", "作弊类"),
            new Item(Exit, "中途退出考试", "异常类"),
            new Item(Account, "中途登录别人账号", "异常类")
        };

        private static readonly HashSet<string> KnownKeys = BuildKnownKeys();

        private static HashSet<string> BuildKnownKeys()
        {
            var set = new HashSet<string>();
            foreach (var item in Items) set.Add(item.Key);
            return set;
        }

        public static IList<Item> AllItems
        {
            get { return Items; }
        }

        public static string[] AllKeys
        {
            get
            {
                var keys = new string[Items.Length];
                for (int i = 0; i < Items.Length; i++) keys[i] = Items[i].Key;
                return keys;
            }
        }

        public static bool IsKnown(string key)
        {
            return !string.IsNullOrEmpty(key) && KnownKeys.Contains(key);
        }

        /// <summary>把中文行为类型映射为稳定键名；未纳入目录的类型返回 null。</summary>
        public static string KeyForType(string type)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(type)) return null;
            switch (type.Trim())
            {
                case "打开浏览器": return Browser;
                case "打开Word文档": return Word;
                case "打开电子表格": return Excel;
                case "打开演示文档": return Ppt;
                case "打开PDF文档": return Pdf;
                case "打开文本文档": return Text;
                case "使用USB存储器": return Usb;
                case "运行远程控制软件": return Remote;
                case "运行通讯软件": return Chat;
                case "运行虚拟机": return Vm;
                case "运行人工智能客户端": return Ai;
                case "中途退出": return Exit;
                case "中途登录别人账号": return Account;
                default: return null;
            }
        }

        /// <summary>数据库中的 CSV 选项转成键列表；null/空表示旧考试，默认全选。</summary>
        public static string[] KeysFromCsv(string csv)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(csv)) return AllKeys;
            if (csv.Trim() == None) return new string[0];
            var list = new List<string>();
            foreach (var raw in csv.Split(','))
            {
                var key = raw.Trim();
                if (IsKnown(key) && !list.Contains(key)) list.Add(key);
            }
            return list.ToArray();
        }

        public static string CsvFromKeys(IEnumerable<string> keys)
        {
            var list = new List<string>();
            if (keys != null)
            {
                foreach (var raw in keys)
                {
                    var key = raw == null ? "" : raw.Trim();
                    if (IsKnown(key) && !list.Contains(key)) list.Add(key);
                }
            }
            return list.Count == 0 ? None : string.Join(",", list.ToArray());
        }

        public static HashSet<string> Parse(string csv)
        {
            return new HashSet<string>(KeysFromCsv(csv));
        }

        public static HashSet<string> AllSet()
        {
            return new HashSet<string>(AllKeys);
        }

        /// <summary>已选集合中是否包含某个中文行为类型；目录外的类型不参与过滤，始终允许记录。</summary>
        public static bool IsEnabled(HashSet<string> selected, string type)
        {
            var key = KeyForType(type);
            if (key == null) return true;
            return selected != null && selected.Contains(key);
        }

        /// <summary>数据库 CSV 选项 + 中文行为类型，服务端校验入口。</summary>
        public static bool IsEnabled(string csv, string type)
        {
            return IsEnabled(Parse(csv), type);
        }
    }
}
