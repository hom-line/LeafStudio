using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (codex680 #3, #5): a .zip's list read as it goes, so a .zip that says it holds millions of files takes no more than the
/// 100,000 rows shown; and one file read from where the list says it is, not found again by its name (two may have the same name).
/// Before it is read the list's row is read again: a .zip changed since it was listed is not trusted.</summary>
internal static class ZipReader
{
    private const uint EndSign = 0x06054b50, End64Sign = 0x06064b50, Locator64Sign = 0x07064b50, CentralSign = 0x02014b50, LocalSign = 0x04034b50;

    public static ZipListing List(string path, CancellationToken cancel = default)
    {
        using var file = WorkbenchFile.OpenShared(path);
        var (count, start) = Directory(file);
        var items = new List<ZipItem>((int)Math.Min(count, FileViewers.ZipItemsLimit));
        using var buffered = new BufferedStream(file, 1 << 16);
        buffered.Seek(start, SeekOrigin.Begin);
        long at = start;
        for (long i = 0; i < count && items.Count < FileViewers.ZipItemsLimit; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (item, length) = Central(buffered, at, (int)i);
            items.Add(item);
            at += length;
        }
        return new(items, (int)Math.Min(count, int.MaxValue));
    }

    /// <summary>What the file holds, read as it is stored (no more than its size in the list); the stream ends the reading of the .zip.</summary>
    public static Stream Open(string path, ZipItem item)
    {
        var file = WorkbenchFile.OpenShared(path);
        try
        {
            file.Seek(item.Central, SeekOrigin.Begin);
            var (again, _) = Central(file, item.Central, item.Index);
            if (again.Name != item.Name || again.Size != item.Size || again.Packed != item.Packed || again.Local != item.Local || again.Method != item.Method)
                throw new ViewerProblem("workbench.zip.changed", item.Name);
            if (item.Locked) throw new ViewerProblem("workbench.zip.locked", item.Name);
            if (item.Method is not (0 or 8)) throw new ViewerProblem("workbench.zip.method", item.Name);
            file.Seek(item.Local, SeekOrigin.Begin);
            Span<byte> head = stackalloc byte[30];
            file.ReadExactly(head);
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) != LocalSign) throw new InvalidDataException("no local header");
            long data = item.Local + 30 + BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(head[28..]);
            if (data + item.Packed > file.Length) throw new InvalidDataException("past the end");
            file.Seek(data, SeekOrigin.Begin);
            Stream part = new Part(file, item.Packed);
            return item.Method == 0 ? part : new DeflateStream(part, CompressionMode.Decompress, leaveOpen: false);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>How many files, and where their list starts (ZIP64 too).</summary>
    private static (long Count, long Start) Directory(FileStream file)
    {
        long length = file.Length;
        if (length < 22) throw new InvalidDataException("too short for a .zip");
        int tail = (int)Math.Min(length, 22 + 0xFFFF + 20);
        var end = new byte[tail];
        file.Seek(length - tail, SeekOrigin.Begin);
        file.ReadExactly(end);
        int e = -1;
        for (int i = tail - 22; i >= 0; i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(i)) == EndSign) { e = i; break; }
        if (e < 0) throw new InvalidDataException("no end of central directory");
        long count = BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(e + 10)), start = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(e + 16));
        if ((count == 0xFFFF || start == 0xFFFFFFFF) && e >= 20 && BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(e - 20)) == Locator64Sign)
        {
            long where = (long)BinaryPrimitives.ReadUInt64LittleEndian(end.AsSpan(e - 12));
            if (where < 0 || where > length - 56) throw new InvalidDataException("bad ZIP64 locator");
            var big = new byte[56];
            file.Seek(where, SeekOrigin.Begin);
            file.ReadExactly(big);
            if (BinaryPrimitives.ReadUInt32LittleEndian(big) != End64Sign) throw new InvalidDataException("no ZIP64 end");
            count = (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(big.AsSpan(32)), long.MaxValue);
            start = (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(big.AsSpan(48)), long.MaxValue);
        }
        if (start > length) throw new InvalidDataException("the list is past the end");
        return (count, start);
    }

    /// <summary>One row of the list at <paramref name="at"/> (the stream is there), and how long it is.</summary>
    private static (ZipItem Item, long Length) Central(Stream stream, long at, int index)
    {
        Span<byte> head = stackalloc byte[46];
        stream.ReadExactly(head);
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != CentralSign) throw new InvalidDataException("bad central directory");
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(head[8..]), method = BinaryPrimitives.ReadUInt16LittleEndian(head[10..]);
        int time = BinaryPrimitives.ReadUInt16LittleEndian(head[12..]), date = BinaryPrimitives.ReadUInt16LittleEndian(head[14..]);
        long packed = BinaryPrimitives.ReadUInt32LittleEndian(head[20..]), size = BinaryPrimitives.ReadUInt32LittleEndian(head[24..]);
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(head[28..]), extraLength = BinaryPrimitives.ReadUInt16LittleEndian(head[30..]);
        int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(head[32..]);
        long local = BinaryPrimitives.ReadUInt32LittleEndian(head[42..]);
        var rest = new byte[nameLength + extraLength + commentLength];
        stream.ReadExactly(rest);
        string name = Encoding.UTF8.GetString(rest, 0, nameLength);
        // ZIP64: the sizes and the place that did not fit, in this order
        for (int x = nameLength; x + 4 <= nameLength + extraLength;)
        {
            int id = BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(x)), len = BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(x + 2));
            if (x + 4 + len > nameLength + extraLength) break;
            if (id == 1)
            {
                int y = x + 4, last = x + 4 + len;
                long Next() { long v = y + 8 <= last ? (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(rest.AsSpan(y)), long.MaxValue) : -1; y += 8; return v; }
                if (size == 0xFFFFFFFF) size = Next();
                if (packed == 0xFFFFFFFF) packed = Next();
                if (local == 0xFFFFFFFF) local = Next();
                if (size < 0 || packed < 0 || local < 0) throw new InvalidDataException("bad ZIP64 sizes");
            }
            x += 4 + len;
        }
        var when = DateTimeOffset.MinValue;
        int year = 1980 + (date >> 9), month = date >> 5 & 15, day = date & 31, hour = time >> 11, minute = time >> 5 & 63, second = (time & 31) * 2;
        if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) && hour < 24 && minute < 60 && second < 60)
            when = new DateTimeOffset(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local));
        bool folder = name.EndsWith('/') || name.EndsWith('\\');
        var item = new ZipItem(name, size, packed, when, folder) { Index = index, Central = at, Local = local, Method = method, Locked = (flags & 1) != 0 };
        return (item, 46 + rest.Length);
    }

    /// <summary>A piece of the .zip: no more than its length is read; the .zip is let go with it.</summary>
    private sealed class Part(FileStream file, long length) : Stream
    {
        private long _left = length;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_left <= 0) return 0;
            int n = file.Read(buffer[..(int)Math.Min(buffer.Length, _left)]);
            _left -= n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (_left <= 0) return 0;
            int n = await file.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _left)], cancel).ConfigureAwait(false);
            _left -= n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
}
