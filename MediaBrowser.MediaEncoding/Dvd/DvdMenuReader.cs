using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Reads a menu cell's buttons and graphics from its video.
/// </summary>
/// <remarks>
/// Every half second or so of DVD video starts with a navigation pack, whose presentation control
/// information (PCI) lists the buttons on screen.
/// </remarks>
internal static class DvdMenuReader
{
    // Menu loops run up to a minute or so. Don't read further than 128 MB.
    private const int MaxSectors = 65536;

    private const int BatchSectors = 64;

    // Where a navigation pack's PCI starts: after the pack header, system header, packet header and substream id.
    private const int Pci = 0x2D;

    private const int HighlightInfo = Pci + 0x60;

    private const int MinVisibleSize = 3;

    private const int EndlessStill = 255;

    /// <summary>
    /// Tells whether a menu cell shows buttons to choose from.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="vobSector">The image sector that the cell's sectors count from.</param>
    /// <param name="cell">The cell.</param>
    /// <returns><c>true</c> if it has buttons.</returns>
    public static bool HasButtons(Stream image, long vobSector, DvdCell cell)
        => ReadPacks(image, vobSector, cell).Any(p => IsNavigationPack(p.Data)
            && ParseHighlight(p.Data, false) is { } highlight
            && (cell.StillTime == EndlessStill || HasVisibleButtons(highlight.Buttons)));

    // Transitions between menus can have a button that lets the enter key skip them. Nobody is meant to see it, so it is
    // only a pixel or two wide or high. The buttons of a menu can be as thin, such as lines under its text, but then
    // there are several.
    private static bool HasVisibleButtons(IReadOnlyList<DvdButton> buttons)
        => buttons.Count > 1
            || buttons.Any(b => b.Right - b.Left + 1 >= MinVisibleSize && b.Bottom - b.Top + 1 >= MinVisibleSize);

    /// <summary>
    /// Reads what a menu cell shows.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="vobSector">The image sector that the cell's sectors count from.</param>
    /// <param name="cell">The cell.</param>
    /// <param name="isWide">Whether the menu is 16:9.</param>
    /// <param name="subpictureStream">The subpicture stream that holds the menu's graphics.</param>
    /// <returns>The screen.</returns>
    public static DvdMenuScreen Read(Stream image, long vobSector, DvdCell cell, bool isWide, int subpictureStream)
    {
        DvdHighlight? highlight = null;
        var units = new List<(long Sector, long Start)>();
        var subpictures = new List<(long Time, byte[] Data)>();
        var pending = new List<byte>();
        long pendingTime = 0;
        foreach (var (sector, data) in ReadPacks(image, vobSector, cell))
        {
            if (IsNavigationPack(data))
            {
                units.Add((sector, U32(data, Pci + 0x0C)));
                highlight ??= ParseHighlight(data, isWide);
                continue;
            }

            if (!TryReadSubpicturePacket(data, subpictureStream, out var payload, out var time))
            {
                continue;
            }

            if (pending.Count == 0)
            {
                pendingTime = time;
            }

            pending.AddRange(payload);

            // A subpicture starts with its size, and may span several packets.
            var size = pending.Count >= 2 ? (pending[0] << 8) | pending[1] : 0;
            if (size > 0 && pending.Count >= size)
            {
                subpictures.Add((pendingTime, pending.Take(size).ToArray()));
                pending.Clear();
            }
        }

        // Show the moment the buttons appear, since menus often fade or animate in first.
        var start = highlight?.StartTime ?? 0;
        var picture = units.LastOrDefault(u => u.Start <= start, units.FirstOrDefault((vobSector + cell.FirstSector, 0)));
        var graphics = subpictures.LastOrDefault(s => s.Time <= start, subpictures.FirstOrDefault());
        return new DvdMenuScreen(
            highlight,
            graphics.Data is null ? null : DvdSubpicture.Decode(graphics.Data),
            new DvdByteRange(picture.Sector * DvdIfo.SectorSize, (vobSector + cell.LastSector + 1) * DvdIfo.SectorSize));
    }

