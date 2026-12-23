using System;
using System.IO;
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

        public void Dispose() => File.Delete(_imagePath);

        [Fact]
        public async Task Open_ApiKey_WorksWithoutUser()
        {
            var builder = new DvdImageBuilder();
            var titleSet = builder.AddTitleSet();
            titleSet.ProgramChains.Add(new DvdImageBuilder.ProgramChainSpec { Programs = [1], Cells = [(0, 30, 0, 9)] });
            titleSet.Titles.Add([(1, 1)]);
            builder.AddTitle(1, 1);
            await File.WriteAllBytesAsync(_imagePath, builder.Build(), TestContext.Current.CancellationToken);
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.Setup(c => c.Configuration).Returns(new ServerConfiguration());

            // Like the real one, the user manager throws if it is asked for the user of an API key.
            var manager = new DvdMenuManager(
                Mock.Of<IMediaEncoder>(),
                new Mock<IUserManager>(MockBehavior.Strict).Object,
                Mock.Of<ILocalizationManager>(),
                configurationManager.Object,
                NullLogger<DvdMenuManager>.Instance);
            var state = await manager.Open(
                new Video { Id = Guid.NewGuid(), Path = _imagePath, IsoType = IsoType.Dvd },
                Guid.Empty,
                false,
                null,
                TestContext.Current.CancellationToken);

            Assert.Equal((DvdMenuStateType.Title, TimeSpan.FromSeconds(30).Ticks), (state!.Type, state.RunTimeTicks));
        }
    }
}
