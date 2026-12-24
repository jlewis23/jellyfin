using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.MediaEncoding.DiscMenu;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// Runs a DVD-Video disc's navigation commands, moving from one <see cref="DvdStop"/> to the next.
/// </summary>
/// <remarks>
/// This follows the behaviour of libdvdnav by Håkan Hjort, Rich Wareham and the dvdnav project (GPL-2.0-or-later,
/// https://code.videolan.org/videolan/libdvdnav), with two simplifications: a title plays as one video, so commands
/// between its cells don't run, and menu video without buttons, such as a transition, is skipped.
/// </remarks>
internal sealed class DvdVirtualMachine
{
    public const int DiscMenuType = 2;
    public const int RootMenuType = 3;

    // A disc whose menus only jump to each other would otherwise never stop.
    private const int MaxJumps = 1000;

    private readonly DvdDisc _disc;
    private readonly Func<long, DvdCell, bool> _hasButtons;
    private readonly DiscPlayerSettings _settings;

    // Menu cells already skipped since the last stop.
    private readonly HashSet<DvdCell> _skipped = new(ReferenceEqualityComparer.Instance);

    private DvdRegisters _registers;
    private DvdDomain _domain = DvdDomain.Stopped;
    private int _titleSetNumber;
    private int _programChainNumber;
    private int _program = 1;
    private int _cell;
    private DvdProgramChain? _programChain;
    private ResumePoint? _resume;
    private TimeSpan? _resumePosition;
    private MenuPoint? _lastMenu;

    /// <summary>
    /// Initializes a new instance of the <see cref="DvdVirtualMachine"/> class.
    /// </summary>
    /// <param name="disc">The disc.</param>
    /// <param name="hasButtons">Tells whether a menu cell shows buttons, given the image sector its video counts from.</param>
    /// <param name="settings">What discs can ask their player about.</param>
    public DvdVirtualMachine(DvdDisc disc, Func<long, DvdCell, bool> hasButtons, DiscPlayerSettings settings)
    {
        _disc = disc;
        _hasButtons = hasButtons;
        _settings = settings;
        _registers = CreateRegisters();
    }

    /// <summary>
    /// Gets where the player is.
    /// </summary>
    public DvdStop Current { get; private set; } = DvdStop.Stopped;

    /// <summary>
    /// Gets the highlighted button, from one.
    /// </summary>
    public int Button => _registers.Button;

    /// <summary>
    /// Gets the number of the audio track chosen in the disc's menus, or <c>null</c> if none was.
    /// </summary>
    public int? AudioTrack => _registers.GetSystem(DvdRegisters.AudioTrack) is < 8 and var track ? track : null;

    /// <summary>
    /// Gets the number of the subtitle track chosen in the disc's menus, -1 if they turned subtitles off, or
    /// <c>null</c> if they did neither.
    /// </summary>
    public int? SubtitleTrack
    {
        get
        {
            if (!_registers.IsSubtitleTrackSet)
            {
                return null;
            }

            // The number comes with a bit that says whether to show it.
            var track = _registers.GetSystem(DvdRegisters.SubtitleTrack);
            return (track & 0x40) != 0 && (track & 0x3F) < 32 ? track & 0x3F : -1;
        }
    }

    private DvdTitleSet? TitleSet => _disc.TitleSets.GetValueOrDefault(_titleSetNumber);

    /// <summary>
    /// Starts the disc as if it had just been inserted.
    /// </summary>
    /// <returns>The first stop.</returns>
    public DvdStop Start()
    {
        _registers = CreateRegisters();
        _resume = null;
        _lastMenu = null;

        // Without a first-play program chain, players start at the first title.
        return Run(() => _disc.FirstPlay is null ? new DvdLink(DvdLinkKind.JumpTitle, 1) : new DvdLink(DvdLinkKind.JumpFirstPlay));
    }

    /// <summary>
    /// Presses a menu button.
    /// </summary>
    /// <param name="button">The button, from one.</param>
    /// <param name="command">The button's command.</param>
    /// <returns>The next stop, which is the same menu if the command only changed settings.</returns>
    public DvdStop Activate(int button, DvdCommand command)
    {
        _registers.Button = button;
        if (Current.IsMenu)
        {
            _lastMenu = new MenuPoint(Current, _titleSetNumber, _program, new DvdRegisters(_registers));
        }

        return _registers.Run([command]) is { } link ? Run(() => link) : Current;
    }

