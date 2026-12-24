using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MediaBrowser.MediaEncoding.Dvd;

/// <summary>
/// One 8-byte instruction of the DVD-Video virtual machine, as used by menus, buttons and program chains.
/// </summary>
/// <param name="Value">The instruction, first byte in the most significant bits.</param>
/// <remarks>
/// The meaning of the instructions, and the numbering of their bits, follow the decoder of libdvdnav by Martin Norbäck,
/// Håkan Hjort and the dvdnav project (GPL-2.0-or-later, https://code.videolan.org/videolan/libdvdnav). Bit 63 is the most
/// significant bit of the first byte.
/// </remarks>
internal readonly record struct DvdCommand(ulong Value)
{
    private static readonly string[] _linkNames =
    {
        "NoLink", "LinkTopC", "LinkNextC", "LinkPrevC", "Link4", "LinkTopPG", "LinkNextPG", "LinkPrevPG",
        "Link8", "LinkTopPGC", "LinkNextPGC", "LinkPrevPGC", "LinkGoUpPGC", "LinkTailPGC", "Link14", "Link15", "RSM"
    };

    private static readonly string[] _compareNames = { "?", "&", "==", "!=", ">=", ">", "<=", "<" };

    private static readonly string[] _setNames = { "nop", "=", "<->", "+=", "-=", "*=", "/=", "%=", "rnd", "&=", "|=", "^=" };

    /// <summary>
    /// Reads a field.
    /// </summary>
    /// <param name="start">The field's most significant bit.</param>
    /// <param name="count">The field's width in bits.</param>
    /// <returns>The field's value.</returns>
    public int Bits(int start, int count)
        => (int)((Value >> (start - count + 1)) & ((1UL << count) - 1));

    public override string ToString()
    {
        var text = new StringBuilder();
        switch (Bits(63, 3))
        {
            case 0:
                AppendIf1(text);
                text.Append(Bits(51, 4) switch
                {
                    0 => "NOP",
                    1 => "Goto " + Bits(7, 8).ToString(CultureInfo.InvariantCulture),
                    2 => "Break",
                    3 => string.Create(CultureInfo.InvariantCulture, $"SetTmpPML {Bits(11, 4)}, Goto {Bits(7, 8)}"),
                    _ => "?special"
                });
                break;
            case 1:
                if (Bits(60, 1) == 1)
                {
                    AppendIf2(text);
                    AppendJump(text);
                }
                else
                {
                    AppendIf1(text);
                    AppendLink(text, false);
                }

                break;
            case 2:
                AppendIf2(text);
                AppendSystemSet(text);
                AppendLink(text, true);
                break;
            case 3:
                AppendIf3(text);
                AppendSet(text, Bits(35, 4), RegisterOrData(Bits(60, 1) == 1, 31));
                AppendLink(text, true);
                break;
            case 4:
                AppendSet(text, Bits(51, 4), RegisterOrData(Bits(60, 1) == 1, 47));
                text.Append(", ");
                AppendIf4(text);
                AppendLinkSub(text);
                break;
            case 5:
            case 6:
                AppendIf5(text);
                text.Append("{ ");
                AppendSet(text, Bits(51, 4), Bits(60, 1) == 1 ? RegisterOrData(true, 47) : Register(Bits(47, 8)));
                text.Append(Bits(63, 3) == 5 ? ", " : " } ");
                AppendLinkSub(text);
                if (Bits(63, 3) == 5)
                {
                    text.Append(" }");
                }

                break;
            default:
                text.Append("?unknown");
                break;
        }

        text.Append(CultureInfo.InvariantCulture, $" [{Value:X16}]");
        return text.ToString();
    }

    private static string Register(int register)
        => (register & 0x80) != 0
            ? "SPRM" + (register & 0x1F).ToString(CultureInfo.InvariantCulture)
            : "g" + (register & 0x0F).ToString(CultureInfo.InvariantCulture);

    private static string Compare(int op) => _compareNames[op & 7];

    private string RegisterOrData(bool immediate, int start)
        => immediate
            ? string.Create(CultureInfo.InvariantCulture, $"{Bits(start, 16)}")
            : Register(Bits(start - 8, 8));

    private void AppendIf1(StringBuilder text)
    {
        var op = Bits(54, 3);
        if (op != 0)
        {
            text.Append("if (").Append(Register(Bits(39, 8))).Append(' ').Append(Compare(op)).Append(' ')
                .Append(RegisterOrData(Bits(55, 1) == 1, 31)).Append(") ");
        }
    }

    private void AppendIf2(StringBuilder text)
    {
        var op = Bits(54, 3);
        if (op != 0)
        {
            text.Append("if (").Append(Register(Bits(15, 8))).Append(' ').Append(Compare(op)).Append(' ')
                .Append(Register(Bits(7, 8))).Append(") ");
        }
    }

    private void AppendIf3(StringBuilder text)
    {
        var op = Bits(54, 3);
        if (op != 0)
        {
            text.Append("if (").Append(Register(Bits(47, 8))).Append(' ').Append(Compare(op)).Append(' ')
                .Append(RegisterOrData(Bits(55, 1) == 1, 15)).Append(") ");
        }
    }

    private void AppendIf4(StringBuilder text)
    {
        var op = Bits(54, 3);
        if (op != 0)
        {
            text.Append("if (").Append(Register(Bits(51, 4))).Append(' ').Append(Compare(op)).Append(' ')
                .Append(RegisterOrData(Bits(55, 1) == 1, 31)).Append(") ");
        }
    }

    private void AppendIf5(StringBuilder text)
    {
        var op = Bits(54, 3);
        if (op == 0)
        {
            return;
        }

        text.Append("if (");
        if (Bits(60, 1) == 1)
        {
            text.Append(Register(Bits(31, 8))).Append(' ').Append(Compare(op)).Append(' ').Append(Register(Bits(23, 8)));
        }
        else
        {
            text.Append(Register(Bits(39, 8))).Append(' ').Append(Compare(op)).Append(' ')
                .Append(RegisterOrData(Bits(55, 1) == 1, 31));
        }

        text.Append(") ");
    }

    private void AppendSet(StringBuilder text, int register, string value)
    {
        var op = Bits(59, 4);
        text.Append(CultureInfo.InvariantCulture, $"g{register} {(op < _setNames.Length ? _setNames[op] : "?set")} {value}");
    }

    private void AppendLink(StringBuilder text, bool optional)
    {
        var op = Bits(51, 4);
        if (optional && op != 0)
        {
            text.Append(", ");
        }

        switch (op)
        {
            case 0:
                if (!optional)
                {
                    text.Append("NOP");
                }

                break;
            case 1:
                AppendLinkSub(text);
                break;
            case 4:
                text.Append(CultureInfo.InvariantCulture, $"LinkPGCN {Bits(14, 15)}");
                break;
            case 5:
                text.Append(CultureInfo.InvariantCulture, $"LinkPTTN {Bits(9, 10)}{ButtonSuffix()}");
                break;
            case 6:
                text.Append(CultureInfo.InvariantCulture, $"LinkPGN {Bits(6, 7)}{ButtonSuffix()}");
                break;
            case 7:
                text.Append(CultureInfo.InvariantCulture, $"LinkCN {Bits(7, 8)}{ButtonSuffix()}");
                break;
            default:
                text.Append("?link");
                break;
        }
    }

    private void AppendLinkSub(StringBuilder text)
    {
        var link = Bits(7, 8) & 0x1F;
        text.Append(link < _linkNames.Length ? _linkNames[link] : "?linksub").Append(ButtonSuffix());
    }

    private string ButtonSuffix()
    {
        var button = Bits(15, 6);
        return button == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" (button {button})");
    }

    private void AppendJump(StringBuilder text)
    {
        switch (Bits(51, 4))
        {
            case 1:
                text.Append("Exit");
                break;
            case 2:
                text.Append(CultureInfo.InvariantCulture, $"JumpTT {Bits(22, 7)}");
                break;
            case 3:
                text.Append(CultureInfo.InvariantCulture, $"JumpVTS_TT {Bits(22, 7)}");
                break;
            case 5:
                text.Append(CultureInfo.InvariantCulture, $"JumpVTS_PTT {Bits(22, 7)}:{Bits(41, 10)}");
                break;
            case 6:
                text.Append(Bits(23, 2) switch
                {
                    0 => "JumpSS FP",
                    1 => string.Create(CultureInfo.InvariantCulture, $"JumpSS VMGM menu {Bits(19, 4)}"),
                    2 => string.Create(CultureInfo.InvariantCulture, $"JumpSS VTSM vts {Bits(31, 8)} title {Bits(39, 8)} menu {Bits(19, 4)}"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"JumpSS VMGM pgc {Bits(46, 15)}")
                });
                break;
            case 8:
                text.Append(Bits(23, 2) switch
                {
                    0 => string.Create(CultureInfo.InvariantCulture, $"CallSS FP rsm {Bits(31, 8)}"),
                    1 => string.Create(CultureInfo.InvariantCulture, $"CallSS VMGM menu {Bits(19, 4)} rsm {Bits(31, 8)}"),
                    2 => string.Create(CultureInfo.InvariantCulture, $"CallSS VTSM menu {Bits(19, 4)} rsm {Bits(31, 8)}"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"CallSS VMGM pgc {Bits(46, 15)} rsm {Bits(31, 8)}")
                });
                break;
            default:
                text.Append("?jump");
                break;
        }
    }

    private void AppendSystemSet(StringBuilder text)
    {
        switch (Bits(59, 4))
        {
            case 1:
                var parts = new List<string>();
                for (var i = 1; i <= 3; i++)
                {
                    var flag = 47 - (i * 8);
                    if (Bits(flag, 1) == 1)
                    {
                        var value = Bits(60, 1) == 1
                            ? Bits(flag - 1, 7).ToString(CultureInfo.InvariantCulture)
                            : "g" + Bits(flag - 4, 4).ToString(CultureInfo.InvariantCulture);
                        parts.Add(string.Create(CultureInfo.InvariantCulture, $"SPRM{i} = {value}"));
                    }
                }

                text.Append(string.Join(' ', parts));
                break;
            case 2:
                text.Append(CultureInfo.InvariantCulture, $"SetNVTMR {RegisterOrData(Bits(60, 1) == 1, 47)} pgc {Bits(30, 15)}");
                break;
            case 3:
                text.Append(CultureInfo.InvariantCulture, $"SetGPRMMD {(Bits(23, 1) == 1 ? "counter" : "register")} g{Bits(19, 4)} = {RegisterOrData(Bits(60, 1) == 1, 47)}");
                break;
            case 6:
                text.Append(CultureInfo.InvariantCulture, $"SetHL_BTNN {(Bits(60, 1) == 1 ? (Bits(31, 16) >> 10).ToString(CultureInfo.InvariantCulture) : Register(Bits(23, 8)))}");
                break;
            default:
                text.Append("?system");
                break;
        }
    }
}
