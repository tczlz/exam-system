using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ExamSystem.Server
{
    /// <summary>
    /// 纯 .NET 导出：同一份资料包 JSON 同时生成 Word（OpenXML）与 PDF（MigraDoc/PDFsharp）。
    /// 不再依赖 Python、Word COM 或 LibreOffice。
    /// </summary>
    public static class ExportDotNet
    {
        public static byte[] BuildPackage(string json, string format, out string error)
        {
            error = null;
            try
            {
                var data = Conv.Obj(json);
                if (data == null || data.Count == 0) { error = "导出数据为空"; return null; }
                string title = Conv.Get<string>(data, "paperTitle", "试卷");
                var students = Conv.List(data, "students");
                bool pdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);

                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    {
                        foreach (var st in students)
                        {
                            string code = Conv.Get<string>(st, "code", "");
                            string name = Conv.Get<string>(st, "name", "");
                            string file = SafeName(code + "-" + name + "-答卷") + (pdf ? ".pdf" : ".docx");
                            var bytes = pdf ? BuildPdf(data, st, "student") : BuildDocx(data, st, "student");
                            AddEntry(zip, file, bytes);
                        }
                        AddEntry(zip, SafeName(title) + "-空白卷" + (pdf ? ".pdf" : ".docx"), pdf ? BuildPdf(data, null, "blank") : BuildDocx(data, null, "blank"));
                        AddEntry(zip, SafeName(title) + "-答案卷" + (pdf ? ".pdf" : ".docx"), pdf ? BuildPdf(data, null, "answer") : BuildDocx(data, null, "answer"));
                    }
                    return ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                error = "纯 .NET 文档生成失败：" + ex.Message;
                return null;
            }
        }

        private static void AddEntry(ZipArchive zip, string name, byte[] bytes)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var s = e.Open()) s.Write(bytes, 0, bytes.Length);
        }

        private static string SafeName(string s)
        {
            var name = (s ?? "").Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace('/', '_').Replace('\\', '_').Trim(' ', '.');
            return string.IsNullOrEmpty(name) ? "未命名" : name;
        }

        // ============================ Word（OpenXML） ============================

        private static byte[] BuildDocx(Dictionary<string, object> data, Dictionary<string, object> student, string kind)
        {
            using (var ms = new MemoryStream())
            {
                using (var doc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document))
                {
                    var main = doc.AddMainDocumentPart();
                    main.Document = new W.Document(new Body());
                    var body = main.Document.Body;
                    int imageNo = 1;

                    AddTitle(body, Conv.Get<string>(data, "paperTitle", "试卷"));

                    // 三行考生信息表；空白卷/答案卷学生与评卷人信息留空。
                    var meta = new W.Table();
                    var tblPr = new TableProperties(
                        new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                        new TableLayout { Type = TableLayoutValues.Fixed },
                        new TableBorders(
                            new TopBorder { Val = BorderValues.Single, Size = 4, Color = "333333" },
                            new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "333333" },
                            new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "333333" },
                            new RightBorder { Val = BorderValues.Single, Size = 4, Color = "333333" },
                            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "333333" },
                            new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "333333" }));
                    meta.Append(tblPr);
                    var grid = new TableGrid(
                        new GridColumn { Width = "3200" },
                        new GridColumn { Width = "3200" },
                        new GridColumn { Width = "3600" });
                    meta.Append(grid);

                    string code = student == null ? "" : Conv.Get<string>(student, "code", "");
                    string name = student == null ? "" : Conv.Get<string>(student, "name", "");
                    string cls = student == null ? "" : Conv.Get<string>(student, "className", "");
                    string examDate = Conv.Get<string>(data, "examDate", "");
                    decimal paperMax = Conv.Get<decimal>(data, "paperMax", 0m);
                    decimal total = student == null ? 0m : Conv.Get<decimal>(student, "total", 0m);
                    string reviewerText = Conv.Get<string>(data, "reviewerText", "");
                    string reviewerImage = Conv.Get<string>(data, "reviewerImage", "");

                    AddMetaRow(meta, main, "考生姓名：" + (kind == "student" ? name : ""), "学号：" + (kind == "student" ? code : ""), "班级：" + (kind == "student" ? cls : ""), "", ref imageNo);
                    AddMetaRow(meta, main, "考试时间：" + examDate, "", "试卷满分：" + ScoreText(paperMax) + " 分", "", ref imageNo);
                    AddMetaRow(meta, main,
                        "试卷总得分：" + (kind == "student" ? ScoreText(total) : "") + " / " + ScoreText(paperMax),
                        "",
                        "评卷人：" + (kind == "student" ? reviewerText : ""),
                        kind == "student" ? reviewerImage : "", ref imageNo);
                    body.Append(meta);
                    body.Append(new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "120" })));

                    int sectionNo = 0;
                    foreach (var block in Conv.List(data, "blocks"))
                    {
                        sectionNo++;
                        string sectionName = Conv.Get<string>(block, "name", "");
                        decimal sectionMax = Conv.Get<decimal>(block, "max", 0m);
                        var p = new W.Paragraph();
                        p.Append(new W.ParagraphProperties(
                            new W.SpacingBetweenLines { Before = "240", After = "80" },
                            new W.ParagraphBorders(new W.BottomBorder { Val = BorderValues.Single, Size = 4, Color = "D0D0D0" })));
                        p.Append(Run(sectionName, true, 24, "000000", "宋体"));
                        p.Append(Run("　本大题得分：" + (kind == "student" ? ScoreText(SectionScore(student, block)) : "") + " / " + ScoreText(sectionMax), false, 20, "0B5CAD", "宋体"));
                        body.Append(p);

                        int no = 0;
                        foreach (var item in Conv.List(block, "items"))
                        {
                            no++;
                            decimal full = Conv.Get<decimal>(item, "score", 0m);
                            var stem = new W.Paragraph();
                            stem.Append(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "40" }, new W.KeepNext()));
                            stem.Append(Run(no + ". ", false, 21, "000000", "宋体"));
                            AppendWordRich(main, stem, Conv.List(item, "stem"), ref imageNo, false);
                            stem.Append(Run("（" + ScoreText(full) + " 分）", false, 19, "555555", "宋体"));
                            body.Append(stem);

                            AppendWordOptions(body, main, Conv.Get<string>(item, "qtype", "single"), Conv.List(item, "options"), ref imageNo);

                            if (kind == "student")
                            {
                                var ans = FindAnswer(student, Conv.Get<string>(item, "qid", ""));
                                if (ans != null)
                                {
                                    var ap = new W.Paragraph();
                                    ap.Append(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "20" }));
                                    ap.Append(Run("考生答案：", true, 20, "1E3A8A", "宋体"));
                                    AppendWordRich(main, ap, Conv.List(ans, "parts"), ref imageNo, false);
                                    body.Append(ap);
                                }
                                var std = new W.Paragraph();
                                std.Append(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "20" }));
                                std.Append(Run("标准答案：", true, 19, "166534", "宋体"));
                                AppendWordRich(main, std, Conv.List(item, "std"), ref imageNo, false);
                                body.Append(std);
                                var sp = new W.Paragraph(new W.ParagraphProperties(new W.Justification { Val = JustificationValues.Right }));
                                sp.Append(Run("小题得分：" + (ans == null ? "0" : ScoreText(Conv.Get<decimal>(ans, "got", 0m))), true, 20, "0B5CAD", "宋体"));
                                sp.Append(Run(" / " + ScoreText(full) + " 分", false, 19, "333333", "宋体"));
                                body.Append(sp);
                            }
                            else if (kind == "answer")
                            {
                                var std = new W.Paragraph();
                                std.Append(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "40" }));
                                std.Append(Run("答案：", true, 20, "166534", "宋体"));
                                AppendWordRich(main, std, Conv.List(item, "std"), ref imageNo, false);
                                body.Append(std);
                            }
                            else
                            {
                                // 空白卷：保留与考生卷一致的作答区
                                string qtype = Conv.Get<string>(item, "qtype", "single");
                                int lines = (qtype == "term" || qtype == "short" || qtype == "essay" || qtype == "solution" || qtype == "calc") ? 4 : (qtype == "fill" ? 2 : 1);
                                AddWriteArea(body, lines);
                            }
                        }
                    }

                    var foot = new W.Paragraph(new W.ParagraphProperties(
                        new W.SpacingBetweenLines { Before = "240" },
                        new W.Justification { Val = JustificationValues.Right }));
                    foot.Append(Run("试卷总得分：", false, 20, "000000", "宋体"));
                    foot.Append(Run(kind == "student" ? ScoreText(total) : "", true, 32, "C00000", "宋体"));
                    foot.Append(Run(" / " + ScoreText(paperMax), false, 20, "333333", "宋体"));
                    body.Append(foot);

                    body.Append(new SectionProperties(
                        new PageSize { Width = 11906, Height = 16838 },
                        new PageMargin { Top = 1134, Right = 1134, Bottom = 1134, Left = 1134, Header = 720, Footer = 720, Gutter = 0 }));
                    main.Document.Save();
                }
                return ms.ToArray();
            }
        }

        private static void AddTitle(Body body, string title)
        {
            var p = new W.Paragraph(new W.ParagraphProperties(new W.Justification { Val = JustificationValues.Center }, new W.SpacingBetweenLines { After = "240" }));
            p.Append(Run(title, true, 32, "000000", "宋体"));
            body.Append(p);
        }

        private static void AddMetaRow(W.Table table, MainDocumentPart main, string c1, string c2, string c3, string reviewerImage, ref int imageNo)
        {
            var row = new W.TableRow(new W.TableRowProperties(new W.TableRowHeight { Val = 440, HeightType = HeightRuleValues.AtLeast }));
            row.Append(Cell(c1));
            row.Append(Cell(c2));
            var c = Cell(c3);
            if (!string.IsNullOrEmpty(reviewerImage))
            {
                // 评卷人签名图片放在第三格；图片过大时按 1.6cm 高度缩放。
                var p = new W.Paragraph();
                var bytes = TryBase64(reviewerImage);
                if (bytes != null && bytes.Length > 0)
                {
                    var img = new W.Run();
                    AddWordImage(main, img, bytes, imageNo++, 1600000);
                    p.Append(img);
                }
                c.Append(p);
            }
            row.Append(c);
            table.Append(row);
        }

        private static TableCell Cell(string text)
        {
            var cell = new TableCell(new TableCellProperties(
                new TableCellWidth { Width = "3200", Type = TableWidthUnitValues.Dxa },
                new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center }));
            var p = new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" }));
            p.Append(Run(text ?? "", false, 19, "000000", "宋体"));
            cell.Append(p);
            return cell;
        }

        private static void AddWriteArea(Body body, int lines)
        {
            var label = new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "40" }));
            label.Append(Run("作答：", true, 20, "475569", "宋体"));
            body.Append(label);

            var table = new W.Table();
            var pr = new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Nil },
                    new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                    new LeftBorder { Val = BorderValues.Nil },
                    new RightBorder { Val = BorderValues.Nil },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                    new InsideVerticalBorder { Val = BorderValues.Nil }));
            table.Append(pr);
            table.Append(new TableGrid(new GridColumn { Width = "10000" }));
            for (int i = 0; i < Math.Max(1, lines); i++)
            {
                var row = new W.TableRow(new W.TableRowProperties(new W.TableRowHeight { Val = 420, HeightType = HeightRuleValues.AtLeast }));
                var cell = new TableCell();
                cell.Append(new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" })));
                row.Append(cell);
                table.Append(row);
            }
            // 用 1x1 表格承载作答区，段落本身不承担分页样式；调用处直接 Append。
            body.Append(table);
            body.Append(new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "80" })));
        }

        private static void AppendWordOptions(Body body, MainDocumentPart main, string qtype, List<Dictionary<string, object>> opts, ref int imageNo)
        {
            if (qtype == "judge")
            {
                var p = new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "40" }, new W.Indentation { Left = "420" }));
                p.Append(Run("A. 正确    B. 错误", false, 20, "000000", "宋体"));
                body.Append(p);
                return;
            }
            if (qtype != "single" && qtype != "multi") return;
            foreach (var o in opts)
            {
                var p = new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "20" }, new W.Indentation { Left = "420" }));
                p.Append(Run(Conv.Get<string>(o, "key", "") + ". ", false, 20, "000000", "宋体"));
                AppendWordRich(main, p, Conv.List(o, "text"), ref imageNo, false);
                body.Append(p);
            }
        }

        private static void AppendWordRich(MainDocumentPart main, W.Paragraph p, List<Dictionary<string, object>> parts, ref int imageNo, bool muted)
        {
            if (parts == null) return;
            foreach (var part in parts)
            {
                string type = Conv.Get<string>(part, "type", "text");
                if (type == "image")
                {
                    var bytes = TryBase64(Conv.Get<string>(part, "data", ""));
                    if (bytes != null && bytes.Length > 0)
                    {
                        var run = new W.Run();
                        AddWordImage(main, run, bytes, imageNo++, 0);
                        p.Append(run);
                    }
                }
                else
                {
                    string text = Conv.Get<string>(part, "text", "");
                    bool gray = muted || Conv.Get<bool>(part, "muted", false);
                    p.Append(Run(text, false, 20, gray ? "777777" : "000000", "宋体"));
                }
            }
        }

        private static W.Run Run(string text, bool bold, int halfPoints, string color, string font)
        {
            var r = new W.Run();
            var rp = new W.RunProperties(
                new W.RunFonts { Ascii = font, HighAnsi = font, EastAsia = font },
                new W.FontSize { Val = halfPoints.ToString() },
                new W.FontSizeComplexScript { Val = halfPoints.ToString() },
                new W.Color { Val = color });
            if (bold) rp.Append(new W.Bold());
            r.Append(rp);
            r.Append(new W.Text(text ?? "") { Space = SpaceProcessingModeValues.Preserve });
            return r;
        }

        private static void AddWordImage(MainDocumentPart main, W.Run run, byte[] bytes, int imageNo, long maxHeightEmu)
        {
            if (main == null || bytes == null || bytes.Length == 0) return;
            try
            {
                ImagePartType type = ImagePartType.Png;
                string ext = ".png";
                using (var probe = System.Drawing.Image.FromStream(new MemoryStream(bytes)))
                {
                    if (probe.RawFormat.Guid == ImageFormat.Jpeg.Guid) { type = ImagePartType.Jpeg; ext = ".jpg"; }
                    else if (probe.RawFormat.Guid == ImageFormat.Gif.Guid) { type = ImagePartType.Gif; ext = ".gif"; }
                    else if (probe.RawFormat.Guid == ImageFormat.Bmp.Guid) { type = ImagePartType.Bmp; ext = ".bmp"; }
                }
                var part = main.AddImagePart(type);
                string relId = main.GetIdOfPart(part);
                using (var s = new MemoryStream(bytes)) part.FeedData(s);

                long cx, cy;
                using (var img = System.Drawing.Image.FromStream(new MemoryStream(bytes)))
                {
                    double maxW = 5.9 * 914400; // 约 15cm
                    double ratio = (double)img.Height / Math.Max(1, img.Width);
                    cx = (long)Math.Min(maxW, img.Width * 9525.0);
                    cy = (long)(cx * ratio);
                    if (maxHeightEmu > 0 && cy > maxHeightEmu)
                    {
                        double scale = (double)maxHeightEmu / cy;
                        cx = (long)(cx * scale); cy = maxHeightEmu;
                    }
                }

                var drawing = new W.Drawing(
                    new DW.Inline(
                        new DW.Extent { Cx = cx, Cy = cy },
                        new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                        new DW.DocProperties { Id = (uint)imageNo, Name = "图片" + imageNo },
                        new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                        new A.Graphic(
                            new A.GraphicData(
                                new A.Picture(
                                    new A.NonVisualPictureProperties(
                                        new A.NonVisualDrawingProperties { Id = (uint)imageNo, Name = "图片" + imageNo },
                                        new A.NonVisualPictureDrawingProperties()),
                                    new A.BlipFill(new A.Blip { Embed = relId }, new A.Stretch(new A.FillRectangle())),
                                    new A.ShapeProperties(
                                        new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                                        new A.PresetGeometry { Preset = A.ShapeTypeValues.Rectangle })))
                            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" })
                    )
                    { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 }
                );
                run.Append(drawing);
            }
            catch { }
        }

        private static decimal SectionScore(Dictionary<string, object> student, Dictionary<string, object> block)
        {
            if (student == null || block == null) return 0m;
            decimal sum = 0m;
            foreach (var item in Conv.List(block, "items"))
            {
                var ans = FindAnswer(student, Conv.Get<string>(item, "qid", ""));
                if (ans != null) sum += Conv.Get<decimal>(ans, "got", 0m);
            }
            return sum;
        }

        private static Dictionary<string, object> FindAnswer(Dictionary<string, object> student, string qid)
        {
            if (student == null || !student.ContainsKey("answers")) return null;
            var map = student["answers"] as Dictionary<string, object>;
            if (map == null || !map.ContainsKey(qid)) return null;
            return map[qid] as Dictionary<string, object>;
        }

        private static byte[] TryBase64(string s)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(s)) return null;
                var comma = s.IndexOf(',');
                if (s.StartsWith("data:") && comma > 0) s = s.Substring(comma + 1);
                return Convert.FromBase64String(s);
            }
            catch { return null; }
        }

        private static string ScoreText(decimal v)
        {
            return Scorer.Round1(v).ToString("0.#");
        }

        // ============================ PDF（MigraDoc） ============================

        private static byte[] BuildPdf(Dictionary<string, object> data, Dictionary<string, object> student, string kind)
        {
            string temp = Path.Combine(Path.GetTempPath(), "ExamPdf_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                var doc = new MigraDoc.DocumentObjectModel.Document();
                doc.DefaultPageSetup.PageFormat = PageFormat.A4;
                doc.DefaultPageSetup.Orientation = Orientation.Portrait;
                doc.DefaultPageSetup.TopMargin = Unit.FromCentimeter(2.0);
                doc.DefaultPageSetup.BottomMargin = Unit.FromCentimeter(1.8);
                doc.DefaultPageSetup.LeftMargin = Unit.FromCentimeter(2.0);
                doc.DefaultPageSetup.RightMargin = Unit.FromCentimeter(2.0);

                var normal = doc.Styles["Normal"];
                normal.Font.Name = "仿宋";
                normal.Font.Size = 10.5;
                normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
                normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.AtLeast;
                normal.ParagraphFormat.LineSpacing = Unit.FromPoint(15);

                var sec = doc.AddSection();
                AddPdfTitle(sec, Conv.Get<string>(data, "paperTitle", "试卷"));
                AddPdfMeta(sec, data, student, kind, temp);
                sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);

                int sectionNo = 0;
                foreach (var block in Conv.List(data, "blocks"))
                {
                    sectionNo++;
                    string sectionName = Conv.Get<string>(block, "name", "");
                    decimal sectionMax = Conv.Get<decimal>(block, "max", 0m);
                    var sp = sec.AddParagraph();
                    sp.Format.SpaceBefore = Unit.FromPoint(8);
                    sp.Format.SpaceAfter = Unit.FromPoint(4);
                    sp.Format.KeepWithNext = true;
                    sp.Format.Borders.Bottom.Width = Unit.FromPoint(0.5);
                    sp.Format.Borders.Bottom.Color = Colors.LightGray;
                    var st = sp.AddFormattedText(sectionName, TextFormat.Bold);
                    st.Font.Size = 12;
                    sp.AddText("　本大题得分：" + (kind == "student" ? ScoreText(SectionScore(student, block)) : "") + " / " + ScoreText(sectionMax));

                    int no = 0;
                    foreach (var item in Conv.List(block, "items"))
                    {
                        no++;
                        decimal full = Conv.Get<decimal>(item, "score", 0m);
                        var q = sec.AddParagraph();
                        q.Format.SpaceBefore = Unit.FromPoint(4);
                        q.Format.SpaceAfter = Unit.FromPoint(2);
                        q.Format.KeepWithNext = true;
                        q.AddFormattedText(no + ". ", TextFormat.Bold);
                        AddPdfRich(sec, q, Conv.List(item, "stem"), temp);
                        var qscore = q.AddFormattedText("（" + ScoreText(full) + " 分）");
                        qscore.Font.Size = 9;

                        AppendPdfOptions(sec, Conv.Get<string>(item, "qtype", "single"), Conv.List(item, "options"), temp);

                        if (kind == "student")
                        {
                            var ans = FindAnswer(student, Conv.Get<string>(item, "qid", ""));
                            var ap = sec.AddParagraph();
                            ap.Format.LeftIndent = Unit.FromCentimeter(0.3);
                            ap.Format.SpaceAfter = Unit.FromPoint(2);
                            ap.AddFormattedText("考生答案：", TextFormat.Bold);
                            if (ans != null) AddPdfRich(sec, ap, Conv.List(ans, "parts"), temp);
                            else ap.AddText("（未作答）");

                            var std = sec.AddParagraph();
                            std.Format.LeftIndent = Unit.FromCentimeter(0.3);
                            std.Format.SpaceAfter = Unit.FromPoint(2);
                            std.AddFormattedText("标准答案：", TextFormat.Bold);
                            AddPdfRich(sec, std, Conv.List(item, "std"), temp);

                            var score = sec.AddParagraph();
                            score.Format.Alignment = ParagraphAlignment.Right;
                            score.Format.SpaceAfter = Unit.FromPoint(2);
                            var qst = score.AddFormattedText("小题得分：" + (ans == null ? "0" : ScoreText(Conv.Get<decimal>(ans, "got", 0m))) + " / " + ScoreText(full) + " 分");
                            qst.Font.Size = 9.5;
                        }
                        else if (kind == "answer")
                        {
                            var std = sec.AddParagraph();
                            std.Format.LeftIndent = Unit.FromCentimeter(0.3);
                            std.Format.SpaceAfter = Unit.FromPoint(2);
                            std.AddFormattedText("答案：", TextFormat.Bold);
                            AddPdfRich(sec, std, Conv.List(item, "std"), temp);
                        }
                        else
                        {
                            string qtype = Conv.Get<string>(item, "qtype", "single");
                            int lines = (qtype == "term" || qtype == "short" || qtype == "essay" || qtype == "solution" || qtype == "calc") ? 4 : (qtype == "fill" ? 2 : 1);
                            var wa = sec.AddParagraph();
                            wa.Format.SpaceBefore = Unit.FromPoint(2);
                            wa.Format.SpaceAfter = Unit.FromPoint(2);
                            var wtxt = wa.AddFormattedText("作答：");
                            wtxt.Font.Color = Colors.Gray;
                            var wt = sec.AddTable();
                            wt.Borders.Width = 0;
                            wt.AddColumn(Unit.FromCentimeter(16.4));
                            for (int i = 0; i < lines; i++)
                            {
                                var row = wt.AddRow();
                                row.Height = Unit.FromCentimeter(0.85);
                                row.Cells[0].Borders.Bottom.Width = Unit.FromPoint(0.5);
                                row.Cells[0].Borders.Bottom.Color = Colors.LightGray;
                            }
                            sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
                        }
                    }
                }

                var foot = sec.AddParagraph();
                foot.Format.SpaceBefore = Unit.FromPoint(10);
                foot.Format.Borders.Top.Width = Unit.FromPoint(0.5);
                foot.Format.Borders.Top.Color = Colors.Gray;
                foot.Format.Alignment = ParagraphAlignment.Right;
                foot.AddText("试卷总得分：");
                if (kind == "student")
                {
                    var ft = foot.AddFormattedText(ScoreText(Conv.Get<decimal>(student, "total", 0m)), TextFormat.Bold);
                    ft.Font.Size = 15;
                    ft.Font.Color = Colors.Red;
                }
                foot.AddText(" / " + ScoreText(Conv.Get<decimal>(data, "paperMax", 0m)));

                var renderer = new PdfDocumentRenderer(true, PdfFontEmbedding.Always);
                renderer.Document = doc;
                renderer.RenderDocument();
                using (var ms = new MemoryStream())
                {
                    renderer.PdfDocument.Save(ms, false);
                    return ms.ToArray();
                }
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        private static void AddPdfTitle(Section sec, string title)
        {
            var p = sec.AddParagraph();
            p.Format.Alignment = ParagraphAlignment.Center;
            p.Format.SpaceAfter = Unit.FromPoint(10);
            var t = p.AddFormattedText(title, TextFormat.Bold);
            t.Font.Size = 16;
        }

        private static void AddPdfMeta(Section sec, Dictionary<string, object> data, Dictionary<string, object> student, string kind, string temp)
        {
            var table = sec.AddTable();
            table.Borders.Width = Unit.FromPoint(0.5);
            table.Borders.Color = Colors.Black;
            table.AddColumn(Unit.FromCentimeter(5.2));
            table.AddColumn(Unit.FromCentimeter(5.2));
            table.AddColumn(Unit.FromCentimeter(5.8));
            string code = student == null ? "" : Conv.Get<string>(student, "code", "");
            string name = student == null ? "" : Conv.Get<string>(student, "name", "");
            string cls = student == null ? "" : Conv.Get<string>(student, "className", "");
            string examDate = Conv.Get<string>(data, "examDate", "");
            decimal paperMax = Conv.Get<decimal>(data, "paperMax", 0m);
            decimal total = student == null ? 0m : Conv.Get<decimal>(student, "total", 0m);
            string reviewerText = Conv.Get<string>(data, "reviewerText", "");
            string reviewerImage = Conv.Get<string>(data, "reviewerImage", "");

            AddPdfMetaRow(table, "考生姓名：" + (kind == "student" ? name : ""), "学号：" + (kind == "student" ? code : ""), "班级：" + (kind == "student" ? cls : ""));
            AddPdfMetaRow(table, "考试时间：" + examDate, "", "试卷满分：" + ScoreText(paperMax) + " 分");
            AddPdfMetaRow(table,
                "试卷总得分：" + (kind == "student" ? ScoreText(total) : "") + " / " + ScoreText(paperMax),
                "",
                "评卷人：" + (kind == "student" ? reviewerText : ""),
                kind == "student" ? reviewerImage : "", temp);
        }

        private static void AddPdfMetaRow(MigraDoc.DocumentObjectModel.Tables.Table table, string c1, string c2, string c3, string reviewerImage = "", string temp = "")
        {
            var row = table.AddRow();
            row.Height = Unit.FromCentimeter(0.75);
            row.Cells[0].AddParagraph(c1).Format.Font.Size = 9.5;
            row.Cells[1].AddParagraph(c2).Format.Font.Size = 9.5;
            var cell = row.Cells[2];
            var p = cell.AddParagraph(c3);
            p.Format.Font.Size = 9.5;
            if (!string.IsNullOrEmpty(reviewerImage))
            {
                var bytes = TryBase64(reviewerImage);
                if (bytes != null && bytes.Length > 0)
                {
                    var file = Path.Combine(temp, "reviewer_" + Guid.NewGuid().ToString("N") + ".png");
                    File.WriteAllBytes(file, bytes);
                    var img = p.AddImage(file);
                    img.LockAspectRatio = true;
                    img.Height = Unit.FromCentimeter(0.65);
                }
            }
        }

        private static void AppendPdfOptions(Section sec, string qtype, List<Dictionary<string, object>> opts, string temp)
        {
            if (qtype == "judge")
            {
                var p = sec.AddParagraph();
                p.Format.LeftIndent = Unit.FromCentimeter(0.7);
                p.Format.SpaceAfter = Unit.FromPoint(1);
                p.AddText("A. 正确    B. 错误");
                return;
            }
            if (qtype != "single" && qtype != "multi") return;
            foreach (var o in opts)
            {
                var p = sec.AddParagraph();
                p.Format.LeftIndent = Unit.FromCentimeter(0.7);
                p.Format.SpaceAfter = Unit.FromPoint(1);
                p.AddText(Conv.Get<string>(o, "key", "") + ". ");
                AddPdfRich(sec, p, Conv.List(o, "text"), temp);
            }
        }

        private static void AddPdfRich(MigraDoc.DocumentObjectModel.Section sec, MigraDoc.DocumentObjectModel.Paragraph p, List<Dictionary<string, object>> parts, string temp)
        {
            if (parts == null) return;
            foreach (var part in parts)
            {
                string type = Conv.Get<string>(part, "type", "text");
                if (type == "image")
                {
                    var bytes = TryBase64(Conv.Get<string>(part, "data", ""));
                    if (bytes != null && bytes.Length > 0)
                    {
                        var file = Path.Combine(temp, "img_" + Guid.NewGuid().ToString("N") + ".png");
                        File.WriteAllBytes(file, bytes);
                        var ip = sec.AddParagraph();
                        ip.Format.SpaceBefore = Unit.FromPoint(2);
                        ip.Format.SpaceAfter = Unit.FromPoint(2);
                        var img = ip.AddImage(file);
                        img.LockAspectRatio = true;
                        img.Width = Unit.FromCentimeter(14);
                    }
                }
                else
                {
                    string text = Conv.Get<string>(part, "text", "");
                    bool muted = Conv.Get<bool>(part, "muted", false);
                    var ft = p.AddFormattedText(text);
                    if (muted) ft.Font.Color = Colors.Gray;
                }
            }
        }
    }
}
