using System.Collections.Generic;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// A program chain (PGC): the cells it plays and the commands that run before, between and after them.
/// </summary>
internal sealed class DvdProgramChain
{
    /// <summary>
    /// Gets the one-based entry cell of each program.
    /// </summary>
    public required IReadOnlyList<int> Programs { get; init; }

    public required IReadOnlyList<DvdCell> Cells { get; init; }

    public required IReadOnlyList<DvdCommand> PreCommands { get; init; }

    public required IReadOnlyList<DvdCommand> PostCommands { get; init; }

    public required IReadOnlyList<DvdCommand> CellCommands { get; init; }

    public required IReadOnlyList<int> AudioControl { get; init; }

    public required IReadOnlyList<long> SubpictureControl { get; init; }

    /// <summary>
    /// Gets the sixteen subpicture colours, each as 0x00YYCrCb.
    /// </summary>
    public required IReadOnlyList<uint> Palette { get; init; }

    public int NextProgramChain { get; init; }

    public int PreviousProgramChain { get; init; }

    public int GoUpProgramChain { get; init; }

    /// <summary>
    /// Gets how many seconds to hold the last picture; 255 holds it until the viewer acts.
    /// </summary>
    public int StillTime { get; init; }
}
