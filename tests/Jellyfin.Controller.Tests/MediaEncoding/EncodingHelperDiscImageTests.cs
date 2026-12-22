using System;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;
using IConfigurationManager = MediaBrowser.Common.Configuration.IConfigurationManager;

namespace Jellyfin.Controller.Tests.MediaEncoding
{
    public class EncodingHelperDiscImageTests
    {
        [Theory]
        [InlineData(TranscodingJobType.Hls, 0, " -af \"apad=whole_dur=29.029,asetpts='if(isnan(PTS),N/SR/TB,PTS)',atrim=start=0:end=29.029\"")]
        [InlineData(TranscodingJobType.Hls, 15.015, " -af \"apad=whole_dur=29.029,asetpts='if(isnan(PTS),N/SR/TB,PTS)',atrim=start=15.015:end=29.029\"")]
        [InlineData(TranscodingJobType.Progressive, 15.015, " -af \"apad=whole_dur=14.014,asetpts='if(isnan(PTS),N/SR/TB,PTS)',atrim=start=0:end=14.014\"")]
        public void GetAudioFilterParam_DiscImage_FillsUpWithSilence(TranscodingJobType type, double start, string expected)
            => Assert.Equal(expected, GetAudioFilterParam("-f concat", type, start));

        [Fact]
        public void GetAudioFilterParam_OtherFile_AddsNothing()
            => Assert.Empty(GetAudioFilterParam(string.Empty, TranscodingJobType.Hls, 0));

        private static string GetAudioFilterParam(string discImageInputOptions, TranscodingJobType type, double start)
        {
            var mediaEncoder = new Mock<IMediaEncoder>();
            mediaEncoder.Setup(e => e.GetDiscImageInputOptions(It.IsAny<MediaSourceInfo>())).Returns(discImageInputOptions);
            var helper = new EncodingHelper(
                Mock.Of<IApplicationPaths>(),
                mediaEncoder.Object,
                Mock.Of<ISubtitleEncoder>(),
                Mock.Of<IConfiguration>(),
                Mock.Of<IConfigurationManager>(),
                Mock.Of<IPathManager>());
            var state = new EncodingJobInfo(type)
            {
                AudioStream = new MediaStream { Type = MediaStreamType.Audio, Channels = 2 },
                MediaSource = new MediaSourceInfo { RunTimeTicks = TimeSpan.FromSeconds(29.029).Ticks },
                BaseRequest = new BaseEncodingJobOptions { StartTimeTicks = TimeSpan.FromSeconds(start).Ticks }
            };

            return helper.GetAudioFilterParam(state, new EncodingOptions());
        }
    }
}
