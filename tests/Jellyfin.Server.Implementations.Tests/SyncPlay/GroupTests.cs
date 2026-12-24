using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Controller.SyncPlay.Requests;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.SyncPlay;

public class GroupTests
{
    public GroupTests()
    {
        var mockLogger = new Mock<ILogger<Emby.Server.Implementations.SyncPlay.Group>>();
        MockLoggerFactory = new Mock<ILoggerFactory>();
        MockLoggerFactory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(mockLogger.Object);

        MockUserManager = new Mock<IUserManager>();
        MockSessionManager = new Mock<ISessionManager>();
        MockLibraryManager = new Mock<ILibraryManager>();
        MockItem = new Mock<BaseItem>();
        MockItem.Setup(i => i.IsVisibleStandalone(It.IsAny<User>())).Returns(true);
    }

    private Mock<ILoggerFactory> MockLoggerFactory { get; }

    private Mock<IUserManager> MockUserManager { get; }

    private Mock<ISessionManager> MockSessionManager { get; }

    private Mock<ILibraryManager> MockLibraryManager { get; }

    private Mock<BaseItem> MockItem { get; }

    [Fact]
    public void HasAccessToPlayQueue_ReturnsTrue_WhenItemsAreVisible()
    {
        MockLibraryManager.Setup(m => m.GetItemById(It.IsAny<Guid>())).Returns(MockItem.Object);

        var group = new Emby.Server.Implementations.SyncPlay.Group(MockLoggerFactory.Object, MockUserManager.Object, MockSessionManager.Object, MockLibraryManager.Object);
        var itemId = Guid.NewGuid();
        var playlist = new List<Guid> { itemId };
        group.PlayQueue.Reset();
        group.PlayQueue.SetPlaylist(playlist);

        Assert.Single(group.PlayQueue.GetPlaylist());
        Assert.Equal(itemId, group.PlayQueue.GetPlaylist()[0].ItemId);

        var user = new User("test-user", "auth-provider", "pwdreset-provider");
        var result = group.HasAccessToPlayQueue(user);

        Assert.True(result);
    }

    [Fact]
    public void HasAccessToPlayQueue_ReturnsFalse_WhenLibraryReturnsNullForItem()
    {
        MockLibraryManager.Setup(m => m.GetItemById(It.IsAny<Guid>())).Returns((BaseItem?)null);

        Assert.Null(MockLibraryManager.Object.GetItemById(Guid.NewGuid()));

        var group = new Emby.Server.Implementations.SyncPlay.Group(MockLoggerFactory.Object, MockUserManager.Object, MockSessionManager.Object, MockLibraryManager.Object);
        var itemId = Guid.NewGuid();
        var playlist = new List<Guid> { itemId };
        group.PlayQueue.Reset();
        group.PlayQueue.SetPlaylist(playlist);

        Assert.Single(group.PlayQueue.GetPlaylist());
        Assert.Equal(itemId, group.PlayQueue.GetPlaylist()[0].ItemId);

        var user = new User("test-user", "auth-provider", "pwdreset-provider");
        var result = group.HasAccessToPlayQueue(user);

        Assert.False(result);
    }

    [Theory]
    [InlineData(VideoType.Iso, "main", 5)]
    [InlineData(VideoType.Iso, "version", 5)]
    // A disc's menu plays its bonus videos as part of the item. The others in the group get the item itself.
    [InlineData(VideoType.Iso, "bonus", 0)]
    [InlineData(VideoType.VideoFile, "bonus", 5)]
    public void CreateGroup_DuringPlayback_GoesOnWithItem(VideoType videoType, string mediaSource, int expectedMinutes)
    {
        var item = new Movie { Id = Guid.NewGuid(), VideoType = videoType };
        var version = new Movie { Id = Guid.NewGuid(), VideoType = videoType };
        MockLibraryManager.Setup(m => m.GetItemById(version.Id)).Returns(version);
        var session = new SessionInfo(MockSessionManager.Object, NullLogger.Instance)
        {
            Id = "session",
            FullNowPlayingItem = item,
            NowPlayingQueue = [new QueueItem { Id = item.Id, PlaylistItemId = "0" }]
        };
        var mediaSourceId = mediaSource switch
        {
            "main" => item.Id,
            "version" => version.Id,
            _ => Guid.NewGuid()
        };
        session.PlayState.MediaSourceId = mediaSourceId.ToString("N", CultureInfo.InvariantCulture);
        session.PlayState.PositionTicks = TimeSpan.FromMinutes(5).Ticks;

        var group = new Emby.Server.Implementations.SyncPlay.Group(MockLoggerFactory.Object, MockUserManager.Object, MockSessionManager.Object, MockLibraryManager.Object);
        group.CreateGroup(session, new NewGroupRequest("group"), CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes).Ticks, group.PositionTicks);
    }
}
