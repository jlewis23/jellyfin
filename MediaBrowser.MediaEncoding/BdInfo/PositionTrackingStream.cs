using System;
using System.IO;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// Remembers where in a disc image the last read happened, which tells where a file inside it is stored.
/// </summary>
internal sealed class PositionTrackingStream : Stream
{
    private readonly Stream _image;

    /// <summary>
    /// Initializes a new instance of the <see cref="PositionTrackingStream"/> class.
    /// </summary>
    /// <param name="image">The disc image. It is disposed along with this stream.</param>
    public PositionTrackingStream(Stream image)
    {
        _image = image;
    }

    /// <summary>
    /// Gets the position the last read started at.
    /// </summary>
    public long LastReadPosition { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _image.Length;

    public override long Position
    {
        get => _image.Position;
        set => _image.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        LastReadPosition = _image.Position;
        return _image.Read(buffer);
    }

    public override long Seek(long offset, SeekOrigin origin) => _image.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _image.Dispose();
        }

        base.Dispose(disposing);
    }
}
