// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Dumps;

/// <summary>A read-only view of a seekable stream in which some ranges of bytes read as zero.</summary>
/// <param name="inner">The stream, which this view owns.</param>
/// <param name="masked">The start and length of each range to read as zero.</param>
internal sealed class MaskedStream(Stream inner, IReadOnlyList<(long Start, int Length)> masked) : Stream
{
    private readonly Stream _inner = inner;
    private readonly IReadOnlyList<(long Start, int Length)> _masked = masked;

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override int Read(Span<byte> buffer)
    {
        long start = _inner.Position;
        int read = _inner.Read(buffer);
        foreach ((long maskStart, int maskLength) in _masked)
        {
            long from = Math.Max(start, maskStart);
            long to = Math.Min(start + read, maskStart + maskLength);
            if (from < to)
            {
                buffer.Slice((int)(from - start), (int)(to - from)).Clear();
            }
        }

        return read;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 1 ? one[0] : -1;
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
