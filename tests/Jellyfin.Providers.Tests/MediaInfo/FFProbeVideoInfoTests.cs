using System;
using System.Collections.Generic;
using System.Linq;
using AutoFixture;
using AutoFixture.AutoMoq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

public class FFProbeVideoInfoTests
{
    private readonly FFProbeVideoInfo _fFProbeVideoInfo;

    public FFProbeVideoInfoTests()
    {
        var serverConfiguration = new ServerConfiguration()
        {
            DummyChapterDuration = (int)TimeSpan.FromMinutes(5).TotalSeconds
        };
        var serverConfig = new Mock<IServerConfigurationManager>();
        serverConfig.Setup(c => c.Configuration)
            .Returns(serverConfiguration);

        IFixture fixture = new Fixture().Customize(new AutoMoqCustomization { ConfigureMembers = true });
        fixture.Inject(serverConfig);
        _fFProbeVideoInfo = fixture.Create<FFProbeVideoInfo>();
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void CreateDummyChapters_InvalidRuntime_ThrowsArgumentException(long? runtime)
    {
        Assert.Throws<ArgumentException>(
            () => _fFProbeVideoInfo.CreateDummyChapters(new Video()
            {
                RunTimeTicks = runtime
            }));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(0L, 0)]
    [InlineData(1L, 1)]
    [InlineData(TimeSpan.TicksPerMinute * 3, 1)]
    [InlineData(TimeSpan.TicksPerMinute * 5, 1)]
    [InlineData((TimeSpan.TicksPerMinute * 5) + 1, 1)]
    [InlineData(TimeSpan.TicksPerMinute * 50, 10)]
    public void CreateDummyChapters_ValidRuntime_CorrectChaptersCount(long? runtime, int chaptersCount)
    {
        var chapters = _fFProbeVideoInfo.CreateDummyChapters(new Video()
        {
            RunTimeTicks = runtime
        });

        Assert.Equal(chaptersCount, chapters.Length);
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(TimeSpan.TicksPerMinute * 3)]
    [InlineData(TimeSpan.TicksPerMinute * 5)]
    [InlineData((TimeSpan.TicksPerMinute * 5) + 1)]
    [InlineData((TimeSpan.TicksPerMinute * 50) + 1)]
    public void CreateDummyChapters_PositiveRuntime_NoChapterBeyondRuntime(long runtime)
    {
        var chapters = _fFProbeVideoInfo.CreateDummyChapters(new Video()
        {
            RunTimeTicks = runtime
        });

        Assert.All(chapters, chapter => Assert.True(chapter.StartPositionTicks < runtime));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_NoExtra_AppliesContainerDates(bool replaceAllMetadata)
    {
        var video = new Video();

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithDates(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(2016, video.ProductionYear);
        Assert.Equal(new DateTime(2016, 5, 4, 0, 0, 0, DateTimeKind.Utc), video.PremiereDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_Extra_IgnoresContainerDates(bool replaceAllMetadata)
    {
        var video = new Video
        {
            ExtraType = ExtraType.Trailer,
            ProductionYear = 1982,
            PremiereDate = new DateTime(1982, 6, 25, 0, 0, 0, DateTimeKind.Utc)
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithDates(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(1982, video.ProductionYear);
        Assert.Equal(new DateTime(1982, 6, 25, 0, 0, 0, DateTimeKind.Utc), video.PremiereDate);
    }

    [Fact]
    public void FetchEmbeddedInfo_ExtraWithoutDates_StaysWithoutDates()
    {
        var video = new Video
        {
            ExtraType = ExtraType.Trailer
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithDates(), CreateRefreshOptions(false), new LibraryOptions());

        Assert.Null(video.ProductionYear);
        Assert.Null(video.PremiereDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_NoYear_AppliesContainerCreationDate(bool replaceAllMetadata)
    {
        var video = new Video();

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(new DateTime(2025, 10, 24, 19, 38, 17, DateTimeKind.Utc), video.PremiereDate);
        Assert.Equal(2025, video.ProductionYear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_KnownYear_IgnoresContainerCreationDate(bool replaceAllMetadata)
    {
        var video = new Video
        {
            ProductionYear = 2007
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(2007, video.ProductionYear);
        Assert.Null(video.PremiereDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_MatchingYear_AppliesContainerCreationDate(bool replaceAllMetadata)
    {
        var video = new Video
        {
            ProductionYear = 2025
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(2025, video.ProductionYear);
        Assert.Equal(new DateTime(2025, 10, 24, 19, 38, 17, DateTimeKind.Utc), video.PremiereDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_KnownYear_StillAppliesTaggedPremiereDate(bool replaceAllMetadata)
    {
        var video = new Video
        {
            ProductionYear = 2007
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithDates(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(new DateTime(2016, 5, 4, 0, 0, 0, DateTimeKind.Utc), video.PremiereDate);
    }

    [Fact]
    public void FetchEmbeddedInfo_KnownYear_ReplacingAppliesTaggedProductionYear()
    {
        var video = new Video
        {
            ProductionYear = 2007
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithDates(), CreateRefreshOptions(true), new LibraryOptions());

        Assert.Equal(2016, video.ProductionYear);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_TaggedDateAndSameYearCreationDate_PrefersTaggedDate(bool replaceAllMetadata)
    {
        var video = new Video();
        var mediaInfo = new MediaBrowser.Model.MediaInfo.MediaInfo
        {
            ProductionYear = 2025,
            PremiereDate = new DateTime(2025, 5, 4, 0, 0, 0, DateTimeKind.Utc),
            ContainerCreationDate = new DateTime(2025, 10, 24, 19, 38, 17, DateTimeKind.Utc)
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, mediaInfo, CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Equal(new DateTime(2025, 5, 4, 0, 0, 0, DateTimeKind.Utc), video.PremiereDate);
    }

    [Fact]
    public void FetchEmbeddedInfo_ExistingPremiereDate_KeepsItOverCreationDate()
    {
        var video = new Video
        {
            ProductionYear = 2025,
            PremiereDate = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(false), new LibraryOptions());

        Assert.Equal(new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc), video.PremiereDate);
    }

    [Fact]
    public void FetchEmbeddedInfo_ExistingPremiereDate_ReplacingUsesCreationDate()
    {
        var video = new Video
        {
            ProductionYear = 2025,
            PremiereDate = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(true), new LibraryOptions());

        Assert.Equal(new DateTime(2025, 10, 24, 19, 38, 17, DateTimeKind.Utc), video.PremiereDate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FetchEmbeddedInfo_ExtraWithCreationDate_StaysWithoutDates(bool replaceAllMetadata)
    {
        var video = new Video
        {
            ExtraType = ExtraType.Trailer
        };

        _fFProbeVideoInfo.FetchEmbeddedInfo(video, CreateMediaInfoWithCreationDate(), CreateRefreshOptions(replaceAllMetadata), new LibraryOptions());

        Assert.Null(video.ProductionYear);
        Assert.Null(video.PremiereDate);
    }

    [Fact]
    public void FetchBdImageInfo_MatchingTrackCounts_CopiesLanguagesAndKeepsProbedStreams()
    {
        var video = new Video { VideoType = VideoType.Iso, IsoType = IsoType.BluRay };
        var chapters = Array.Empty<ChapterInfo>();
        var probed = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Codec = "hevc", Index = 0 },
            new() { Type = MediaStreamType.Audio, Codec = "dts", Index = 1 },
            new() { Type = MediaStreamType.Audio, Codec = "ac3", Index = 2, Language = "fre" },
            new() { Type = MediaStreamType.Subtitle, Codec = "pgssub", Index = 3, Language = "und" }
        };
        var disc = new BlurayDiscInfo
        {
            RunTimeTicks = TimeSpan.FromMinutes(118).Ticks,
            Chapters = [0, 300.5, 900],
            MediaStreams =
            [
                new() { Type = MediaStreamType.Video, Codec = "hevc" },
                new() { Type = MediaStreamType.Audio, Codec = "DTS-HD MA", Language = "eng" },
                new() { Type = MediaStreamType.Audio, Codec = "AC3", Language = "spa" },
                new() { Type = MediaStreamType.Subtitle, Codec = "pgssub", Language = "eng" }
            ]
        };

        _fFProbeVideoInfo.FetchBdImageInfo(video, ref chapters, probed, disc);

        Assert.Equal(4, probed.Count);
        Assert.Equal(["hevc", "dts", "ac3", "pgssub"], probed.Select(s => s.Codec));
        Assert.Equal([0, 1, 2, 3], probed.Select(s => s.Index));
        Assert.Equal("eng", probed[1].Language);
        Assert.Equal("fre", probed[2].Language); // a language ffprobe already found is kept
        Assert.Equal("eng", probed[3].Language);
        Assert.Equal(TimeSpan.FromMinutes(118).Ticks, video.RunTimeTicks);
        Assert.Equal([0L, TimeSpan.FromSeconds(300.5).Ticks, TimeSpan.FromSeconds(900).Ticks], chapters.Select(c => c.StartPositionTicks));
    }

    [Fact]
    public void FetchBdImageInfo_TrackCountsDiffer_LeavesLanguagesAlone()
    {
        // ffmpeg exposes the AC-3 core of a TrueHD track as an extra stream; BDInfo lists the track once.
        var video = new Video { VideoType = VideoType.Iso, IsoType = IsoType.BluRay };
        var chapters = Array.Empty<ChapterInfo>();
        var probed = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Codec = "h264", Index = 0 },
            new() { Type = MediaStreamType.Audio, Codec = "truehd", Index = 1 },
            new() { Type = MediaStreamType.Audio, Codec = "ac3", Index = 2 },
            new() { Type = MediaStreamType.Subtitle, Codec = "pgssub", Index = 3 }
        };
        var disc = new BlurayDiscInfo
        {
            MediaStreams =
            [
                new() { Type = MediaStreamType.Video, Codec = "h264" },
                new() { Type = MediaStreamType.Audio, Codec = "TrueHD", Language = "eng" },
                new() { Type = MediaStreamType.Subtitle, Codec = "pgssub", Language = "eng" }
            ]
        };

        _fFProbeVideoInfo.FetchBdImageInfo(video, ref chapters, probed, disc);

        Assert.Null(probed[1].Language);
        Assert.Null(probed[2].Language);
        Assert.Equal("eng", probed[3].Language);
        Assert.Empty(chapters);
    }

    [Fact]
    public void FetchBdImageInfo_ExternalAudio_IsNotMatchedToDiscTracks()
    {
        var video = new Video { VideoType = VideoType.Iso, IsoType = IsoType.BluRay };
        var chapters = Array.Empty<ChapterInfo>();
        var probed = new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Codec = "aac", IsExternal = true, Index = 0 },
            new() { Type = MediaStreamType.Audio, Codec = "dts", Index = 1 }
        };
        var disc = new BlurayDiscInfo
        {
            MediaStreams = [new() { Type = MediaStreamType.Audio, Codec = "DTS", Language = "jpn" }]
        };

        _fFProbeVideoInfo.FetchBdImageInfo(video, ref chapters, probed, disc);

        Assert.Null(probed[0].Language);
        Assert.Equal("jpn", probed[1].Language);
    }

    private static MediaBrowser.Model.MediaInfo.MediaInfo CreateMediaInfoWithDates()
        => new()
        {
            ProductionYear = 2016,
            PremiereDate = new DateTime(2016, 5, 4, 0, 0, 0, DateTimeKind.Utc)
        };

    private static MediaBrowser.Model.MediaInfo.MediaInfo CreateMediaInfoWithCreationDate()
        => new()
        {
            ContainerCreationDate = new DateTime(2025, 10, 24, 19, 38, 17, DateTimeKind.Utc)
        };

    private static MetadataRefreshOptions CreateRefreshOptions(bool replaceAllMetadata)
        => new(Mock.Of<IDirectoryService>())
        {
            ReplaceAllMetadata = replaceAllMetadata
        };
}
