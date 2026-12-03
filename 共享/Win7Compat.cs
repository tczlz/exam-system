using System;
using System.IO;
using System.Net.NetworkInformation;
using System.Numerics;
using System.Text;
using System.Collections.Generic;

namespace ExamSystem.Common
{
    internal static class TextCompat
    {
        internal static bool IsBlank(string value)
        {
            if (value == null) return true;
            for (int i = 0; i < value.Length; i++)
                if (!char.IsWhiteSpace(value[i])) return false;
            return true;
        }

        internal static string JoinInts(IEnumerable<int> values)
        {
            if (values == null) return "";
            var sb = new StringBuilder();
            foreach (var value in values)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(value);
            }
            return sb.ToString();
        }
    }

    internal static class PathCompat
    {
        internal static string Combine(params string[] parts)
        {
            if (parts == null || parts.Length == 0) return "";
            var result = parts[0] ?? "";
            for (int i = 1; i < parts.Length; i++)
                result = System.IO.Path.Combine(result, parts[i] ?? "");
            return result;
        }
    }

    internal static class WebCompat
    {
        internal static string HtmlEncode(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&#39;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }

    internal static class XmlCompat
    {
        internal static bool IsXmlChar(char c)
        {
            return c == '\t' || c == '\n' || c == '\r' ||
                   (c >= 0x20 && c <= 0xD7FF) ||
                   (c >= 0xE000 && c <= 0xFFFD) ||
                   (c >= 0xD800 && c <= 0xDFFF);
        }
    }

    internal static class NetworkCompat
    {
        internal static int PrefixLength(UnicastIPAddressInformation info)
        {
            if (info == null) return 0;
            try
            {
                var mask = info.IPv4Mask;
                if (mask == null) return 0;
                int bits = 0;
                foreach (var b in mask.GetAddressBytes())
                {
                    int v = b;
                    while (v != 0) { bits += v & 1; v >>= 1; }
                }
                return bits;
            }
            catch { return 0; }
        }
    }
}

namespace System.IO
{
    public static class StreamCompatExtensions
    {
        public static void CopyTo(this Stream source, Stream destination)
        {
            if (source == null) throw new ArgumentNullException("source");
            if (destination == null) throw new ArgumentNullException("destination");
            var buffer = new byte[8192];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                destination.Write(buffer, 0, read);
        }
    }
}

namespace System.Numerics
{
    /// <summary>
    /// .NET 3.5 没有 System.Numerics；考试码最多使用 75 位，这里用 128 位无符号整数替代。
    /// 只实现考试码所需的移位、按位或、按位与和整数转换。
    /// </summary>
    public struct BigInteger
    {
        private readonly ulong _lo;
        private readonly ulong _hi;

        public BigInteger(ulong lo, ulong hi)
        {
            _lo = lo;
            _hi = hi;
        }

        public static implicit operator BigInteger(int value)
        {
            return new BigInteger(unchecked((ulong)(long)value), 0);
        }

        public static implicit operator BigInteger(uint value)
        {
            return new BigInteger(value, 0);
        }

        public static implicit operator BigInteger(long value)
        {
            return new BigInteger(unchecked((ulong)value), 0);
        }

        public static explicit operator int(BigInteger value)
        {
            return unchecked((int)value._lo);
        }

        public static explicit operator uint(BigInteger value)
        {
            return unchecked((uint)value._lo);
        }

        public static BigInteger operator <<(BigInteger value, int shift)
        {
            if (shift <= 0) return value;
            if (shift >= 128) return new BigInteger(0, 0);
            if (shift >= 64)
                return new BigInteger(0, value._lo << (shift - 64));
            return new BigInteger(value._lo << shift,
                (value._hi << shift) | (value._lo >> (64 - shift)));
        }

        public static BigInteger operator >>(BigInteger value, int shift)
        {
            if (shift <= 0) return value;
            if (shift >= 128) return new BigInteger(0, 0);
            if (shift >= 64)
                return new BigInteger(value._hi >> (shift - 64), 0);
            return new BigInteger((value._lo >> shift) | (value._hi << (64 - shift)),
                value._hi >> shift);
        }

        public static BigInteger operator |(BigInteger left, BigInteger right)
        {
            return new BigInteger(left._lo | right._lo, left._hi | right._hi);
        }

        public static BigInteger operator &(BigInteger left, BigInteger right)
        {
            return new BigInteger(left._lo & right._lo, left._hi & right._hi);
        }
    }
}
