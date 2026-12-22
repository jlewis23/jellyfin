using System;
using System.Linq;
using MediaBrowser.MediaEncoding.BlurayMenu;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BlurayMenu;

public class BlurayMenuManagerTests
{
    private static readonly BlurayDiscInfo _movie = CreatePlaylist("00667.MPLS", 1, 2, 3, 4);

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
        StreamPids = [0x1011, 0x1100, 0x1100, 0x1101, 0x1200, 0x1201]
    };

    [Fact]
    public void IsMovie_MoviePlaylist_ReturnsTrue()
        => Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00667.mpls", 1, 2, 3, 4), _movie));

    [Theory]
    [InlineData(4, 2, 3, 1)]
    [InlineData(1, 3, 2, 4, 9)]
    public void IsMovie_Decoy_ReturnsTrue(params int[] clips)
        => Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00483.MPLS", clips), _movie));

    [Theory]
    [InlineData(5, 6, 7, 8)]
    [InlineData(1, 2, 3, 8)]
    [InlineData(1, 2)]
    [InlineData(9)]
    public void IsMovie_OtherVideo_ReturnsFalse(params int[] clips)
        => Assert.False(BlurayMenuManager.IsMovie(CreatePlaylist("00470.MPLS", clips), _movie));

    [Fact]
    public void IsMovie_MovieInOneClip_OnlyMatchesItsPlaylist()
    {
        var movie = CreatePlaylist("00800.MPLS", 1);

        Assert.True(BlurayMenuManager.IsMovie(CreatePlaylist("00800.MPLS", 1), movie));
        Assert.False(BlurayMenuManager.IsMovie(CreatePlaylist("00801.MPLS", 2), movie));
    }

    [Theory]
    [InlineData(MediaStreamType.Audio, 0x1100, 1)]
    [InlineData(MediaStreamType.Audio, 0x1101, 3)]
    [InlineData(MediaStreamType.Subtitle, 0x1200, 4)]
    [InlineData(MediaStreamType.Subtitle, 0x1201, 5)]
    [InlineData(MediaStreamType.Audio, 0x1200, null)]
    [InlineData(MediaStreamType.Audio, 0x1102, null)]
    [InlineData(MediaStreamType.Subtitle, 0, null)]
    public void GetStreamIndex_Pid_ReturnsTrackOfTheSameKind(MediaStreamType type, int pid, int? expected)
        => Assert.Equal(expected, BlurayMenuManager.GetStreamIndex(_disc, _streams, type, pid));

    [Fact]
    public void GetStreamIndex_ExternalSubtitles_AreLeftOut()
    {
        var streams = _streams.Prepend(new MediaStream { Type = MediaStreamType.Subtitle, Index = 6, IsExternal = true });

        Assert.Equal(4, BlurayMenuManager.GetStreamIndex(_disc, streams, MediaStreamType.Subtitle, 0x1200));
    }

    [Fact]
    public void GetStreamIndex_OtherNumberOfTracks_ReturnsNull()
        => Assert.Null(BlurayMenuManager.GetStreamIndex(_disc, _streams.Skip(2), MediaStreamType.Audio, 0x1101));

    private static BlurayDiscInfo CreatePlaylist(string name, params int[] clips)
        => new()
        {
            PlaylistName = name,
            RunTimeTicks = TimeSpan.FromMinutes(30 * clips.Length).Ticks,
            ImageClips = clips.Select(c => new BlurayImageClip([(c * 1000L, (c * 1000L) + 500)], TimeSpan.FromMinutes(30), null, null)).ToList()
        };
}
