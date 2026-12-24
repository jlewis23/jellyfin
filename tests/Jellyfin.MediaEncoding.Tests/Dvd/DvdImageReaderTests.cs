using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Jellyfin.MediaEncoding.Tests.BdInfo;
using MediaBrowser.MediaEncoding.Dvd;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public class DvdImageReaderTests
    {
        private const int SectorSize = DvdImageReader.SectorSize;

        // Cell categories: plain; first and last cell of an interleaved angle block.
        private const byte Plain = 0x00;
        private const byte FirstAngle = 0x54;
        private const byte LastAngle = 0xD4;

        private static DvdTitleInfo? Read(byte[] image)
        {
            using var stream = new MemoryStream(image, false);
            return DvdImageReader.ReadMainTitle(stream);
        }

        private static DvdImageBuilder.ProgramChainSpec Chain(int[] programs, params (byte, int, long, long)[] cells)
        {
            var pgc = new DvdImageBuilder.ProgramChainSpec { Programs = programs, Cells = cells };
            pgc.AudioControl[0] = 0x8000;
            return pgc;
        }

        [Fact]
        public void ReadMainTitle_PicksLongestTitle()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 30, 0, 9)));
            titleSet.ProgramChains.Add(Chain([1, 2, 2], (Plain, 60, 10, 19), (Plain, 40, 20, 39)));
            titleSet.Titles.Add([(1, 1)]);
            titleSet.Titles.Add([(2, 1), (2, 2)]);
            builder.AddTitle(1, 1).AddTitle(1, 2);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            Assert.Equal(2, title.TitleNumber);
            Assert.Equal(TimeSpan.FromSeconds(100), title.Duration);
            Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(60)], title.Chapters);
            var vob = builder.TitleVobSector(1);
            Assert.Equal([new DvdTitlePart(new DvdByteRange((vob + 10) * SectorSize, (vob + 40) * SectorSize), TimeSpan.FromSeconds(100))], title.Parts);
            Assert.False(title.HasInterleavedCells);
        }

        [Fact]
        public void ReadMainTitle_FilesInOtherOrder_FindsThemByName()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 0, 9)));
            titleSet.Titles.Add([(1, 1)]);
            var disc = builder.AddTitle(1, 1).Build();
            byte[] Sectors(long first, int count) => disc.AsSpan((int)first * SectorSize, count * SectorSize).ToArray();
            var vmg = Sectors(builder.VmgSector, 2);
            var vts = Sectors(builder.TitleVobSector(1) - titleSet.TitleVobOffset, 4);
            var video = Sectors(builder.TitleVobSector(1), 10);
            Random.Shared.NextBytes(video.AsSpan(SectorSize));

            // Tools that aren't made for discs sort the files, which puts the copies of the IFO files first.
            var image = UdfImageBuilder.Build(
                (@"VIDEO_TS\VIDEO_TS.BUP", vmg),
                (@"VIDEO_TS\VIDEO_TS.IFO", vmg),
                (@"VIDEO_TS\VTS_01_0.BUP", vts),
                (@"VIDEO_TS\VTS_01_0.IFO", vts),
                (@"VIDEO_TS\VTS_01_1.VOB", video));

            var title = Read(image);

            Assert.NotNull(title);
            var (start, end) = Assert.Single(title.Parts).Range;
            Assert.Equal(video, image[(int)start..(int)end]);
        }

        [Theory]
        [InlineData("iw", "he")]
        [InlineData("in", "id")]
        [InlineData("ji", "yi")]
        [InlineData("DE", "de")]
        public void LanguageCode_OldCode_GivesCurrentOne(string code, string expected)
        {
            Assert.Equal(expected, DvdIfo.LanguageCode(DvdIfo.LetterCode(code)));
            Assert.Equal(DvdIfo.LetterCode(code.ToLowerInvariant()), DvdIfo.DiscLanguageCode(expected));
        }

        [Fact]
        public void Read_MenusListSameDataOverAndOver_LeavesThemOut()
        {
            const int Languages = 99;
            const int Menus = 1000;
            const int Cells = 255;
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 0, 9)));
            titleSet.Titles.Add([(1, 1)]);
            var image = builder.AddTitle(1, 1).Build();

            // Every language has the same list of menus, and every menu in it is the same program chain.
            var ifo = image.AsSpan(builder.VmgSector * SectorSize);
            BinaryPrimitives.WriteInt32BigEndian(ifo[0x1C..], 9); // Last sector of the IFO
            BinaryPrimitives.WriteInt32BigEndian(ifo[0xC8..], 2); // Sector of the menu table
            var table = ifo[(2 * SectorSize)..];
            const int Menu = 8 + (Languages * 8);
            BinaryPrimitives.WriteInt16BigEndian(table, Languages);
            for (var i = 1; i <= Languages; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(table[((i * 8) + 4)..], Menu);
            }

            const int ProgramChain = 8 + (Menus * 8);
            BinaryPrimitives.WriteInt16BigEndian(table[Menu..], Menus);
            for (var i = 1; i <= Menus; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(table[(Menu + (i * 8) + 4)..], ProgramChain);
            }

            var chain = table[(Menu + ProgramChain)..];
            chain[3] = Cells;
            BinaryPrimitives.WriteInt16BigEndian(chain[0xE6..], 0xEC);
            BinaryPrimitives.WriteInt16BigEndian(chain[0xE8..], 0xEC);

            using var stream = new MemoryStream(image, false);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var disc = Assert.Single(DvdDiscReader.Read(stream));

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 200_000_000);
            Assert.Empty(disc.Menus);
            Assert.NotNull(DvdImageReader.ReadMainTitle(disc, stream));
        }

        [Fact]
        public void ReadMainTitle_CellsOutOfOrder_GivesPartsInPlayingOrder()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1, 2], (Plain, 10, 20, 29), (Plain, 10, 0, 9)));
            titleSet.Titles.Add([(1, 1), (1, 2)]);
            builder.AddTitle(1, 1);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            var vob = builder.TitleVobSector(1);
            Assert.Equal(
                [new DvdByteRange((vob + 20) * SectorSize, (vob + 30) * SectorSize), new DvdByteRange(vob * SectorSize, (vob + 10) * SectorSize)],
                title.Parts.Select(p => p.Range));
        }

        [Fact]
        public void ReadMainTitle_ClockRestarts_StartsNewPart()
        {
            const byte RestartsClock = 0x02;
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (RestartsClock, 10, 0, 9), (Plain, 20, 10, 19), (RestartsClock, 30, 20, 29)));
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)], title.Parts.Select(p => p.Duration));
        }

        [Fact]
        public void ReadTitle_FindsTitleByNumber()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 30, 0, 9)));
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 10, 19)));
            titleSet.Titles.Add([(1, 1)]);
            titleSet.Titles.Add([(2, 1)]);
            builder.AddTitle(1, 1).AddTitle(1, 2);
            using var image = new MemoryStream(builder.Build());

            Assert.Equal(TimeSpan.FromSeconds(30), DvdImageReader.ReadTitle(image, 1)?.Duration);
            Assert.Equal(TimeSpan.FromSeconds(60), DvdImageReader.ReadTitle(image, 2)?.Duration);
            Assert.Null(DvdImageReader.ReadTitle(image, 3));
        }

        [Fact]
        public void ReadTitle_ProgramChainWithoutChapters_IsReadByItself()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 30, 0, 9)));
            titleSet.ProgramChains.Add(Chain([1, 2], (Plain, 60, 10, 19), (Plain, 20, 20, 29)));
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);
            using var image = new MemoryStream(builder.Build());

            var title = DvdImageReader.ReadTitle(image, 1, 2);

            Assert.NotNull(title);
            Assert.Equal((1, 2), (title.TitleNumber, title.ProgramChainNumber));
            Assert.Equal(TimeSpan.FromSeconds(80), title.Duration);
            Assert.Equal(TimeSpan.FromSeconds(60), title.GetCellStart(2, 2));
            Assert.Empty(title.Chapters);
            Assert.Null(DvdImageReader.ReadTitle(image, 1)!.ProgramChainNumber);
            Assert.Null(DvdImageReader.ReadTitle(image, 1, 3));
        }

        [Theory]
        [InlineData(new byte[] { 0x01, 0x58, 0x32, 0xD1 }, 7119.4790)] // 213371 frames, at 1001/30000 seconds each
        [InlineData(new byte[] { 0x00, 0x00, 0x01, 0xC0 }, 1.001)]
        [InlineData(new byte[] { 0x01, 0x58, 0x32, 0x52 }, 7112.48)] // 25 fps
        [InlineData(new byte[] { 0x00, 0x01, 0x00, 0x00 }, 60)] // No frame rate
        public void Time_ReturnsPlayingTime(byte[] data, double expected)
            => Assert.Equal(expected, DvdIfo.Time(data, 0).TotalSeconds, 4);

        [Fact]
        public void ReadMainTitle_AngleBlock_PlaysFirstAngle()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain(
                [1, 2, 4],
                (Plain, 10, 0, 9),
                (FirstAngle, 20, 10, 19),
                (LastAngle, 20, 20, 29),
                (Plain, 5, 30, 39)));
            titleSet.Titles.Add([(1, 1), (1, 2), (1, 3)]);
            builder.AddTitle(1, 1);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            Assert.Equal(TimeSpan.FromSeconds(35), title.Duration);
            Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)], title.Chapters);
            var vob = builder.TitleVobSector(1);
            Assert.Equal(
                [new DvdByteRange(vob * SectorSize, (vob + 20) * SectorSize), new DvdByteRange((vob + 30) * SectorSize, (vob + 40) * SectorSize)],
                title.Parts.Select(p => p.Range));
            Assert.True(title.HasInterleavedCells);
        }

        [Fact]
        public void ReadMainTitle_ListsTracksInDiscOrder()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.IsWide = true;
            titleSet.Audio.Add((0, "en", 1)); // AC-3
            titleSet.Audio.Add((6, "FR", 3)); // DTS, director's comments
            titleSet.Audio.Add((4, "de", 1)); // LPCM, not played by this title
            titleSet.Subpictures.Add(("en", 1));
            titleSet.Subpictures.Add(("es", 13)); // director's comments
            var pgc = Chain([1], (Plain, 60, 0, 9));
            pgc.AudioControl[1] = 0x8100; // DTS stream 1
            pgc.SubpictureControl[0] = 0x80000102; // widescreen 0, letterbox 1, pan-scan 2
            pgc.SubpictureControl[1] = 0x80030303;
            titleSet.ProgramChains.Add(pgc);
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            Assert.Equal(
                [
                    new DvdTrackInfo(0x80, false, "en", false, 0),
                    new DvdTrackInfo(0x89, false, "fr", true, 1),
                    new DvdTrackInfo(0x20, true, "en", false, 0),
                    new DvdTrackInfo(0x23, true, "es", true, 1)
                ],
                title.Tracks);
        }

        [Fact]
        public void ReadMainTitle_AbsoluteTitleSetAddress_FindsTitleSet()
        {
            var builder = new DvdImageBuilder { RelativeTitleSetAddresses = false };
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 0, 9)));
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);

            var title = Read(builder.Build());

            Assert.NotNull(title);
            Assert.Equal(TimeSpan.FromSeconds(60), title.Duration);
        }

        [Fact]
        public void ReadMainTitle_VideoPastEndOfImage_SkipsTitle()
        {
            var builder = new DvdImageBuilder { TrailingSectors = 0 };
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 0, 9)));
            titleSet.ProgramChains.Add(Chain([1], (Plain, 90, 10, 5000)));
            titleSet.Titles.Add([(1, 1)]);
            titleSet.Titles.Add([(2, 1)]);
            builder.AddTitle(1, 1).AddTitle(1, 2);
            var image = builder.Build();

            // Cut the image short of the second title's video.
            var title = Read(image.AsSpan(0, (int)(builder.TitleVobSector(1) + 100) * SectorSize).ToArray());

            Assert.NotNull(title);
            Assert.Equal(1, title.TitleNumber);
        }

        [Fact]
        public void ReadMainTitle_NoMpegVideoAtTitle_ReturnsNull()
        {
            var builder = new DvdImageBuilder { WritePackHeaders = false };
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(Chain([1], (Plain, 60, 0, 9)));
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);

            Assert.Null(Read(builder.Build()));
        }

        [Fact]
        public void ReadMainTitle_NotADvd_ReturnsNull()
        {
            Assert.Null(Read(new byte[200 * SectorSize]));
        }

        [Fact]
        public void ReadMainTitle_TruncatedIfo_ReturnsNull()
        {
            var builder = new DvdImageBuilder();
            builder.AddTitle(1, 1);
            var image = builder.Build();

            // The title table points past the end of VIDEO_TS.IFO.
            image[(builder.VmgSector * SectorSize) + 0xC7] = 9;

            Assert.Null(Read(image));
        }
    }
}
