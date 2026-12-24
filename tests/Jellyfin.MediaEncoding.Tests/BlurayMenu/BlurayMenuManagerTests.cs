using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.MediaEncoding.BlurayMenu;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BlurayMenu;

public class BlurayMenuManagerTests
{
    private static readonly BlurayDiscInfo _movie = CreateMovie(true);

    // TrueHD sound comes with an AC-3 version that has the same packet id.
    private static readonly MediaStreamType[] _types =
    [
        MediaStreamType.Video,
        MediaStreamType.Audio,
        MediaStreamType.Audio,
        MediaStreamType.Audio,
        MediaStreamType.Subtitle,
        MediaStreamType.Subtitle
    ];

    private static readonly MediaStream[] _streams = _types.Select((type, i) => new MediaStream { Type = type, Index = i }).ToArray();

    private static readonly BlurayDiscInfo _disc = new()
    {
        MediaStreams = _types.Select(type => new MediaStream { Type = type }).ToArray(),
        StreamPids = [0x1011, 0x1100, 0x1100, 0x1101, 0x1200, 0x1201],
        PlaylistPids = [0x1011, 0x1100, 0x1101, 0x1201, 0x1200]
    };

    [Fact]
    public void IsMovie_MoviePlaylist_ReturnsTrue()
        => Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00001.mpls", 1, 2, 3, 4), _movie));

    [Theory]
    [InlineData(4, 2, 3, 1)]
    [InlineData(1, 3, 2, 4, 9)]
    public void IsMovie_Decoy_ReturnsTrue(params int[] clips)
        => Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00002.MPLS", clips), _movie));

    [Theory]
    [InlineData(5, 6, 7, 8)]
    [InlineData(1, 2, 3, 8)]
    [InlineData(1, 2)]
    [InlineData(9)]
    public void IsMovie_OtherVideo_ReturnsFalse(params int[] clips)
        => Assert.False(BlurayMenuManager.IsMovie(CreatePlaylist("00003.MPLS", clips), _movie));

    [Theory]
    [InlineData(true, 1, 2, 3, 4)]
    [InlineData(true, 9, 1, 2, 3, 4)] // After a logo
    [InlineData(false, 1, 3, 2, 4)]
    public void IsMovie_NobodyKnowsRightOrder_LeavesItToTheDisc(bool expected, params int[] clips)
        => Assert.Equal(expected, BlurayMenuManager.IsMovie(CreatePlaylist("00002.MPLS", clips), CreateMovie(false)));

    [Fact]
    public void IsMovie_MovieInOneClip_OnlyMatchesItsPlaylist()
    {
        var movie = CreatePlaylist("00001.MPLS", 1);

        Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00001.MPLS", 1), movie));
        Assert.False(BlurayMenuManager.IsMovie(CreatePlaylist("00002.MPLS", 2), movie));
    }

    [Fact]
    public void IsDecoy_OnlyIfClipsAreInAnotherOrder()
    {
        Assert.False(BlurayMenuManager.IsDecoy(CreatePlaylist("00001.mpls", 1, 2, 3, 4), _movie));
        Assert.False(BlurayMenuManager.IsDecoy(CreatePlaylist("00002.MPLS", 1, 2, 3, 4), _movie));
        Assert.True(BlurayMenuManager.IsDecoy(CreatePlaylist("00003.MPLS", 4, 2, 3, 1), _movie));
    }

    [Theory]
    [InlineData(MediaStreamType.Audio, 1, 1)]
    [InlineData(MediaStreamType.Audio, 2, 3)]
    [InlineData(MediaStreamType.Subtitle, 1, 5)]
    [InlineData(MediaStreamType.Subtitle, 2, 4)]
    [InlineData(MediaStreamType.Audio, 3, null)]
    [InlineData(MediaStreamType.Audio, 0, null)]
    [InlineData(MediaStreamType.Subtitle, 0xFFF, null)]
    public void GetStreamIndex_Number_CountsInTheOrderOfThePlaylist(MediaStreamType type, int number, int? expected)
        => Assert.Equal(expected, BlurayMenuManager.GetStreamIndex(_disc, _disc, _streams, type, number));