    /// <summary>
    /// Continues after a title has played to its end.
    /// </summary>
    /// <returns>The next stop.</returns>
    public DvdStop EndTitle()
    {
        if (_domain != DvdDomain.Title)
        {
            return Current;
        }

        // The whole title was played, so continue from the end of its last program chain. Those without chapters play
        // by themselves.
        var parts = GetParts();
        var last = parts?.Any(p => p.ProgramChain == _programChainNumber) == true ? parts[^1].ProgramChain : _programChainNumber;
        if (last != _programChainNumber && !SetProgramChain(last))
        {
            return Stop();
        }

        if (_programChain is null || _programChain.Cells.Count == 0)
        {
            return Stop();
        }

        _cell = _programChain.Cells.Count;
        UpdateProgram();
        return Run(PlayCellEnd);
    }

    /// <summary>
    /// Leaves the playing title for a menu, as a remote control's menu button does. If the disc doesn't go to one, this
    /// goes back to the menu that the viewer came from.
    /// </summary>
    /// <param name="programChain">The program chain that was playing, from one.</param>
    /// <param name="cell">The cell of the title that was playing, from one.</param>
    /// <param name="position">The position in the title, to resume at.</param>
    /// <returns>The menu, or the current stop if the disc has none.</returns>
    public DvdStop CallMenu(int programChain, int cell, TimeSpan position)
    {
        if (_domain == DvdDomain.Title)
        {
            if (programChain != _programChainNumber)
            {
                SetProgramChain(programChain);
            }

            _cell = cell;
            UpdateProgram();
            SaveResumePoint(0, position);
        }

        var (domain, titleSetNumber, number, current) = (_domain, _titleSetNumber, _programChainNumber, _programChain);
        foreach (var (menuDomain, type) in new[] { (DvdDomain.TitleSetMenu, RootMenuType), (DvdDomain.DiscMenu, DiscMenuType) })
        {
            _domain = menuDomain;
            if (SetMenu(type))
            {
                var stop = Run(() => PlayProgramChain(1));
                return stop.IsMenu ? stop : ReturnToLastMenu() ?? stop;
            }
        }

        (_domain, _titleSetNumber, _programChainNumber, _programChain) = (domain, titleSetNumber, number, current);
        return ReturnToLastMenu() ?? Current;
    }

    private DvdRegisters CreateRegisters()
    {
        var registers = new DvdRegisters(_settings);
        var allowed = ~_disc.ForbiddenRegions & 0x3F;
        if (allowed != 0 && (registers.GetSystem(DvdRegisters.Regions) & allowed) == 0)
        {
            // Some discs look at the region, and only show a complaint in others than their own. Take the first of those.
            registers.SetSystem(DvdRegisters.Regions, allowed & -allowed);
        }

        return registers;
    }

    // Many discs only play on when they are asked for their menu during a logo before the movie, for example.
    private DvdStop? ReturnToLastMenu()
    {
        if (_lastMenu is not { } menu)
        {
            return null;
        }

        _domain = menu.Stop.Domain;
        _titleSetNumber = menu.TitleSetNumber;
        _programChain = menu.Stop.ProgramChain;
        _programChainNumber = menu.Stop.ProgramChainNumber;
        _program = menu.Program;
        _cell = menu.Stop.CellNumber;
        _registers = new DvdRegisters(menu.Registers);
        Current = menu.Stop;
        return Current;
    }

    private DvdStop Run(Func<DvdLink?> start)
    {
        _skipped.Clear();
        _resumePosition = null;
        var link = start();
        for (var jumps = 0; link.HasValue; jumps++)
        {
            if (jumps == MaxJumps)
            {
                return Stop();
            }

            link = Follow(link.Value);
        }

        if (_domain == DvdDomain.Stopped)
        {
            return Stop();
        }

        var isTitle = _domain == DvdDomain.Title;
        Current = new DvdStop(
            _domain,
            _domain == DvdDomain.DiscMenu ? 0 : _titleSetNumber,
            _programChainNumber,
            _cell,
            _programChain,
            GetVobSector(),
            isTitle ? _registers.GetSystem(DvdRegisters.TitleNumber) : 0,
            isTitle ? _resumePosition : null);
        return Current;
    }

