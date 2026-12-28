using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.MediaEncoding;

/// <summary>
/// Copies the languages that a Blu-ray disc gives for its tracks to the tracks that ffprobe found.
/// </summary>
public static class BlurayStreamLanguages
{
    /// <summary>
    /// Copies the languages of one kind of track.
    /// </summary>
    /// <param name="probed">The tracks that ffprobe found.</param>
    /// <param name="onDisc">The tracks that the disc lists, in the same order.</param>
    /// <param name="type">The kind of track.</param>
    /// <returns><c>false</c> if the tracks don't match, so that none got a language.</returns>
    public static bool Copy(IEnumerable<MediaStream> probed, IEnumerable<MediaStream> onDisc, MediaStreamType type)
    {
        var tracks = probed.Where(s => s.Type == type && !s.IsExternal).ToList();
        var languages = onDisc.Where(s => s.Type == type).Select(s => s.Language).ToList();
        if (tracks.Count != languages.Count)
        {
            return false;
        }

        for (var i = 0; i < tracks.Count; i++)
        {
            var isUnknown = string.IsNullOrEmpty(tracks[i].Language) || string.Equals(tracks[i].Language, "und", StringComparison.OrdinalIgnoreCase);
            if (isUnknown && !string.IsNullOrEmpty(languages[i]))
            {
                tracks[i].Language = languages[i];
            }
        }

        return true;
    }
}
