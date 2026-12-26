using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SpicaUpdater
{
    class PatchException : Exception
    {
        public PatchException(string message) : base(message) { }
    }

    // publish/jar_patch.py 的同一套做法，輸出必須逐位元組相同；改一邊就要改另一邊。
    // 原版可能快 200 MB，所以只把 zip 目錄讀進記憶體，內容用串流搬。
    static class JarPatch
    {
        // 名字用一個位元組對一個字元的方式讀，比對結果跟比位元組一樣
        static readonly Encoding Raw = Encoding.GetEncoding(28591);

        class Entry
        {
            public string Name;
            public long Offset;
            public byte[] Record;
        }

        public static void Build(string basePath, IList<string> drop, IList<KeyValuePair<string, string>> add, string output)
        {
            using (var jar = new FileStream(basePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long directoryOffset;
                byte[] tail;
                var entries = Entries(jar, out directoryOffset, out tail);

                var added = add.Select(a => new KeyValuePair<string, string>(Raw.GetString(Encoding.UTF8.GetBytes(a.Key)), a.Value)).ToList();
                var replaced = new HashSet<string>(added.Select(a => a.Key), StringComparer.Ordinal);
                if (replaced.Count != added.Count) throw new PatchException("同一個路徑放了兩次");
                var gone = drop.Select(d => Raw.GetString(Encoding.UTF8.GetBytes(d))).ToList();
                Func<string, string, bool> hits = (name, d) =>
                    name == d || (d.EndsWith("/", StringComparison.Ordinal) && name.StartsWith(d, StringComparison.Ordinal));
                foreach (var d in gone)
                    if (!entries.Any(e => hits(e.Name, d))) throw new PatchException("要拿掉的檔不在裡面：" + d);
                Func<string, bool> keep = name => !replaced.Contains(name) && !gone.Any(d => hits(name, d));

                // 每一段從自己的開頭到下一段的開頭，這樣不用解讀各種 zip 工具寫法不同的尾巴
                var starts = entries.Select(e => e.Offset).OrderBy(o => o).ToList();
                if (starts.Count == 0 || starts.Distinct().Count() != starts.Count || starts[0] != 0 || starts[starts.Count - 1] > directoryOffset)
                    throw new PatchException("zip 內容的排列不支援");
                var kept = new HashSet<long>(entries.Where(e => keep(e.Name)).Select(e => e.Offset));

                using (var result = new FileStream(output, FileMode.Create, FileAccess.Write))
                {
                    var moved = new Dictionary<long, long>();
                    var buffer = new byte[1 << 16];
                    for (int i = 0; i < starts.Count; i++)
                    {
                        if (!kept.Contains(starts[i])) continue;
                        moved[starts[i]] = result.Position;
                        long stop = i + 1 < starts.Count ? starts[i + 1] : directoryOffset;
                        Copy(jar, starts[i], stop - starts[i], result, buffer);
                    }

                    var directory = new MemoryStream();
                    var dw = new BinaryWriter(directory);
                    foreach (var e in entries.Where(e => kept.Contains(e.Offset)))
                    {
                        var record = (byte[])e.Record.Clone();
                        BitConverter.GetBytes(Offset32(moved[e.Offset])).CopyTo(record, 42);
                        dw.Write(record);
                    }
                    var bw = new BinaryWriter(result);
                    foreach (var a in added)
                    {
                        var name = Raw.GetBytes(a.Key);
                        using (var data = new FileStream(a.Value, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            uint size = Offset32(data.Length);
                            uint crc = Crc32(data, buffer);
                            var meta = new MemoryStream();
                            var mw = new BinaryWriter(meta);
                            mw.Write((ushort)20); mw.Write((ushort)0x0800); mw.Write((ushort)0); mw.Write((ushort)0); mw.Write((ushort)0x21);
                            mw.Write(crc); mw.Write(size); mw.Write(size);
                            mw.Write(checked((ushort)name.Length)); mw.Write((ushort)0);

                            uint at = Offset32(result.Position);
                            dw.Write(0x02014b50u); dw.Write((ushort)20); dw.Write(meta.ToArray());
                            dw.Write((ushort)0); dw.Write((ushort)0); dw.Write((ushort)0); dw.Write(0u); dw.Write(at);
                            dw.Write(name);

                            bw.Write(0x04034b50u); bw.Write(meta.ToArray()); bw.Write(name); bw.Flush();
                            Copy(data, 0, data.Length, result, buffer);
                        }
                    }
                    int count = kept.Count + added.Count;
                    if (count >= 0xFFFF) throw new PatchException("檔案太多");
                    uint directoryAt = Offset32(result.Position);
                    bw.Write(directory.ToArray());
                    bw.Write(0x06054b50u); bw.Write((ushort)0); bw.Write((ushort)0);
                    bw.Write((ushort)count); bw.Write((ushort)count);
                    bw.Write((uint)directory.Length); bw.Write(directoryAt);
                    bw.Write(tail);
                    bw.Flush();
                }
            }
        }

        static uint Offset32(long value)
        {
            if (value < 0 || value >= uint.MaxValue) throw new PatchException("檔案太大");
            return (uint)value;
        }

        // 回傳目錄裡的每一筆；tail 是結尾紀錄從「註解長度」開始到檔尾
        static List<Entry> Entries(FileStream jar, out long offset, out byte[] tail)
        {
            var last = new byte[(int)Math.Min(jar.Length, 22 + 65535)];
            jar.Position = jar.Length - last.Length;
            Fill(jar, last, last.Length);
            int at = -1;
            for (int i = last.Length - 4; i >= 0 && at < 0; i--)
                if (last[i] == 0x50 && last[i + 1] == 0x4b && last[i + 2] == 5 && last[i + 3] == 6) at = i;
            if (at < 0 || last.Length < at + 22) throw new PatchException("不是完整的 zip");
            long end = jar.Length - last.Length + at;
            int disk = BitConverter.ToUInt16(last, at + 4), cdDisk = BitConverter.ToUInt16(last, at + 6);
            int here = BitConverter.ToUInt16(last, at + 8), count = BitConverter.ToUInt16(last, at + 10);
            uint size = BitConverter.ToUInt32(last, at + 12), start = BitConverter.ToUInt32(last, at + 16);
            int comment = BitConverter.ToUInt16(last, at + 20);
            if (disk != 0 || cdDisk != 0 || here != count || count == 0xFFFF || start == uint.MaxValue)
                throw new PatchException("不支援 zip64 或分割的 zip");
            if ((long)start + size != end || end + 22 + comment != jar.Length) throw new PatchException("zip 目錄的位置對不上");
            tail = last.Skip(at + 20).ToArray();
            offset = start;

            var directory = new byte[checked((int)size)];
            jar.Position = start;
            Fill(jar, directory, directory.Length);
            var entries = new List<Entry>(count);
            int p = 0;
            for (int i = 0; i < count; i++)
            {
                if (p + 46 > directory.Length || BitConverter.ToUInt32(directory, p) != 0x02014b50u) throw new PatchException("zip 目錄壞了");
                int nameLength = BitConverter.ToUInt16(directory, p + 28);
                int stop = p + 46 + nameLength + BitConverter.ToUInt16(directory, p + 30) + BitConverter.ToUInt16(directory, p + 32);
                if (stop > directory.Length) throw new PatchException("zip 目錄的長度對不上");
                var record = new byte[stop - p];
                Array.Copy(directory, p, record, 0, record.Length);
                entries.Add(new Entry { Name = Raw.GetString(directory, p + 46, nameLength), Offset = BitConverter.ToUInt32(directory, p + 42), Record = record });
                p = stop;
            }
            if (p != directory.Length) throw new PatchException("zip 目錄的長度對不上");
            return entries;
        }

        static void Fill(Stream from, byte[] buffer, int length)
        {
            int done = 0, n;
            while (done < length && (n = from.Read(buffer, done, length - done)) > 0) done += n;
            if (done < length) throw new PatchException("檔案讀不完整");
        }

        static void Copy(FileStream from, long start, long length, Stream to, byte[] buffer)
        {
            from.Position = start;
            while (length > 0)
            {
                int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                if (n <= 0) throw new PatchException("檔案讀不完整");
                to.Write(buffer, 0, n);
                length -= n;
            }
        }

        // .NET Framework 沒有公開的 CRC32
        static readonly uint[] Table = MakeTable();

        static uint[] MakeTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        static uint Crc32(Stream data, byte[] buffer)
        {
            uint crc = uint.MaxValue;
            int n;
            while ((n = data.Read(buffer, 0, buffer.Length)) > 0)
                for (int i = 0; i < n; i++) crc = Table[(crc ^ buffer[i]) & 0xff] ^ (crc >> 8);
            return ~crc;
        }
    }
}