    private DvdStop Stop()
    {
        _domain = DvdDomain.Stopped;
        Current = DvdStop.Stopped;
        return Current;
    }

    private long GetVobSector() => _domain switch
    {
        DvdDomain.DiscMenu => _disc.MenuVobSector,
        DvdDomain.TitleSetMenu => TitleSet?.MenuVobSector ?? 0,
        DvdDomain.Title => TitleSet?.TitleVobSector ?? 0,
        _ => 0
    };

    // Each step returns the next jump, or null once there is something to show.
    private DvdLink? Follow(DvdLink link)
    {
        if (link.Button != 0)
        {
            _registers.Button = link.Button;
        }

        switch (link.Kind)
        {
            case DvdLinkKind.TopCell:
                return PlayCell();
            case DvdLinkKind.NextCell:
                _cell++;
                UpdateProgram();
                return PlayCell();
            case DvdLinkKind.PreviousCell:
                _cell = Math.Max(_cell - 1, 1);
                UpdateProgram();
                return PlayCell();
            case DvdLinkKind.TopProgram:
                return PlayProgram();
            case DvdLinkKind.NextProgram:
                _program++;
                return PlayProgram();
            case DvdLinkKind.PreviousProgram:
                _program = Math.Max(_program - 1, 1);
                return PlayProgram();
            case DvdLinkKind.TopProgramChain:
                return PlayProgramChain(1);
            case DvdLinkKind.NextProgramChain:
                return PlayOther(_programChain?.NextProgramChain ?? 0);
            case DvdLinkKind.PreviousProgramChain:
                return PlayOther(_programChain?.PreviousProgramChain ?? 0);
            case DvdLinkKind.GoUpProgramChain:
                return PlayOther(_programChain?.GoUpProgramChain ?? 0);
            case DvdLinkKind.TailProgramChain:
                return PlayProgramChainEnd();
            case DvdLinkKind.Resume:
                return Resume(link.Button);
            case DvdLinkKind.ProgramChain:
                return PlayOther(link.Target);
            case DvdLinkKind.PartOfTitle:
                return SetPart(_registers.GetSystem(DvdRegisters.TitleSetTitle), link.Target) ? PlayProgram() : Exit();
            case DvdLinkKind.Program:
                _program = link.Target;
                return PlayProgram();
            case DvdLinkKind.Cell:
                _cell = link.Target;
                UpdateProgram();
                return PlayCell();
            case DvdLinkKind.JumpTitle:
                return PlayTitle(link.Target);
            case DvdLinkKind.JumpTitleSetTitle:
                return SetPart(link.Target, 1) ? PlayProgramChain(_program) : Exit();
            case DvdLinkKind.JumpTitleSetPart:
                return SetPart(link.Target, link.Second) ? PlayProgramChain(_program) : Exit();
            case DvdLinkKind.CallFirstPlay:
                SaveResumePoint(link.Second, null);
                goto case DvdLinkKind.JumpFirstPlay;
            case DvdLinkKind.JumpFirstPlay:
                _domain = DvdDomain.FirstPlay;
                _programChain = _disc.FirstPlay;
                _programChainNumber = 0;
                return _programChain is null ? Exit() : PlayProgramChain(1);
            case DvdLinkKind.CallDiscMenu:
                SaveResumePoint(link.Second, null);
                goto case DvdLinkKind.JumpDiscMenu;
            case DvdLinkKind.JumpDiscMenu:
                _domain = DvdDomain.DiscMenu;
                return SetMenu(link.Target) ? PlayProgramChain(1) : Exit();
            case DvdLinkKind.CallTitleSetMenu:
                SaveResumePoint(link.Second, null);
                _domain = DvdDomain.TitleSetMenu;
                return SetMenu(link.Target) ? PlayProgramChain(1) : Exit();
            case DvdLinkKind.JumpTitleSetMenu:
                if (link.Target != 0)
                {
                    _titleSetNumber = link.Target;
                }

                _domain = DvdDomain.TitleSetMenu;
                _registers.SetSystem(DvdRegisters.TitleSetTitle, link.Second);
                _registers.SetSystem(DvdRegisters.TitleNumber, GetTitleNumber(link.Second));
                return SetMenu(link.Third) ? PlayProgramChain(1) : Exit();
            case DvdLinkKind.CallDiscMenuProgramChain:
                SaveResumePoint(link.Second, null);
                goto case DvdLinkKind.JumpDiscMenuProgramChain;
            case DvdLinkKind.JumpDiscMenuProgramChain:
                _domain = DvdDomain.DiscMenu;
                return PlayOther(link.Target);
            default:
                return Exit();
        }
    }

