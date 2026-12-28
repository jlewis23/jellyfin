using System;
using System.Collections.Generic;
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
                + "stream\nexact_stream_id 0x80\nstream_codec ac3\nstream_meta language eng\n"
                + "stream\nexact_stream_id 0x81\nstream_codec ac3\nstream_meta title Commentary\n"
                + "stream\nexact_stream_id 0x20\nstream_codec dvd_subtitle\nstream_extradata " + header + "\nstream_meta language fre\n"
                + "file 'subfile,,start,2048,end,4096,,:/media/It'\\''s a disc.iso'\nduration 10.5\n"
                + "file 'subfile,,start,8192,end,10240,,:/media/It'\\''s a disc.iso'\nduration 5\n",
                script);
        }

        [Theory]
        [InlineData(0x87, "ac3")]
        [InlineData(0x88, "dts")]
        [InlineData(0xA0, "pcm_dvd")]
        [InlineData(0x1C0, "mp2")]
        public void Create_TellsKindOfSound(int streamId, string codec)
        {
            var title = CreateTitle([new DvdTrackInfo(streamId, false, null, false, 0)]);

            Assert.Contains($"\nexact_stream_id 0x{streamId:x}\nstream_codec {codec}\nfile ", DvdConcatScript.Create("/disc.iso", title, code => code, null), StringComparison.Ordinal);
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

        [Fact]
        public void GetUrl_PathHasSeparator_ListsPartsInsteadOfSplittingIt()
        {
            const string Path = "/media/It's | a disc.iso";
            const string Prefix = "concatf:data:text/plain;base64,";

            var url = DvdConcatScript.GetUrl(Path, new DvdByteRange(0, 2048), new DvdByteRange(4096, 6144));

            Assert.StartsWith(Prefix, url, StringComparison.Ordinal);
            Assert.Equal(
                "'subfile,,start,0,end,2048,,:/media/It'\\''s | a disc.iso'\n"
                + "'subfile,,start,4096,end,6144,,:/media/It'\\''s | a disc.iso'\n",
                Encoding.UTF8.GetString(Convert.FromBase64String(url[Prefix.Length..])));
            Assert.Equal("subfile,,start,0,end,2048,,:" + Path, DvdConcatScript.GetUrl(Path, new DvdByteRange(0, 2048)));
        }

        [Theory]
        [InlineData("/disc.iso", "4.4", true)]
        [InlineData("/a|b.iso", "4.4", false)]
        [InlineData("/a|b.iso", "5.0", true)]
        [InlineData("/a|b.iso", null, true)]
        [InlineData("/a\nb.iso", null, false)]
        [InlineData("/a\rb.iso", "8.0", false)]
        public void CanJoinParts_PathHasSeparator_NeedsNewerFfmpeg(string path, string? version, bool expected)
            => Assert.Equal(expected, DvdConcatScript.CanJoinParts(path, version is null ? null : Version.Parse(version)));

        private static DvdTitleInfo CreateTitle(IReadOnlyList<DvdTrackInfo>? tracks = null)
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
                Tracks = tracks ??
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