    private static IEnumerable<(long Sector, byte[] Data)> ReadPacks(Stream image, long vobSector, DvdCell cell)
    {
        var first = vobSector + cell.FirstSector;
        var end = Math.Min(Math.Min(vobSector + cell.LastSector + 1, first + MaxSectors), image.Length / DvdIfo.SectorSize);
        for (var sector = first; sector < end; sector += BatchSectors)
        {
            var count = (int)Math.Min(BatchSectors, end - sector);
            if (DvdIfo.ReadSectors(image, sector, count) is not { } batch)
            {
                yield break;
            }

            for (var i = 0; i < count; i++)
            {
                yield return (sector + i, batch.AsSpan(i * DvdIfo.SectorSize, DvdIfo.SectorSize).ToArray());
            }
        }
    }

    private static bool IsNavigationPack(byte[] pack)
        => U32(pack, 0) == 0x1BA && U32(pack, 0x0E) == 0x1BB && U32(pack, 0x26) == 0x1BF && pack[0x2C] == 0;

    private static DvdHighlight? ParseHighlight(byte[] pack, bool isWide)
    {
        // The low bits of the status say whether there are buttons at all.
        int count = pack[HighlightInfo + 0x11];
        if ((U16(pack, HighlightInfo) & 3) == 0 || count == 0)
        {
            return null;
        }

        // A menu can list its buttons several times over, laid out for different display shapes.
        // Widescreen layouts have bit 0 of the group's type set.
        var mode = U16(pack, HighlightInfo + 0x0E);
        var groups = Math.Clamp((mode >> 12) & 3, 1, 3);
        var group = 0;
        for (var i = 0; isWide && i < groups; i++)
        {
            if (((mode >> (8 - (i * 4))) & 1) != 0)
            {
                group = i;
                break;
            }
        }

        var perGroup = 36 / groups;
        var buttons = new List<DvdButton>();
        for (var i = 0; i < Math.Min(count, perGroup); i++)
        {
            var offset = HighlightInfo + 0x2E + (((group * perGroup) + i) * 18);
            var horizontal = (pack[offset] << 16) | U16(pack, offset + 1);
            var vertical = (pack[offset + 3] << 16) | U16(pack, offset + 4);
            buttons.Add(new DvdButton(
                (horizontal >> 12) & 0x3FF,
                (vertical >> 12) & 0x3FF,
                horizontal & 0x3FF,
                vertical & 0x3FF,
                horizontal >> 22,
                (vertical >> 22) != 0,
                pack[offset + 6] & 0x3F,
                pack[offset + 7] & 0x3F,
                pack[offset + 8] & 0x3F,
                pack[offset + 9] & 0x3F,
                new DvdCommand(DvdIfo.U64(pack, offset + 10))));
        }

        var select = new uint[3];
        var activate = new uint[3];
        for (var i = 0; i < 3; i++)
        {
            select[i] = U32(pack, HighlightInfo + 0x16 + (i * 8));
            activate[i] = U32(pack, HighlightInfo + 0x1A + (i * 8));
        }

        return new DvdHighlight(buttons, pack[HighlightInfo + 0x14] & 0x3F, select, activate, U32(pack, HighlightInfo + 2));
    }

    // Subpictures travel in private stream 1, whose payload starts with a substream id of 0x20 and up.
    private static bool TryReadSubpicturePacket(byte[] pack, int stream, out ArraySegment<byte> payload, out long time)
    {
        payload = default;
        time = 0;
        if (U32(pack, 0) != 0x1BA)
        {
            return false;
        }

        var packet = 14 + (pack[13] & 7);
        if (U32(pack, packet) != 0x1BD)
        {
            return false;
        }

        var end = Math.Min(packet + 6 + U16(pack, packet + 4), pack.Length);
        var data = packet + 9 + pack[packet + 8];
        if (data >= end || pack[data] != 0x20 + stream)
        {
            return false;
        }

        if ((pack[packet + 7] & 0x80) != 0)
        {
            time = ((long)(pack[packet + 9] & 0x0E) << 29)
                | ((long)pack[packet + 10] << 22)
                | ((long)(pack[packet + 11] & 0xFE) << 14)
                | ((long)pack[packet + 12] << 7)
                | (long)(pack[packet + 13] >> 1);
        }

        payload = new ArraySegment<byte>(pack, data + 1, end - data - 1);
        return true;
    }

    private static int U16(byte[] data, int offset) => DvdIfo.U16(data, offset);

    private static uint U32(byte[] data, int offset) => (uint)DvdIfo.U32(data, offset);
}
