using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.MediaEncoding.DiscMenu;
using MediaBrowser.MediaEncoding.Dvd;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Dvd
{
    public class DvdVirtualMachineTests
    {
        // Commands as they appear on real discs.
        private const ulong JumpRootMenu = 0x3006000101830000; // JumpSS VTSM, title set 1, root menu
        private const ulong JumpTitle1 = 0x3002000000010000;
        private const ulong JumpTitle2 = 0x3002000000020000;
        private const ulong CallRootMenu = 0x3008000000830000; // CallSS VTSM, root menu
        private const ulong Tail = 0x200100000000000D; // LinkTailPGC
        private const ulong Resume = 0x2001000000000010; // RSM
        private const ulong Exit = 0x3001000000000000;

        private static readonly DvdCell _still = new(0x02, 255, 0, TimeSpan.FromSeconds(0.5), 0, 9);
        private static readonly DvdCell _video = new(0x02, 0, 0, TimeSpan.FromSeconds(60), 0, 9);

        private static DvdCommand[] Commands(params ulong[] values) => values.Select(v => new DvdCommand(v)).ToArray();

        private static ulong LinkProgramChain(int number) => 0x2004000000000000UL | (uint)number;

        private static ulong SetRegister(int register, int value) => 0x7100000000000000UL | ((ulong)register << 32) | ((ulong)value << 16);

        private static DvdProgramChain Chain(DvdCell[] cells, DvdCommand[]? pre = null, DvdCommand[]? post = null, int next = 0) => new()
        {
            Programs = Enumerable.Range(1, cells.Length).ToArray(),
            Cells = cells,
            PreCommands = pre ?? [],
            PostCommands = post ?? [],
            CellCommands = [],
            AudioControl = new int[8],
            SubpictureControl = new long[32],
            Palette = new uint[16],
            NextProgramChain = next
        };

        private static DvdVirtualMachine Player(DvdCommand[] firstPlay, DvdProgramChain[] menus, params DvdProgramChain[] titles)
            => Player(firstPlay, menus, titles, []);

        private static DvdVirtualMachine Player(DvdCommand[] firstPlay, DvdProgramChain[] menus, DvdProgramChain[] titles, DvdProgramChain[] withoutChapters, int forbiddenRegions = 0)
        {
            var disc = new DvdDisc
            {
                FirstPlay = Chain([], firstPlay),
                ForbiddenRegions = forbiddenRegions,
                MenuVobSector = 100,
                MenuIsWide = false,
                MenuHeight = 480,
                Menus = [],
                Titles = titles.Select((_, i) => new DvdTitleEntry(i + 1, 1, i + 1, 0)).ToArray(),
                TitleSets = new Dictionary<int, DvdTitleSet>
                {
                    [1] = new DvdTitleSet
                    {
                        Number = 1,
                        MenuVobSector = 200,
                        TitleVobSector = 300,
                        MenuIsWide = false,
                        MenuHeight = 480,
                        IsWide = false,
                        Height = 480,
                        Audio = [],
                        Subpictures = [],
                        Menus = [new DvdMenuLanguageUnit("en", menus.Select((m, i) => new DvdMenuEntry(i == 0, i == 0 ? 3 : 0, m)).ToArray())],
                        Titles = titles
                            .Select((t, i) => (IReadOnlyList<DvdPartOfTitle>)t.Programs.Select((_, p) => new DvdPartOfTitle(i + 1, p + 1)).ToArray())
                            .ToArray(),
                        ProgramChains = [.. titles, .. withoutChapters]
                    }
                }
            };

            // Only menu stills have buttons in these discs.
            return new DvdVirtualMachine(disc, (_, cell) => cell == _still, new DiscPlayerSettings());
        }

        [Fact]
        public void Start_FollowsFirstPlayToMenu()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still])], Chain([_video]));

            var stop = player.Start();

            Assert.Equal(DvdDomain.TitleSetMenu, stop.Domain);
            Assert.Equal((1, 1, 1), (stop.TitleSetNumber, stop.ProgramChainNumber, stop.CellNumber));
            Assert.Equal(200, stop.VobSector);
        }

        [Fact]
        public void Start_MenuVideoWithoutButtons_IsSkipped()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_video, _still])], Chain([_video]));

            Assert.Equal(2, player.Start().CellNumber);
        }

        [Fact]
        public void Start_LoopingMenuVideoWithoutButtons_StopsThere()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_video], post: Commands(LinkProgramChain(1)))], Chain([_video]));

            Assert.Equal(DvdDomain.TitleSetMenu, player.Start().Domain);
        }

        [Fact]
        public void Start_CommandOnlyChoosesButton_GoesOnToMenu()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still], Commands(0x2001000000000800))], Chain([_video])); // LinkNoLink, button 2

            Assert.Equal(_still, player.Start().Cell);
            Assert.Equal(2, player.Button);
        }

        [Fact]
        public void Start_ProgramChainWithoutCellsLeadsToItself_Stops()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([], next: 1)], Chain([_video]));

            Assert.Equal(DvdDomain.Stopped, player.Start().Domain);
        }

        [Fact]
        public void Start_Again_ForgetsWhatTheDiscSet()
        {
            var player = Player(
                Commands(
                    0x7300000000010000, // g0 += 1
                    0x00B1000000020004, // if (g0 != 2) goto 4
                    JumpTitle2,
                    JumpTitle1),
                [],
                Chain([_video]),
                Chain([_video]));

            Assert.Equal(1, player.Start().TitleNumber);
            Assert.Equal(1, player.Start().TitleNumber);
        }

        [Theory]
        [InlineData(0b000000, 1)] // For all regions
        [InlineData(0b111110, 1)]
        [InlineData(0b000001, 2)]
        [InlineData(0b111111, 1)]
        public void Start_DiscOnlyForOtherRegion_PlaysInThatOne(int forbiddenRegions, int expected)
        {
            // The player is for region 1. The disc looks at that: g0 = regions, if (g0 != 1) goto 4
            var player = Player(Commands(0x6100000000940000, 0x00B1000000010004, JumpTitle1, JumpTitle2), [], [Chain([_video]), Chain([_video])], [], forbiddenRegions);

            Assert.Equal(expected, player.Start().TitleNumber);
        }

        [Fact]
        public void Start_EndlessJumps_Stops()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([], Commands(LinkProgramChain(1)))], Chain([_video]));

            Assert.Equal(DvdDomain.Stopped, player.Start().Domain);
        }

        [Fact]
        public void Activate_PostCommandsChooseByButton()
        {
            // Discs often give every button the same command, and look at which one was pressed afterwards.
            var menu = Chain(
                [_still],
                post: Commands(
                    0x6100000000880000, // g0 = highlighted button
                    0x7600000004000000, // g0 /= 1024
                    0x00B1000000010005, // if (g0 != 1) goto 5
                    JumpTitle1,
                    JumpTitle2));
            var player = Player(Commands(JumpRootMenu), [menu], Chain([_video]), Chain([_video]));

            player.Start();
            Assert.Equal(2, player.Activate(2, new DvdCommand(Tail)).TitleNumber);

            player.Start();
            Assert.Equal(1, player.Activate(1, new DvdCommand(Tail)).TitleNumber);
        }

        [Fact]
        public void Activate_CommandOnlySetsRegister_StaysAtMenu()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still])], Chain([_video]));
            var menu = player.Start();

            Assert.Same(menu, player.Activate(1, new DvdCommand(SetRegister(3, 7))));
        }

        [Theory]
        [InlineData(0x5100008200000000, 2, null)] // SetSTN audio 2
        [InlineData(0x51000000C1000000, null, 1)] // SetSTN subpicture 1, shown
        [InlineData(0x5100008081000000, 0, -1)] // SetSTN audio 0, subpicture 1, hidden
        [InlineData(0x51000000BE000000, null, -1)] // SetSTN no subpicture
        [InlineData(0x5100000000810000, null, null)] // SetSTN angle 1
        public void Activate_LanguageButton_RemembersTracks(ulong command, int? audioTrack, int? subtitleTrack)
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still])], Chain([_video]));
            player.Start();
            player.Activate(1, new DvdCommand(command));

            player.Activate(2, new DvdCommand(JumpTitle1));

            Assert.Equal(DvdDomain.Title, player.Current.Domain);
            Assert.Equal((audioTrack, subtitleTrack), (player.AudioTrack, player.SubtitleTrack));
        }

        [Fact]
        public void Activate_ChapterButton_StartsTitleThere()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still])], Chain([_video, _video, _video]));
            player.Start();

            var stop = player.Activate(1, new DvdCommand(0x3005000300010000)); // JumpVTS_PTT 1:3

            Assert.Equal(DvdDomain.Title, stop.Domain);
            Assert.Equal((1, 3), (stop.TitleNumber, stop.CellNumber));
        }

        [Fact]
        public void EndTitle_RunsPostCommands()
        {
            var player = Player(Commands(JumpTitle1), [Chain([_still])], Chain([_video, _video], post: Commands(CallRootMenu)));

            Assert.Equal(DvdDomain.Title, player.Start().Domain);
            Assert.Equal(DvdDomain.TitleSetMenu, player.EndTitle().Domain);
        }

        [Fact]
        public void EndTitle_NothingNext_Stops()
        {
            var player = Player(Commands(JumpTitle1), [Chain([_still])], Chain([_video]));
            player.Start();

            Assert.Equal(DvdDomain.Stopped, player.EndTitle().Domain);
        }

        [Fact]
        public void EndTitle_ProgramChainWithoutChapters_IsPlayedAndLeft()
        {
            var player = Player(
                Commands(JumpTitle1),
                [Chain([_still])],
                [Chain([_video], next: 2)],
                [Chain([_video], post: Commands(CallRootMenu))]);
            player.Start();

            var stop = player.EndTitle();

            Assert.Equal((DvdDomain.Title, 1, 2), (stop.Domain, stop.TitleNumber, stop.ProgramChainNumber));
            Assert.Equal(DvdDomain.TitleSetMenu, player.EndTitle().Domain);
        }

        [Fact]
        public void CallMenu_ThenResume_ReturnsToPosition()
        {
            var player = Player(Commands(JumpTitle1), [Chain([_still])], Chain([_video, _video, _video]));
            player.Start();

            Assert.Equal(DvdDomain.TitleSetMenu, player.CallMenu(1, 2, TimeSpan.FromSeconds(75)).Domain);
            var stop = player.Activate(1, new DvdCommand(Resume));

            Assert.Equal(DvdDomain.Title, stop.Domain);
            Assert.Equal((1, 2), (stop.TitleNumber, stop.CellNumber));
            Assert.Equal(TimeSpan.FromSeconds(75), stop.ResumePosition);
        }

        [Theory]
        [InlineData(Resume)]
        [InlineData(JumpTitle2)]
        [InlineData(Exit)]
        public void CallMenu_DiscGoesElsewhere_ReturnsToLastMenu(ulong command)
        {
            // Discs can note that a logo plays, and only go on when they are asked for their menu.
            var root = Chain([], Commands(0x20A4000100000002, command)); // if (g1 == 0) LinkPGCN 2
            var menu = Chain([_still], post: Commands(SetRegister(1, 1), JumpTitle1));
            var player = Player(Commands(JumpRootMenu), [root, menu], Chain([_video]), Chain([_video]));
            var stop = player.Start();
            Assert.Equal((DvdDomain.TitleSetMenu, 2), (stop.Domain, stop.ProgramChainNumber));
            Assert.Equal((DvdDomain.Title, 1), (player.Activate(3, new DvdCommand(Tail)).Domain, player.Current.TitleNumber));

            Assert.Same(stop, player.CallMenu(1, 1, TimeSpan.FromSeconds(5)));

            // The disc has forgotten what the button did.
            Assert.Equal(3, player.Button);
            Assert.Equal(DvdDomain.TitleSetMenu, player.Activate(1, new DvdCommand(LinkProgramChain(1))).Domain);
            Assert.Equal((DvdDomain.Title, 1), (player.Activate(3, new DvdCommand(Tail)).Domain, player.Current.TitleNumber));
        }

        [Fact]
        public void CallMenu_MenuOnlyLeadsToTitle_GoesOnToIt()
        {
            // The disc went through the same black picture on its way to the title before.
            var player = Player(Commands(JumpRootMenu), [Chain([_video], post: Commands(JumpTitle1))], Chain([_video]));
            Assert.Equal(DvdDomain.Title, player.Start().Domain);

            Assert.Equal(DvdDomain.Title, player.CallMenu(1, 1, TimeSpan.Zero).Domain);
        }

        [Fact]
        public void CallMenu_NoMenus_KeepsPlaying()
        {
            var player = Player(Commands(JumpTitle1), [], Chain([_video]));
            var title = player.Start();

            Assert.Same(title, player.CallMenu(1, 1, TimeSpan.Zero));
            Assert.Equal(DvdDomain.Stopped, player.EndTitle().Domain);
        }

        [Fact]
        public void Activate_Exit_Stops()
        {
            var player = Player(Commands(JumpRootMenu), [Chain([_still])], Chain([_video]));
            player.Start();

            Assert.Equal(DvdDomain.Stopped, player.Activate(1, new DvdCommand(Exit)).Domain);
        }

        [Theory]
        [InlineData(0x7300000000050000, 10, 15)] // +=
        [InlineData(0x73000000FFFF0000, 10, 65535)] // += stops at the largest value
        [InlineData(0x7400000000050000, 10, 5)] // -=
        [InlineData(0x74000000000B0000, 10, 0)] // -= stops at zero
        [InlineData(0x7500000000050000, 10, 50)] // *=
        [InlineData(0x7600000000030000, 10, 3)] // /=
        [InlineData(0x7600000000000000, 10, 65535)] // /= 0
        [InlineData(0x7700000000030000, 10, 1)] // %=
        [InlineData(0x7900000000060000, 10, 2)] // &=
        [InlineData(0x7A00000000050000, 10, 15)] // |=
        [InlineData(0x7B00000000060000, 10, 12)] // ^=
        public void Registers_Arithmetic(ulong command, int before, int after)
        {
            var registers = new DvdRegisters(new DiscPlayerSettings());

            Assert.Null(registers.Run(Commands(SetRegister(0, before), command)));
            Assert.Equal(after, registers.GetGeneral(0));
        }

        [Theory]
        [InlineData(0x71A081040007000F, 7)] // if (SPRM1 == 15) g4 = 7
        [InlineData(0x71A0810400070001, 0)] // if (SPRM1 == 1) g4 = 7
        [InlineData(0x71A0020400070002, 7)] // if (g2 == 2) g4 = 7
        public void Registers_CompareAndSet_ComparesAnyRegister(ulong command, int expected)
        {
            var registers = new DvdRegisters(new DiscPlayerSettings());

            registers.Run(Commands(SetRegister(2, 2), command));

            Assert.Equal(expected, registers.GetGeneral(4));
        }

        [Theory]
        [InlineData(0xA1A2030100070000)] // if (g1 == 7) { g2 = g3 }
        [InlineData(0xC1A2030100070000)] // The same, and links in any case
        public void Registers_CompareThenCopy_CopiesOtherRegister(ulong command)
        {
            var registers = new DvdRegisters(new DiscPlayerSettings());

            registers.Run(Commands(SetRegister(1, 7), SetRegister(3, 99), command));

            Assert.Equal(99, registers.GetGeneral(2));
        }

        [Theory]
        [InlineData(0, ('d' << 8) | 'e')] // Menu language
        [InlineData(12, ('C' << 8) | 'H')] // Country
        [InlineData(16, ('f' << 8) | 'r')] // Language of the sound
        [InlineData(18, ('i' << 8) | 't')] // Language of the subtitles
        [InlineData(20, 0b10)] // Region 2
        public void Registers_PlayerSettings_CanBeRead(int register, int expected)
        {
            var registers = new DvdRegisters(new DiscPlayerSettings
            {
                MenuLanguage = new DiscLanguage("de", "deu"),
                AudioLanguage = new DiscLanguage("fr", "fra"),
                SubtitleLanguage = new DiscLanguage("it", "ita"),
                Country = "CH",
                DvdRegion = 2
            });

            registers.Run(Commands(0x6100000000800000UL | ((ulong)register << 16))); // g0 = the register

            Assert.Equal(expected, registers.GetGeneral(0));
        }

        [Fact]
        public void Registers_EndlessLoop_Ends()
            => Assert.Null(new DvdRegisters(new DiscPlayerSettings()).Run(Commands(0x0001000000000001))); // Goto 1

        [Theory]
        [InlineData(0x3006000101830000, "JumpSS VTSM vts 1 title 1 menu 3")]
        [InlineData(0x20A4000000050013, "if (g0 == 5) LinkPGCN 19")]
        [InlineData(0x00C1000002010015, "if (g0 >= 513) Goto 21")]
        [InlineData(0x3022000000010004, "if (g0 == g4) JumpTT 1")]
        [InlineData(0x71A081040007000F, "if (SPRM1 == 15) g4 = 7")]
        [InlineData(0x4600000000000000, "SetHL_BTNN g0")]
        [InlineData(0x200100000000000D, "LinkTailPGC")]
        [InlineData(0xA1A203010007000D, "if (g1 == 7) { g2 = g3, LinkTailPGC }")]
        public void Command_ToString_ReadsLikeOtherTools(ulong command, string text)
            => Assert.StartsWith(text + " [", new DvdCommand(command).ToString(), StringComparison.Ordinal);
    }
}
