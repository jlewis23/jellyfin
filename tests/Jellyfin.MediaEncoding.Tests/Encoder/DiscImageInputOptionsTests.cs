using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.MediaEncoding.Encoder;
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
    public sealed class DiscImageInputOptionsTests : IDisposable
    {
        private readonly string _imagePath = Path.GetTempFileName();
        private readonly Mock<IBlurayExaminer> _examiner = new();
        private readonly string _cachePath = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
        private readonly MediaEncoder _encoder;

        public DiscImageInputOptionsTests()
        {
            var paths = new Mock<IServerApplicationPaths>();
            paths.SetupGet(p => p.CachePath).Returns(_cachePath);
            var configuration = new Mock<IServerConfigurationManager>();
            configuration.SetupGet(c => c.ApplicationPaths).Returns(paths.Object);
            _encoder = new MediaEncoder(
                Mock.Of<ILogger<MediaEncoder>>(),
                configuration.Object,
                Mock.Of<IFileSystem>(),
                _examiner.Object,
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

        private MediaSourceInfo BlurayImage() => new()
        {
            Path = _imagePath,
            Protocol = MediaProtocol.File,
            VideoType = VideoType.Iso,
            IsoType = IsoType.BluRay
        };

        [Fact]
        public void GetDiscImageInputOptions_BlurayImage_SelectsMainPlaylist()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo { PlaylistName = "00800.MPLS" });

            Assert.Equal("-playlist 800", _encoder.GetDiscImageInputOptions(BlurayImage()));
        }

        [Fact]
        public void GetInputArgument_BlurayImageClips_PlaysThemFromScript()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo
            {
                PlaylistName = "00800.MPLS",
                ImageClips = [new BlurayImageClip([(2048, 4096)], TimeSpan.FromSeconds(10), null, null)]
            });

            var argument = _encoder.GetInputArgument(_imagePath, BlurayImage());

            Assert.Contains($"file 'subfile,,start,2048,end,4096,,:{_imagePath}'\nduration 10\n", File.ReadAllText(argument.Trim('"')), StringComparison.Ordinal);
            Assert.StartsWith("-f concat ", _encoder.GetDiscImageInputOptions(BlurayImage()), StringComparison.Ordinal);
        }

        [Fact]
        public void GetInputArgument_NoBlurayImageClips_LetsFfmpegOpenImage()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo { PlaylistName = "00800.MPLS", ImageClips = [] });

            Assert.Equal($"bluray:\"{_imagePath}\"", _encoder.GetInputArgument(_imagePath, BlurayImage()));
        }

        [Fact]
        public void GetDiscImageInputOptions_SameImage_ScansDiscOnce()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo { PlaylistName = "00001.MPLS" });

            _encoder.GetDiscImageInputOptions(BlurayImage());
            _encoder.GetDiscImageInputOptions(BlurayImage());

            _examiner.Verify(e => e.GetDiscInfo(_imagePath), Times.Once);
        }

        [Fact]
        public void GetDiscImageInputOptions_ImageChanged_ScansDiscAgain()
        {
            _examiner.SetupSequence(e => e.GetDiscInfo(_imagePath))
                .Returns(new BlurayDiscInfo { PlaylistName = "00001.MPLS" })
                .Returns(new BlurayDiscInfo { PlaylistName = "00002.MPLS" });

            Assert.Equal("-playlist 1", _encoder.GetDiscImageInputOptions(BlurayImage()));
            File.SetLastWriteTimeUtc(_imagePath, DateTime.UtcNow.AddMinutes(1));

            Assert.Equal("-playlist 2", _encoder.GetDiscImageInputOptions(BlurayImage()));
        }

        [Fact]
        public void GetDiscImageInputOptions_ScanFails_LetsFfmpegChoose()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Throws(new InvalidDataException("not a UDF image"));

            Assert.Equal(string.Empty, _encoder.GetDiscImageInputOptions(BlurayImage()));
        }

        [Fact]
        public void GetDiscImageInputOptions_ImageWasInUse_ScansDiscLater()
        {
            _examiner.SetupSequence(e => e.GetDiscInfo(_imagePath))
                .Throws(new IOException("The image is in use"))
                .Returns(new BlurayDiscInfo { PlaylistName = "00001.MPLS" });

            Assert.Equal(string.Empty, _encoder.GetDiscImageInputOptions(BlurayImage()));
            Assert.Equal("-playlist 1", _encoder.GetDiscImageInputOptions(BlurayImage()));
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(2, true)] // Ends early
        [InlineData(3, true)] // Isn't in the first clip
        [InlineData(9, false)]
        public void NeedsSilence_BlurayTrackHasGap_ReturnsTrue(int track, bool expected)
        {
            var first = DiscTrackEndsTests.CreateBlurayClip(10, (0x1100, 10), (0x1101, 10));
            var second = DiscTrackEndsTests.CreateBlurayClip(10, (0x1100, 10), (0x1101, 5), (0x1102, 10));
            File.WriteAllBytes(_imagePath, [.. first, .. second]);
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo
            {
                PlaylistName = "00001.MPLS",
                StreamPids = [0x1011, 0x1100, 0x1101, 0x1102],
                ImageClips =
                [
                    new BlurayImageClip([(0, first.Length)], TimeSpan.FromSeconds(10), null, null) { StreamPids = [0x1011, 0x1100, 0x1101] },
                    new BlurayImageClip([(first.Length, first.Length + second.Length)], TimeSpan.FromSeconds(10), null, null) { StreamPids = [0x1011, 0x1100, 0x1101, 0x1102] }
                ]
            });

            // Subtitles in a file next to the image come before the disc's tracks.
            var source = BlurayImage();
            var tracks = Enumerable.Range(0, 10).Select(i => new MediaStream { Type = i == 0 ? MediaStreamType.Video : MediaStreamType.Audio, Index = i + 1 }).ToList();
            source.MediaStreams = [new MediaStream { Type = MediaStreamType.Subtitle, IsExternal = true, Path = _imagePath + ".srt" }, .. tracks];

            Assert.Equal(expected, _encoder.NeedsSilence(source, tracks[track]));
            Assert.Equal(track == 3, _encoder.StartsWithSilence(source, tracks[track], TimeSpan.Zero));
            Assert.False(_encoder.StartsWithSilence(source, tracks[track], TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public void GetInputArgument_FileNextToImage_IsOrdinaryFile()
        {
            var subtitles = _imagePath + ".mks";

            Assert.Equal($"file:\"{subtitles}\"", _encoder.GetInputArgument(subtitles, BlurayImage()));
        }

        [Fact]
        public void GetDiscImageInputOptions_LinkedImageChanges_ScansDiscAgain()
        {
            var link = _imagePath + ".link";
            try
            {
                File.CreateSymbolicLink(link, _imagePath);
            }
            catch (IOException)
            {
                Assert.Skip("Windows only lets some users create links.");
            }

            try
            {
                _examiner.SetupSequence(e => e.GetDiscInfo(link))
                    .Returns(new BlurayDiscInfo { PlaylistName = "00001.MPLS" })
                    .Returns(new BlurayDiscInfo { PlaylistName = "00002.MPLS" });
                var source = BlurayImage();
                source.Path = link;
                Assert.Equal("-playlist 1", _encoder.GetDiscImageInputOptions(source));

                File.WriteAllBytes(_imagePath, new byte[100]);

                Assert.Equal("-playlist 2", _encoder.GetDiscImageInputOptions(source));
            }
            finally
            {
                File.Delete(link);
            }
        }

        [Fact]
        public void NeedsSilence_OtherFile_ReturnsFalse()
            => Assert.False(_encoder.NeedsSilence(
                new MediaSourceInfo { Path = _imagePath, Protocol = MediaProtocol.File, VideoType = VideoType.VideoFile },
                new MediaStream { Type = MediaStreamType.Audio, Index = 1 }));

        [Fact]
        public void GetDiscImageInputOptions_NoPlaylistFound_LetsFfmpegChoose()
        {
            _examiner.Setup(e => e.GetDiscInfo(_imagePath)).Returns(new BlurayDiscInfo());

            Assert.Equal(string.Empty, _encoder.GetDiscImageInputOptions(BlurayImage()));
        }

        [Theory]
        [InlineData(VideoType.VideoFile, null)]
        [InlineData(VideoType.BluRay, null)]
        [InlineData(VideoType.Iso, IsoType.Dvd)]
        [InlineData(VideoType.Iso, null)]
        public void GetDiscImageInputOptions_NotBlurayImage_ReturnsEmpty(VideoType videoType, IsoType? isoType)
        {
            var source = BlurayImage();
            source.VideoType = videoType;
            source.IsoType = isoType;

            Assert.Equal(string.Empty, _encoder.GetDiscImageInputOptions(source));
            _examiner.Verify(e => e.GetDiscInfo(It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public void GetDiscImageInputOptions_MissingImage_ReturnsEmpty()
        {
            var source = BlurayImage();
            source.Path = _imagePath + ".missing";

            Assert.Equal(string.Empty, _encoder.GetDiscImageInputOptions(source));
        }
    }
}
