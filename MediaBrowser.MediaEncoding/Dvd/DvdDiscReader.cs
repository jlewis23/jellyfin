using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using static MediaBrowser.MediaEncoding.Dvd.DvdIfo;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Reads a disc image's IFO files into a <see cref="DvdDisc"/>.
/// </summary>
/// <remarks>
/// IFO files address the video by sector, so images without a readable file system work, too.
/// </remarks>
internal sealed class DvdDiscReader
{
    // Next to the disc itself, the image holds a copy of VIDEO_TS.IFO.
    private const int MaxDiscs = 8;

    private const int MaxTitles = 99;

    // The tables of real discs are far smaller. Those of a damaged one can list the same data over and over.
    private const int MaxTableSize = 16 * 1024 * 1024;

    private readonly Stream _image;

    // Where the disc's files start, by name.
    private readonly IReadOnlyDictionary<string, long>? _files;

    private int _tableSize;

    private DvdDiscReader(Stream image, IReadOnlyDictionary<string, long>? files)
    {
        _image = image;
        _files = files;
    }

    /// <summary>
    /// Reads every DVD-Video structure in the image, normally one.
    /// </summary>
    /// <param name="image">The image, readable and seekable.</param>
    /// <returns>The readable discs. The one that the image's file system names comes first.</returns>
    public static IEnumerable<DvdDisc> Read(Stream image)
    {
        var files = DvdFileFinder.FindSectors(image);
        var named = files.TryGetValue("VIDEO_TS.IFO", out var sector) ? sector : (long?)null;
        IEnumerable<long> sectors = FindVmgSectors(image);
        foreach (var vmgSector in (named.HasValue ? sectors.Prepend(named.Value) : sectors).Distinct().Take(MaxDiscs))
        {
            DvdDisc? disc;
            try
            {
                disc = new DvdDiscReader(image, vmgSector == named ? files : null).ReadDisc(vmgSector);
            }
            catch (InvalidDataException)
            {
                continue;
            }

            if (disc is not null)
            {
                yield return disc;
            }
        }
    }

    private DvdDisc? ReadDisc(long vmgSector)
    {
        var vmg = ReadIfo(_image, vmgSector, VmgSignature);
        if (vmg is null)
        {
            return null;
        }

        var titles = ParseTitles(vmg);
        var titleSets = new Dictionary<int, DvdTitleSet>();
        foreach (var entry in titles.DistinctBy(t => t.TitleSetNumber))
        {
            if (ReadTitleSet(vmgSector, entry) is { } titleSet)
            {
                titleSets[entry.TitleSetNumber] = titleSet;
            }
        }

        return new DvdDisc
        {
            FirstPlay = Lenient(() => ParseFirstPlay(vmg)),
            ForbiddenRegions = U8(vmg, 0x23),
            MenuVobSector = FindVideo("VIDEO_TS.VOB", vmgSector + U32(vmg, 0xC0)),
            MenuIsWide = IsWide(vmg, 0x100),
            MenuHeight = Height(vmg, 0x100),
            Menus = Lenient(() => ParseMenus(vmg, 0xC8)) ?? [],
            Titles = titles,
            TitleSets = titleSets
        };
    }

    private DvdTitleSet? ReadTitleSet(long vmgSector, DvdTitleEntry entry)
    {
        // The title table gives each title set's start relative to VIDEO_TS.IFO. Accept an absolute address too.
        var named = FindFile(GetTitleSetFile(entry.TitleSetNumber, "0.IFO"));
        foreach (var sector in new[] { named ?? -1, vmgSector + entry.TitleSetSector, entry.TitleSetSector }.Distinct())
        {
            try
            {
                var vts = ReadIfo(_image, sector, VtsSignature);
                if (vts is not null)
                {
                    return ParseTitleSet(vts, sector, entry.TitleSetNumber);
                }
            }
            catch (InvalidDataException)
            {
                // Not a usable title set at this address.
            }
        }

        return null;
    }

    private static string GetTitleSetFile(int titleSet, string end) => string.Create(CultureInfo.InvariantCulture, $"VTS_{titleSet:D2}_{end}");

    private long? FindFile(string name) => _files is not null && _files.TryGetValue(name, out var sector) ? sector : null;

    private long FindVideo(string name, long addressed)
        => FindFile(name) is { } sector && StartsWithPackHeader(_image, sector) ? sector : addressed;

