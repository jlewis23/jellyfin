using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using MediaBrowser.MediaEncoding.Dvd;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public class DvdMenuReaderTests
    {
        private const int SectorSize = DvdImageReader.SectorSize;
        private const int Highlight = 0x8D;

        // A 4x2 picture at (2, 1): line 0 is colours 1 1 2 3, line 1 is colour 0 throughout.
        private static readonly byte[] _subpicture =
        [
            0x00, 0x24, // size
            0x00, 0x08, // control sequence
            0x96, 0x70, // even lines: 2x1, 1x2, 1x3
            0x00, 0x00, // odd lines: fill with 0
            0x00, 0x00, 0x00, 0x08, // delay, this is the last sequence
            0x03, 0x32, 0x10, // palette entries 3 2 1 0
            0x04, 0xFF, 0xF0, // colour 0 transparent
            0x05, 0x00, 0x20, 0x05, 0x00, 0x10, 0x02, // columns 2-5, lines 1-2
            0x06, 0x00, 0x04, 0x00, 0x06, // fields
            0x01, // show
            0xFF,
            0x00, 0x00, 0x00, 0x00
        ];

        private static readonly DvdCell _cell = new(0, 255, 0, TimeSpan.FromSeconds(1), 0, 2);

        private static byte[] NavigationPack(uint start, params (int Group, int Left, int Top, int Right, int Bottom)[] buttons)
        {
            var pack = new byte[SectorSize];
            BinaryPrimitives.WriteUInt32BigEndian(pack, 0x1BA);
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(0x0E), 0x1BB);
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(0x26), 0x1BF);
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(0x2D + 0x0C), start);
            if (buttons.Length == 0)
            {
                return pack;
            }

            // Two groups: letterbox first, then widescreen.
            pack[Highlight + 1] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(Highlight + 2), start);
            BinaryPrimitives.WriteUInt16BigEndian(pack.AsSpan(Highlight + 0x0E), 0x2210);
            pack[Highlight + 0x11] = (byte)buttons.Count(b => b.Group == 0);
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(Highlight + 0x16), 0x3333FFF0);
            var next = new int[2];
            foreach (var (group, left, top, right, bottom) in buttons)
            {
                var offset = Highlight + 0x2E + (((group * 18) + next[group]++) * 18);
                WriteBits(pack, offset, (1 << 22) | (left << 12) | right);
                WriteBits(pack, offset + 3, (top << 12) | bottom);
                pack[offset + 6] = 1;
                pack[offset + 7] = 2;
                pack[offset + 8] = 3;
                pack[offset + 9] = 4;
                BinaryPrimitives.WriteUInt64BigEndian(pack.AsSpan(offset + 10), 0x200100000000000D);
            }

            return pack;
        }

        private static void WriteBits(byte[] data, int offset, int value)
        {
            data[offset] = (byte)(value >> 16);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 1), (ushort)value);
        }

        private static byte[] SubpicturePack(int stream, ReadOnlySpan<byte> data)
        {
            var pack = new byte[SectorSize];
            BinaryPrimitives.WriteUInt32BigEndian(pack, 0x1BA);
            BinaryPrimitives.WriteUInt32BigEndian(pack.AsSpan(14), 0x1BD);
            BinaryPrimitives.WriteUInt16BigEndian(pack.AsSpan(18), (ushort)(3 + 1 + data.Length));
            pack[23] = (byte)(0x20 + stream);
            data.CopyTo(pack.AsSpan(24));
            return pack;
        }

        private static MemoryStream Image(params byte[][] packs) => new(packs.SelectMany(p => p).ToArray());

        [Fact]
        public void Read_ReadsButtonsForDisplayShape()
        {
            var nav = NavigationPack(900, (0, 10, 20, 30, 40), (1, 100, 200, 300, 400));
            using var image = Image(nav, new byte[SectorSize], new byte[SectorSize]);

            var wide = DvdMenuReader.Read(image, 0, _cell, true, 0).Highlight;
            var normal = DvdMenuReader.Read(image, 0, _cell, false, 0).Highlight;

            Assert.Equal(new DvdButton(100, 200, 300, 400, 1, false, 1, 2, 3, 4, new DvdCommand(0x200100000000000D)), Assert.Single(wide!.Buttons));
            Assert.Equal((10, 20, 30, 40), (normal!.Buttons[0].Left, normal.Buttons[0].Top, normal.Buttons[0].Right, normal.Buttons[0].Bottom));
        }

        [Fact]
        public void Read_ButtonsAppearLate_ShowsPictureFromThen()
        {
            using var image = Image(NavigationPack(0), NavigationPack(45000, (0, 1, 1, 2, 2)), new byte[SectorSize]);

            var screen = DvdMenuReader.Read(image, 0, _cell, false, 0);

            Assert.Equal(new DvdByteRange(SectorSize, 3 * SectorSize), screen.Picture);
        }

        [Fact]
        public void HasButtons_NoHighlight_ReturnsFalse()
        {
            using var image = Image(NavigationPack(0), new byte[SectorSize], new byte[SectorSize]);

            Assert.False(DvdMenuReader.HasButtons(image, 0, _cell));
        }

        [Theory]
        [InlineData(0, false, 2, 2, 3, 3)] // Lets the enter key skip a transition
        [InlineData(0, false, 0, 0, 719, 1)]
        [InlineData(0, true, 388, 262, 528, 308)]
        [InlineData(0, true, 100, 200, 249, 203)] // A line under a menu's text
        [InlineData(0, true, 100, 200, 249, 201, 100, 240, 249, 241)]
        [InlineData(255, true, 2, 2, 3, 3)] // Waits until a button is pressed
        public void HasButtons_LeavesOutTransitions(int stillTime, bool expected, params int[] sides)
        {
            var buttons = sides.Chunk(4).Select(b => (0, b[0], b[1], b[2], b[3])).ToArray();
            using var image = Image(NavigationPack(900, buttons), new byte[SectorSize], new byte[SectorSize]);

            Assert.Equal(expected, DvdMenuReader.HasButtons(image, 0, _cell with { StillTime = stillTime }));
        }

        [Fact]
        public void Read_SubpictureOverTwoPackets_IsJoined()
        {
            using var image = Image(NavigationPack(0), SubpicturePack(1, _subpicture.AsSpan(0, 10)), SubpicturePack(1, _subpicture.AsSpan(10)));

            var subpicture = DvdMenuReader.Read(image, 0, _cell, false, 1).Subpicture;

            Assert.NotNull(subpicture);
            Assert.Equal((2, 1, 4, 2), (subpicture.Left, subpicture.Top, subpicture.Width, subpicture.Height));
            Assert.Equal([1, 1, 2, 3, 0, 0, 0, 0], subpicture.Pixels);
            Assert.Equal(0x3210FFF0u, subpicture.Colors);
            Assert.Null(DvdMenuReader.Read(image, 0, _cell, false, 0).Subpicture);
        }

        [Fact]
        public void Decode_DamagedData_ReturnsNull()
            => Assert.Null(DvdSubpicture.Decode(_subpicture[..20]));

        [Fact]
        public void Render_HighlightsOnlySelectedButton()
        {
            var nav = NavigationPack(0, (0, 2, 1, 3, 2));
            using var image = Image(nav, SubpicturePack(0, _subpicture), new byte[SectorSize]);
            var screen = DvdMenuReader.Read(image, 0, _cell, false, 0);
            var palette = new uint[16];
            palette[1] = 0x108080; // black
            palette[3] = 0xEB8080; // white

            var pixels = ReadPixels(DvdMenuRenderer.Render(screen, palette, 480, 1, false));

            Assert.Equal(0xFFFFFFFF, Pixel(pixels, 2, 1)); // in the button: white
            Assert.Equal(0xFFFFFFFF, Pixel(pixels, 5, 1)); // outside, colour 3: white as always
            Assert.Equal(0x000000FFu, Pixel(ReadPixels(DvdMenuRenderer.Render(screen, palette, 480, 0, false)), 2, 1));
            Assert.Equal(0u, Pixel(pixels, 0, 0) & 0xFF); // elsewhere: transparent
        }

        private static uint Pixel(byte[] rows, int x, int y)
            => BinaryPrimitives.ReadUInt32BigEndian(rows.AsSpan((y * (1 + (720 * 4))) + 1 + (x * 4)));

        private static byte[] ReadPixels(byte[] png)
        {
            Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
            using var zlib = new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress);
            using var rows = new MemoryStream();
            zlib.CopyTo(rows);
            return rows.ToArray();
        }
    }
}
