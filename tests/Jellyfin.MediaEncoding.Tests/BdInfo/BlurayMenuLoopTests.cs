using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.MediaEncoding.BdInfo;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BdInfo;

public class BlurayMenuLoopTests
{
    [Fact]
    public void Shorten_LoopedMenu_KeepsAFewMinutes()
    {
        var playlist = CreatePlaylist([(1, 50), .. Enumerable.Repeat((2, 45), 500)]);

        BlurayMenuLoop.Shorten(playlist);

        // 50 seconds, and six times 45 seconds.
        Assert.Equal(7, playlist.ImageClips.Count);
        Assert.Equal(TimeSpan.FromSeconds(320).Ticks, playlist.RunTimeTicks);
        Assert.Equal(TimeSpan.FromSeconds(45), BlurayMenuLoop.GetLength(playlist));
    }

    [Fact]
    public void Shorten_LongClipsBeforeTheLoop_KeepsThemAll()
    {
        var playlist = CreatePlaylist([(1, 400), (2, 400), (3, 10), (3, 10), (3, 10)]);

        BlurayMenuLoop.Shorten(playlist);

        Assert.Equal(3, playlist.ImageClips.Count);
        Assert.Equal(TimeSpan.FromSeconds(810).Ticks, playlist.RunTimeTicks);
    }

    [Fact]
    public void Shorten_NoLoop_KeepsEverything()
    {
        var playlist = CreatePlaylist([(1, 400), (2, 400), (1, 400), (3, 400)]);

        BlurayMenuLoop.Shorten(playlist);

        Assert.Equal(4, playlist.ImageClips.Count);
        Assert.Null(BlurayMenuLoop.GetLength(playlist));
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(319, 319)]
    [InlineData(320, 275)]
    [InlineData(330, 285)]
    [InlineData(20_000, 290)]
    public void GetPosition_LoopedMenu_ShowsTheSame(int position, int expected)
    {
        var playlist = CreatePlaylist([(1, 50), .. Enumerable.Repeat((2, 45), 500)]);
        BlurayMenuLoop.Shorten(playlist);

        Assert.Equal(TimeSpan.FromSeconds(expected), BlurayMenuLoop.GetPosition(playlist, TimeSpan.FromSeconds(position)));
    }

    private static BlurayDiscInfo CreatePlaylist(IEnumerable<(int Clip, int Seconds)> clips)
    {
        var imageClips = clips
            .Select(c => new BlurayImageClip([(c.Clip * 1000L, (c.Clip * 1000L) + 500)], TimeSpan.FromSeconds(c.Seconds), null, null))
            .ToList();
        return new BlurayDiscInfo
        {
            ImageClips = imageClips,
            RunTimeTicks = imageClips.Sum(c => c.Duration.Ticks),
            HasLoops = true
        };
    }
}
