using System;
using System.Globalization;
using System.IO;
using Jellyfin.MediaEncoding.Tests.Dvd;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.MediaEncoding.Dvd;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.MediaEncoding.Probing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder
{
    public sealed class DvdImageInputTests : IDisposable
    {
        private const int SectorSize = DvdImageReader.SectorSize;

        private readonly string _imagePath = Path.GetTempFileName();
        private readonly string _cachePath = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        private readonly MediaEncoder _encoder;

        public DvdImageInputTests()
        {
            var paths = new Mock<IServerApplicationPaths>();
            paths.SetupGet(p => p.CachePath).Returns(_cachePath);
            var configuration = new Mock<IServerConfigurationManager>();
            configuration.SetupGet(c => c.ApplicationPaths).Returns(paths.Object);
            _encoder = new MediaEncoder(
                Mock.Of<ILogger<MediaEncoder>>(),
                configuration.Object,
                Mock.Of<IFileSystem>(),
                Mock.Of<IBlurayExaminer>(),
                Mock.Of<ILocalizationManager>(),
                new ConfigurationBuilder().Build(),
                Mock.Of<IServerConfigurationManager>());
        }

        public void Dispose()
        {
            File.Delete(_imagePath);
            if (Directory.Exists(_cachePath))
            {
                Directory.Delete(_cachePath, true);
            }

            _encoder.Dispose();
        }

        private MediaSourceInfo DvdImage() => new()
        {
            Path = _imagePath,
            Protocol = MediaProtocol.File,
            VideoType = VideoType.Iso,
            IsoType = IsoType.Dvd
        };

        // A disc with one 60-second title in sectors 0-9 of its title VOBs.
        private long WriteDvdImage()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            var pgc = new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [(0, 60, 0, 9)] };
            titleSet.ProgramChains.Add(pgc);
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);
            File.WriteAllBytes(_imagePath, builder.Build());
            return builder.TitleVobSector(1) * SectorSize;
        }

        private static DvdTitleInfo Title(params TimeSpan[] chapters) => new()
        {
            TitleNumber = 1,
            Duration = TimeSpan.FromSeconds(1713.7),
            Chapters = chapters,
            Parts = [new DvdTitlePart(new DvdByteRange(0, SectorSize), TimeSpan.FromSeconds(1713.7))],
            Tracks = []
        };

        [Fact]
        public void GetInputArgument_DvdImage_PlaysMainTitleFromScript()
        {
            var start = WriteDvdImage();

            var argument = _encoder.GetInputArgument(_imagePath, DvdImage());

            var script = File.ReadAllText(argument.Trim('"'));
            Assert.Contains($"file 'subfile,,start,{start},end,{start + (10 * SectorSize)},,:{_imagePath}'\nduration 60\n", script, StringComparison.Ordinal);
            Assert.Equal(DvdConcatScript.InputOptions, _encoder.GetDiscImageInputOptions(DvdImage()));
            Assert.Equal(argument, _encoder.GetInputArgument(_imagePath, DvdImage()));
        }

        [Fact]
        public void GetInputArgument_OtherFileOfDvdSource_IsNotRedirected()
        {
            WriteDvdImage();
            var subtitles = _imagePath + ".mks";

            Assert.Equal($"file:\"{subtitles}\"", _encoder.GetInputArgument(subtitles, DvdImage()));
        }

        [Fact]
        public void GetInputArgument_UnreadableDvdImage_FallsBackToFile()
        {
            File.WriteAllBytes(_imagePath, new byte[100 * SectorSize]);

            Assert.Equal($"file:\"{_imagePath}\"", _encoder.GetInputArgument(_imagePath, DvdImage()));
            Assert.Empty(_encoder.GetDiscImageInputOptions(DvdImage()));
        }

        [Fact]
        public void GetDvdImageTitle_SameImage_ReadsDiscOnce()
        {
            WriteDvdImage();
            var first = _encoder.GetDvdImageTitle(DvdImage());

            Assert.NotNull(first);
            Assert.Same(first, _encoder.GetDvdImageTitle(DvdImage()));
        }

        [Fact]
        public void GetDvdImageTitle_TitleNumber_ReadsThatTitle()
        {
            WriteDvdImage();
            var source = DvdImage();
            source.DvdTitleNumber = 2;

            Assert.Null(_encoder.GetDvdImageTitle(source));
            Assert.NotNull(_encoder.GetDvdImageTitle(DvdImage()));
        }

        [Fact]
        public void GetDvdImageTitle_ImageWasInUse_IsReadLater()
        {
            WriteDvdImage();
            using (File.Open(_imagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Null(_encoder.GetDvdImageTitle(DvdImage()));
            }

            Assert.NotNull(_encoder.GetDvdImageTitle(DvdImage()));
        }

        [Fact]
        public void GetDvdImageTitle_ProgramChain_IsKeptApartFromItsTitle()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [(0, 60, 0, 9)] });
            titleSet.ProgramChains.Add(new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [(0, 30, 10, 19)] });
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);
            File.WriteAllBytes(_imagePath, builder.Build());
            var title = DvdImage();
            title.DvdTitleNumber = 1;
            var programChain = DvdImage();
            programChain.DvdTitleNumber = 1;
            programChain.DvdProgramChainNumber = 2;

            Assert.Equal(TimeSpan.FromSeconds(60), _encoder.GetDvdImageTitle(title)!.Duration);
            Assert.Equal(TimeSpan.FromSeconds(30), _encoder.GetDvdImageTitle(programChain)!.Duration);
        }

        [Theory]
        [InlineData(10, false, false)]
        [InlineData(5, false, true)]
        [InlineData(5, true, true)]
        public void NeedsSilence_DvdSoundEndsEarly_ReturnsTrue(double soundEnd, bool hasExternalSubtitles, bool expected)
        {
            var clip = DiscTrackEndsTests.CreateDvdClip(10, 0, (0x80, soundEnd));
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.Audio.Add((0, "en", 1)); // AC-3
            var pgc = new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [(0, 10, 0, (clip.Length / SectorSize) - 1)] };
            pgc.AudioControl[0] = 0x8000;
            titleSet.ProgramChains.Add(pgc);
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);
            var image = builder.Build();
            clip.CopyTo(image, builder.TitleVobSector(1) * SectorSize);
            File.WriteAllBytes(_imagePath, image);

            var source = DvdImage();
            var sound = new MediaStream { Type = MediaStreamType.Audio };
            source.MediaStreams = [new MediaStream { Type = MediaStreamType.Video }, sound];
            if (hasExternalSubtitles)
            {
                source.MediaStreams = [new MediaStream { Type = MediaStreamType.Subtitle, IsExternal = true, Path = _imagePath + ".srt" }, .. source.MediaStreams];
            }

            Assert.Equal(expected, _encoder.NeedsSilence(source, sound));
        }

        [Theory]
        [InlineData(VideoType.VideoFile, null)]
        [InlineData(VideoType.Iso, IsoType.BluRay)]
        [InlineData(VideoType.Dvd, null)]
        public void GetDvdImageTitle_NotDvdImage_ReturnsNull(VideoType videoType, IsoType? isoType)
        {
            WriteDvdImage();
            var source = DvdImage();
            source.VideoType = videoType;
            source.IsoType = isoType;

            Assert.Null(_encoder.GetDvdImageTitle(source));
        }

        [Fact]
        public void ApplyDvdTitleInfo_AddsDurationSizeAndChapters()
        {
            var result = new InternalMediaInfoResult { Format = new MediaFormatInfo { Duration = "1715.328", Size = "517", BitRate = "2" } };

            MediaEncoder.ApplyDvdTitleInfo(result, Title(TimeSpan.Zero, TimeSpan.FromSeconds(61)), true);

            Assert.Equal("1713.7", result.Format.Duration);
            Assert.Equal((SectorSize.ToString(CultureInfo.InvariantCulture), "10"), (result.Format.Size, result.Format.BitRate));
            Assert.Equal(2, result.Chapters.Count);
            Assert.Equal("61", result.Chapters[1].StartTime);
            Assert.Equal("1713.7", result.Chapters[1].EndTime);
        }

        [Fact]
        public void ApplyDiscSize_SeveralParts_AddsThemUp()
        {
            var result = new InternalMediaInfoResult { Format = new MediaFormatInfo { Size = "517", BitRate = "2" } };

            MediaEncoder.ApplyDiscSize(result, [(1000, TimeSpan.FromSeconds(1)), (5000, TimeSpan.FromSeconds(3))]);

            Assert.Equal(("6000", "12000"), (result.Format.Size, result.Format.BitRate));
        }

        [Fact]
        public void ApplyDvdTitleInfo_ChaptersNotRequested_AddsNone()
        {
            var result = new InternalMediaInfoResult { Format = new MediaFormatInfo() };

            MediaEncoder.ApplyDvdTitleInfo(result, Title(TimeSpan.Zero, TimeSpan.FromSeconds(61)), false);

            Assert.Null(result.Chapters);
        }
    }
}
