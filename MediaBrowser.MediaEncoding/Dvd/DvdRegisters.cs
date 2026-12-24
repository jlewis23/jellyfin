using System;
using System.Collections.Generic;
using MediaBrowser.MediaEncoding.DiscMenu;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// The registers of the DVD-Video virtual machine, and the evaluation of its commands.
/// </summary>
/// <remarks>
/// This follows the decoder of libdvdnav, too: see <see cref="DvdCommand"/>. Counter mode isn't timed: a register set to
/// count keeps the value it was given.
/// </remarks>
internal sealed class DvdRegisters
{
    public const int MenuLanguage = 0;
    public const int AudioTrack = 1;
    public const int SubtitleTrack = 2;
    public const int TitleNumber = 4;
    public const int TitleSetTitle = 5;
    public const int TitleProgramChain = 6;
    public const int PartOfTitle = 7;
    public const int HighlightedButton = 8;
    public const int Regions = 20;

    // A looping command list would otherwise never end.
    private const int MaxCommands = 100_000;

    private readonly ushort[] _general;
    private readonly ushort[] _system;

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdRegisters"/> class.
    /// </summary>
    /// <param name="settings">What discs can ask their player about.</param>
    public DvdRegisters(DiscPlayerSettings settings)
    {
        _general = new ushort[16];
        _system = new ushort[32];
        _system[MenuLanguage] = GetCode(settings.MenuLanguage.TwoLetterCode);
        _system[AudioTrack] = 15; // Audio track: none chosen
        _system[SubtitleTrack] = 62; // Subpicture track: none chosen
        _system[3] = 1; // Angle
        _system[TitleNumber] = 1;
        _system[TitleSetTitle] = 1;
        _system[PartOfTitle] = 1;
        _system[HighlightedButton] = 1 << 10;
        _system[12] = GetCode(settings.Country); // Parental country
        _system[13] = 15; // Parental level: no limit
        _system[14] = 3 << 10; // A 16:9 display
        _system[15] = 0x7CFC; // Every audio format
        _system[16] = GetCode(settings.AudioLanguage.TwoLetterCode); // Preferred audio language
        _system[18] = GetCode(settings.SubtitleLanguage.TwoLetterCode); // Preferred subtitle language
        SetSystem(Regions, 1 << (settings.DvdRegion - 1)); // One bit for each
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdRegisters"/> class with the values of another one.
    /// </summary>
    /// <param name="other">The registers to copy.</param>
    public DvdRegisters(DvdRegisters other)
    {
        _general = [.. other._general];
        _system = [.. other._system];
        IsSubtitleTrackSet = other.IsSubtitleTrackSet;
    }

    /// <summary>
    /// Gets or sets the highlighted menu button, from one.
    /// </summary>
    public int Button
    {
        get => _system[HighlightedButton] >> 10;
        set => _system[HighlightedButton] = (ushort)(value << 10);
    }

    /// <summary>
    /// Gets a value indicating whether the disc's commands chose a subtitle track, or none.
    /// </summary>
    public bool IsSubtitleTrackSet { get; private set; }

    public int GetSystem(int register) => _system[register];

    public void SetSystem(int register, int value) => _system[register] = (ushort)value;

    public int GetGeneral(int register) => _general[register];

    /// <summary>
    /// Runs a command list until it jumps somewhere or ends.
    /// </summary>
    /// <param name="commands">The commands.</param>
    /// <returns>The jump, or <c>null</c> if the list ran to its end.</returns>
    public DvdLink? Run(IReadOnlyList<DvdCommand> commands)
    {
        var line = 0;
        for (var total = 0; line < commands.Count && total < MaxCommands; total++)
        {
            var next = Execute(commands[line], out var link);
            if (link.HasValue)
            {
                return link;
            }

            line = next > 0 ? next - 1 : line + 1;
        }

        return null;
    }

    // Returns the one-based line to go to, or 0 for the next one.
    private int Execute(DvdCommand command, out DvdLink? link)
    {
        link = null;
        bool condition;
        switch (command.Bits(63, 3))
        {
            case 0:
                if (!Compare(command, Register(command.Bits(39, 8)), RegisterOrData(command, command.Bits(55, 1), 31)))
                {
                    return 0;
                }

                switch (command.Bits(51, 4))
                {
                    case 1:
                        return command.Bits(7, 8);
                    case 2:
                        // Break: past the end of any command list.
                        return int.MaxValue;
                    case 3:
                        SetSystem(13, command.Bits(11, 4));
                        return command.Bits(7, 8);
                    default:
                        return 0;
                }

            case 1:
                if (command.Bits(60, 1) == 1)
                {
                    if (Compare(command, Register(command.Bits(15, 8)), Register(command.Bits(7, 8))))
                    {
                        link = Jump(command);
                    }
                }
                else if (Compare(command, Register(command.Bits(39, 8)), RegisterOrData(command, command.Bits(55, 1), 31)))
                {
                    link = Link(command);
                }

                return 0;
            case 2:
                if (Compare(command, Register(command.Bits(15, 8)), Register(command.Bits(7, 8))))
                {
                    SetSystem(command);
                    link = Link(command);
                }

                return 0;
            case 3:
                if (Compare(command, Register(command.Bits(47, 8)), RegisterOrData(command, command.Bits(55, 1), 15)))
                {
                    Set(command, command.Bits(35, 4), command.Bits(19, 4), RegisterOrData(command, command.Bits(60, 1), 31));
                    link = Link(command);
                }

                return 0;
            case 4:
                Set(command, command.Bits(51, 4), command.Bits(35, 4), RegisterOrData(command, command.Bits(60, 1), 47));
                if (Compare(command, _general[command.Bits(51, 4)], RegisterOrData(command, command.Bits(55, 1), 31)))
                {
                    link = LinkSub(command);
                }

                return 0;
            case 5:
            case 6:
                condition = command.Bits(60, 1) == 1
                    ? Compare(command, Register(command.Bits(31, 8)), Register(command.Bits(23, 8)))
                    : Compare(command, Register(command.Bits(39, 8)), RegisterOrData(command, command.Bits(55, 1), 31));
                if (condition)
                {
                    // Unlike in the other kinds, the register to copy comes before the one to compare.
                    Set(command, command.Bits(51, 4), command.Bits(43, 4), command.Bits(60, 1) == 1 ? command.Bits(47, 16) : Register(command.Bits(47, 8)));
                }

                // Kind 6 links whether or not the condition held.
                if (condition || command.Bits(63, 3) == 6)
                {
                    link = LinkSub(command);
                }

                return 0;
            default:
                return 0;
        }
    }

    // Languages and countries are two letters.
    private static ushort GetCode(string letters) => (ushort)((letters[0] << 8) | letters[1]);

    private static bool Compare(DvdCommand command, int left, int right)
        => command.Bits(54, 3) switch
        {
            0 => true,
            1 => (left & right) != 0,
            2 => left == right,
            3 => left != right,
            4 => left >= right,
            5 => left > right,
            6 => left <= right,
            _ => left < right
        };

    private int Register(int register)
        => (register & 0x80) != 0 ? _system[register & 0x1F] : _general[register & 0x0F];

    private int RegisterOrData(DvdCommand command, int immediate, int start)
        => immediate == 1 ? command.Bits(start, 16) : Register(command.Bits(start - 8, 8));

    private void Set(DvdCommand command, int register, int other, int value)
    {
        int current = _general[register];
        switch (command.Bits(59, 4))
        {
            case 1:
                current = value;
                break;
            case 2:
                _general[other] = (ushort)current;
                current = value;
                break;
            case 3:
                current = Math.Min(current + value, ushort.MaxValue);
                break;
            case 4:
                current = Math.Max(current - value, 0);
                break;
            case 5:
                current = (int)Math.Min((long)current * value, ushort.MaxValue);
                break;
            case 6:
                current = value == 0 ? ushort.MaxValue : current / value;
                break;
            case 7:
                current = value == 0 ? ushort.MaxValue : current % value;
                break;
            case 8:
                current = Random.Shared.Next(1, Math.Max(value, 1) + 1);
                break;
            case 9:
                current &= value;
                break;
            case 10:
                current |= value;
                break;
            case 11:
                current ^= value;
                break;
            default:
                return;
        }

        _general[register] = (ushort)current;
    }

    private void SetSystem(DvdCommand command)
    {
        var immediate = command.Bits(60, 1);
        switch (command.Bits(59, 4))
        {
            case 1:
                // Audio track, subpicture track and angle, each only if flagged.
                for (var i = 1; i <= 3; i++)
                {
                    var flag = 47 - (i * 8);
                    if (command.Bits(flag, 1) == 1)
                    {
                        SetSystem(i, immediate == 1 ? command.Bits(flag - 1, 7) : _general[command.Bits(flag - 4, 4)]);
                        IsSubtitleTrackSet |= i == SubtitleTrack;
                    }
                }

                break;
            case 2:
                SetSystem(9, RegisterOrData(command, immediate, 47));
                SetSystem(10, command.Bits(30, 15));
                break;
            case 3:
                _general[command.Bits(19, 4)] = (ushort)RegisterOrData(command, immediate, 47);
                break;
            case 6:
                SetSystem(HighlightedButton, RegisterOrData(command, immediate, 31));
                break;
        }
    }

    private DvdLink? Link(DvdCommand command)
    {
        var button = command.Bits(15, 6);
        return command.Bits(51, 4) switch
        {
            1 => LinkSub(command),
            4 => new DvdLink(DvdLinkKind.ProgramChain, command.Bits(14, 15)),
            5 => new DvdLink(DvdLinkKind.PartOfTitle, command.Bits(9, 10), Button: button),
            6 => new DvdLink(DvdLinkKind.Program, command.Bits(6, 7), Button: button),
            7 => new DvdLink(DvdLinkKind.Cell, command.Bits(7, 8), Button: button),
            _ => null
        };
    }

    private DvdLink? LinkSub(DvdCommand command)
    {
        var kind = command.Bits(4, 5);
        var button = command.Bits(15, 6);
        if (kind == (int)DvdLinkKind.None && button != 0)
        {
            // This only chooses a button.
            Button = button;
        }

        return kind is > (int)DvdLinkKind.None and <= (int)DvdLinkKind.Resume ? new DvdLink((DvdLinkKind)kind, Button: button) : null;
    }

    private static DvdLink? Jump(DvdCommand command)
    {
        var menu = command.Bits(19, 4);
        var cell = command.Bits(31, 8);
        return (command.Bits(51, 4), command.Bits(23, 2)) switch
        {
            (1, _) => new DvdLink(DvdLinkKind.Exit),
            (2, _) => new DvdLink(DvdLinkKind.JumpTitle, command.Bits(22, 7)),
            (3, _) => new DvdLink(DvdLinkKind.JumpTitleSetTitle, command.Bits(22, 7)),
            (5, _) => new DvdLink(DvdLinkKind.JumpTitleSetPart, command.Bits(22, 7), command.Bits(41, 10)),
            (6, 0) => new DvdLink(DvdLinkKind.JumpFirstPlay),
            (6, 1) => new DvdLink(DvdLinkKind.JumpDiscMenu, menu),
            (6, 2) => new DvdLink(DvdLinkKind.JumpTitleSetMenu, command.Bits(31, 8), command.Bits(39, 8), menu),
            (6, _) => new DvdLink(DvdLinkKind.JumpDiscMenuProgramChain, command.Bits(46, 15)),
            (8, 0) => new DvdLink(DvdLinkKind.CallFirstPlay, 0, cell),
            (8, 1) => new DvdLink(DvdLinkKind.CallDiscMenu, menu, cell),
            (8, 2) => new DvdLink(DvdLinkKind.CallTitleSetMenu, menu, cell),
            (8, _) => new DvdLink(DvdLinkKind.CallDiscMenuProgramChain, command.Bits(46, 15), cell),
            _ => null
        };
    }
}
