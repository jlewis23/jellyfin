using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Finds the titles of a DVD-Video disc image the way a DVD player does: from the disc's IFO files.
/// </summary>
/// <remarks>
/// Like ffmpeg, this reads only decrypted images: a CSS-encrypted disc can't be played from its bytes.
/// </remarks>
public static class DvdImageReader
{
    /// <summary>
    /// The size of a DVD sector in bytes.
    /// </summary>
    public const int SectorSize = DvdIfo.SectorSize;

    /// <summary>
    /// Finds the main title of a DVD image: its longest title, which players treat as the feature.
    /// </summary>
    /// <param name="image">The image, readable and seekable.</param>
    /// <returns>The main title, or <c>null</c> if the image holds no readable DVD-Video title.</returns>
    public static DvdTitleInfo? ReadMainTitle(Stream image)
    {
        ArgumentNullException.ThrowIfNull(image);

        foreach (var disc in DvdDiscReader.Read(image))
        {
            if (ReadMainTitle(disc, image) is { } title)
            {
                return title;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds one title of a DVD image.
    /// </summary>
    /// <param name="image">The image, readable and seekable.</param>
    /// <param name="titleNumber">The disc-wide title number, from one.</param>
    /// <param name="programChainNumber">The program chain to play by itself, from one, or <c>null</c> for those with the title's chapters.</param>
    /// <returns>The title, or <c>null</c> if the image has no such readable title.</returns>
    public static DvdTitleInfo? ReadTitle(Stream image, int titleNumber, int? programChainNumber = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        return DvdDiscReader.Read(image)
            .Select(disc => ReadTitle(disc, titleNumber, programChainNumber, image))
            .FirstOrDefault(title => title is not null);
    }

    /// <summary>
    /// Finds the main title of a disc: its longest one, or the first of those.
    /// </summary>
    /// <param name="disc">The disc.</param>
    /// <param name="image">The image the disc was read from.</param>
    /// <returns>The main title, or <c>null</c> if the disc has no readable title.</returns>
    internal static DvdTitleInfo? ReadMainTitle(DvdDisc disc, Stream image)
        => disc.Titles
            .Select(entry => ReadTitle(disc, entry.TitleNumber, null, image))
            .OfType<DvdTitleInfo>()
            .MaxBy(title => title.Duration);

    /// <summary>
    /// Finds one title of a disc.
    /// </summary>
    /// <param name="disc">The disc.</param>
    /// <param name="titleNumber">The disc-wide title number, from one.</param>
    /// <param name="programChainNumber">The program chain to play by itself, from one, or <c>null</c> for those with the title's chapters.</param>
    /// <param name="image">The image the disc was read from.</param>
    /// <returns>The title, or <c>null</c> if it isn't readable.</returns>
    internal static DvdTitleInfo? ReadTitle(DvdDisc disc, int titleNumber, int? programChainNumber, Stream image)
    {
        if (titleNumber < 1 || titleNumber > disc.Titles.Count)
        {
            return null;
        }

        var entry = disc.Titles[titleNumber - 1];
        if (!disc.TitleSets.TryGetValue(entry.TitleSetNumber, out var titleSet)
            || entry.TitleSetTitle < 1
            || entry.TitleSetTitle > titleSet.Titles.Count)
        {
            return null;
        }

        // Most titles play one program chain; a few chain several, one after another.
        var parts = programChainNumber.HasValue ? [] : titleSet.Titles[entry.TitleSetTitle - 1];
        var chain = programChainNumber is { } single ? [single] : parts.Select(p => p.ProgramChain).Distinct().ToList();
        if (chain.Count == 0 || chain.Any(n => n < 1 || n > titleSet.ProgramChains.Count))
        {
            return null;
        }

        var duration = TimeSpan.Zero;
        var titleParts = new List<DvdTitlePart>();
        var interleaved = false;
        var cellStarts = new Dictionary<int, TimeSpan[]>();
        foreach (var number in chain)
        {
            var pgc = titleSet.ProgramChains[number - 1];
            var starts = new TimeSpan[pgc.Cells.Count];
            for (var i = 0; i < pgc.Cells.Count; i++)
            {
                var cell = pgc.Cells[i];
                starts[i] = duration;
                if (cell.IsOtherAngle)
                {
                    continue;
                }

                if (cell.LastSector < cell.FirstSector)
                {
                    return null;
                }

                interleaved |= cell.IsInterleaved;
                duration += cell.Duration;

                // Cell sectors count from the title set's first title VOB (VTS_nn_1.VOB).
                AddCell(
                    titleParts,
                    cell,
                    new DvdByteRange(
                        (titleSet.TitleVobSector + cell.FirstSector) * SectorSize,
                        (titleSet.TitleVobSector + cell.LastSector + 1) * SectorSize));
            }

            cellStarts[number] = starts;
        }

        if (duration <= TimeSpan.Zero
            || titleParts.Count == 0
            || titleParts.Any(p => p.Range.End > image.Length)
            || !StartsWithPackHeader(image, titleParts[0].Range.Start))
        {
            return null;
        }

        // Each chapter starts at its program's entry cell.
        var chapters = new List<TimeSpan>();
        foreach (var part in parts)
        {
            var pgc = titleSet.ProgramChains[part.ProgramChain - 1];
            if (part.Program < 1 || part.Program > pgc.Programs.Count)
            {
                continue;
            }

            var entryCell = pgc.Programs[part.Program - 1];
            if (entryCell < 1 || entryCell > pgc.Cells.Count)
            {
                continue;
            }

            var start = cellStarts[part.ProgramChain][entryCell - 1];
            if (chapters.Count == 0 || start > chapters[^1])
            {
                chapters.Add(start);
            }
        }

        return new DvdTitleInfo
        {
            TitleNumber = entry.TitleNumber,
            ProgramChainNumber = programChainNumber,
            Duration = duration,
            Chapters = chapters,
            Parts = titleParts,
            Tracks = GetTracks(titleSet, titleSet.ProgramChains[chain[0] - 1]),
            Palette = titleSet.ProgramChains[chain[0] - 1].Palette,
            Height = titleSet.Height,
            HasInterleavedCells = interleaved,
            CellStarts = cellStarts
        };
    }

    private static bool StartsWithPackHeader(Stream image, long offset)
    {
        Span<byte> header = stackalloc byte[4];
        image.Position = offset;
        image.ReadExactly(header);
        return header.SequenceEqual(new byte[] { 0x00, 0x00, 0x01, 0xBA });
    }

    // Cells that follow on from each other, both on the disc and in time, play as one part.
    private static void AddCell(List<DvdTitlePart> parts, DvdCell cell, DvdByteRange range)
    {
        if (parts.Count > 0 && parts[^1].Range.End == range.Start && !cell.RestartsClock)
        {
            var previous = parts[^1];
            parts[^1] = new DvdTitlePart(previous.Range with { End = range.End }, previous.Duration + cell.Duration);
        }
        else
        {
            parts.Add(new DvdTitlePart(range, cell.Duration));
        }
    }

    // A program chain lists which of the title set's tracks it plays, and under which MPEG stream number.
    private static List<DvdTrackInfo> GetTracks(DvdTitleSet titleSet, DvdProgramChain pgc)
    {
        var tracks = new List<DvdTrackInfo>();
        for (var i = 0; i < titleSet.Audio.Count; i++)
        {
            var control = pgc.AudioControl[i];
            if ((control & 0x8000) == 0)
            {
                continue;
            }

            var attributes = titleSet.Audio[i];
            int? firstId = attributes.CodingMode switch
            {
                0 => 0x80, // AC-3
                2 or 3 => 0x1C0, // MPEG audio
                4 => 0xA0, // LPCM
                6 => 0x88, // DTS
                _ => null
            };

            if (firstId.HasValue)
            {
                // Code extensions 3 and 4 are director's comments.
                tracks.Add(new DvdTrackInfo(firstId.Value + ((control >> 8) & 7), false, attributes.Language, attributes.CodeExtension is 3 or 4, i));
            }
        }

        for (var i = 0; i < titleSet.Subpictures.Count; i++)
        {
            var control = pgc.SubpictureControl[i];
            if ((control & 0x80000000) == 0)
            {
                continue;
            }

            // The disc names a stream for each display shape. The picture is always sent whole, so use the
            // widescreen one, not those placed for letterboxed or cropped pictures.
            // Code extensions 13 to 15 are director's comments.
            var attributes = titleSet.Subpictures[i];
            var id = 0x20 + (int)((control >> (titleSet.IsWide ? 16 : 24)) & 0x1F);
            tracks.Add(new DvdTrackInfo(id, true, attributes.Language, attributes.CodeExtension is >= 13 and <= 15, i));
        }

        return tracks.DistinctBy(t => t.StreamId).ToList();
    }
}
