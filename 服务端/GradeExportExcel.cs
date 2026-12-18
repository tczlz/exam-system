using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Xml;

namespace ExamSystem.Server
{
    internal sealed class GradeSectionInfo
    {
        public string QType;
        public string Name;
        public decimal MaxScore;
    }

    internal sealed class GradeStudentRow
    {
        public string Code;
        public string Name;
        public string Major;
        public string ClassName;
        public string ExamName;
        public string Status;
        public decimal? TotalScore;
        public Dictionary<string, decimal> SectionScores = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>生成成绩导出的 .xlsx 文件，不依赖 Excel 或第三方组件。</summary>
    internal static class GradeExportExcel
    {
        public static byte[] Build(string sheetName, IList<GradeSectionInfo> sections, IList<GradeStudentRow> rows)
        {
            var data = new byte[0];
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    Add(zip, "[Content_Types].xml", ContentTypes());
                    Add(zip, "_rels/.rels", RootRels());
                    Add(zip, "xl/workbook.xml", Workbook(sheetName));
                    Add(zip, "xl/_rels/workbook.xml.rels", WorkbookRels());
                    Add(zip, "xl/styles.xml", Styles());
                    Add(zip, "xl/worksheets/sheet1.xml", Sheet(sections, rows));
                }
                data = ms.ToArray();
            }
            return data;
        }

