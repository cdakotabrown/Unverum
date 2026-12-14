using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Unverum
{
    /// <summary>The file list of a UE4 .pak (index only; nothing is extracted).</summary>
    public sealed record PakListing(int Version, string Mount, IReadOnlyList<string> Files, bool Encrypted)
    {
        /// <summary>Full asset paths (mount + file), with any leading "../" and "/" removed.</summary>
        public IEnumerable<string> AssetPaths
        {
            get
            {
                foreach (var file in Files)
                    yield return PakIndex.Normalize(Mount + file);
            }
        }
    }

    public class PakFormatException : Exception
    {
        public PakFormatException(string message) : base(message) { }
    }

    /// <summary>
    /// Minimal, read-only UE4 pak index reader (versions 1-11, unencrypted indexes).
    /// A port of Tools/pakscan/pakindex.py.
    /// </summary>
    public static class PakIndex
    {
        private const uint Magic = 0x5A6F12E1;
        private const int MaxString = 4096;
        private const int MaxEntries = 1_000_000;

        public static string Normalize(string path)
        {
            var p = path.Replace('\\', '/');
            while (p.StartsWith("../"))
                p = p.Substring(3);
            return p.TrimStart('/');
        }

        public static PakListing List(string path)
        {
            using var stream = File.OpenRead(path);
            return List(stream);
        }

        public static PakListing List(Stream stream)
        {
            var (version, indexOffset, indexSize, encrypted) = ReadFooter(stream);
            if (encrypted)
                return new PakListing(version, "", Array.Empty<string>(), true);
            if (indexSize > int.MaxValue)
                throw new PakFormatException("index too large");
            var index = ReadAt(stream, indexOffset, (int)indexSize);
            if (version >= 10)
            {
                var (mount, names) = ParseV10(stream, index);
                return new PakListing(version, mount, names, false);
            }
            Exception last = null;
            foreach (var compressionSize in version >= 8 ? new[] { 4, 1 } : new[] { 4 })
            {
                try
                {
                    var (mount, names) = ParseLegacy(index, version, compressionSize);
                    if (names.TrueForAll(IsPrintable))
                        return new PakListing(version, mount, names, false);
                }
                catch (Exception e) when (e is PakFormatException or ArgumentException or IndexOutOfRangeException)
                {
                    last = e;
                }
            }
            throw new PakFormatException($"could not parse index{(last == null ? "" : $": {last.Message}")}");
        }

        private static bool IsPrintable(string s)
        {
            if (string.IsNullOrEmpty(s))
                return false;
            foreach (var c in s)
                if (char.IsControl(c))
                    return false;
            return true;
        }

        private static byte[] ReadAt(Stream stream, long offset, int count)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = stream.Read(buffer, read, count - read);
                if (n == 0)
                    throw new PakFormatException("unexpected end of file");
                read += n;
            }
            return buffer;
        }

        private static (int Version, long Offset, long Size, bool Encrypted) ReadFooter(Stream stream)
        {
            var size = stream.Length;
            var tailLength = (int)Math.Min(size, 1024);
            var tail = ReadAt(stream, size - tailLength, tailLength);
            // Walk back from the end to the last plausible footer: magic, version, index offset, index size
            for (var i = tailLength - 4; i >= 0; i--)
            {
                if (BitConverter.ToUInt32(tail, i) != Magic || i + 24 > tailLength)
                    continue;
                var version = BitConverter.ToInt32(tail, i + 4);
                var offset = BitConverter.ToInt64(tail, i + 8);
                var length = BitConverter.ToInt64(tail, i + 16);
                if (version is >= 1 and <= 12 && offset >= 0 && offset < size && length > 0 && length <= size)
                    return (version, offset, length, i >= 1 && tail[i - 1] == 1);
            }
            throw new PakFormatException("no pak footer");
        }

        private static string ReadString(byte[] buffer, ref int pos)
        {
            var n = BitConverter.ToInt32(buffer, pos);
            pos += 4;
            if (n == 0)
                return "";
            string s;
            if (n < 0)
            {
                n = -n;
                if (n > MaxString)
                    throw new PakFormatException("bad string length");
                s = Encoding.Unicode.GetString(buffer, pos, 2 * n);
                pos += 2 * n;
            }
            else
            {
                if (n > MaxString)
                    throw new PakFormatException("bad string length");
                s = Encoding.UTF8.GetString(buffer, pos, n);
                pos += n;
            }
            return s.TrimEnd('\0');
        }

        private static int SkipEntry(byte[] buffer, int pos, int version, int compressionSize)
        {
            pos += 24; // offset, size, uncompressed size
            int compression;
            if (version < 8)
            {
                compression = BitConverter.ToInt32(buffer, pos);
                pos += 4;
            }
            else if (compressionSize == 1)
            {
                compression = buffer[pos];
                pos += 1;
            }
            else
            {
                compression = (int)BitConverter.ToUInt32(buffer, pos);
                pos += 4;
            }
            if (version == 1)
                pos += 8; // timestamp
            pos += 20; // sha1
            if (version >= 3)
            {
                if (compression != 0)
                {
                    var blocks = BitConverter.ToUInt32(buffer, pos);
                    pos += 4;
                    if (blocks > MaxEntries)
                        throw new PakFormatException("bad block count");
                    pos += 16 * (int)blocks;
                }
                pos += 1 + 4; // encrypted flag, block size
            }
            return pos;
        }

        private static (string, List<string>) ParseLegacy(byte[] index, int version, int compressionSize)
        {
            var pos = 0;
            var mount = ReadString(index, ref pos);
            var count = BitConverter.ToInt32(index, pos);
            pos += 4;
            if (count < 0 || count > MaxEntries)
                throw new PakFormatException("bad entry count");
            var names = new List<string>(count);
            for (var i = 0; i < count; i++)
            {
                names.Add(ReadString(index, ref pos));
                pos = SkipEntry(index, pos, version, compressionSize);
            }
            return (mount, names);
        }

        // UE4.26+ (v10/11): read the full directory index
        private static (string, List<string>) ParseV10(Stream stream, byte[] index)
        {
            var pos = 0;
            var mount = ReadString(index, ref pos);
            pos += 4 + 8; // entry count, path hash seed
            var hasPathHashIndex = BitConverter.ToInt32(index, pos);
            pos += 4;
            if (hasPathHashIndex != 0)
                pos += 8 + 8 + 20;
            var hasFullDirectoryIndex = BitConverter.ToInt32(index, pos);
            pos += 4;
            if (hasFullDirectoryIndex == 0)
                throw new PakFormatException("no full directory index");
            var offset = BitConverter.ToInt64(index, pos);
            var size = BitConverter.ToInt64(index, pos + 8);
            if (size < 0 || size > int.MaxValue)
                throw new PakFormatException("bad directory index size");
            var directory = ReadAt(stream, offset, (int)size);
            var p = 0;
            var directories = BitConverter.ToInt32(directory, p);
            p += 4;
            var names = new List<string>();
            for (var d = 0; d < directories; d++)
            {
                var dir = ReadString(directory, ref p);
                var files = BitConverter.ToInt32(directory, p);
                p += 4;
                for (var f = 0; f < files; f++)
                {
                    var name = ReadString(directory, ref p);
                    p += 4;
                    names.Add((dir + name).TrimStart('/'));
                }
            }
            return (mount, names);
        }
    }
}
