using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Jellyfin.MediaEncoding.Tests.BdInfo
{
    /// <summary>
    /// Builds small disc images in memory with the file system of Blu-rays, UDF, as in ECMA-167.
    /// </summary>
    internal sealed class UdfImageBuilder
    {
        private const int SectorSize = 2048;

        // The descriptors of the volume, and where to look for them.
        private const int VolumeSector = 32;
        private const int AnchorSector = 256;

        // The files' sectors count from here.
        private const int PartitionSector = 257;

        private byte[] _partition = [];

        /// <summary>Builds an image.</summary>
        /// <param name="files">The files, with backslashes in their paths. Those without contents are folders that contain themselves.</param>
        /// <returns>The image.</returns>
        public static byte[] Build(params (string Path, byte[]? Contents)[] files)
        {
            var builder = new UdfImageBuilder();
            var fileSet = builder.Reserve();
            var root = builder.WriteFolder(files);
            builder.Write(fileSet, Describe(256, 512, d => PutExtent(d, 400, SectorSize, root)));

            var image = new byte[(PartitionSector * SectorSize) + builder._partition.Length];
            foreach (var (i, name) in new[] { "BEA01", "NSR03", "TEA01" }.Index())
            {
                Encoding.ASCII.GetBytes(name).CopyTo(image, ((16 + i) * SectorSize) + 1);
                image[((16 + i) * SectorSize) + 6] = 1;
            }

            void Add(int sector, int kind, Action<byte[]> fill)
                => Describe(kind, 512, fill, sector).CopyTo(image, sector * SectorSize);

            Add(VolumeSector, 5, d =>
            {
                Put32(d, 188, PartitionSector);
                Put32(d, 192, builder._partition.Length / SectorSize);
            });
            Add(VolumeSector + 1, 6, d =>
            {
                Put32(d, 212, SectorSize);
                PutExtent(d, 248, SectorSize, fileSet);
                Put32(d, 264, 6); // Size of the list of partitions
                Put32(d, 268, 1);
                d[440] = 1; // An ordinary partition, whose number is 0
                d[441] = 6;
                d[442] = 1;
            });
            Add(VolumeSector + 2, 8, _ => { });
            Add(AnchorSector, 2, d => PutExtent(d, 16, 3 * SectorSize, VolumeSector));
            builder._partition.CopyTo(image, PartitionSector * SectorSize);
            return image;
        }

        // Everything starts with a tag, which says what it is, and where.
        private static byte[] Describe(int kind, int size, Action<byte[]> fill, int sector = 0)
        {
            var descriptor = new byte[size];
            fill(descriptor);
            Put16(descriptor, 0, kind);
            Put16(descriptor, 2, 3); // Version
            Put32(descriptor, 12, sector);
            descriptor[4] = (byte)descriptor.Take(16).Sum(b => b);
            return descriptor;
        }

        private static void Put16(byte[] data, int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);

        private static void Put32(byte[] data, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

        private static void PutExtent(byte[] data, int offset, int length, int sector)
        {
            Put32(data, offset, length);
            Put32(data, offset + 4, sector);
        }

        private int Reserve(int sectors = 1)
        {
            var first = _partition.Length / SectorSize;
            Array.Resize(ref _partition, _partition.Length + (sectors * SectorSize));
            return first;
        }

        private void Write(int sector, byte[] data) => data.CopyTo(_partition, sector * SectorSize);

        private int WriteFolder(IEnumerable<(string Path, byte[]? Contents)> files)
        {
            var folder = Reserve();
            var list = new List<byte>();
            foreach (var group in files.GroupBy(f => f.Path.Split('\\')[0]))
            {
                var (path, contents) = group.First();
                var isFolder = contents is null || path != group.Key;
                var file = (path == group.Key, contents) switch
                {
                    (true, null) => folder,
                    (true, _) => WriteEntry(Reserve(), false, contents),
                    _ => WriteFolder(group.Select(f => (f.Path[(group.Key.Length + 1)..], f.Contents)))
                };
                var name = Encoding.ASCII.GetBytes(group.Key);
                list.AddRange(Describe(257, (38 + 1 + name.Length + 3) / 4 * 4, d =>
                {
                    Put16(d, 16, 1);
                    d[18] = (byte)(isFolder ? 2 : 0);
                    d[19] = (byte)(1 + name.Length);
                    PutExtent(d, 20, SectorSize, file);
                    d[38] = 8; // Bits of each letter
                    name.CopyTo(d, 39);
                }));
            }

            return WriteEntry(folder, true, [.. list]);
        }

        private int WriteEntry(int sector, bool isFolder, byte[] contents)
        {
            var first = Reserve((contents.Length + SectorSize - 1) / SectorSize);
            Write(first, contents);
            Write(sector, Describe(261, 184, d =>
            {
                Put16(d, 20, 4);
                d[27] = (byte)(isFolder ? 4 : 5);
                Put32(d, 56, contents.Length);
                Put32(d, 172, 8); // Size of the list of extents
                PutExtent(d, 176, contents.Length, first);
            }));
            return sector;
        }
    }
}
