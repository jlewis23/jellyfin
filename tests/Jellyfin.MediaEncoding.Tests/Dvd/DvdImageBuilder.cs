using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MediaBrowser.MediaEncoding.Dvd;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    /// <summary>
    /// Builds small DVD-Video images in memory: a VIDEO_TS.IFO, title set IFOs and title VOB sectors,
    /// laid out by sector the way a disc is.
    /// </summary>
    internal sealed class DvdImageBuilder
    {
        private const int SectorSize = DvdImageReader.SectorSize;

        private readonly List<(int TitleSet, int TitleSetTitle)> _titles = new();
        private readonly List<TitleSetSpec> _titleSets = new();

        /// <summary>Gets or sets the sector VIDEO_TS.IFO starts at.</summary>
        public int VmgSector { get; set; } = 20;

        /// <summary>Gets or sets a value indicating whether the title table gives title set addresses relative to VIDEO_TS.IFO.</summary>
        public bool RelativeTitleSetAddresses { get; set; } = true;

        /// <summary>Gets or sets the number of sectors past the last title VOB sector.</summary>
        public int TrailingSectors { get; set; } = 4;

        /// <summary>Gets or sets a value indicating whether title VOB sectors start with an MPEG pack header.</summary>
        public bool WritePackHeaders { get; set; } = true;

        /// <summary>Gets or sets the command that runs when the disc is inserted, or 0 for none.</summary>
        public ulong FirstPlayCommand { get; set; }

        public DvdImageBuilder AddTitle(int titleSet, int titleSetTitle)
        {
            _titles.Add((titleSet, titleSetTitle));
            return this;
        }

        public TitleSetSpec AddTitleSet()
        {
            var spec = new TitleSetSpec();
            _titleSets.Add(spec);
            return spec;
        }

        /// <summary>Gets the sector the title VOBs of a title set start at.</summary>
        /// <param name="titleSet">The title set's number, counted from 1.</param>
        /// <returns>The sector.</returns>
        public long TitleVobSector(int titleSet) => IfoSector(titleSet) + _titleSets[titleSet - 1].TitleVobOffset;

        public byte[] Build()
        {
            var lastSector = Enumerable.Range(1, _titleSets.Count)
                .Select(n => TitleVobSector(n) + _titleSets[n - 1].VobSectors())
                .DefaultIfEmpty(VmgSector + 2)
                .Max();
            var image = new byte[(lastSector + TrailingSectors) * SectorSize];

            WriteVmg(image);
            for (var n = 1; n <= _titleSets.Count; n++)
            {
                WriteTitleSet(image, n);
            }

            return image;
        }

        // Each title set gets 1000 sectors: its IFO, then its title VOBs.
        private long IfoSector(int titleSet) => VmgSector + 10 + ((titleSet - 1) * 1000L);

        private void WriteVmg(byte[] image)
        {
            var ifo = (int)VmgSector * SectorSize;
            Encoding.ASCII.GetBytes("DVDVIDEO-VMG").CopyTo(image, ifo);
            Put32(image, ifo + 0x1C, 1); // last sector of the IFO
            Put32(image, ifo + 0xC4, 1); // title table at sector 1

            if (FirstPlayCommand != 0)
            {
                const int ProgramChain = 0x400;
                const int CommandTable = 0xEC;
                Put32(image, ifo + 0x84, ProgramChain);
                Put16(image, ifo + ProgramChain + 0xE4, CommandTable);
                Put16(image, ifo + ProgramChain + CommandTable, 1); // one command before the chain, which has no cells
                BinaryPrimitives.WriteUInt64BigEndian(image.AsSpan(ifo + ProgramChain + CommandTable + 8), FirstPlayCommand);
            }

            var table = ifo + SectorSize;
            Put16(image, table, _titles.Count);
            for (var i = 0; i < _titles.Count; i++)
            {
                var entry = table + 8 + (i * 12);
                image[entry + 1] = 1;
                image[entry + 6] = (byte)_titles[i].TitleSet;
                image[entry + 7] = (byte)_titles[i].TitleSetTitle;
                var sector = IfoSector(_titles[i].TitleSet);
                Put32(image, entry + 8, RelativeTitleSetAddresses ? sector - VmgSector : sector);
            }
        }

        private void WriteTitleSet(byte[] image, int number)
        {
            var spec = _titleSets[number - 1];
            var ifo = (int)IfoSector(number) * SectorSize;
            Encoding.ASCII.GetBytes("DVDVIDEO-VTS").CopyTo(image, ifo);
            Put32(image, ifo + 0x1C, 3); // last sector of the IFO
            Put32(image, ifo + 0xC4, spec.TitleVobOffset);
            Put32(image, ifo + 0xC8, 1); // chapter table at sector 1
            Put32(image, ifo + 0xCC, 2); // program chain table at sector 2
            image[ifo + 0x200] = (byte)(spec.IsWide ? 3 << 2 : 0);

            Put16(image, ifo + 0x202, spec.Audio.Count);
            for (var i = 0; i < spec.Audio.Count; i++)
            {
                var (codingMode, language, extension) = spec.Audio[i];
                var offset = ifo + 0x204 + (i * 8);
                image[offset] = (byte)((codingMode << 5) | (language is null ? 0 : 1 << 2));
                WriteLanguage(image, offset, language);
                image[offset + 5] = (byte)extension;
            }

            Put16(image, ifo + 0x254, spec.Subpictures.Count);
            for (var i = 0; i < spec.Subpictures.Count; i++)
            {
                var (language, extension) = spec.Subpictures[i];
                var offset = ifo + 0x256 + (i * 6);
                image[offset] = (byte)(language is null ? 0 : 1);
                WriteLanguage(image, offset, language);
                image[offset + 5] = (byte)extension;
            }

            // Chapter table: an offset per title, then (program chain, program) pairs.
            var parts = ifo + SectorSize;
            Put16(image, parts, spec.Titles.Count);
            var position = 8 + (spec.Titles.Count * 4);
            for (var t = 0; t < spec.Titles.Count; t++)
            {
                Put32(image, parts + 8 + (t * 4), position);
                foreach (var (pgc, program) in spec.Titles[t])
                {
                    Put16(image, parts + position, pgc);
                    Put16(image, parts + position + 2, program);
                    position += 4;
                }
            }

            Put32(image, parts + 4, position - 1);

            // Program chain table: an entry per chain, then the chains.
            var chains = ifo + (2 * SectorSize);
            Put16(image, chains, spec.ProgramChains.Count);
            position = 8 + (spec.ProgramChains.Count * 8);
            for (var i = 0; i < spec.ProgramChains.Count; i++)
            {
                var pgc = spec.ProgramChains[i];
                Put32(image, chains + 8 + (i * 8), 0x81000000u + (uint)i);
                Put32(image, chains + 8 + (i * 8) + 4, position);

                var start = chains + position;
                image[start + 2] = (byte)pgc.Programs.Length;
                image[start + 3] = (byte)pgc.Cells.Length;
                for (var a = 0; a < 8; a++)
                {
                    Put16(image, start + 0x0C + (a * 2), pgc.AudioControl[a]);
                }

                for (var s = 0; s < 32; s++)
                {
                    Put32(image, start + 0x1C + (s * 4), pgc.SubpictureControl[s]);
                }

                Put16(image, start + 0x9C, pgc.NextProgramChain);

                const int ProgramMap = 0xEC;
                var cellTable = ProgramMap + pgc.Programs.Length + (pgc.Programs.Length % 2);
                Put16(image, start + 0xE6, ProgramMap);
                Put16(image, start + 0xE8, cellTable);
                for (var p = 0; p < pgc.Programs.Length; p++)
                {
                    image[start + ProgramMap + p] = (byte)pgc.Programs[p];
                }

                for (var c = 0; c < pgc.Cells.Length; c++)
                {
                    var (category, seconds, first, last) = pgc.Cells[c];
                    var cell = start + cellTable + (c * 24);
                    image[cell] = category;
                    WriteTime(image, cell + 4, seconds);
                    Put32(image, cell + 8, first);
                    Put32(image, cell + 20, last);
                }

                position += cellTable + (pgc.Cells.Length * 24);
            }

            if (WritePackHeaders)
            {
                var vob = TitleVobSector(number);
                for (var s = 0; s < spec.VobSectors(); s++)
                {
                    new byte[] { 0x00, 0x00, 0x01, 0xBA }.CopyTo(image, (vob + s) * SectorSize);
                }
            }
        }

        private static void WriteLanguage(byte[] image, int offset, string? language)
        {
            if (language is not null)
            {
                image[offset + 2] = (byte)language[0];
                image[offset + 3] = (byte)language[1];
            }
        }

        // BCD hours, minutes, seconds; frame byte 0x40 means 25 fps and no frames.
        private static void WriteTime(byte[] image, int offset, int seconds)
        {
            static byte Bcd(int value) => (byte)(((value / 10) << 4) | (value % 10));
            image[offset] = Bcd(seconds / 3600);
            image[offset + 1] = Bcd((seconds / 60) % 60);
            image[offset + 2] = Bcd(seconds % 60);
            image[offset + 3] = 0x40;
        }

        private static void Put16(byte[] data, int offset, int value)
            => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), (ushort)value);

        private static void Put32(byte[] data, int offset, long value)
            => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), (uint)value);

        internal sealed class TitleSetSpec
        {
            /// <summary>Gets or sets where the title VOBs start, in sectors from the title set's IFO.</summary>
            public int TitleVobOffset { get; set; } = 8;

            public bool IsWide { get; set; }

            public List<(int CodingMode, string? Language, int Extension)> Audio { get; } = new();

            public List<(string? Language, int Extension)> Subpictures { get; } = new();

            public List<(int ProgramChain, int Program)[]> Titles { get; } = new();

            public List<ProgramChainSpec> ProgramChains { get; } = new();

            public int VobSectors() => (int)ProgramChains.SelectMany(p => p.Cells).Select(c => c.LastSector + 1).DefaultIfEmpty(0).Max();
        }

        internal sealed class ProgramChainSpec
        {
            public int[] Programs { get; set; } = Array.Empty<int>();

            public (byte Category, int Seconds, long FirstSector, long LastSector)[] Cells { get; set; } = Array.Empty<(byte, int, long, long)>();

            /// <summary>Gets or sets the program chain that plays after this one, counted from 1, or 0 for none.</summary>
            public int NextProgramChain { get; set; }

            public int[] AudioControl { get; } = new int[8];

            public long[] SubpictureControl { get; } = new long[32];
        }
    }
}