    private DvdLink? Exit()
    {
        _domain = DvdDomain.Stopped;
        return null;
    }

    private DvdLink? PlayTitle(int titleNumber)
    {
        if (titleNumber < 1 || titleNumber > _disc.Titles.Count)
        {
            return Exit();
        }

        var entry = _disc.Titles[titleNumber - 1];
        _titleSetNumber = entry.TitleSetNumber;
        return SetPart(entry.TitleSetTitle, 1) ? PlayProgramChain(_program) : Exit();
    }

    private DvdLink? PlayOther(int programChain)
        => SetProgramChain(programChain) ? PlayProgramChain(1) : Exit();

    private DvdLink? PlayProgramChain(int program)
    {
        // Set before the commands run, since they may leave for a menu that resumes here.
        _program = program;
        _cell = 0;
        return _registers.Run(_programChain!.PreCommands) ?? PlayProgram();
    }

    private DvdLink? PlayProgram()
    {
        if (_programChain is null || _program < 1 || _program > _programChain.Programs.Count)
        {
            return PlayProgramChainEnd();
        }

        _cell = _programChain.Programs[_program - 1];
        return PlayCell();
    }

    private DvdLink? PlayCell()
    {
        if (_programChain is null || _cell < 1 || _cell > _programChain.Cells.Count)
        {
            return PlayProgramChainEnd();
        }

        UpdateProgram();
        if (_domain == DvdDomain.Title)
        {
            return null;
        }

        // Stop where the viewer has something to press, or where the disc waits. A menu that keeps coming
        // back to the same video without buttons is waiting too.
        var cell = _programChain.Cells[_cell - 1];
        return cell.StillTime == byte.MaxValue || !_skipped.Add(cell) || _hasButtons(GetVobSector(), cell)
            ? null
            : PlayCellEnd();
    }

    private DvdLink? PlayCellEnd()
    {
        var cells = _programChain!.Cells;
        var command = cells[_cell - 1].CommandNumber;
        if (command > 0
            && command <= _programChain.CellCommands.Count
            && _registers.Run([_programChain.CellCommands[command - 1]]) is { } link)
        {
            return link;
        }

        do
        {
            _cell++;
        }
        while (_cell <= cells.Count && cells[_cell - 1].IsOtherAngle);

        return PlayCell();
    }

    private DvdLink? PlayProgramChainEnd()
    {
        if (_programChain is null)
        {
            return Exit();
        }

        // Program chains without cells can lead to each other, so this counts as a jump.
        return _registers.Run(_programChain.PostCommands) ?? new DvdLink(DvdLinkKind.ProgramChain, _programChain.NextProgramChain);
    }

    private DvdLink? Resume(int button)
    {
        if (_resume is not { } resume)
        {
            return Exit();
        }

        _domain = DvdDomain.Title;
        _titleSetNumber = resume.TitleSetNumber;
        if (!SetProgramChain(resume.ProgramChain))
        {
            return Exit();
        }

        for (var i = 0; i < resume.Registers.Count; i++)
        {
            _registers.SetSystem(DvdRegisters.TitleNumber + i, resume.Registers[i]);
        }

        if (button != 0)
        {
            _registers.Button = button;
        }

        if (resume.Cell == 0)
        {
            _program = 1;
            return PlayProgram();
        }

        _cell = resume.Cell;
        _resumePosition = resume.Position;
        return PlayCell();
    }