    // Damaged menus shouldn't stop the disc's titles from playing.
    private static T? Lenient<T>(Func<T?> parse)
        where T : class
    {
        try
        {
            return parse();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    // The first-play program chain is addressed by byte, not by sector.
    private DvdProgramChain? ParseFirstPlay(byte[] vmg)
    {
        var offset = U32(vmg, 0x84);
        return offset > 0 && offset < vmg.Length ? ParseProgramChain(vmg, (int)offset) : null;
    }

    // VIDEO_TS.IFO: the title search pointer table (TT_SRPT) lists every title on the disc.
    private static List<DvdTitleEntry> ParseTitles(byte[] vmg)
    {
        var table = Table(vmg, 0xC4);
        var count = Math.Min(U16(vmg, table), MaxTitles);
        var titles = new List<DvdTitleEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var entry = table + 8 + (i * 12);
            titles.Add(new DvdTitleEntry(i + 1, U8(vmg, entry + 6), U8(vmg, entry + 7), U32(vmg, entry + 8)));
        }

        return titles;
    }

    // VTS_nn_0.IFO: a title set's tracks, its titles' chapters (VTS_PTT_SRPT) and program chains (VTS_PGCIT).
    private DvdTitleSet ParseTitleSet(byte[] vts, long ifoSector, int number)
    {
        var audio = new List<DvdStreamAttributes>();
        for (var i = 0; i < Math.Min(U16(vts, 0x202), 8); i++)
        {
            var offset = 0x204 + (i * 8);
            var first = U8(vts, offset);
            audio.Add(new DvdStreamAttributes(first >> 5, Language(vts, offset, (first >> 2) & 3), U8(vts, offset + 5)));
        }

        var subpictures = new List<DvdStreamAttributes>();
        for (var i = 0; i < Math.Min(U16(vts, 0x254), 32); i++)
        {
            var offset = 0x256 + (i * 6);
            subpictures.Add(new DvdStreamAttributes(0, Language(vts, offset, U8(vts, offset) & 3), U8(vts, offset + 5)));
        }

        var partTable = Table(vts, 0xC8);
        var titleCount = U16(vts, partTable);
        var partTableEnd = Math.Min(partTable + U32(vts, partTable + 4) + 1, vts.Length);
        var titles = new List<IReadOnlyList<DvdPartOfTitle>>(titleCount);
        for (var t = 0; t < titleCount; t++)
        {
            var start = partTable + U32(vts, partTable + 8 + (t * 4));
            var end = t + 1 < titleCount ? partTable + U32(vts, partTable + 8 + ((t + 1) * 4)) : partTableEnd;
            var parts = new List<DvdPartOfTitle>();
            for (var p = start; p + 4 <= end; p += 4)
            {
                CountTableSize(4);
                parts.Add(new DvdPartOfTitle(U16(vts, (int)p), U16(vts, (int)p + 2)));
            }

            titles.Add(parts);
        }

        var chainTable = Table(vts, 0xCC);
        var chainCount = U16(vts, chainTable);
        var chains = new List<DvdProgramChain>(chainCount);
        for (var i = 0; i < chainCount; i++)
        {
            chains.Add(ParseProgramChain(vts, chainTable + (int)U32(vts, chainTable + 8 + (i * 8) + 4)));
        }

        return new DvdTitleSet
        {
            Number = number,
            MenuVobSector = FindVideo(GetTitleSetFile(number, "0.VOB"), ifoSector + U32(vts, 0xC0)),
            TitleVobSector = FindVideo(GetTitleSetFile(number, "1.VOB"), ifoSector + U32(vts, 0xC4)),
            MenuIsWide = IsWide(vts, 0x100),
            MenuHeight = Height(vts, 0x100),
            IsWide = IsWide(vts, 0x200),
            Height = Height(vts, 0x200),
            Audio = audio,
            Subpictures = subpictures,
            Menus = Lenient(() => ParseMenus(vts, 0xD0)) ?? [],
            Titles = titles,
            ProgramChains = chains
        };
    }

    // Video attributes: bits 3-2 are the aspect ratio, 3 meaning 16:9.
    private static bool IsWide(byte[] ifo, int offset) => ((U8(ifo, offset) >> 2) & 3) == 3;

    // Bits 5-4 are the video standard, 1 meaning PAL.
    private static int Height(byte[] ifo, int offset) => ((U8(ifo, offset) >> 4) & 3) == 1 ? 576 : 480;

    // The menu table (PGCI_UT) holds one set of program chains for each menu language.
    private List<DvdMenuLanguageUnit> ParseMenus(byte[] ifo, int pointerOffset)
    {
        var units = new List<DvdMenuLanguageUnit>();
        if (OptionalTable(ifo, pointerOffset) is not { } table)
        {
            return units;
        }

        var unitCount = U16(ifo, table);
        for (var u = 0; u < unitCount; u++)
        {
            var pointer = table + 8 + (u * 8);
            var unit = table + (int)U32(ifo, pointer + 4);
            var chainCount = U16(ifo, unit);
            var entries = new List<DvdMenuEntry>(chainCount);
            for (var i = 0; i < chainCount; i++)
            {
                var chainPointer = unit + 8 + (i * 8);
                var category = U8(ifo, chainPointer);
                entries.Add(new DvdMenuEntry(
                    (category & 0x80) != 0,
                    category & 0x0F,
                    ParseProgramChain(ifo, unit + (int)U32(ifo, chainPointer + 4))));
            }

            units.Add(new DvdMenuLanguageUnit(LanguageCode(U16(ifo, pointer)), entries));
        }

        return units;
    }

    private DvdProgramChain ParseProgramChain(byte[] data, int pgc)
    {
        int programCount = U8(data, pgc + 2);
        int cellCount = U8(data, pgc + 3);
        CountTableSize(0xEC + (cellCount * 24));

        var audioControl = new int[8];
        for (var i = 0; i < audioControl.Length; i++)
        {
            audioControl[i] = U16(data, pgc + 0x0C + (i * 2));
        }

        var subpictureControl = new long[32];
        for (var i = 0; i < subpictureControl.Length; i++)
        {
            subpictureControl[i] = U32(data, pgc + 0x1C + (i * 4));
        }

        var palette = new uint[16];
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = (uint)U32(data, pgc + 0xA4 + (i * 4)) & 0xFFFFFF;
        }

        var programs = new int[programCount];
        var cells = new DvdCell[cellCount];
        if (cellCount > 0)
        {
            var programMap = U16(data, pgc + 0xE6);
            var cellTable = U16(data, pgc + 0xE8);
            if (programMap == 0 || cellTable == 0)
            {
                throw new InvalidDataException("Program chain has cells but no cell table.");
            }

            for (var i = 0; i < programCount; i++)
            {
                programs[i] = U8(data, pgc + programMap + i);
            }

            for (var i = 0; i < cellCount; i++)
            {
                var cell = pgc + cellTable + (i * 24);
                cells[i] = new DvdCell(
                    U8(data, cell),
                    U8(data, cell + 2),
                    U8(data, cell + 3),
                    Time(data, cell + 4),
                    U32(data, cell + 8),
                    U32(data, cell + 20));
            }
        }

        // The command table lists the pre, post and cell commands one after another.
        var pre = new List<DvdCommand>();
        var post = new List<DvdCommand>();
        var cellCommands = new List<DvdCommand>();
        var commandTable = U16(data, pgc + 0xE4);
        if (commandTable != 0)
        {
            var next = pgc + commandTable + 8;
            for (var kind = 0; kind < 3; kind++)
            {
                var target = kind switch { 0 => pre, 1 => post, _ => cellCommands };
                var count = U16(data, pgc + commandTable + (kind * 2));
                CountTableSize(count * 8);
                for (var i = 0; i < count; i++, next += 8)
                {
                    target.Add(new DvdCommand(U64(data, next)));
                }
            }
        }

        return new DvdProgramChain
        {
            Programs = programs,
            Cells = cells,
            PreCommands = pre,
            PostCommands = post,
            CellCommands = cellCommands,
            AudioControl = audioControl,
            SubpictureControl = subpictureControl,
            Palette = palette,
            NextProgramChain = U16(data, pgc + 0x9C),
            PreviousProgramChain = U16(data, pgc + 0x9E),
            GoUpProgramChain = U16(data, pgc + 0xA0),
            StillTime = U8(data, pgc + 0xA2)
        };
    }

    private void CountTableSize(int bytes)
    {
        _tableSize += bytes;
        if (_tableSize > MaxTableSize)
        {
            throw new InvalidDataException("The disc's tables list too much.");
        }
    }
}
