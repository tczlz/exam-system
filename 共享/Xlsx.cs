using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace ExamSystem.Common
{
    /// <summary>
    /// 极简 .xlsx（Office Open XML）只读解析器，不依赖 Excel 或第三方库。
    /// 输出与 XlsReader 相同的 XlsSheet 结构，便于导入逻辑复用。
    /// </summary>
    public static class XlsxReader
    {
        public static List<XlsSheet> Read(byte[] file)
        {
            if (file == null || file.Length < 4 || file[0] != 0x50 || file[1] != 0x4B)
                throw new InvalidDataException("不是有效的 .xlsx 文件");

            using (var ms = new MemoryStream(file))
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
            {
                var shared = ReadSharedStrings(zip);
                var rels = ReadRels(zip);

                var result = new List<XlsSheet>();
                var wb = LoadXml(zip, "xl/workbook.xml");
                if (wb == null) throw new InvalidDataException("缺少 xl/workbook.xml，文件可能不是 Excel 工作簿");

                var nsMgr = new XmlNamespaceManager(wb.NameTable);
                var sheetsNode = wb.SelectNodes("//*[local-name()='sheets']/*[local-name()='sheet']");
                if (sheetsNode == null || sheetsNode.Count == 0) throw new InvalidDataException("工作簿中没有工作表");

                foreach (XmlNode sn in sheetsNode)
                {
                    var name = Attr(sn, "name");
                    var rid = Attr(sn, "id"); // r:id
                    if (string.IsNullOrEmpty(rid))
                    {
                        var attr = sn.Attributes["r:id"];
                        if (attr != null) rid = attr.Value;
                    }
                    string target = null;
                    if (!string.IsNullOrEmpty(rid)) rels.TryGetValue(rid, out target);
                    if (string.IsNullOrEmpty(target)) continue;
                    if (!target.StartsWith("xl/")) target = "xl/" + target.TrimStart('/');

                    var sheet = new XlsSheet { Name = name ?? "" };
                    var doc = LoadXml(zip, target);
                    if (doc != null) FillSheet(doc, shared, sheet);
                    result.Add(sheet);
                }
                return result;
            }
        }

        private static void FillSheet(XmlDocument doc, List<string> shared, XlsSheet sheet)
        {
            var rows = doc.SelectNodes("//*[local-name()='sheetData']/*[local-name()='row']");
            if (rows == null) return;
            foreach (XmlNode row in rows)
            {
                var rowAttr = row.Attributes["r"];
                int rowIdx = 0;
                if (rowAttr != null) int.TryParse(rowAttr.Value, out rowIdx);
                rowIdx = rowIdx - 1;
                if (rowIdx < 0) continue;

                foreach (XmlNode cell in row.ChildNodes)
                {
                    if (cell.LocalName != "c") continue;
                    var refAttr = cell.Attributes["r"];
                    int col = 0;
                    if (refAttr != null) col = ColOf(refAttr.Value);
                    if (col < 0 || col > 255) continue;

                    var text = CellText(cell, shared);
                    if (text == null) continue;
                    text = text.Trim();
                    if (text.Length == 0) continue;
                    sheet.Cells[rowIdx * 256 + col] = text;
                }
            }
        }

        private static string CellText(XmlNode cell, List<string> shared)
        {
            var t = cell.Attributes["t"] != null ? cell.Attributes["t"].Value : "";
            if (t == "inlineStr")
            {
                var isNode = cell.SelectSingleNode("*[local-name()='is']");
                return isNode == null ? null : InnerText(isNode);
            }

            var v = cell.SelectSingleNode("*[local-name()='v']");
            if (v == null) return null;
            var raw = v.InnerText;
            if (t == "s")
            {
                int idx;
                if (int.TryParse(raw, out idx) && idx >= 0 && idx < shared.Count) return shared[idx];
                return null;
            }
            return raw;
        }

        private static string InnerText(XmlNode node)
        {
            var sb = new StringBuilder();
            foreach (XmlNode n in node.SelectNodes(".//*[local-name()='t']"))
                sb.Append(n.InnerText);
            return sb.ToString();
        }

        private static List<string> ReadSharedStrings(ZipArchive zip)
        {
            var list = new List<string>();
            var doc = LoadXml(zip, "xl/sharedStrings.xml");
            if (doc == null) return list;
            var sis = doc.SelectNodes("//*[local-name()='sst']/*[local-name()='si']");
            if (sis == null) return list;
            foreach (XmlNode si in sis)
            {
                var direct = si.SelectSingleNode("*[local-name()='t']");
                list.Add(direct != null ? direct.InnerText : InnerText(si));
            }
            return list;
        }

        private static Dictionary<string, string> ReadRels(ZipArchive zip)
        {
            var d = new Dictionary<string, string>();
            var doc = LoadXml(zip, "xl/_rels/workbook.xml.rels");
            if (doc == null) return d;
            var nodes = doc.SelectNodes("//*[local-name()='Relationship']");
            if (nodes == null) return d;
            foreach (XmlNode n in nodes)
            {
                var id = Attr(n, "Id");
                var target = Attr(n, "Target");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                {
                    target = target.Replace("\\", "/");
                    if (target.StartsWith("../")) target = target.Substring(3);
                    d[id] = target;
                }
            }
            return d;
        }

        private static XmlDocument LoadXml(ZipArchive zip, string name)
        {
            var e = zip.GetEntry(name);
            if (e == null)
            {
                foreach (var x in zip.Entries)
                    if (string.Equals(x.FullName, name, StringComparison.OrdinalIgnoreCase)) { e = x; break; }
            }
            if (e == null) return null;
            using (var s = e.Open())
            {
                var doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.Load(s);
                return doc;
            }
        }

        private static string Attr(XmlNode n, string local)
        {
            foreach (XmlAttribute a in n.Attributes)
                if (a.LocalName == local) return a.Value;
            return null;
        }

        /// <summary>把 A1 / AB12 这样的单元格引用换算成 0 基列号</summary>
        private static int ColOf(string cellRef)
        {
            int col = 0;
            for (int i = 0; i < cellRef.Length; i++)
            {
                var ch = cellRef[i];
                if (ch >= 'A' && ch <= 'Z') col = col * 26 + (ch - 'A' + 1);
                else if (ch >= 'a' && ch <= 'z') col = col * 26 + (ch - 'a' + 1);
                else break;
            }
            return col - 1;
        }
    }
}
