using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Reads the raw building blocks of a DVD-Video disc image: sectors, IFO files and their big-endian fields.
/// </summary>
/// <remarks>
/// The IFO layouts are those documented by libdvdread and http://dvd.sourceforge.net/dvdinfo/.
/// </remarks>
internal static class DvdIfo
{
    /// <summary>
    /// The size of a DVD sector in bytes.
    /// </summary>
    public const int SectorSize = 2048;

    // Disc file systems are small and come first, so VIDEO_TS.IFO normally sits within the first few
    // hundred sectors. Give up after 64 MB.
    private const int MaxVmgSearchSectors = 32768;

    // An IFO file is at most a few hundred kilobytes.
    private const int MaxIfoSectors = 1024;

    private const int SignatureLength = 12;

    public static ReadOnlySpan<byte> VmgSignature => "DVDVIDEO-VMG"u8;

    public static ReadOnlySpan<byte> VtsSignature => "DVDVIDEO-VTS"u8;

    /// <summary>
    /// Finds the sectors that start with the VIDEO_TS.IFO signature, in disc order.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <returns>The candidate sectors.</returns>
    public static IEnumerable<long> FindVmgSectors(Stream image)
    {
        const int Batch = 64;
        var sectors = Math.Min(image.Length / SectorSize, MaxVmgSearchSectors);
        var buffer = new byte[Batch * SectorSize];
        for (long first = 0; first < sectors; first += Batch)
        {
            var count = (int)Math.Min(Batch, sectors - first);
            image.Position = first * SectorSize;
            image.ReadExactly(buffer, 0, count * SectorSize);
            for (var i = 0; i < count; i++)
            {
                if (buffer.AsSpan(i * SectorSize, SignatureLength).SequenceEqual(VmgSignature))
                {
                    yield return first + i;
                }
            }
        }
    }

    /// <summary>
    /// Reads a whole IFO file, checking its signature.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="sector">The IFO's first sector.</param>
    /// <param name="signature">The expected signature.</param>
    /// <returns>The IFO's bytes, or <c>null</c> if no such IFO starts there.</returns>
    public static byte[]? ReadIfo(Stream image, long sector, ReadOnlySpan<byte> signature)
    {
        var first = ReadSectors(image, sector, 1);
        if (first is null || !first.AsSpan(0, SignatureLength).SequenceEqual(signature))
        {
            return null;
        }

        // The last sector of the IFO, counted from its first.
        var lastSector = U32(first, 0x1C);
        return lastSector < MaxIfoSectors ? ReadSectors(image, sector, (int)lastSector + 1) : null;
    }

    /// <summary>
    /// Reads whole sectors from the image.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="sector">The first sector.</param>
    /// <param name="count">How many sectors to read.</param>
    /// <returns>The sectors' bytes, or <c>null</c> if they lie outside the image.</returns>
    public static byte[]? ReadSectors(Stream image, long sector, int count)
    {
        var offset = sector * SectorSize;
        var length = count * SectorSize;
        if (sector < 0 || count < 0 || offset + length > image.Length)
        {
            return null;
        }

        var data = new byte[length];
        image.Position = offset;
        image.ReadExactly(data);
        return data;
    }

    /// <summary>
    /// Checks whether a sector holds video.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <param name="sector">The sector.</param>
    /// <returns><c>true</c> if it starts with an MPEG pack header.</returns>
    public static bool StartsWithPackHeader(Stream image, long sector)
        => ReadSectors(image, sector, 1) is { } data && U32(data, 0) == 0x1BA;

    /// <summary>
    /// Reads a language code from stream attributes.
    /// </summary>
    /// <param name="data">The IFO.</param>
    /// <param name="offset">The attributes' offset.</param>
    /// <param name="languageType">The attributes' language type; 1 means they carry an ISO 639-1 code.</param>
    /// <returns>The lowercase two-letter code, or <c>null</c>.</returns>
    public static string? Language(byte[] data, int offset, int languageType)
        => languageType == 1 ? LanguageCode(U16(data, offset + 2)) : null;