        private static void Add(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var stream = entry.Open())
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        private static string ContentTypes()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
                + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
                + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
                + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
                + "</Types>";
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>"
                + "</Relationships>";
        }

        private static string Workbook(string sheetName)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" "
                + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
                + "<sheets><sheet name=\"" + X(CleanSheetName(sheetName)) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets>"
                + "</workbook>";
        }

        private static string WorkbookRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
                + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>"
                + "</Relationships>";
        }

        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
                + "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
                + "<fonts count=\"2\">"
                + "<font><sz val=\"10\"/><name val=\"微软雅黑\"/><family val=\"2\"/></font>"
                + "<font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"微软雅黑\"/><family val=\"2\"/></font>"
                + "</fonts>"
                + "<fills count=\"3\">"
                + "<fill><patternFill patternType=\"none\"/></fill>"
                + "<fill><patternFill patternType=\"gray125\"/></fill>"
                + "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF2F6FD0\"/><bgColor indexed=\"64\"/></patternFill></fill>"
                + "</fills>"
                + "<borders count=\"2\">"
                + "<border><left/><right/><top/><bottom/><diagonal/></border>"
                + "<border><left style=\"thin\"><color rgb=\"FFD5DCE8\"/></left><right style=\"thin\"><color rgb=\"FFD5DCE8\"/></right>"
                + "<top style=\"thin\"><color rgb=\"FFD5DCE8\"/></top><bottom style=\"thin\"><color rgb=\"FFD5DCE8\"/></bottom><diagonal/></border>"
                + "</borders>"
                + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
                + "<cellXfs count=\"4\">"
                + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>"
                + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\"/></xf>"
                + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>"
                + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"right\" vertical=\"center\"/></xf>"
                + "</cellXfs>"
                + "<cellStyles count=\"1\"><cellStyle name=\"常规\" xfId=\"0\" builtinId=\"0\"/></cellStyles>"
                + "</styleSheet>";
        }

        private static string Sheet(IList<GradeSectionInfo> sections, IList<GradeStudentRow> rows)
        {
            var headers = new List<string> { "学号", "姓名", "专业", "班级", "考试名称", "状态" };
            foreach (var sec in sections) headers.Add(sec.Name + "得分");
            headers.Add("总分");
            int lastCol = headers.Count;

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<dimension ref=\"A1:").Append(Col(lastCol)).Append(Math.Max(1, rows.Count + 1)).Append("\"/>");
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            sb.Append("<sheetFormatPr defaultRowHeight=\"18\"/>");

            var widths = new List<double>();
            for (int i = 0; i < headers.Count; i++)
            {
                double chars = DisplayWidth(headers[i]);
                if (i < 4) chars = Math.Max(chars, 10);
                if (i == 4) chars = Math.Max(chars, 24);
                widths.Add(Math.Min(42, chars * 1.9 + 4));
            }
            foreach (var row in rows)
            {
                var values = new List<string> { row.Code, row.Name, row.Major, row.ClassName, "", row.Status };
                for (int i = 0; i < sections.Count; i++) values.Add("");
                values.Add("");
                for (int i = 0; i < values.Count && i < widths.Count; i++)
                    widths[i] = Math.Max(widths[i], Math.Min(42, DisplayWidth(values[i]) * 1.9 + 4));
            }

            sb.Append("<cols>");
            for (int i = 0; i < widths.Count; i++)
                sb.Append("<col min=\"").Append(i + 1).Append("\" max=\"").Append(i + 1)
                  .Append("\" width=\"").Append(widths[i].ToString("0.##", CultureInfo.InvariantCulture))
                  .Append("\" customWidth=\"1\"/>");
            sb.Append("</cols><sheetData>");

            sb.Append("<row r=\"1\" ht=\"28\" customHeight=\"1\">");
            for (int i = 0; i < headers.Count; i++)
                sb.Append(StringCell(Col(i + 1) + "1", headers[i], 1));
            sb.Append("</row>");

            for (int ri = 0; ri < rows.Count; ri++)
            {
                var row = rows[ri];
                int r = ri + 2;
                sb.Append("<row r=\"").Append(r).Append("\" ht=\"22\" customHeight=\"1\">");
                sb.Append(StringCell("A" + r, row.Code, 2));
                sb.Append(StringCell("B" + r, row.Name, 2));
                sb.Append(StringCell("C" + r, row.Major, 2));
                sb.Append(StringCell("D" + r, row.ClassName, 2));
                sb.Append(StringCell("E" + r, row.ExamName, 2));
                sb.Append(StringCell("F" + r, row.Status, 2));

                for (int i = 0; i < sections.Count; i++)
                {
                    decimal score;
                    int col = 7 + i;
                    if (row.SectionScores.TryGetValue(sections[i].QType, out score))
                        sb.Append(NumberCell(Col(col) + r, score));
                    else
                        sb.Append("<c r=\"").Append(Col(col)).Append(r).Append("\" s=\"3\"/>");
                }

                int totalCol = 7 + sections.Count;
                if (row.TotalScore.HasValue)
                    sb.Append(NumberCell(Col(totalCol) + r, row.TotalScore.Value));
                else
                    sb.Append("<c r=\"").Append(Col(totalCol)).Append(r).Append("\" s=\"3\"/>");
                sb.Append("</row>");
            }

            sb.Append("</sheetData>");
            sb.Append("<autoFilter ref=\"A1:").Append(Col(lastCol)).Append(Math.Max(1, rows.Count + 1)).Append("\"/>");
            sb.Append("<pageMargins left=\"0.3\" right=\"0.3\" top=\"0.4\" bottom=\"0.4\" header=\"0.2\" footer=\"0.2\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        private static string StringCell(string reference, string value, int style)
        {
            if (string.IsNullOrEmpty(value))
                return "<c r=\"" + reference + "\" s=\"" + style + "\"/>";
            return "<c r=\"" + reference + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">"
                + X(value) + "</t></is></c>";
        }

        private static string NumberCell(string reference, decimal value)
        {
            return "<c r=\"" + reference + "\" s=\"3\"><v>"
                + value.ToString("0.##", CultureInfo.InvariantCulture)
                + "</v></c>";
        }

        private static string Col(int index)
        {
            var sb = new StringBuilder();
            while (index > 0)
            {
                int n = (index - 1) % 26;
                sb.Insert(0, (char)('A' + n));
                index = (index - 1) / 26;
            }
            return sb.ToString();
        }

        private static double DisplayWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            double width = 0;
            foreach (char c in text) width += c > 255 ? 2 : 1;
            return width;
        }

        private static string CleanSheetName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "成绩";
            var sb = new StringBuilder();
            foreach (char c in name)
            {
                if (c == '[' || c == ']' || c == ':' || c == '*' || c == '?' || c == '/' || c == '\\') continue;
                sb.Append(c);
            }
            var cleaned = sb.ToString().Trim();
            if (cleaned.Length == 0) cleaned = "成绩";
            if (cleaned.Length > 31) cleaned = cleaned.Substring(0, 31);
            return cleaned;
        }

        private static string X(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
                if (ExamSystem.Common.XmlCompat.IsXmlChar(c)) sb.Append(c);
            return SecurityElement.Escape(sb.ToString());
        }
    }
}
