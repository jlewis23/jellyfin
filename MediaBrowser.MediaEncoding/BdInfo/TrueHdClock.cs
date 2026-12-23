using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;

namespace MediaBrowser.MediaEncoding.BdInfo;

/// <summary>
/// The timestamps that a clip's Dolby TrueHD audio starts and ends with.
/// </summary>
/// <remarks>
/// Every TrueHD access unit, 1/1200 of a second long, carries a 16-bit running timestamp. When a movie is cut
/// into clips after it was encoded, the timestamps run on from one clip into the next.
/// </remarks>
/// <param name="Start">The first timestamp, in samples.</param>
/// <param name="End">The timestamp that would come next after the last one, in samples.</param>
/// <param name="UnitLength">The length of an access unit in samples.</param>
internal readonly record struct TrueHdClock(ushort Start, ushort End, int UnitLength)
{
    // Clips interleave audio with video at up to 128 Mbit/s, and TrueHD can be picked up about every 0.1 seconds.
    private const int ReadSize = 6 * 1024 * 1024;

    // Blu-ray clips hold 188-byte transport stream packets, each after a 4-byte arrival time.
    private const int PacketSize = 192;

    private const uint MajorSync = 0xF8726FBA;

    // Tells the AC-3 track apart that shares its packets with a TrueHD track.
    private const int CoreStreamIdExtension = 0x76;

    // Where a movie was cut, its audio can lose a few units.
    private const int MaxMissingUnits = 50;

    /// <summary>
    /// Reads the clock of a clip.
    /// </summary>
    /// <param name="clip">The clip (.m2ts).</param>
    /// <param name="pid">The packet id of its TrueHD track.</param>
    /// <returns>The clock, or <c>null</c> if the clip has no readable TrueHD audio.</returns>
    public static TrueHdClock? Read(Stream clip, int pid)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ReadSize);
        try
        {
            if (!TryReadUnits(ReadAudio(clip, 0, pid, buffer), out var start, out var last, out var unitLength))
            {
                return null;
            }

            var tailStart = Math.Max(0, clip.Length - ReadSize) / PacketSize * PacketSize;
            if (tailStart > 0 && !TryReadUnits(ReadAudio(clip, tailStart, pid, buffer), out _, out last, out _))
            {
                return null;
            }

            return new TrueHdClock(start, (ushort)(last + unitLength), unitLength);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Checks whether another clip carries on where this one stops.
    /// </summary>
    /// <param name="next">The other clip's clock.</param>
    /// <returns><c>true</c> if it does.</returns>
    public bool ContinuesInto(TrueHdClock next)
    {
        // Timestamps wrap around, so look at the distance between them.
        var gap = (short)(next.Start - End);
        return next.UnitLength == UnitLength && gap >= -UnitLength && gap <= MaxMissingUnits * UnitLength;
    }

    // Returns the audio at the start of the buffer, where there is always room for it: it comes from the packets read so far.
    private static ReadOnlySpan<byte> ReadAudio(Stream clip, long position, int pid, byte[] buffer)
    {
        var size = (int)(Math.Min(ReadSize, clip.Length - position) / PacketSize * PacketSize);
        clip.Position = position;
        clip.ReadExactly(buffer, 0, size);

        var length = 0;
        var isTrueHd = false;
        for (var i = 0; i < size; i += PacketSize)
        {
            var packet = buffer.AsSpan(i + 4, PacketSize - 4);
            if (packet[0] != 0x47 || (BinaryPrimitives.ReadUInt16BigEndian(packet[1..]) & 0x1FFF) != pid)
            {
                continue;
            }

            var hasPayload = (packet[3] & 0x10) != 0;
            var payloadStart = (packet[3] & 0x20) != 0 ? 5 + packet[4] : 4;
            if (!hasPayload || payloadStart >= packet.Length)
            {
                continue;
            }

            var payload = packet[payloadStart..];
            var isPacketStart = (packet[1] & 0x40) != 0;
            if (isPacketStart)
            {
                isTrueHd = payload.Length > 9 && GetStreamIdExtension(payload) != CoreStreamIdExtension;
                payload = payload.Length > 9 ? payload[Math.Min(9 + payload[8], payload.Length)..] : [];
            }

            if (isTrueHd)
            {
                payload.CopyTo(buffer.AsSpan(length));
                length += payload.Length;
            }
        }

        return buffer.AsSpan(0, length);
    }

    // The extension is the last of a packetized elementary stream header's optional fields.
    private static int? GetStreamIdExtension(ReadOnlySpan<byte> packet)
    {
        int flags = packet[7];
        if ((flags & 0x01) == 0)
        {
            return null;
        }

        var position = 9
            + (flags >> 6) switch { 2 => 5, 3 => 10, _ => 0 }
            + ((flags & 0x20) != 0 ? 6 : 0)
            + ((flags & 0x10) != 0 ? 3 : 0)
            + ((flags & 0x08) != 0 ? 1 : 0)
            + ((flags & 0x04) != 0 ? 1 : 0)
            + ((flags & 0x02) != 0 ? 2 : 0);
        if (position >= packet.Length)
        {
            return null;
        }

        int extensionFlags = packet[position++];
        position += ((extensionFlags & 0x80) != 0 ? 16 : 0)
            + ((extensionFlags & 0x20) != 0 ? 2 : 0)
            + ((extensionFlags & 0x10) != 0 ? 2 : 0);

        // One more flag and field length come before the extension itself.
        return (extensionFlags & 0x41) == 0x01 && position + 1 < packet.Length && (packet[position + 1] & 0x80) == 0
            ? packet[position + 1]
            : null;
    }

    private static bool TryReadUnits(ReadOnlySpan<byte> audio, out ushort first, out ushort last, out int unitLength)
    {
        first = 0;
        last = 0;
        unitLength = 0;

        // Units can only be told apart from a major sync on, which follows a unit's length and timestamp.
        Span<byte> sync = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(sync, MajorSync);
        var position = audio.IndexOf(sync) - 4;
        if (position < 0 || position + 9 > audio.Length)
        {
            return false;
        }

        // 40 samples at 44.1 or 48 kHz, and two or four times that at higher rates.
        unitLength = 40 << ((audio[position + 8] >> 4) & 7);
        first = BinaryPrimitives.ReadUInt16BigEndian(audio[(position + 2)..]);
        last = first;
        while (position + 4 <= audio.Length)
        {
            var size = (BinaryPrimitives.ReadUInt16BigEndian(audio[position..]) & 0x0FFF) * 2;
            if (size < 4 || position + size > audio.Length)
            {
                break;
            }

            last = BinaryPrimitives.ReadUInt16BigEndian(audio[(position + 2)..]);
            position += size;
        }

        return true;
    }
}