    /// <summary>
    /// Turns a disc's language code, which is two letters stored as a 16-bit value, into an ISO 639-1 code.
    /// </summary>
    /// <param name="code">The code, first letter in the high byte.</param>
    /// <returns>The lowercase code, or <c>null</c> if it isn't two letters.</returns>
    public static string? LanguageCode(int code)
    {
        var first = (char)(code >> 8);
        var second = (char)(code & 0xFF);
        if (!char.IsAsciiLetter(first) || !char.IsAsciiLetter(second))
        {
            return null;
        }

        // Discs still use the codes of 1988 for these.
        return string.Concat(char.ToLowerInvariant(first), char.ToLowerInvariant(second)) switch
        {
            "iw" => "he",
            "in" => "id",
            "ji" => "yi",
            var letters => letters
        };
    }

    /// <summary>
    /// Turns an ISO 639-1 code into the one that discs use.
    /// </summary>
    /// <param name="language">The language's code.</param>
    /// <returns>The disc's code, first letter in the high byte.</returns>
    public static int DiscLanguageCode(string language)
        => LetterCode(language switch
        {
            "he" => "iw",
            "id" => "in",
            "yi" => "ji",
            _ => language
        });

    /// <summary>
    /// Stores two letters as a 16-bit value.
    /// </summary>
    /// <param name="letters">The letters.</param>
    /// <returns>The value, first letter in the high byte.</returns>
    public static int LetterCode(string letters) => (letters[0] << 8) | letters[1];

    /// <summary>
    /// Reads a playing time: BCD hours, minutes, seconds and frames, the frames' top two bits giving the frame rate.
    /// </summary>
    /// <param name="data">The IFO.</param>
    /// <param name="offset">The time's offset.</param>
    /// <returns>The time.</returns>
    public static TimeSpan Time(byte[] data, int offset)
    {
        var frames = U8(data, offset + 3);
        var seconds = (Bcd(U8(data, offset)) * 3600) + (Bcd(U8(data, offset + 1)) * 60) + Bcd(U8(data, offset + 2));
        long count = Bcd((byte)(frames & 0x3F));

        // NTSC times count 30 frames as a second, but the frames play at 29.97 per second. That adds up to 7 seconds in
        // a two hour movie.
        return (frames >> 6) switch
        {
            1 => TimeSpan.FromTicks(((seconds * 25L) + count) * TimeSpan.TicksPerSecond / 25),
            3 => TimeSpan.FromTicks(((seconds * 30L) + count) * TimeSpan.TicksPerSecond * 1001 / 30000),
            _ => TimeSpan.FromSeconds(seconds)
        };
    }

    /// <summary>
    /// Follows a table pointer, a sector count from the start of the IFO.
    /// </summary>
    /// <param name="data">The IFO.</param>
    /// <param name="pointerOffset">Where the pointer is.</param>
    /// <returns>The table's offset in the IFO, or <c>null</c> if the pointer is zero.</returns>
    public static int? OptionalTable(byte[] data, int pointerOffset)
    {
        var sector = U32(data, pointerOffset);
        return sector == 0 ? null : Table(data, pointerOffset);
    }

    /// <summary>
    /// Follows a table pointer, a sector count from the start of the IFO.
    /// </summary>
    /// <param name="data">The IFO.</param>
    /// <param name="pointerOffset">Where the pointer is.</param>
    /// <returns>The table's offset in the IFO.</returns>
    public static int Table(byte[] data, int pointerOffset)
    {
        var position = U32(data, pointerOffset) * SectorSize;
        return position < data.Length ? (int)position : throw new InvalidDataException("IFO table pointer is out of range.");
    }

    public static byte U8(byte[] data, int offset)
        => offset >= 0 && offset < data.Length ? data[offset] : throw new InvalidDataException("IFO file ends early.");

    public static int U16(byte[] data, int offset)
        => offset >= 0 && offset + 2 <= data.Length
            ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("IFO file ends early.");

    public static long U32(byte[] data, int offset)
        => offset >= 0 && offset + 4 <= data.Length
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("IFO file ends early.");

    public static ulong U64(byte[] data, int offset)
        => offset >= 0 && offset + 8 <= data.Length
            ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset))
            : throw new InvalidDataException("IFO file ends early.");

    private static int Bcd(byte value) => ((value >> 4) * 10) + (value & 0x0F);
}