    [Fact]
    public void GetStreamIndex_ExternalSubtitles_AreLeftOut()
    {
        var streams = _streams.Prepend(new MediaStream { Type = MediaStreamType.Subtitle, Index = 6, IsExternal = true });

        Assert.Equal(4, BlurayMenuManager.GetStreamIndex(_disc, _disc, streams, MediaStreamType.Subtitle, 2));
    }

    [Fact]
    public void GetStreamIndex_OtherNumberOfTracks_ReturnsNull()
        => Assert.Null(BlurayMenuManager.GetStreamIndex(_disc, _disc, _streams.Skip(2), MediaStreamType.Audio, 2));

    [Fact]
    public void GetStreamIndex_OtherPlaylist_FindsSameTrack()
    {
        // A copy of the movie that starts with another language.
        var copy = new BlurayDiscInfo
        {
            MediaStreams = _disc.MediaStreams,
            StreamPids = _disc.StreamPids,
            PlaylistPids = [0x1011, 0x1101, 0x1100, 0x1200, 0x1201]
        };

        Assert.Equal(3, BlurayMenuManager.GetStreamIndex(copy, _disc, _streams, MediaStreamType.Audio, 1));
        Assert.Equal(1, BlurayMenuManager.GetStreamIndex(copy, _disc, _streams, MediaStreamType.Audio, 2));
    }

    [Theory]
    [InlineData("IMPLEMENTOR=\"Somebody\"\nJAVA_RUNTIME_VERSION=\"24+1\"\nJAVA_VERSION=\"21.0.13.1\"\n", 21)]
    [InlineData("JAVA_VERSION=\"24\"\r\n", 24)]
    [InlineData("JAVA_VERSION=\"1.8.0_392\"\n", 8)]
    [InlineData("OS_NAME=\"Windows\"\n", null)]
    [InlineData("", null)]
    public void ParseJavaVersion_ReturnsMajorVersion(string release, int? expected)
        => Assert.Equal(expected, BlurayMenuManager.ParseJavaVersion(release));

    [Fact]
    public async Task FindExpendable_LeavesOtherViewersAlone()
    {
        var viewer = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var sessions = new[] { Guid.NewGuid(), viewer, viewer, Guid.NewGuid() }.Select(u => BlurayMenuSessionTests.CreateSession(u)).ToArray();
        var connections = sessions.Select(s => s.StreamUpdates(Stream.Null, cancellation.Token)).ToArray();
        var later = DateTime.UtcNow + TimeSpan.FromMinutes(1);

        Assert.Same(sessions[1], BlurayMenuManager.FindExpendable(sessions, viewer, later));
        Assert.Null(BlurayMenuManager.FindExpendable(sessions, Guid.NewGuid(), later));

        await cancellation.CancelAsync();
        await Task.WhenAll(connections);
    }

    [Fact]
    public async Task FindExpendable_NobodyWatches_ReturnsTheOneLeftFirst()
    {
        var sessions = new[] { BlurayMenuSessionTests.CreateSession(Guid.NewGuid()), BlurayMenuSessionTests.CreateSession(Guid.NewGuid()) };
        var start = sessions[1].StartTime;

        // Its app may only just have started it.
        Assert.Null(BlurayMenuManager.FindExpendable(sessions, Guid.NewGuid(), start + TimeSpan.FromSeconds(1)));
        Assert.Same(sessions[0], BlurayMenuManager.FindExpendable(sessions, Guid.NewGuid(), start + TimeSpan.FromMinutes(1)));

        // Somebody has watched the older one since.
        await Task.Delay(20, TestContext.Current.CancellationToken);
        await sessions[0].StreamUpdates(Stream.Null, new CancellationToken(true));
        Assert.Same(sessions[1], BlurayMenuManager.FindExpendable(sessions, Guid.NewGuid(), start + TimeSpan.FromMinutes(1)));
    }

    private static BlurayDiscInfo CreateMovie(bool isRecognized)
    {
        var movie = CreatePlaylist("00001.MPLS", 1, 2, 3, 4);
        movie.IsRecognizedAmongDecoys = isRecognized;
        return movie;
    }

    private static BlurayDiscInfo CreatePlaylist(string name, params int[] clips)
        => new()
        {
            PlaylistName = name,
            RunTimeTicks = TimeSpan.FromMinutes(30 * clips.Length).Ticks,
            ClipNames = clips.Select(c => $"{c:D5}.M2TS").ToList()
        };
}
