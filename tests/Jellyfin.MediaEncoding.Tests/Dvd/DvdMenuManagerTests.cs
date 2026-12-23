using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Dvd;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public sealed class DvdMenuManagerTests : IDisposable
    {
        private readonly string _imagePath = Path.GetTempFileName();
        private readonly Guid _videoId = Guid.NewGuid();
        private readonly Mock<IMediaEncoder> _mediaEncoder = new();
        private readonly DvdMenuManager _manager;

        public DvdMenuManagerTests()
        {
            _mediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new MediaInfo());
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.Setup(c => c.Configuration).Returns(new ServerConfiguration());

            // Like the real one, the user manager throws if it is asked for the user of an API key.
            _manager = new DvdMenuManager(
                _mediaEncoder.Object,
                new Mock<IUserManager>(MockBehavior.Strict).Object,
                Mock.Of<ILocalizationManager>(),
                configurationManager.Object,
                NullLogger<DvdMenuManager>.Instance);
        }

        public void Dispose() => File.Delete(_imagePath);

        [Fact]
        public async Task Open_ApiKey_WorksWithoutUser()
        {
            var state = await Open(new DvdImageBuilder(), (0, 30, 0, 9));

            Assert.Equal((DvdMenuStateType.Title, TimeSpan.FromSeconds(30).Ticks), (state!.Type, state.RunTimeTicks));
        }

        [Fact]
        public async Task Open_DiscStartsCopyOfMovie_PlaysTheItemItself()
        {
            var state = await Open(new DvdImageBuilder { FirstPlayCommand = 0x3002000000020000 }, (0, 30, 0, 9), (0, 30, 0, 9)); // JumpTT 2

            Assert.Equal((2, _videoId.ToString("N")), (state!.TitleNumber, state.MediaSourceId));
        }

        [Fact]
        public async Task Open_DiscStartsOtherTitle_PlaysThatByItself()
        {
            var state = await Open(new DvdImageBuilder { FirstPlayCommand = 0x3002000000020000 }, (0, 30, 0, 9), (0, 30, 10, 19));

            Assert.Equal(2, state!.TitleNumber);
            Assert.NotEqual(_videoId.ToString("N"), state.MediaSourceId);
        }

        [Fact]
        public async Task EndTitle_RequestArrivesTwice_GoesOnOnce()
        {
            var first = await Open(new DvdImageBuilder(), (0, 30, 0, 9), (0, 20, 10, 19), (0, 10, 20, 29));

            var second = await EndTitle(first!, first!.Number);
            var again = await EndTitle(first, first.Number);
            var third = await EndTitle(first, second!.Number);

            Assert.Equal([30, 20, 20, 10], new[] { first, second, again, third }.Select(GetSeconds));
            Assert.Equal(second.Number, again!.Number);
        }

        [Fact]
        public async Task EndTitle_RequestWasInterrupted_GoesOnOnce()
        {
            _mediaEncoder
                .SetupSequence(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException())
                .ReturnsAsync(new MediaInfo());
            var first = await Open(new DvdImageBuilder(), (0, 30, 0, 9), (0, 20, 10, 19), (0, 10, 20, 29));

            await Assert.ThrowsAsync<OperationCanceledException>(() => EndTitle(first!, first!.Number));
            var second = await EndTitle(first!, first!.Number);

            Assert.Equal(20, GetSeconds(second));
        }

        [Fact]
        public async Task EndTitle_WithoutNumber_AlwaysGoesOn()
        {
            var first = await Open(new DvdImageBuilder(), (0, 30, 0, 9), (0, 20, 10, 19), (0, 10, 20, 29));

            await EndTitle(first!, null);
            var third = await EndTitle(first!, null);

            Assert.Equal(10, GetSeconds(third));
        }

        [Fact]
        public void IsMovie_SameVideo_NeedsTheMovieToHaveAllTracks()
        {
            var movie = CreateTitle(0, 0x80, 0x81, 0x20);

            Assert.True(DvdMenuManager.IsMovie(CreateTitle(0, 0x80, 0x81, 0x20), movie));
            Assert.True(DvdMenuManager.IsMovie(CreateTitle(0, 0x81), movie));
            Assert.False(DvdMenuManager.IsMovie(CreateTitle(0, 0x82), movie));
            Assert.False(DvdMenuManager.IsMovie(CreateTitle(2048, 0x80, 0x81, 0x20), movie));
        }

        [Theory]
        [InlineData(false, 1, 2)]
        [InlineData(false, 2, null)]
        [InlineData(false, null, null)] // The app chooses
        [InlineData(true, 0, 3)]
        [InlineData(true, null, null)]
        public void GetStreamIndex_Title_CountsTheVideoFirst(bool isSubtitle, int? number, int? expected)
        {
            var title = CreateTitle(0, 0x80, 0x81, 0x20);

            Assert.Equal(expected, DvdMenuManager.GetStreamIndex(title, title, CreateStreams(), null, isSubtitle, number));
        }

        [Theory]
        [InlineData(false, 1, 4)]
        [InlineData(true, 0, 5)]
        public void GetStreamIndex_FilesNextToTheImage_AreLeftOut(bool isSubtitle, int number, int expected)
        {
            var title = CreateTitle(0, 0x80, 0x81, 0x20);

            Assert.Equal(expected, DvdMenuManager.GetStreamIndex(title, title, CreateStreams(MediaStreamType.Subtitle, MediaStreamType.Audio), null, isSubtitle, number));
        }

        [Fact]
        public void GetStreamIndex_OtherNumberOfTracks_ReturnsNull()
        {
            var title = CreateTitle(0, 0x80, 0x81, 0x82, 0x20);

            Assert.Null(DvdMenuManager.GetStreamIndex(title, title, CreateStreams(), null, false, 1));
        }

        [Theory]
        [InlineData(0, 2)]
        [InlineData(null, 2)] // It has no other sound
        public void GetStreamIndex_CopyOfMovie_FindsTrackInTheMovie(int? number, int expected)
            => Assert.Equal(expected, DvdMenuManager.GetStreamIndex(CreateTitle(0, 0x81, 0x20), CreateTitle(0, 0x80, 0x81, 0x20), CreateStreams(), null, false, number));

        private static double GetSeconds(DvdMenuState? state) => TimeSpan.FromTicks(state!.RunTimeTicks).TotalSeconds;

        private Task<DvdMenuState?> EndTitle(DvdMenuState state, int? number)
            => _manager.EndTitle(state.SessionId, Guid.Empty, number, TestContext.Current.CancellationToken);

        // Opens a disc whose titles play one cell each, one after the other.
        private async Task<DvdMenuState?> Open(DvdImageBuilder builder, params (byte Category, int Seconds, long FirstSector, long LastSector)[] titles)
        {
            var titleSet = builder.AddTitleSet();
            for (var i = 1; i <= titles.Length; i++)
            {
                titleSet.ProgramChains.Add(new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [titles[i - 1]], NextProgramChain = i < titles.Length ? i + 1 : 0 });
                titleSet.Titles.Add([(i, 1)]);
                builder.AddTitle(1, i);
            }

            await File.WriteAllBytesAsync(_imagePath, builder.Build(), TestContext.Current.CancellationToken);
            return await _manager.Open(
                new DvdVideo { Id = _videoId, Path = _imagePath, IsoType = IsoType.Dvd },
                Guid.Empty,
                false,
                null,
                TestContext.Current.CancellationToken);
        }

        // The tracks of a title with two for sound and one for subtitles, after those of files next to the image.
        private static MediaStream[] CreateStreams(params MediaStreamType[] externalTypes)
            => externalTypes
                .Select(type => new MediaStream { Type = type, IsExternal = true })
                .Concat(new[] { MediaStreamType.Video, MediaStreamType.Audio, MediaStreamType.Audio, MediaStreamType.Subtitle }.Select(type => new MediaStream { Type = type }))
                .Select((stream, index) =>
                {
                    stream.Index = index;
                    return stream;
                })
                .ToArray();

        private static DvdTitleInfo CreateTitle(long start, params int[] streamIds)
            => new()
            {
                TitleNumber = 1,
                Duration = TimeSpan.FromSeconds(30),
                Chapters = [],
                Parts = [new DvdTitlePart(new DvdByteRange(start, start + 2048), TimeSpan.FromSeconds(30))],
                Tracks = streamIds
                    .GroupBy(id => id < 0x80)
                    .SelectMany(tracks => tracks.Select((id, i) => new DvdTrackInfo(id, tracks.Key, null, false, i)))
                    .ToList()
            };

        private sealed class DvdVideo : Video
        {
            public override IReadOnlyList<MediaStream> GetMediaStreams() => [];
        }
    }
}
