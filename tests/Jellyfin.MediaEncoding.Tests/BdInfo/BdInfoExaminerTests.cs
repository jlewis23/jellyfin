using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BDInfo;
using BDInfo.IO;
using MediaBrowser.MediaEncoding.BdInfo;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BdInfo
{
    public class BdInfoExaminerTests
    {
        private const byte Video = 0x1B; // H.264
        private const byte Audio = 0x81; // AC-3

        [Fact]
        public void ReadPlaylist_OnlyOpensWhatItNeeds()
        {
            var root = new Folder("DISC", null);
            var disc = root.Add("BDMV");
            var playlists = disc.Add("PLAYLIST");
            var clips = disc.Add("CLIPINF");
            var streams = disc.Add("STREAM");
            playlists.Files =
            [
                new DiscFile("00001.mpls", CreatePlaylist(("00010", 10), ("00020", 600))),
                new DiscFile("00002.mpls", null)
            ];
            clips.Files =
            [
                new DiscFile("00010.clpi", CreateClipInfo((0x1011, Video), (0x1100, Audio))),
                new DiscFile("00020.clpi", CreateClipInfo((0x1011, Video), (0x1100, Audio), (0x1101, Audio))),
                new DiscFile("00030.clpi", null)
            ];

            // Opening one of these, which hold the video, would throw.
            streams.Files = [new DiscFile("00010.m2ts", null), new DiscFile("00020.m2ts", null), new DiscFile("00030.m2ts", null)];

            var bdrom = new BDROM(root);
            var playlist = bdrom.PlaylistFiles["00001.MPLS"];
            BdInfoExaminer.ReadPlaylist(bdrom, playlist, []);

            Assert.Equal(610, playlist.TotalLength);
            Assert.Equal(["00010.M2TS", "00020.M2TS"], playlist.StreamClips.Select(c => c.Name));
            Assert.Equal([0x1011, 0x1100, 0x1101], playlist.SortedStreams.Select(s => (int)s.PID).Order());
        }

        [Fact]
        public void GetDiscInfo_Image_ReadsPlaylistAndFindsClip()
        {
            var clip = CreateClip(5);
            var image = UdfImageBuilder.Build(
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist(("00010", 600))),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video), (0x1100, Audio))),
                (@"BDMV\STREAM\00010.m2ts", clip));

            var info = GetDiscInfo(image);

            Assert.Equal("00001.MPLS", info.PlaylistName);
            Assert.Equal(TimeSpan.FromMinutes(10).Ticks, info.RunTimeTicks);
            Assert.Equal([MediaStreamType.Video, MediaStreamType.Audio], info.MediaStreams.Select(s => s.Type));
            Assert.Equal("eng", info.MediaStreams[1].Language);
            var (start, end) = Assert.Single(Assert.Single(info.ImageClips).Ranges);
            Assert.Equal(clip, image[(int)start..(int)end]);
        }

        [Theory]
        [InlineData(@"BDMV\META")]
        [InlineData(@"BDMV\")] // Without a name, it has the path of the folder around it
        [InlineData(@"BDMV\A", @"BDMV\B", @"BDMV\C", @"BDMV\D", @"BDMV\E", @"BDMV\F", @"BDMV\G", @"BDMV\H")]
        public void GetDiscInfo_FolderContainsItself_ReadsPlaylist(params string[] folders)
        {
            var image = UdfImageBuilder.Build(
            [
                .. folders.Select(f => (f, (byte[]?)null)),
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist(("00010", 600))),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video))),
                (@"BDMV\STREAM\00010.m2ts", CreateClip(1))
            ]);

            Assert.Equal("00001.MPLS", GetDiscInfo(image).PlaylistName);
        }

        [Fact]
        public void GetDiscInfo_ImageOnceEncrypted_FindsClip()
        {
            // Programs that remove the encryption can leave its files.
            var image = UdfImageBuilder.Build(
                (@"AACS\Unit_Key_RO.inf", new byte[100]),
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist(("00010", 600))),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video))),
                (@"BDMV\STREAM\00010.m2ts", CreateClip(1)));

            Assert.Single(GetDiscInfo(image).ImageClips);
        }

        [Theory]
        [InlineData("tr-TR")] // Has a capital i of its own
        [InlineData("en-US")]
        public void GetDiscInfo_AnyLanguage_ReadsPlaylist(string culture)
        {
            var image = UdfImageBuilder.Build(
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist(("00010", 600))),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video))),
                (@"BDMV\STREAM\00010.m2ts", CreateClip(1)));
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            try
            {
                Assert.Equal("00001.MPLS", GetDiscInfo(image).PlaylistName);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Fact]
        public void GetDiscInfo_ExtraIsMissing_ReadsMovie()
        {
            var image = UdfImageBuilder.Build(
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist(("00555", 700))),
                (@"BDMV\PLAYLIST\00002.mpls", CreatePlaylist(("00010", 600))),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video))),
                (@"BDMV\STREAM\00010.m2ts", CreateClip(1)));

            Assert.Equal("00002.MPLS", GetDiscInfo(image).PlaylistName);
        }

        [Fact]
        public void GetDiscInfo_SeveralAngles_ListsVideoOnce()
        {
            var image = UdfImageBuilder.Build(
                (@"BDMV\PLAYLIST\00001.mpls", CreatePlaylist([("00010", 600)], "00020")),
                (@"BDMV\CLIPINF\00010.clpi", CreateClipInfo((0x1011, Video), (0x1100, Audio))),
                (@"BDMV\CLIPINF\00020.clpi", CreateClipInfo((0x1011, Video), (0x1100, Audio))),
                (@"BDMV\STREAM\00010.m2ts", CreateClip(1)),
                (@"BDMV\STREAM\00020.m2ts", CreateClip(1)));

            Assert.Equal([0x1011, 0x1100], GetDiscInfo(image).StreamPids);
        }

        private static BlurayDiscInfo GetDiscInfo(byte[] image)
        {
            var path = Path.Join(Path.GetTempPath(), Path.GetRandomFileName());
            File.WriteAllBytes(path, image);
            try
            {
                return new BdInfoExaminer(Mock.Of<IFileSystem>()).GetDiscInfo(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // Packets with nothing but the byte that each starts with, and a number.
        private static byte[] CreateClip(int units)
        {
            var clip = new byte[units * 32 * 192];
            for (var i = 0; i < clip.Length; i += 192)
            {
                clip[i + 4] = 0x47;
                clip[i + 5] = (byte)(i / 192);
            }

            return clip;
        }

        private static byte[] CreatePlaylist(params (string Clip, int Seconds)[] items) => CreatePlaylist(items, null);

        private static byte[] CreatePlaylist((string Clip, int Seconds)[] items, string? otherAngle)
        {
            using var file = new MemoryStream();
            using var writer = new BigEndianWriter(file);
            writer.Text("MPLS0200");
            writer.Number(0x40); // Where the items are
            var itemLength = otherAngle is null ? 50 : 62;
            var chapters = 0x40 + 10 + (items.Length * (2 + itemLength));
            writer.Number(chapters);
            writer.Skip(0x40 - 16);

            writer.Number(chapters - 0x40 - 4);
            writer.Skip(2);
            writer.Short(items.Length);
            writer.Skip(2);
            foreach (var (clip, seconds) in items)
            {
                writer.Short(itemLength); // Length of the rest of the item
                writer.Text(clip + "M2TS");
                writer.Bytes(0, (byte)(otherAngle is null ? 0 : 0x10), 0);
                writer.Number(0);
                writer.Number(seconds * 45_000);
                writer.Skip(12);
                if (otherAngle is not null)
                {
                    writer.Bytes(2, 0); // The number of angles
                    writer.Text(otherAngle + "M2TS");
                    writer.Skip(1);
                }

                writer.Short(14); // Length of the track list, which is empty
                writer.Skip(14);
                writer.Skip(2);
            }

            writer.Skip(6); // No chapters
            return file.ToArray();
        }

        private static byte[] CreateClipInfo(params (int Pid, byte Type)[] tracks)
        {
            using var file = new MemoryStream();
            using var writer = new BigEndianWriter(file);
            writer.Text("HDMV0200");
            writer.Skip(4);
            writer.Number(0x28); // Where the tracks are
            writer.Skip(0x28 - 16);

            writer.Number(10 + (tracks.Length * 8));
            writer.Skip(8);
            writer.Bytes((byte)tracks.Length, 0);
            foreach (var (pid, type) in tracks)
            {
                writer.Short(pid);
                writer.Bytes(5, type, 0x31, (byte)'e', (byte)'n', (byte)'g');
            }

            return file.ToArray();
        }

        private sealed class BigEndianWriter(Stream stream) : IDisposable
        {
            public void Text(string text) => stream.Write(Encoding.ASCII.GetBytes(text));

            public void Bytes(params byte[] bytes) => stream.Write(bytes);

            public void Skip(int count) => stream.Write(new byte[count]);

            public void Number(int value)
            {
                var bytes = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(bytes, value);
                stream.Write(bytes);
            }

            public void Short(int value) => Bytes((byte)(value >> 8), (byte)value);

            public void Dispose() => stream.Dispose();
        }

        private sealed class Folder(string name, Folder? parent) : IDirectoryInfo
        {
            private Folder[] _folders = [];

            public string Name => name;

            public string FullName => name;

            public IDirectoryInfo? Parent => parent;

            public IFileInfo[] Files { get; set; } = [];

            public Folder Add(string folderName)
            {
                var folder = new Folder(folderName, this);
                _folders = [.. _folders, folder];
                return folder;
            }

            public IFileInfo[] GetFiles() => Files;

            public IFileInfo[] GetFiles(string searchPattern)
                => Files.Where(f => f.Extension == searchPattern.TrimStart('*')).ToArray();

            public IFileInfo[] GetFiles(string searchPattern, SearchOption searchOption) => GetFiles(searchPattern);

            public IDirectoryInfo[] GetDirectories() => _folders;
        }

        private sealed class DiscFile(string name, byte[]? contents) : IFileInfo
        {
            public string Name => name;

            public string FullName => name;

            public string Extension => Path.GetExtension(name);

            public long Length => contents?.Length ?? 0;

            public bool IsDir => false;

            public Stream OpenRead() => contents is null ? throw new InvalidOperationException(name) : new MemoryStream(contents);

            public StreamReader OpenText() => new(OpenRead());
        }
    }
}
