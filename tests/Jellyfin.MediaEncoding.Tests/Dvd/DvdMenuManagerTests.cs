using System;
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

            Assert.Equal(expected, DvdMenuManager.GetStreamIndex(title, title, null, isSubtitle, number));
        }

        [Theory]
        [InlineData(0, 2)]
        [InlineData(null, 2)] // It has no other sound
        public void GetStreamIndex_CopyOfMovie_FindsTrackInTheMovie(int? number, int expected)
            => Assert.Equal(expected, DvdMenuManager.GetStreamIndex(CreateTitle(0, 0x81, 0x20), CreateTitle(0, 0x80, 0x81, 0x20), null, false, number));

        // Opens a disc whose titles play one cell each.
        private async Task<DvdMenuState?> Open(DvdImageBuilder builder, params (byte Category, int Seconds, long FirstSector, long LastSector)[] titles)
        {
            var titleSet = builder.AddTitleSet();
            for (var i = 1; i <= titles.Length; i++)
            {
                titleSet.ProgramChains.Add(new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [titles[i - 1]] });
                titleSet.Titles.Add([(i, 1)]);
                builder.AddTitle(1, i);
            }

            await File.WriteAllBytesAsync(_imagePath, builder.Build(), TestContext.Current.CancellationToken);
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.Setup(c => c.Configuration).Returns(new ServerConfiguration());
            var mediaEncoder = new Mock<IMediaEncoder>();
            mediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new MediaInfo());

            // Like the real one, the user manager throws if it is asked for the user of an API key.
            var manager = new DvdMenuManager(
                mediaEncoder.Object,
                new Mock<IUserManager>(MockBehavior.Strict).Object,
                Mock.Of<ILocalizationManager>(),
                configurationManager.Object,
                NullLogger<DvdMenuManager>.Instance);
            return await manager.Open(
                new Video { Id = _videoId, Path = _imagePath, IsoType = IsoType.Dvd },
                Guid.Empty,
                false,
                null,
                TestContext.Current.CancellationToken);
        }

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
    }
}
