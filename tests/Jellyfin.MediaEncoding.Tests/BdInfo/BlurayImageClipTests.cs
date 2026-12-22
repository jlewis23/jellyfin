using System;
using System.IO;
using MediaBrowser.MediaEncoding.BdInfo;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BdInfo
{
    public class BlurayImageClipTests
    {
        private const int SectorSize = 2048;

        [Fact]
        public void GetRanges_FileInOnePiece_GivesOneRange()
        {
            using var image = new PositionTrackingStream(new MemoryStream(new byte[100 * SectorSize]));
            using var file = new FileInImage(image, (5 * SectorSize) + 100, [10, 11, 12, 13, 14, 15]);

            Assert.Equal([(10L * SectorSize, (15L * SectorSize) + 100)], BlurayImageClipReader.GetRanges(file, image));
        }

        [Fact]
        public void GetRanges_ScatteredFile_GivesEachPiece()
        {
            using var image = new PositionTrackingStream(new MemoryStream(new byte[100 * SectorSize]));
            using var file = new FileInImage(image, 7 * SectorSize, [10, 11, 12, 40, 41, 20, 21]);

            Assert.Equal(
                [(10L * SectorSize, 13L * SectorSize), (40L * SectorSize, 42L * SectorSize), (20L * SectorSize, 22L * SectorSize)],
                BlurayImageClipReader.GetRanges(file, image));
        }

        [Fact]
        public void Create_WritesClipsInOrder()
        {
            var script = BlurayConcatScript.Create(
                "/media/disc.iso",
                [
                    new BlurayImageClip([(2048, 4096)], TimeSpan.FromSeconds(10.5), null, null),
                    new BlurayImageClip([(8192, 10240), (0, 2048)], TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(17))
                ]);

            Assert.Equal(
                "ffconcat version 1.0\n"
                + "file 'subfile,,start,2048,end,4096,,:/media/disc.iso'\nduration 10.5\n"
                + "file 'concat:subfile,,start,8192,end,10240,,:/media/disc.iso|subfile,,start,0,end,2048,,:/media/disc.iso'\n"
                + "inpoint 12\noutpoint 17\nduration 5\n",
                script);
        }

        /// <summary>A file whose sectors lie at given places in an image.</summary>
        private sealed class FileInImage : Stream
        {
            private readonly Stream _image;
            private readonly int[] _sectors;

            public FileInImage(Stream image, long length, int[] sectors)
            {
                _image = image;
                _sectors = sectors;
                Length = length;
            }

            public override bool CanRead => true;

            public override bool CanSeek => true;

            public override bool CanWrite => false;

            public override long Length { get; }

            public override long Position { get; set; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var inSector = (int)(Position % SectorSize);
                _image.Position = ((long)_sectors[Position / SectorSize] * SectorSize) + inSector;
                var read = _image.Read(buffer, offset, (int)Math.Min(Math.Min(count, SectorSize - inSector), Length - Position));
                Position += read;
                return read;
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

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
    }
}
