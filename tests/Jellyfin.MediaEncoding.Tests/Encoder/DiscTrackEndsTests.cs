using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.MediaEncoding.Dvd;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder
{
    public class DiscTrackEndsTests
    {
        private const int Video = 0x1E0;
        private const int BlurayVideo = 0x1011;

        [Theory]
        [InlineData(9.9, true)]
        [InlineData(8.5, true)]
        [InlineData(7, false)]
        public void Find_Dvd_LeavesOutTracksThatEndEarly(double end, bool expected)
        {
            var clip = CreateDvdClip(10, 0, (0x80, 10), (0x1C0, end));

            var tracks = DiscTrackEnds.Find(new MemoryStream(clip), CreateTitle((clip.Length, 10)));

            Assert.Contains(Video, tracks);
            Assert.Contains(0x80, tracks);
            Assert.Equal(expected, tracks.Contains(0x1C0));
        }

        [Theory]
        [InlineData(5)] // Timestamps have 33 bits, at 90 kHz
        [InlineData(2)]
        public void Find_TimestampsRunOver_CountsOn(int seconds)
        {
            var clip = CreateDvdClip(10, ((1L << 33) / 90_000.0) - seconds, (0x80, 10), (0x81, 6));

            Assert.Equal([0x80, Video], DiscTrackEnds.Find(new MemoryStream(clip), CreateTitle((clip.Length, 10))).Order());
        }

        [Fact]
        public void Find_TimestampsStartOver_CountsOn()
        {
            var first = CreateDvdClip(10, 5000, (0x80, 10), (0x81, 10));
            var second = CreateDvdClip(10, 0, (0x80, 10));

            Assert.Equal([0x80, Video], DiscTrackEnds.Find(new MemoryStream([.. first, .. second]), CreateTitle((first.Length + second.Length, 20))).Order());
        }

        [Theory]
        [InlineData(10)]
        [InlineData(30)]
        public void Find_LastPacketComesLate_GoesByItsTimestamp(int seconds)
        {
            // Some programs keep the rest of a track until the end.
            var clip = CreateDvdClip(seconds, 0, (0x80, seconds), (0x81, 5));

            Assert.Equal([0x80, Video], DiscTrackEnds.Find(new MemoryStream([.. clip, .. CreatePack(5 * 90_000, 0x81)]), CreateTitle((clip.Length + 2048, seconds))).Order());
        }

        [Theory]
        [InlineData(0, 0x80, true)]
        [InlineData(0, 0x81, false)] // Isn't in the first part
        [InlineData(0, 0x99, false)]
        [InlineData(20, 0x81, true)]
        [InlineData(29, 0x81, true)]
        [InlineData(12, 0x80, true)]
        [InlineData(15, 0x81, false)] // Only starts with the next part
        [InlineData(25, 0x80, false)] // Has ended
        public void IsPlaying_Dvd_LooksAtPosition(double position, int track, bool expected)
        {
            var first = CreateDvdClip(20, 5000, (0x80, 20));
            var second = CreateDvdClip(10, 0, (0x80, 3), (0x81, 10));

            Assert.Equal(expected, DiscTrackEnds.IsPlaying(new MemoryStream([.. first, .. second]), CreateTitle((first.Length, 20), (second.Length, 10)), track, TimeSpan.FromSeconds(position)));
        }

        [Fact]
        public void IsPlaying_Bluray_FollowsPartsOfClip()
        {
            var clip = CreateBlurayClip(64, (0x1100, 32));
            var half = clip.Length / 6144 / 2 * 6144;
            var image = new MemoryStream([.. clip[half..], .. clip[..half]]);
            BlurayImageClip[] clips = [new BlurayImageClip([(clip.Length - half, clip.Length), (0, clip.Length - half)], TimeSpan.FromSeconds(64), null, null)];

            Assert.True(DiscTrackEnds.IsPlaying(image, clips, 0x1100, TimeSpan.Zero));
            Assert.True(DiscTrackEnds.IsPlaying(image, clips, 0x1100, TimeSpan.FromSeconds(10)));
            Assert.False(DiscTrackEnds.IsPlaying(image, clips, 0x1100, TimeSpan.FromSeconds(50)));
        }

        [Fact]
        public void IsPlaying_PartOfBlurayClip_GoesByItsTracks()
        {
            BlurayImageClip[] clips = [new BlurayImageClip([(0, 0)], TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), null) { StreamPids = [0x1011, 0x1100] }];

            Assert.True(DiscTrackEnds.IsPlaying(Stream.Null, clips, 0x1100, TimeSpan.Zero));
            Assert.False(DiscTrackEnds.IsPlaying(Stream.Null, clips, 0x1101, TimeSpan.Zero));
        }

        [Theory]
        [InlineData(1, true)]
        [InlineData(5, false)]
        public void Find_LastPartHasNoSound_GoesByItsLength(int seconds, bool expected)
        {
            var clip = CreateDvdClip(10, 0, (0x80, 10));
            var last = CreateDvdClip(seconds, 0);

            var tracks = DiscTrackEnds.Find(new MemoryStream([.. clip, .. last]), CreateTitle((clip.Length, 10), (last.Length, seconds)));

            Assert.Contains(Video, tracks);
            Assert.Equal(expected, tracks.Contains(0x80));
        }

        [Fact]
        public void Find_Bluray_LeavesOutTracksThatEndEarly()
        {
            var clip = CreateBlurayClip(10, (0x1100, 10), (0x1101, 4), (0x1200, 5));

            // The clip's second half lies before its first one.
            var half = clip.Length / 2;
            var image = new MemoryStream([.. clip[half..], .. clip[..half]]);
            var tracks = DiscTrackEnds.Find(image, [new BlurayImageClip([(half, clip.Length), (0, half)], TimeSpan.FromSeconds(10), null, null)]);

            Assert.Equal([BlurayVideo, 0x1100], tracks.Order());
        }

        /// <summary>
        /// Creates a clip with a video pack every tenth of a second, and one of each other track until it ends.
        /// </summary>
        /// <param name="seconds">How long the clip is.</param>
        /// <param name="start">The timestamp at the start, in seconds.</param>
        /// <param name="tracks">The other tracks' ids, and when they end.</param>
        /// <returns>The clip.</returns>
        internal static byte[] CreateDvdClip(int seconds, double start, params (int Id, double End)[] tracks)
            => Create(seconds, Video, tracks, (time, id) => CreatePack((long)((start + time) * 90_000), id));

        /// <summary>
        /// Creates a clip with a video packet every tenth of a second, and one of each other track until it ends.
        /// </summary>
        /// <param name="seconds">How long the clip is.</param>
        /// <param name="tracks">The other tracks' ids, and when they end.</param>
        /// <returns>The clip.</returns>
        internal static byte[] CreateBlurayClip(int seconds, params (int Id, double End)[] tracks)
            => Create(seconds, BlurayVideo, tracks, (time, id) =>
            {
                // An arrival time, then a transport stream packet with an adaptation field.
                var packet = new byte[192];
                packet[4] = 0x47;
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(5), (ushort)(0x4000 | id));
                packet[7] = 0x30;
                packet[8] = 7;
                WritePacketHeader(packet.AsSpan(16), id == BlurayVideo ? 0x1E0 : 0x1BD, (long)(time * 90_000));
                return packet;
            });

        private static byte[] Create(int seconds, int video, (int Id, double End)[] tracks, Func<double, int, byte[]> createUnit)
        {
            var units = new List<byte[]>();
            for (var i = 0; i < seconds * 10; i++)
            {
                var time = i / 10.0;
                units.Add(createUnit(time, video));
                units.AddRange(tracks.Where(t => time < t.End).Select(t => createUnit(time + 0.01, t.Id)));
            }

            return units.SelectMany(u => u).ToArray();
        }

        // A sector: a pack header, then a packet.
        private static byte[] CreatePack(long time, int id)
        {
            var pack = new byte[DvdImageReader.SectorSize];
            BinaryPrimitives.WriteUInt32BigEndian(pack, 0x1BA);
            pack[13] = 0xF8;

            var isPrivate = id < 0x100;
            WritePacketHeader(pack.AsSpan(14), isPrivate ? 0x1BD : id, time);
            pack[14 + 14] = isPrivate ? (byte)id : (byte)0;
            return pack;
        }

        private static void WritePacketHeader(Span<byte> packet, int id, long time)
        {
            BinaryPrimitives.WriteInt32BigEndian(packet, id);
            packet[6] = 0x80;
            packet[7] = 0x80; // There is a timestamp
            packet[8] = 5;
            packet[9] = (byte)(0x21 | ((time >> 29) & 0x0E));
            packet[10] = (byte)(time >> 22);
            packet[11] = (byte)(0x01 | (time >> 14));
            packet[12] = (byte)(time >> 7);
            packet[13] = (byte)(0x01 | (time << 1));
        }

        private static DvdTitleInfo CreateTitle(params (int Length, int Seconds)[] parts)
        {
            var start = 0L;
            var titleParts = new List<DvdTitlePart>();
            foreach (var (length, seconds) in parts)
            {
                titleParts.Add(new DvdTitlePart(new DvdByteRange(start, start + length), TimeSpan.FromSeconds(seconds)));
                start += length;
            }

            return new DvdTitleInfo
            {
                TitleNumber = 1,
                Duration = TimeSpan.FromSeconds(parts.Sum(p => p.Seconds)),
                Chapters = [],
                Parts = titleParts,
                Tracks = []
            };
        }
    }
}
