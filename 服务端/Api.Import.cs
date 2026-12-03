using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Net;
using System.Text;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    /// <summary>题库批量导入（严格按 importQuestionTemplateNew.xls 模板列结构）</summary>
    public static partial class Api
    {
        private const string TemplateFileName = "题库格式.xls";

        // ==================== 模板下载 ====================

        public static void QTemplate(HttpListenerContext ctx)
        {
            var path = ExamSystem.Common.PathCompat.Combine(AppDomain.CurrentDomain.BaseDirectory, "www", "template", TemplateFileName);
            if (!File.Exists(path)) path = ExamSystem.Common.PathCompat.Combine(AppDomain.CurrentDomain.BaseDirectory, "template", TemplateFileName);
            if (!File.Exists(path)) { Fail(ctx, "服务端缺少题库导入模板文件"); return; }
            var bytes = File.ReadAllBytes(path);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/vnd.ms-excel";
            ctx.Response.AddHeader("Content-Disposition", "attachment; filename*=UTF-8''" + Uri.EscapeDataString(TemplateFileName));
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        // ==================== 导入 ====================

        public static void QImport(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "filename", "");
            var b64 = Conv.Get<string>(b, "base64", "");
            if (string.IsNullOrEmpty(b64)) { Fail(ctx, "没有收到文件内容"); return; }
            name = name ?? "";
            var fileExt = Path.GetExtension(name).ToLowerInvariant();
            if (fileExt != ".xls" && fileExt != ".xlsx") { Fail(ctx, "请使用 .xls / .xlsx 格式的题库导入模板"); return; }

            byte[] bytes;
            try { bytes = Convert.FromBase64String(b64); }
            catch { Fail(ctx, "文件内容不是合法的 Base64 数据"); return; }
            if (bytes.Length < 512) { Fail(ctx, "文件为空或已损坏"); return; }
            if (fileExt == ".xls" && !(bytes[0] == 0xD0 && bytes[1] == 0xCF)) { Fail(ctx, "该文件不是 Excel 97-2003(.xls) 格式的模板文件"); return; }
            if (fileExt == ".xlsx" && !(bytes[0] == 0x50 && bytes[1] == 0x4B)) { Fail(ctx, "该文件不是 .xlsx 格式的表格文件"); return; }

            List<XlsSheet> sheets;
            try { sheets = ReadWorkbook(bytes, fileExt); }
            catch (Exception ex) { Fail(ctx, "解析 Excel 失败：" + ex.Message); return; }
            if (sheets.Count == 0) { Fail(ctx, "未在文件中找到工作表"); return; }

            // 优先取名为“课程题库”的表，其次取第一个有表头的表
            XlsSheet sheet = null;
            foreach (var s in sheets) if (s.Name != null && s.Name.Trim() == "课程题库") { sheet = s; break; }
            if (sheet == null) sheet = sheets[0];

            var header = LocateHeader(sheet);
            if (header == null)
            {
                Fail(ctx, "未找到模板表头。请使用系统提供的题库导入模板（首行须含“目录/题目类型/大题题干/正确答案/选项数/选项A…”）");
                return;
            }

            var rows = new List<Dictionary<string, object>>();
            int imported = 0, skipped = 0, failed = 0;

            using (var c = Db.OpenMain())
            {
                for (int r = header.Row + 1; r <= sheet.MaxRow; r++)
                {
                    var cells = RowCells(sheet, r, header);
                    if (IsBlank(cells)) continue;
                    if (IsInstructionRow(cells)) continue;

                    var rawType = CellText(cells, "题目类型");
                    var stem = CellText(cells, "大题题干");
                    var subStem = CellText(cells, "小题题干");
                    if (stem.Length == 0 && rawType.Length == 0 && subStem.Length == 0) continue;

                    var result = new Dictionary<string, object>();
                    result["row"] = r + 1;                 // Excel 行号（1 基）
                    result["type"] = rawType;
                    try
                    {
                        string mapped;
                        string err;
                        var q = BuildQuestion(cells, rawType, out mapped, out err);
                        if (q == null)
                        {
                            result["status"] = "skipped";
                            result["msg"] = err;
                            skipped++;
                        }
                        else
                        {
                            var dirPath = Conv.Get<string>(q, "directory", "");
                            int? fid = Folder.EnsurePath(c, dirPath);
                            Db.Exec(c, @"INSERT INTO Questions(QType,DisplayName,Stem,OptionsJson,AnswerJson,Score,ScopeTag,Directory,Difficulty,Knowledge,Tags,Analysis,FolderId)
                                         VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12)",
                                mapped,
                                Conv.Get<string>(q, "display", DefaultDisplay(mapped)),
                                Conv.Get<string>(q, "stem", ""),
                                Conv.Get<string>(q, "optionsJson", null),
                                Conv.Get<string>(q, "answerJson", null),
                                DBNull.Value,
                                Trunc(dirPath, 50),
                                Trunc(dirPath, 300),
                                Trunc(Conv.Get<string>(q, "difficulty", "中等"), 10),
                                Trunc(Conv.Get<string>(q, "knowledge", ""), 200),
                                Trunc(Conv.Get<string>(q, "tags", ""), 300),
                                Conv.Get<string>(q, "analysis", null),
                                fid.HasValue ? (object)fid.Value : DBNull.Value);
                            result["status"] = "imported";
                            result["mapped"] = mapped;
                            result["folder"] = dirPath;
                            imported++;
                        }
                    }
                    catch (Exception ex)
                    {
                        result["status"] = "failed";
                        result["msg"] = ex.Message;
                        failed++;
                    }
                    rows.Add(result);
                }
            }

            Db.Log("题库导入 文件=" + name + " 成功=" + imported + " 跳过=" + skipped + " 失败=" + failed);
            Ok(ctx, new Dictionary<string, object>
            {
                { "total", rows.Count }, { "imported", imported }, { "skipped", skipped }, { "failed", failed },
                { "rows", rows }, { "sheet", sheet.Name }
            });
        }

        // ==================== 表头定位 ====================

        private class HeaderInfo
        {
            public int Row;
            public Dictionary<string, int> Cols = new Dictionary<string, int>();
        }

        private static HeaderInfo LocateHeader(XlsSheet sheet)
        {
            int limit = Math.Min(sheet.MaxRow, 10);
            for (int r = 0; r <= limit; r++)
            {
                int typeCol = -1, stemCol = -1, optCol = -1;
                var cols = new Dictionary<string, int>();
                for (int c = 0; c < 40; c++)
                {
                    var v = sheet.Get(r, c);
                    if (string.IsNullOrEmpty(v)) continue;
                    var t = Clean(v);
                    if (t.Length > 20) continue;
                    if (t == "题目类型") typeCol = c;
                    if (t == "大题题干" || t == "题干") stemCol = c;
                    if (t == "选项数") optCol = c;
                    if (!cols.ContainsKey(t)) cols[t] = c;
                }
                if (typeCol >= 0 && stemCol >= 0 && optCol >= 0)
                {
                    var info = new HeaderInfo { Row = r, Cols = cols };
                    return info;
                }
            }
            return null;
        }

        private static Dictionary<string, string> RowCells(XlsSheet sheet, int r, HeaderInfo header)
        {
            var d = new Dictionary<string, string>();
            foreach (var kv in header.Cols)
            {
                var v = sheet.Get(r, kv.Value);
                d[kv.Key] = v == null ? "" : Clean(v);
            }
            return d;
        }

        private static bool IsBlank(Dictionary<string, string> cells)
        {
            foreach (var kv in cells) if (!string.IsNullOrEmpty(kv.Value)) return false;
            return true;
        }

        private static bool IsInstructionRow(Dictionary<string, string> cells)
        {
            foreach (var kv in cells)
                if (kv.Value != null && kv.Value.IndexOf("导入前请", StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        private static string CellText(Dictionary<string, string> cells, string key)
        {
            string v;
            return cells.TryGetValue(key, out v) && v != null ? v.Trim() : "";
        }

        private static string Clean(string s)
        {
            if (s == null) return "";
            var t = s.Replace('\u3000', ' ').Replace("\r", "").Trim();
            return t;
        }

        private static string Trunc(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Length <= n ? s : s.Substring(0, n);
        }

        // ==================== 行 → 题目 ====================

        private static Dictionary<string, object> BuildQuestion(Dictionary<string, string> cells, string rawType, out string mapped, out string error)
        {
            mapped = null; error = null;
            var type = NormalizeType(rawType);
            if (type == null)
            {
                if (string.IsNullOrEmpty(rawType))
                    error = "题目类型为空（可能是大题下的小题行或空行，未导入）";
                else
                    error = "题型“" + rawType + "”需要多小题/组合结构，当前版本不支持导入；可改用单选、多选、填空、判断或简答题";
                return null;
            }

            var stem = CellText(cells, "大题题干");
            if (stem.Length == 0) stem = CellText(cells, "小题题干");
            if (stem.Length == 0 && type != "fill") { error = "题干为空（大题题干为必填项）"; return null; }

            var custom = CellText(cells, "自定义题型");
            int optCount = ParseInt(CellText(cells, "选项数"));
            var opts = new List<string>();
            var letters = new[] { "A", "B", "C", "D", "E", "F", "G", "H" };
            for (int i = 0; i < letters.Length; i++)
            {
                var t = CellText(cells, "选项" + letters[i]);
                if (t.Length > 0) opts.Add(t);
            }

            var directory = NormalizeDirectory(CellText(cells, "目录"));
            var difficulty = NormalizeDifficulty(CellText(cells, "难易度"));
            var knowledge = CellText(cells, "知识点");
            var tags = CellText(cells, "标签").Replace('；', ';');
            var analysis = CellText(cells, "答案解析");

            var q = new Dictionary<string, object>();
            q["stem"] = stem;
            q["directory"] = directory;
            q["difficulty"] = difficulty;
            q["knowledge"] = knowledge;
            q["tags"] = tags;
            q["analysis"] = analysis;
            if (custom.Length > 0) q["display"] = custom;

            switch (type)
            {
                case "single":
                case "multi":
                    {
                        if (optCount <= 0) { error = "选项数必须填写（如 4）"; return null; }
                        if (optCount > 8) { error = "选项数超过模板上限（最多 8 个选项 A~H）"; return null; }
                        if (opts.Count != optCount) { error = "选项数与实际选项不符：填写 " + optCount + " 个，实际 " + opts.Count + " 个（模板要求二者一致）"; return null; }
                        var keys = ExtractKeys(CellText(cells, "正确答案"), optCount);
                        if (keys.Count == 0) { error = "正确答案为空或不是有效选项（应为 A/B/C… 字母）"; return null; }
                        if (type == "single" && keys.Count != 1) { error = "单选题正确答案只能有 1 个，当前为 " + string.Join(",", keys.ToArray()); return null; }
                        if (type == "multi" && keys.Count < 2) { error = "多选题正确答案至少 2 个，当前为 " + string.Join(",", keys.ToArray()); return null; }
                        q["optionsJson"] = Conv.ToJson(new Dictionary<string, object> { { "list", BuildOptions(opts) } });
                        q["answerJson"] = Conv.ToJson(new Dictionary<string, object> { { "keys", keys.ToArray() } });
                        q["score"] = type == "single" ? 2m : 3m;
                        mapped = type;
                        return q;
                    }
                case "judge":
                    {
                        if (optCount > 0 && optCount != 2) { error = "判断题选项数必须为 2"; return null; }
                        var ans = CellText(cells, "正确答案").ToUpperInvariant().Replace(" ", "");
                        string key = null;
                        if (ans == "A" || ans == "正确" || ans == "对" || ans == "T" || ans == "TRUE") key = "T";
                        else if (ans == "B" || ans == "错误" || ans == "错" || ans == "F" || ans == "FALSE") key = "F";
                        if (key == null) { error = "判断题正确答案应填 A（正确）或 B（错误）"; return null; }
                        // 模板约定 A=正确、B=错误，选项文本以模板为准（缺省时用标准两项）
                        var jOpts = new List<object>();
                        jOpts.Add(new Dictionary<string, object> { { "key", "T" }, { "text", opts.Count > 0 && opts[0].Length > 0 ? opts[0] : "正确" } });
                        jOpts.Add(new Dictionary<string, object> { { "key", "F" }, { "text", opts.Count > 1 && opts[1].Length > 0 ? opts[1] : "错误" } });
                        q["optionsJson"] = Conv.ToJson(new Dictionary<string, object> { { "list", jOpts } });
                        q["answerJson"] = Conv.ToJson(new Dictionary<string, object> { { "keys", new[] { key } } });
                        q["score"] = 1m;
                        mapped = "judge";
                        return q;
                    }
                case "fill":
                    {
                        if (optCount <= 0) optCount = opts.Count;
                        if (optCount <= 0) { error = "填空题需填写选项数（＝空数），并在 A/B/C… 列填写每空答案"; return null; }
                        if (optCount > 8) { error = "空数超过模板上限（最多 8 空）"; return null; }
                        var blanks = new List<object>();
                        for (int i = 0; i < optCount; i++)
                        {
                            var txt = i < opts.Count ? opts[i] : "";
                            if (string.IsNullOrEmpty(txt)) { error = "第 " + (i + 1) + " 空答案为空"; return null; }
                            string[] alt = txt.Contains("###")
                                ? txt.Split(new[] { "###" }, StringSplitOptions.None)
                                : txt.Split(new[] { ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
                            var alts = new List<string>();
                            foreach (var a in alt) if (a.Trim().Length > 0) alts.Add(a.Trim());
                            if (alts.Count <= 1) blanks.Add(alts.Count == 1 ? (object)alts[0] : (object)txt);
                            else blanks.Add(alts);
                        }
                        var caseFlags = new List<object>();
                        for (int i = 0; i < blanks.Count; i++) caseFlags.Add(false);
                        q["answerJson"] = Conv.ToJson(new Dictionary<string, object>
                        {
                            { "blanks", blanks }, { "ignoreCase", caseFlags }, { "ignoreOrder", false }
                        });
                        q["score"] = 2m;
                        mapped = "fill";
                        return q;
                    }
                default: // 名词解释 / 简答题 / 论述题 / 解答题 / 计算题
                    {
                        var anscell = CellText(cells, "正确答案");
                        var aText = CellText(cells, "选项A");
                        var reference = aText;
                        if (reference.Length == 0 && anscell.Length > 1) reference = anscell;
                        // 主观题没有选项，也写入空列表，保持与手工建题的数据结构一致
                        q["optionsJson"] = Conv.ToJson(new Dictionary<string, object> { { "list", new List<object>() } });
                        q["answerJson"] = Conv.ToJson(new Dictionary<string, object> { { "reference", reference } });
                        q["score"] = 10m;
                        mapped = type;
                        return q;
                    }
            }
        }

        private static List<object> BuildOptions(List<string> texts)
        {
            var letters = new[] { "A", "B", "C", "D", "E", "F", "G", "H" };
            var list = new List<object>();
            for (int i = 0; i < texts.Count; i++)
                list.Add(new Dictionary<string, object> { { "key", letters[i] }, { "text", texts[i] } });
            return list;
        }

        private static string NormalizeType(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var t = raw.Replace(" ", "").Replace("（", "(").Replace("）", ")");

            // 需要多小题/组合结构的题型（当前版本不支持导入）
            var complex = new[] { "连线", "排序", "完型", "完形", "阅读", "共用选项", "选做", "测评", "组合", "写作", "选词", "材料", "实验" };
            foreach (var kw in complex) if (t.IndexOf(kw, StringComparison.Ordinal) >= 0) return null;

            if (t.IndexOf("单选") >= 0) return "single";
            if (t.IndexOf("多选") >= 0 || t.IndexOf("不定项") >= 0) return "multi";
            if (t.IndexOf("判断") >= 0) return "judge";
            // 分录题 / 资料题 属于填空题分支
            if (t.IndexOf("填空") >= 0 || t.IndexOf("分录") >= 0 || t.IndexOf("资料") >= 0) return "fill";
            if (t.IndexOf("名词解释") >= 0 || t.IndexOf("名词") >= 0) return "term";
            if (t.IndexOf("论述") >= 0) return "essay";
            if (t.IndexOf("计算") >= 0) return "calc";
            if (t.IndexOf("简答") >= 0) return "short";
            if (t.IndexOf("解答") >= 0 || t.IndexOf("分析") >= 0) return "solution";
            if (t.IndexOf("主观") >= 0) return "solution";
            return null;
        }

        private static List<string> ExtractKeys(string raw, int optCount)
        {
            var letters = "ABCDEFGH";
            var list = new List<string>();
            if (string.IsNullOrEmpty(raw)) return list;
            var up = raw.ToUpperInvariant();
            for (int i = 0; i < up.Length; i++)
            {
                var ch = up[i];
                int idx = letters.IndexOf(ch);
                if (idx < 0) continue;
                if (idx >= optCount) continue;
                var s = ch.ToString();
                if (!list.Contains(s)) list.Add(s);
            }
            return list;
        }

        private static int ParseInt(string s)
        {
            int v;
            return int.TryParse((s ?? "").Trim(), out v) ? v : 0;
        }

        private static string NormalizeDirectory(string raw)
        {
            var t = (raw ?? "").Trim();
            if (t.Length == 0) return "";
            while (t.StartsWith("/") || t.StartsWith("\\")) t = t.Substring(1);
            t = t.Replace('\\', '/');
            var parts = t.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join("/", parts);
        }

        private static string NormalizeDifficulty(string raw)
        {
            var t = (raw ?? "").Trim();
            if (t.Length == 0) return "中等";
            if (t == "易" || t == "简单" || t == "容易" || t == "低") return "简单";
            if (t == "中" || t == "中等" || t == "一般") return "中等";
            if (t == "难" || t == "较难" || t == "困难" || t == "高") return "较难";
            return t;
        }
    }
}
