using System;
using System.Collections.Generic;
using System.IO;
using DiscUtils.Udf;
using MediaBrowser.MediaEncoding.BdInfo;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Finds the files of a DVD-Video image through its file system, as software players do.
/// </summary>
/// <remarks>
/// A disc's IFO files say where its files are, too. That is wrong in images which a general tool made from the files of a
/// disc, since it can put them in another order.
/// </remarks>
internal static class DvdFileFinder
{
    /// <summary>
    /// Finds the sectors that the files in the disc's video folder start at.
    /// </summary>
    /// <param name="image">The disc image.</param>
    /// <returns>The sectors by file name, as far as they can be read.</returns>
    public static IReadOnlyDictionary<string, long> FindSectors(Stream image)
    {
        var sectors = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Disposing this one would close the image.
            var tracker = new PositionTrackingStream(image);
            using var reader = new UdfReader(tracker);
            var start = new byte[1];
            foreach (var path in reader.GetFiles("VIDEO_TS"))
            {
                using var file = reader.OpenFile(path, FileMode.Open, FileAccess.Read);
                if (file.Read(start) == start.Length)
                {
                    sectors[BdInfoUdfFileInfo.GetName(path)] = tracker.LastReadPosition / DvdIfo.SectorSize;
                }
            }
        }
        catch (Exception)
        {
            // The image has no such file system, or a damaged one. How DiscUtils fails depends on the damage.
        }

        return sectors;
    }
}
