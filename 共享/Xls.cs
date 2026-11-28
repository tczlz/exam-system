using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ExamSystem.Common
{
    /// <summary>
    /// 极简 .xls（BIFF5/BIFF8，OLE2 复合文档）只读解析器，不依赖 Excel 或第三方库。
    /// 只取单元格文本，用于题库导入；不做样式、公式计算。
    /// </summary>
    public class XlsSheet
    {
        public string Name = "";
        public readonly Dictionary<int, string> Cells = new Dictionary<int, string>(); // key = row * 256 + col

        public string Get(int row, int col)
        {
            string v;
            return Cells.TryGetValue(row * 256 + col, out v) ? v : null;
        }

        public int MaxRow
        {
            get { int m = 0; foreach (var k in Cells.Keys) { int r = k / 256; if (r > m) m = r; } return m; }
        }
    }

    public static class XlsReader
    {
        public static List<XlsSheet> Read(byte[] file)
        {
            var stream = CompoundFile.ReadStream(file, "Workbook");
            if (stream == null) stream = CompoundFile.ReadStream(file, "Book");
            if (stream == null) throw new InvalidDataException("不是有效的 Excel 97-2003 文件（缺少 Workbook 流）");
            return Biff.Parse(stream);
        }

        // ---------------- OLE2 复合文档 ----------------
        private static class CompoundFile
        {
            private sealed class DirEntry
            {
                public string Name;
                public byte Type;
                public int Start;
                public long Size;
            }

            public static byte[] ReadStream(byte[] file, string name)
            {
                int secSize = 1 << BitConverter.ToUInt16(file, 30);
                int miniSize = 1 << BitConverter.ToUInt16(file, 32);
                int fatCount = (int)BitConverter.ToUInt32(file, 44);
                int dirStart = (int)BitConverter.ToUInt32(file, 48);
                long miniCutoff = BitConverter.ToUInt32(file, 56);
                int miniFatStart = (int)BitConverter.ToUInt32(file, 60);
                int difatStart = (int)BitConverter.ToUInt32(file, 68);
                int difatCount = (int)BitConverter.ToUInt32(file, 72);

                // DIFAT
                var fatSectors = new List<int>();
                for (int i = 0; i < 109 && fatSectors.Count < fatCount; i++)
                {
                    int s = (int)BitConverter.ToUInt32(file, 76 + i * 4);
                    if (s >= 0 && s != -1) fatSectors.Add(s);
                }
                int next = difatStart;
                for (int n = 0; n < difatCount && next >= 0 && next != -1; n++)
                {
                    int off = Offset(next, secSize);
                    for (int i = 0; i < (secSize / 4) - 1; i++)
                    {
                        int s = (int)BitConverter.ToUInt32(file, off + i * 4);
                        if (s >= 0 && s != -1) fatSectors.Add(s);
                    }
                    next = (int)BitConverter.ToUInt32(file, off + secSize - 4);
                }

                var fat = new int[fatSectors.Count * (secSize / 4)];
                int p = 0;
                foreach (var s in fatSectors)
                {
                    int off = Offset(s, secSize);
                    for (int i = 0; i < secSize / 4; i++) fat[p++] = (int)BitConverter.ToUInt32(file, off + i * 4);
                }

                // 目录
                var entries = new List<DirEntry>();
                foreach (int s in Chain(dirStart, fat))
                {
                    int off = Offset(s, secSize);
                    for (int e = 0; e < secSize / 128; e++)
                    {
                        int ep = off + e * 128;
                        var de = new DirEntry
                        {
                            Name = Encoding.Unicode.GetString(file, ep, 64).TrimEnd('\0'),
                            Type = file[ep + 66],
                            Start = (int)BitConverter.ToUInt32(file, ep + 116),
                            Size = BitConverter.ToUInt32(file, ep + 120)
                        };
                        entries.Add(de);
                    }
                }
                if (entries.Count == 0) return null;

                DirEntry target = null;
                foreach (var de in entries)
                    if (de.Type == 2 && string.Equals(de.Name, name, StringComparison.OrdinalIgnoreCase)) { target = de; break; }
                if (target == null) return null;

                if (target.Size < miniCutoff)
                {
                    // 小流：走 MiniFAT + 根目录流
                    var miniFat = new int[0];
                    if (miniFatStart >= 0 && miniFatStart != -1)
                    {
                        var list = new List<int>();
                        foreach (int s in Chain(miniFatStart, fat))
                        {
                            int off = Offset(s, secSize);
                            for (int i = 0; i < secSize / 4; i++) list.Add((int)BitConverter.ToUInt32(file, off + i * 4));
                        }
                        miniFat = list.ToArray();
                    }
                    var root = entries[0];
                    var miniStream = ReadByChain(file, root.Start, fat, secSize, root.Size);
                    var outp = new List<byte>();
                    int cur = target.Start;
                    while (cur >= 0 && cur != -1 && outp.Count < target.Size)
                    {
                        int off = cur * miniSize;
                        int len = Math.Min(miniSize, (int)target.Size - outp.Count);
                        for (int i = 0; i < len; i++) outp.Add(miniStream[off + i]);
                        cur = cur < miniFat.Length ? miniFat[cur] : -1;
                    }
                    return outp.ToArray();
                }
                return ReadByChain(file, target.Start, fat, secSize, target.Size);
            }

            private static int Offset(int sector, int secSize) { return (sector + 1) * secSize; }

            private static IEnumerable<int> Chain(int start, int[] fat)
            {
                int cur = start, guard = 0;
                while (cur >= 0 && cur != -1 && guard++ < 1000000)
                {
                    yield return cur;
                    cur = cur < fat.Length ? fat[cur] : -1;
                }
            }

            private static byte[] ReadByChain(byte[] file, int start, int[] fat, int secSize, long size)
            {
                if (size > int.MaxValue) size = int.MaxValue;
                var res = new byte[size];
                int p = 0;
                foreach (int s in Chain(start, fat))
                {
                    int off = Offset(s, secSize);
                    int len = Math.Min(secSize, (int)size - p);
                    if (len <= 0) break;
                    Buffer.BlockCopy(file, off, res, p, len);
                    p += len;
                    if (p >= size) break;
                }
                return res;
            }
        }

        // ---------------- BIFF 记录 ----------------
        private static class Biff
        {
            public static List<XlsSheet> Parse(byte[] data)
            {
                var sheets = new List<XlsSheet>();
                var sst = new List<string>();
                var boundNames = new List<string>();
                var boundOffsets = new List<int>();
                XlsSheet cur = null;
                int biffVersion = 8;
                var pendingFormulaCell = new KeyValuePair<int, int>(-1, -1);

                int pos = 0;
                while (pos + 4 <= data.Length)
                {
                    int type = BitConverter.ToUInt16(data, pos);
                    int len = BitConverter.ToUInt16(data, pos + 2);
                    int body = pos + 4;
                    if (body + len > data.Length) break;

                    switch (type)
                    {
                        case 0x0809: // BOF
                            if (len >= 4)
                            {
                                int dt = BitConverter.ToUInt16(data, body + 2);
                                if (dt == 0x0010)
                                {
                                    cur = new XlsSheet();
                                    cur.Name = sheets.Count < boundNames.Count ? boundNames[sheets.Count] : ("Sheet" + (sheets.Count + 1));
                                    sheets.Add(cur);
                                }
                            }
                            break;
                        case 0x0085: // BOUNDSHEET
                            if (len >= 6)
                            {
                                boundOffsets.Add((int)BitConverter.ToUInt32(data, body));
                                boundNames.Add(ReadShortString(data, body + 6, len - 6, ref biffVersion));
                            }
                            break;
                        case 0x00FC: // SST
                            ReadSst(data, body, len, sst);
                            break;
                        case 0x003C: // CONTINUE（SST 续块已由 ReadSst 处理，此处忽略）
                            break;
                        case 0x00FD: // LABELSST
                            if (len >= 10 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                int isst = (int)BitConverter.ToUInt32(data, body + 6);
                                if (isst >= 0 && isst < sst.Count) Put(cur, r, c, sst[isst]);
                            }
                            break;
                        case 0x0204: // LABEL
                            if (len >= 8 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                Put(cur, r, c, ReadShortString(data, body + 6, len - 6, ref biffVersion));
                            }
                            break;
                        case 0x0203: // NUMBER
                            if (len >= 14 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                Put(cur, r, c, Fmt(BitConverter.ToDouble(data, body + 6)));
                            }
                            break;
                        case 0x027E: // RK
                            if (len >= 10 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                Put(cur, r, c, Fmt(RkToDouble(BitConverter.ToInt32(data, body + 6))));
                            }
                            break;
                        case 0x00BD: // MULRK
                            if (len >= 6 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int firstCol = BitConverter.ToUInt16(data, body + 2);
                                int n = (len - 6) / 6;
                                for (int i = 0; i < n; i++)
                                {
                                    int rk = BitConverter.ToInt32(data, body + 4 + i * 6 + 2);
                                    Put(cur, r, firstCol + i, Fmt(RkToDouble(rk)));
                                }
                            }
                            break;
                        case 0x0006: // FORMULA
                            if (len >= 14 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                byte b0 = data[body + 12], b1 = data[body + 13];
                                if (b0 == 0 && (b1 == 0xFF || b1 == 0x00) && b1 == 0xFF)
                                    pendingFormulaCell = new KeyValuePair<int, int>(r, c);   // 字符串结果在 STRING 记录里
                                else
                                    Put(cur, r, c, Fmt(BitConverter.ToDouble(data, body + 6)));
                            }
                            break;
                        case 0x0207: // STRING（公式字符串结果）
                            if (cur != null && pendingFormulaCell.Key >= 0)
                            {
                                Put(cur, pendingFormulaCell.Key, pendingFormulaCell.Value, ReadShortString(data, body, len, ref biffVersion));
                                pendingFormulaCell = new KeyValuePair<int, int>(-1, -1);
                            }
                            break;
                        case 0x0205: // BOOLERR
                            if (len >= 8 && cur != null)
                            {
                                int r = BitConverter.ToUInt16(data, body);
                                int c = BitConverter.ToUInt16(data, body + 2);
                                if (data[body + 7] == 0) Put(cur, r, c, data[body + 6] != 0 ? "TRUE" : "FALSE");
                            }
                            break;
                        case 0x000A: // EOF
                            pendingFormulaCell = new KeyValuePair<int, int>(-1, -1);
                            break;
                    }
                    pos = body + len;
                }
                return sheets;
            }

            private static void Put(XlsSheet s, int r, int c, string v)
            {
                if (v == null) return;
                v = v.Trim();
                if (v.Length == 0) return;
                s.Cells[r * 256 + c] = v;
            }

            private static string Fmt(double d)
            {
                if (Math.Abs(d - Math.Round(d)) < 1e-9) return ((long)Math.Round(d)).ToString();
                return d.ToString("0.########");
            }

            private static double RkToDouble(int rk)
            {
                bool mul100 = (rk & 1) != 0;
                bool isInt = (rk & 2) != 0;
                double v;
                if (isInt) v = rk >> 2;
                else
                {
                    long bits = ((long)(rk & 0xFFFFFFFC)) << 32;
                    v = BitConverter.Int64BitsToDouble(bits);
                }
                return mul100 ? v / 100.0 : v;
            }

            private static void ReadSst(byte[] data, int body, int len, List<string> sst)
            {
                int bodyEnd = body + len;
                int unique = (int)BitConverter.ToUInt32(data, body + 4);   // 唯一字符串数
                var chunks = new List<int[]> { new[] { body + 8, bodyEnd } };
                int scan = bodyEnd;
                while (scan + 4 <= data.Length)
                {
                    int t = BitConverter.ToUInt16(data, scan);
                    int l = BitConverter.ToUInt16(data, scan + 2);
                    if (t != 0x003C) break;
                    chunks.Add(new[] { scan + 4, scan + 4 + l });
                    scan += 4 + l;
                }

                int ci = 0, cp = chunks[0][0];

                Func<bool> ensure = null;
                ensure = () =>
                {
                    while (cp >= chunks[ci][1])
                    {
                        if (ci + 1 >= chunks.Count) return false;
                        ci++; cp = chunks[ci][0];
                    }
                    return true;
                };

                for (int n = 0; n < unique; n++)
                {
                    if (!ensure()) break;
                    if (cp + 3 > data.Length) break;
                    int cch = BitConverter.ToUInt16(data, cp);
                    byte flags = data[cp + 2];
                    cp += 3;
                    bool high = (flags & 0x01) != 0;
                    bool ext = (flags & 0x04) != 0;
                    bool rich = (flags & 0x08) != 0;
                    int runs = 0, cbExt = 0;
                    if (rich) { if (cp + 2 > data.Length) break; runs = BitConverter.ToUInt16(data, cp); cp += 2; }
                    if (ext) { if (cp + 4 > data.Length) break; cbExt = (int)BitConverter.ToUInt32(data, cp); cp += 4; }

                    var sb = new StringBuilder(cch);
                    for (int i = 0; i < cch; i++)
                    {
                        if (cp >= chunks[ci][1])
                        {
                            if (ci + 1 >= chunks.Count) break;
                            ci++; cp = chunks[ci][0];
                            // 字符串跨块时，续块首字节是新的 grbit
                            high = (data[cp] & 0x01) != 0;
                            cp++;
                        }
                        if (high)
                        {
                            if (cp + 2 > data.Length) break;
                            sb.Append((char)BitConverter.ToUInt16(data, cp));
                            cp += 2;
                        }
                        else
                        {
                            if (cp + 1 > data.Length) break;
                            sb.Append((char)data[cp]);
                            cp += 1;
                        }
                    }
                    sst.Add(sb.ToString());

                    // 跳过紧跟的扩展/格式信息
                    cp += runs * 4;
                    cp += cbExt;
                }
            }

            /// <summary>XLUnicodeString / BIFF5 字节串</summary>
            private static string ReadShortString(byte[] data, int off, int len, ref int biffVersion)
            {
                if (len < 1) return "";
                int cch = data[off];
                off += 1;
                bool high = false;
                if (biffVersion >= 8 && len >= 2)
                {
                    high = (data[off] & 0x01) != 0;
                    off += 1;
                }
                if (cch == 0 && len >= 3 && data[off] == 0) cch = 0;   // 空
                int need = high ? cch * 2 : cch;
                if (off + need > data.Length) need = Math.Max(0, data.Length - off);
                if (high) return Encoding.Unicode.GetString(data, off, Math.Min(need, cch * 2));
                Encoding enc;
                try { enc = Encoding.GetEncoding(936); } catch { enc = Encoding.Default; }
                return enc.GetString(data, off, Math.Min(cch, need));
            }
        }
    }
}
