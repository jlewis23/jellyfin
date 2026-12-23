using System;
using System.Linq;
using System.Text;
using MediaBrowser.MediaEncoding.Dvd;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public class DvdConcatScriptTests
    {
        [Fact]
        public void Create_ListsTracksAndParts()
        {
            var script = DvdConcatScript.Create("/media/It's a disc.iso", CreateTitle(), code => code == "en" ? "eng" : "fre", new Version(5, 0));

            var header = Convert.ToHexString(Encoding.ASCII.GetBytes("size: 720x576\npalette: 000000, ffffff, " + string.Join(", ", Enumerable.Repeat("000000", 14)) + "\n"));
            Assert.Equal(
                "ffconcat version 1.0\n"
                + "stream\nexact_stream_id 0x1e0\n"
                + "stream\nexact_stream_id 0x80\nstream_meta language eng\n"
                + "stream\nexact_stream_id 0x81\nstream_meta title Commentary\n"
                + "stream\nexact_stream_id 0x20\nstream_codec dvd_subtitle\nstream_extradata " + header + "\nstream_meta language fre\n"
                + "file 'subfile,,start,2048,end,4096,,:/media/It'\\''s a disc.iso'\nduration 10.5\n"
                + "file 'subfile,,start,8192,end,10240,,:/media/It'\\''s a disc.iso'\nduration 5\n",
                script);
        }

        [Fact]
        public void Create_OldFfmpeg_LeavesOutWhatItDoesNotKnow()
        {
            var title = CreateTitle();
            var version = new Version(4, 4);

            Assert.Equal(
                "ffconcat version 1.0\n"
                + "stream\nexact_stream_id 0x1e0\n"
                + "stream\nexact_stream_id 0x80\n"
                + "stream\nexact_stream_id 0x81\n"
                + "file 'subfile,,start,2048,end,4096,,:/disc.iso'\nduration 10.5\n"
                + "file 'subfile,,start,8192,end,10240,,:/disc.iso'\nduration 5\n",
                DvdConcatScript.Create("/disc.iso", title, code => code, version));
            Assert.Equal([0x80, 0x81], DvdConcatScript.GetTracks(title, version).Select(t => t.StreamId));
            Assert.Equal(title.Tracks, DvdConcatScript.GetTracks(title, null));
        }

        [Fact]
        public void GetUrl_LongPart_IsReadInChunks()
        {
            const long Gigabyte = 1L << 30;

            Assert.Equal(
                $"concat:subfile,,start,2048,end,{Gigabyte + 2048},,:/disc.iso"
                + $"|subfile,,start,{Gigabyte + 2048},end,{(2 * Gigabyte) + 2048},,:/disc.iso"
                + $"|subfile,,start,{(2 * Gigabyte) + 2048},end,{(2 * Gigabyte) + 4096},,:/disc.iso",
                DvdConcatScript.GetUrl("/disc.iso", new DvdByteRange(2048, (2 * Gigabyte) + 4096)));
        }

        private static DvdTitleInfo CreateTitle()
        {
            var palette = new uint[16];
            Array.Fill(palette, 0x108080u); // black
            palette[1] = 0xEB8080; // white
            return new DvdTitleInfo
            {
                TitleNumber = 1,
                Duration = TimeSpan.FromSeconds(15.5),
                Chapters = [],
                Parts =
                [
                    new DvdTitlePart(new DvdByteRange(2048, 4096), TimeSpan.FromSeconds(10.5)),
                    new DvdTitlePart(new DvdByteRange(8192, 10240), TimeSpan.FromSeconds(5))
                ],
                Tracks =
                [
                    new DvdTrackInfo(0x80, false, "en", false, 0),
                    new DvdTrackInfo(0x81, false, null, true, 1),
                    new DvdTrackInfo(0x20, true, "fr", false, 0)
                ],
                Palette = palette,
                Height = 576
            };
        }
    }
}
