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
        [InlineData(TranscodingJobType.Hls, 0, "0", "29.029", "29.029")]
        [InlineData(TranscodingJobType.Hls, 15.015, "15.015", "14.014", "29.029")]
        [InlineData(TranscodingJobType.Progressive, 15.015, "0", "14.014", "14.014")]
        [InlineData(TranscodingJobType.Hls, 28, "24.029", "5", "29.029")] // Encoding starts 5 seconds before the end at the latest
        [InlineData(TranscodingJobType.Progressive, 28, "0", "5", "5")]
        public void GetAudioFilterParam_DiscImage_FillsUpWithSilence(TranscodingJobType type, double start, string first, string length, string end)
            => Assert.Equal(
                $" -af \"asetpts=PTS-{first}/TB,aresample=async=1,apad=whole_dur={length},asetpts='if(isnan(PTS),N/SR/TB,PTS)+{first}/TB',atrim=end={end}\"",
                GetAudioFilterParam("-f concat", type, start));

        [Fact]
        public void GetAudioFilterParam_SoundStartsLater_FillsUpFromTheStart()
        {
            Assert.Contains("PTS-20/TB,aresample=async=1:first_pts=0,", GetAudioFilterParam("-f concat", TranscodingJobType.Hls, 20, 20), StringComparison.Ordinal);
            Assert.DoesNotContain("first_pts", GetAudioFilterParam("-f concat", TranscodingJobType.Hls, 10, 20), StringComparison.Ordinal);
        }

        [Fact]
        public void GetAudioFilterParam_OtherFile_AddsNothing()
            => Assert.Empty(GetAudioFilterParam(string.Empty, TranscodingJobType.Hls, 0));

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void CanStreamCopyAudio_NeedsSilence_ReturnsFalse(bool needsSilence, bool expected)
        {
            var audio = new MediaStream { Type = MediaStreamType.Audio, Codec = "ac3", Channels = 6 };
            var mediaEncoder = new Mock<IMediaEncoder>();
            mediaEncoder.Setup(e => e.NeedsSilence(It.IsAny<MediaSourceInfo>(), audio)).Returns(needsSilence);
            var state = new EncodingJobInfo(TranscodingJobType.Hls)
            {
                AudioStream = audio,
                MediaSource = new MediaSourceInfo(),
                BaseRequest = new BaseEncodingJobOptions { AllowAudioStreamCopy = true, EnableAutoStreamCopy = true }
            };

            Assert.Equal(expected, CreateHelper(mediaEncoder.Object).CanStreamCopyAudio(state, audio, ["ac3"]));
        }

        private static EncodingHelper CreateHelper(IMediaEncoder mediaEncoder)
            => new(
                Mock.Of<IApplicationPaths>(),
                mediaEncoder,
                Mock.Of<ISubtitleEncoder>(),
                Mock.Of<IConfiguration>(),
                Mock.Of<IConfigurationManager>(),
                Mock.Of<IPathManager>());

        private static string GetAudioFilterParam(string discImageInputOptions, TranscodingJobType type, double start, double silentPosition = -1)
        {
            var mediaEncoder = new Mock<IMediaEncoder>();
            mediaEncoder.Setup(e => e.StartsWithSilence(It.IsAny<MediaSourceInfo>(), It.IsAny<MediaStream>(), TimeSpan.FromSeconds(silentPosition))).Returns(true);
            mediaEncoder.Setup(e => e.GetDiscImageInputOptions(It.IsAny<MediaSourceInfo>())).Returns(discImageInputOptions);
            var helper = CreateHelper(mediaEncoder.Object);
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