    private void SaveResumePoint(int cell, TimeSpan? position)
        => _resume = new ResumePoint(
            _titleSetNumber,
            _programChainNumber,
            cell == 0 ? _cell : cell,
            position,
            Enumerable.Range(DvdRegisters.TitleNumber, 5).Select(_registers.GetSystem).ToArray());

    private bool SetProgramChain(int number)
    {
        var chain = _domain switch
        {
            DvdDomain.Title => TitleSet?.ProgramChains.ElementAtOrDefault(number - 1),
            _ => GetMenus()?.Entries.ElementAtOrDefault(number - 1)?.ProgramChain
        };

        if (chain is null)
        {
            return false;
        }

        _programChain = chain;
        _programChainNumber = number;
        _program = 1;
        if (_domain == DvdDomain.Title)
        {
            _registers.SetSystem(DvdRegisters.TitleProgramChain, number);
        }

        return true;
    }

    private bool SetMenu(int menuType)
    {
        var entries = GetMenus()?.Entries;
        for (var i = 0; i < entries?.Count; i++)
        {
            if (entries[i].IsEntry && entries[i].MenuType == menuType)
            {
                return SetProgramChain(i + 1);
            }
        }

        return false;
    }

    // The menus in the player's language, or in the disc's first one.
    private DvdMenuLanguageUnit? GetMenus()
    {
        var units = _domain switch
        {
            DvdDomain.DiscMenu => _disc.Menus,
            DvdDomain.TitleSetMenu => TitleSet?.Menus,
            _ => null
        };

        var language = DvdIfo.LanguageCode(_registers.GetSystem(DvdRegisters.MenuLanguage));
        return units?.FirstOrDefault(u => string.Equals(u.Language, language, StringComparison.Ordinal)) ?? units?.ElementAtOrDefault(0);
    }

    private IReadOnlyList<DvdPartOfTitle>? GetParts()
        => TitleSet?.Titles.ElementAtOrDefault(_registers.GetSystem(DvdRegisters.TitleSetTitle) - 1);

    private bool SetPart(int titleSetTitle, int part)
    {
        if (TitleSet?.Titles.ElementAtOrDefault(titleSetTitle - 1)?.ElementAtOrDefault(part - 1) is not { } target)
        {
            return false;
        }

        _domain = DvdDomain.Title;
        if (!SetProgramChain(target.ProgramChain))
        {
            return false;
        }

        _program = target.Program;
        _registers.SetSystem(DvdRegisters.TitleSetTitle, titleSetTitle);
        _registers.SetSystem(DvdRegisters.TitleNumber, GetTitleNumber(titleSetTitle));
        _registers.SetSystem(DvdRegisters.PartOfTitle, part);
        return true;
    }

    private int GetTitleNumber(int titleSetTitle)
        => _disc.Titles.FirstOrDefault(t => t.TitleSetNumber == _titleSetNumber && t.TitleSetTitle == titleSetTitle)?.TitleNumber ?? 1;

    // Works out the program, and in a title the chapter, that the current cell belongs to.
    private void UpdateProgram()
    {
        if (_programChain is null)
        {
            return;
        }

        var program = 0;
        while (program < _programChain.Programs.Count && _programChain.Programs[program] <= _cell)
        {
            program++;
        }

        _program = Math.Max(program, 1);
        if (_domain != DvdDomain.Title || GetParts() is not { } parts)
        {
            return;
        }

        for (var i = parts.Count - 1; i >= 0; i--)
        {
            if (parts[i].ProgramChain == _programChainNumber && parts[i].Program <= _program)
            {
                _registers.SetSystem(DvdRegisters.PartOfTitle, i + 1);
                return;
            }
        }
    }

    private sealed record ResumePoint(int TitleSetNumber, int ProgramChain, int Cell, TimeSpan? Position, IReadOnlyList<int> Registers);

    // A menu whose button the viewer has pressed, as it was then.
    private sealed record MenuPoint(DvdStop Stop, int TitleSetNumber, int Program, DvdRegisters Registers);
}
