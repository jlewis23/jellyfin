using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using MediaBrowser.MediaEncoding.BdInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BdInfo
{
    public class TrueHdClockTests
    {
        private const int Pid = 0x1100;

        // An access unit of 8 bytes, or 16 with a major sync: length, timestamp and, if synced, the format.
        private static byte[] Unit(int timestamp, bool sync, byte format = 0x00)
        {
            var unit = new byte[sync ? 16 : 8];
            BinaryPrimitives.WriteUInt16BigEndian(unit, (ushort)(0xA000 | (unit.Length / 2)));
            BinaryPrimitives.WriteUInt16BigEndian(unit.AsSpan(2), (ushort)timestamp);
            if (sync)
            {
                BinaryPrimitives.WriteUInt32BigEndian(unit.AsSpan(4), 0xF8726FBA);
                unit[8] = format;
            }

            return unit;
        }

        // Puts a payload into one transport stream packet, as the start of a PES packet with a stream id extension.
        private static byte[] Packet(int pid, byte extension, byte[] payload)
        {
            var packet = new byte[192];
            packet[4] = 0x47;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(5), (ushort)(0x4000 | pid));
            packet[7] = 0x30;
            var pes = new List<byte> { 0, 0, 1, 0xFD, 0, 0, 0x80, 0x01, 3, 0x01, 0x81, extension };
            pes.AddRange(payload);
            var stuffing = 183 - pes.Count;
            packet[8] = (byte)stuffing;
            pes.ToArray().CopyTo(packet, 9 + stuffing);
            return packet;
        }

        private static MemoryStream Clip(params byte[][] packets)
        {
            var clip = new MemoryStream();
            foreach (var packet in packets)
            {
                clip.Write(packet);
            }

            return clip;
        }

        [Fact]
        public void Read_FindsFirstAndLastTimestamp()
        {
            using var clip = Clip(
                Packet(0x1011, 0x55, Unit(9, true)), // video
                Packet(Pid, 0x72, Unit(60, false)), // before the first major sync
                Packet(Pid, 0x72, Unit(100, true)),
                Packet(Pid, 0x76, Unit(7, true)), // AC-3 core
                Packet(Pid, 0x72, Unit(140, false)),
                Packet(Pid, 0x72, Unit(185, false)));

            Assert.Equal(new TrueHdClock(100, 225, 40), TrueHdClock.Read(clip, Pid));
        }

        [Fact]
        public void Read_HighSampleRate_HasLongerUnits()
        {
            using var clip = Clip(Packet(Pid, 0x72, Unit(100, true, 0x10)), Packet(Pid, 0x72, Unit(180, false)));

            Assert.Equal(new TrueHdClock(100, 260, 80), TrueHdClock.Read(clip, Pid));
        }

        [Fact]
        public void Read_NoTrueHd_ReturnsNull()
        {
            using var clip = Clip(Packet(Pid, 0x76, Unit(100, true)));

            Assert.Null(TrueHdClock.Read(clip, Pid));
        }

        [Theory]
        [InlineData(1000, 1000, true)]
        [InlineData(1000, 2600, true)]
        [InlineData(65000, 1064, true)] // wrapped around
        [InlineData(1000, 900, false)]
        [InlineData(1000, 9000, false)]
        public void ContinuesInto_AllowsSmallGaps(int end, int start, bool expected)
            => Assert.Equal(expected, new TrueHdClock(0, (ushort)end, 40).ContinuesInto(new TrueHdClock((ushort)start, 0, 40)));
    }
}
