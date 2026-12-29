using System.Buffers;

namespace ReforgerMcp;

// Split on CRLF, CR or LF exactly as the line tools do, including a final empty line.
// A block ends at a complete line break, which is also a UTF-8 character boundary.
// Only a single unusually long line needs more space than the reusable scratch block.
internal ref struct PakTextLines(ReadOnlySpan<byte> source, PakArchive.ReadBuffers buffers, CancellationToken ct)
{
    private ReadOnlySpan<byte> bytes = source;
    private ReadOnlySpan<char> block;
    private bool started, finished;
    public ReadOnlySpan<char> Current { get; private set; }

    // A count-only search can skip entire blocks. For previews and reads every line
    // is visited so the original line numbers and paging totals remain authoritative.
    public bool MoveNext(SearchValues<string>? countFilter = null)
    {
        if (finished) return false;
        while (block.IsEmpty && !bytes.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            int size = BlockLength(bytes);
            var chars = buffers.Chars(size);
            block = chars[..PakArchive.Utf8.GetChars(bytes[..size], chars)];
            if (block.Contains('\0')) throw new InvalidDataException("Binary data is not readable UTF-8 text.");
            if (!started) block = block.TrimStart('\uFEFF');
            started = true;
            bytes = bytes[size..];
            if (countFilter is not null && !block.ContainsAny(countFilter)) block = default;
        }
        int end = block.IndexOfAny('\r', '\n');
        if (end < 0)
        {
            Current = block;
            finished = true;
        }
        else
        {
            Current = block[..end];
            int next = end + 1;
            if (block[end] == '\r' && next < block.Length && block[next] == '\n') next++;
            block = block[next..];
        }
        return true;
    }

    private static int BlockLength(ReadOnlySpan<byte> source)
    {
        if (source.Length <= PakArchive.ReadBuffers.BlockSize) return source.Length;
        int end = source[..(PakArchive.ReadBuffers.BlockSize - 1)].LastIndexOfAny((byte)'\r', (byte)'\n');
        if (end < 0) end = source.IndexOfAny((byte)'\r', (byte)'\n');
        if (end < 0) return source.Length;
        bool pair = source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n';
        return end + (pair ? 2 : 1);
    }
}
