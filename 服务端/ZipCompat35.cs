using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.SharpZipLib.Zip;

namespace System.IO.Compression
{
    public enum ZipArchiveMode
    {
        Read,
        Create,
        Update
    }

    public enum CompressionLevel
    {
        Optimal,
        Fastest,
        NoCompression
    }

    /// <summary>
    /// .NET 3.5 没有 System.IO.Compression；用 SharpZipLib 提供项目所需的 ZipArchive 子集。
    /// </summary>
    public sealed class ZipArchive : IDisposable
    {
        private readonly Stream _baseStream;
        private readonly ZipArchiveMode _mode;
        private readonly bool _leaveOpen;
        private readonly List<ZipArchiveEntry> _entries = new List<ZipArchiveEntry>();
        private readonly Dictionary<string, ZipArchiveEntry> _map = new Dictionary<string, ZipArchiveEntry>();
        private bool _disposed;

        public ZipArchive(Stream stream, ZipArchiveMode mode)
            : this(stream, mode, false)
        {
        }

        public ZipArchive(Stream stream, ZipArchiveMode mode, bool leaveOpen)
        {
            if (stream == null) throw new ArgumentNullException("stream");
            _baseStream = stream;
            _mode = mode;
            _leaveOpen = leaveOpen;
            if (mode == ZipArchiveMode.Read) Load();
            else if (mode == ZipArchiveMode.Update) throw new NotSupportedException("Win7 兼容层不支持 ZipArchiveMode.Update");
        }

        public IList<ZipArchiveEntry> Entries
        {
            get { return _entries; }
        }

        public ZipArchiveEntry GetEntry(string name)
        {
            return _map.ContainsKey(name ?? "") ? _map[name ?? ""] : null;
        }

        public ZipArchiveEntry CreateEntry(string name)
        {
            return CreateEntry(name, CompressionLevel.Optimal);
        }

        public ZipArchiveEntry CreateEntry(string name, CompressionLevel level)
        {
            if (_mode != ZipArchiveMode.Create) throw new InvalidOperationException("当前 ZipArchive 不是创建模式");
            if (_disposed) throw new ObjectDisposedException("ZipArchive");
            var entry = new ZipArchiveEntry(name ?? "", level == CompressionLevel.NoCompression);
            _entries.Add(entry);
            _map[entry.Name] = entry;
            return entry;
        }

        private void Load()
        {
            using (var zip = new ZipInputStream(_baseStream))
            {
                ZipEntry item;
                while ((item = zip.GetNextEntry()) != null)
                {
                    if (item.IsDirectory) continue;
                    byte[] data;
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[8192];
                        int read;
                        while ((read = zip.Read(chunk, 0, chunk.Length)) > 0)
                            buffer.Write(chunk, 0, read);
                        data = buffer.ToArray();
                    }
                    var entry = new ZipArchiveEntry(item.Name, false, data);
                    _entries.Add(entry);
                    _map[entry.Name] = entry;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_mode == ZipArchiveMode.Create) Save();
            }
            finally
            {
                if (!_leaveOpen) _baseStream.Close();
            }
        }

        private void Save()
        {
            var zip = new ZipOutputStream(_baseStream);
            zip.IsStreamOwner = false;
            try
            {
                zip.SetLevel(6);
                foreach (var entry in _entries)
                {
                    if (entry.IsStore) zip.SetLevel(0); else zip.SetLevel(6);
                    var item = new ZipEntry(entry.Name);
                    item.DateTime = DateTime.Now;
                    zip.PutNextEntry(item);
                    var data = entry.GetBytes();
                    zip.Write(data, 0, data.Length);
                    zip.CloseEntry();
                }
                zip.Finish();
            }
            finally
            {
                zip.Close();
            }
        }
    }

    public sealed class ZipArchiveEntry
    {
        private readonly byte[] _readBytes;
        private readonly MemoryStream _writeBuffer;
        private readonly bool _store;

        internal ZipArchiveEntry(string name, bool store)
        {
            Name = name;
            _store = store;
            _writeBuffer = new MemoryStream();
        }

        internal ZipArchiveEntry(string name, bool store, byte[] readBytes)
        {
            Name = name;
            _store = store;
            _readBytes = readBytes;
        }

        public string Name { get; private set; }

        public string FullName
        {
            get { return Name; }
        }

        public long Length
        {
            get
            {
                if (_readBytes != null) return _readBytes.Length;
                return _writeBuffer == null ? 0 : _writeBuffer.Length;
            }
        }

        internal bool IsStore
        {
            get { return _store; }
        }

        public Stream Open()
        {
            if (_readBytes != null) return new MemoryStream(_readBytes, false);
            if (_writeBuffer == null) throw new InvalidOperationException("Zip 条目不可写");
            return _writeBuffer;
        }

        internal byte[] GetBytes()
        {
            if (_readBytes != null) return _readBytes;
            return _writeBuffer == null ? new byte[0] : _writeBuffer.ToArray();
        }
    }
}
