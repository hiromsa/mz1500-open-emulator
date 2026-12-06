using System.Text;

namespace Mz1500.Core.Debugger;

/// <summary>One decoded Z80 instruction line produced by <see cref="Z80Disassembler"/>.</summary>
public sealed record DisassemblyLine(
    ushort Address,
    int Length,
    string BytesHex,
    string Mnemonic,
    string Operands,
    ushort? BranchTarget,
    bool IsCallOrBlockRepeat)
{
    public string FullInstruction => string.IsNullOrEmpty(Operands) ? Mnemonic : $"{Mnemonic} {Operands}";
}

/// <summary>
/// Full Z80 instruction disassembler supporting base, CB, ED, DD (IX), FD (IY),
/// and DDCB / FDCB indexed bit instructions without mutating machine state.
/// </summary>
public static class Z80Disassembler
{
    private static readonly string[] Reg8 = ["B", "C", "D", "E", "H", "L", "(HL)", "A"];
    private static readonly string[] Reg16 = ["BC", "DE", "HL", "SP"];
    private static readonly string[] Reg16Stack = ["BC", "DE", "HL", "AF"];
    private static readonly string[] Cond = ["NZ", "Z", "NC", "C", "PO", "PE", "P", "M"];
    private static readonly string[] AluOp = ["ADD A,", "ADC A,", "SUB", "SBC A,", "AND", "XOR", "OR", "CP"];
    private static readonly string[] RotOp = ["RLC", "RRC", "RL", "RR", "SLA", "SRA", "SLL", "SRL"];

    public static DisassemblyLine DisassembleAt(Func<int, byte> readByte, ushort address)
    {
        var idxReg = (string?)null;
        var offset = 0;

        byte ReadAt(int rel) => readByte((address + rel) & 0xFFFF);

        var op = ReadAt(offset++);
        if (op is 0xDD or 0xFD)
        {
            var next = ReadAt(offset);
            if (next is not (0xDD or 0xFD or 0xED))
            {
                idxReg = op == 0xDD ? "IX" : "IY";
                op = ReadAt(offset++);
            }
            else
            {
                return BuildLine(readByte, address, 1, "NOP*", "", null, false);
            }
        }

        if (op == 0xCB)
        {
            if (idxReg is not null)
            {
                var disp = (sbyte)ReadAt(offset++);
                var cbOp = ReadAt(offset++);
                var (mn, ops) = DecodeIndexedCb(cbOp, idxReg, disp);
                return BuildLine(readByte, address, offset, mn, ops, null, false);
            }

            var cb = ReadAt(offset++);
            var (cbMn, cbOps) = DecodeCb(cb);
            return BuildLine(readByte, address, offset, cbMn, cbOps, null, false);
        }

        if (op == 0xED)
        {
            var ed = ReadAt(offset++);
            var (edMn, edOps, target, isBlock, extraLen) = DecodeEd(ed, address, () => ReadAt(offset), () => (ushort)(ReadAt(offset) | (ReadAt(offset + 1) << 8)));
            offset += extraLen;
            return BuildLine(readByte, address, offset, edMn, edOps, target, isBlock);
        }

        string R16(int index) => index == 2 && idxReg is not null ? idxReg : Reg16[index];
        string R16Stack(int index) => index == 2 && idxReg is not null ? idxReg : Reg16Stack[index];

        sbyte? cachedDisp = null;
        string ReadMemHl()
        {
            if (idxReg is null)
            {
                return "(HL)";
            }

            cachedDisp ??= (sbyte)ReadAt(offset++);
            return FormatIndexed(idxReg, cachedDisp.Value);
        }

        string R8(int index, bool allowIxHalf = true)
        {
            if (index == 6)
            {
                return ReadMemHl();
            }

            if (allowIxHalf && idxReg is not null && index is 4 or 5)
            {
                return index == 4 ? $"{idxReg}H" : $"{idxReg}L";
            }

            return Reg8[index];
        }

        byte Imm8() => ReadAt(offset++);
        ushort Imm16()
        {
            var lo = ReadAt(offset++);
            var hi = ReadAt(offset++);
            return (ushort)(lo | (hi << 8));
        }

        ushort RelTarget()
        {
            var rel = (sbyte)Imm8();
            return (ushort)((address + offset + rel) & 0xFFFF);
        }

        var x = op >> 6;
        var y = (op >> 3) & 7;
        var z = op & 7;
        var p = y >> 1;
        var q = y & 1;

        string mnem;
        string operands = "";
        ushort? branch = null;
        var isCall = false;

        switch (x)
        {
            case 0:
                switch (z)
                {
                    case 0:
                        switch (y)
                        {
                            case 0: mnem = "NOP"; break;
                            case 1: mnem = "EX"; operands = "AF,AF'"; break;
                            case 2:
                                branch = RelTarget();
                                mnem = "DJNZ";
                                operands = $"${branch:X4}";
                                break;
                            case 3:
                                branch = RelTarget();
                                mnem = "JR";
                                operands = $"${branch:X4}";
                                break;
                            default:
                                branch = RelTarget();
                                mnem = "JR";
                                operands = $"{Cond[y - 4]},${branch:X4}";
                                break;
                        }
                        break;
                    case 1:
                        if (q == 0)
                        {
                            var val = Imm16();
                            mnem = "LD";
                            operands = $"{R16(p)},${val:X4}";
                        }
                        else
                        {
                            mnem = "ADD";
                            operands = $"{(idxReg ?? "HL")},{R16(p)}";
                        }
                        break;
                    case 2:
                        mnem = "LD";
                        switch (y)
                        {
                            case 0: operands = "(BC),A"; break;
                            case 1: operands = "A,(BC)"; break;
                            case 2: operands = "(DE),A"; break;
                            case 3: operands = "A,(DE)"; break;
                            case 4: operands = $"(${Imm16():X4}),{idxReg ?? "HL"}"; break;
                            case 5: operands = $"{idxReg ?? "HL"},(${Imm16():X4})"; break;
                            case 6: operands = $"(${Imm16():X4}),A"; break;
                            default: operands = $"A,(${Imm16():X4})"; break;
                        }
                        break;
                    case 3:
                        mnem = q == 0 ? "INC" : "DEC";
                        operands = R16(p);
                        break;
                    case 4:
                        mnem = "INC";
                        operands = R8(y);
                        break;
                    case 5:
                        mnem = "DEC";
                        operands = R8(y);
                        break;
                    case 6:
                    {
                        var dst = R8(y);
                        var val = Imm8();
                        mnem = "LD";
                        operands = $"{dst},${val:X2}";
                        break;
                    }
                    default:
                        mnem = y switch
                        {
                            0 => "RLCA",
                            1 => "RRCA",
                            2 => "RLA",
                            3 => "RRA",
                            4 => "DAA",
                            5 => "CPL",
                            6 => "SCF",
                            _ => "CCF",
                        };
                        break;
                }
                break;

            case 1:
                if (y == 6 && z == 6)
                {
                    mnem = "HALT";
                }
                else
                {
                    var allowHalfOnBoth = y != 6 && z != 6;
                    var dst = R8(y, allowHalfOnBoth);
                    var src = R8(z, allowHalfOnBoth);
                    mnem = "LD";
                    operands = $"{dst},{src}";
                }
                break;

            case 2:
                mnem = AluOp[y];
                if (mnem.Contains(' ', StringComparison.Ordinal))
                {
                    var parts = mnem.Split(' ');
                    mnem = parts[0];
                    operands = $"{parts[1]}{R8(z)}";
                }
                else
                {
                    operands = R8(z);
                }
                break;

            default:
                switch (z)
                {
                    case 0:
                        mnem = "RET";
                        operands = Cond[y];
                        break;
                    case 1:
                        if (q == 0)
                        {
                            mnem = "POP";
                            operands = R16Stack(p);
                        }
                        else
                        {
                            switch (p)
                            {
                                case 0: mnem = "RET"; break;
                                case 1: mnem = "EXX"; break;
                                case 2: mnem = "JP"; operands = $"({idxReg ?? "HL"})"; break;
                                default: mnem = "LD"; operands = $"SP,{idxReg ?? "HL"}"; break;
                            }
                        }
                        break;
                    case 2:
                        branch = Imm16();
                        mnem = "JP";
                        operands = $"{Cond[y]},${branch:X4}";
                        break;
                    case 3:
                        switch (y)
                        {
                            case 0:
                                branch = Imm16();
                                mnem = "JP";
                                operands = $"${branch:X4}";
                                break;
                            case 2: mnem = "OUT"; operands = $"(${Imm8():X2}),A"; break;
                            case 3: mnem = "IN"; operands = $"A,(${Imm8():X2})"; break;
                            case 4: mnem = "EX"; operands = $"(SP),{idxReg ?? "HL"}"; break;
                            case 5: mnem = "EX"; operands = "DE,HL"; break;
                            case 6: mnem = "DI"; break;
                            default: mnem = "EI"; break;
                        }
                        break;
                    case 4:
                        branch = Imm16();
                        mnem = "CALL";
                        operands = $"{Cond[y]},${branch:X4}";
                        isCall = true;
                        break;
                    case 5:
                        if (q == 0)
                        {
                            mnem = "PUSH";
                            operands = R16Stack(p);
                        }
                        else
                        {
                            branch = Imm16();
                            mnem = "CALL";
                            operands = $"${branch:X4}";
                            isCall = true;
                        }
                        break;
                    case 6:
                        mnem = AluOp[y];
                        var imm = Imm8();
                        if (mnem.Contains(' ', StringComparison.Ordinal))
                        {
                            var parts = mnem.Split(' ');
                            mnem = parts[0];
                            operands = $"{parts[1]}${imm:X2}";
                        }
                        else
                        {
                            operands = $"${imm:X2}";
                        }
                        break;
                    default:
                        mnem = "RST";
                        operands = $"${y * 8:X2}";
                        branch = (ushort)(y * 8);
                        isCall = true;
                        break;
                }
                break;
        }

        return BuildLine(readByte, address, offset, mnem, operands, branch, isCall);
    }

    public static IReadOnlyList<DisassemblyLine> DisassembleRange(
        Func<int, byte> readByte,
        ushort startAddress,
        int instructionCount)
    {
        var lines = new List<DisassemblyLine>(instructionCount);
        var pc = startAddress;
        for (var i = 0; i < instructionCount; i++)
        {
            var line = DisassembleAt(readByte, pc);
            lines.Add(line);
            pc = (ushort)((pc + line.Length) & 0xFFFF);
        }

        return lines;
    }

    private static (string Mnemonic, string Operands) DecodeCb(byte op)
    {
        var x = op >> 6;
        var y = (op >> 3) & 7;
        var z = op & 7;
        return x switch
        {
            0 => (RotOp[y], Reg8[z]),
            1 => ("BIT", $"{y},{Reg8[z]}"),
            2 => ("RES", $"{y},{Reg8[z]}"),
            _ => ("SET", $"{y},{Reg8[z]}"),
        };
    }

    private static (string Mnemonic, string Operands) DecodeIndexedCb(byte op, string idx, sbyte disp)
    {
        var x = op >> 6;
        var y = (op >> 3) & 7;
        var z = op & 7;
        var mem = FormatIndexed(idx, disp);
        var suffix = z == 6 ? "" : $",{Reg8[z]}";
        return x switch
        {
            0 => (RotOp[y], $"{mem}{suffix}"),
            1 => ("BIT", $"{y},{mem}"),
            2 => ("RES", $"{y},{mem}{suffix}"),
            _ => ("SET", $"{y},{mem}{suffix}"),
        };
    }

    private static (string Mnemonic, string Operands, ushort? BranchTarget, bool IsBlockRepeat, int ExtraBytes) DecodeEd(
        byte op,
        ushort address,
        Func<byte> peek8,
        Func<ushort> peek16)
    {
        var x = op >> 6;
        var y = (op >> 3) & 7;
        var z = op & 7;
        var p = y >> 1;
        var q = y & 1;

        if (x == 1)
        {
            switch (z)
            {
                case 0: return ("IN", y == 6 ? "(C)" : $"{Reg8[y]},(C)", null, false, 0);
                case 1: return ("OUT", y == 6 ? "(C),0" : $"(C),{Reg8[y]}", null, false, 0);
                case 2: return (q == 0 ? "SBC" : "ADC", $"HL,{Reg16[p]}", null, false, 0);
                case 3:
                {
                    var nn = peek16();
                    return ("LD", q == 0 ? $"(${nn:X4}),{Reg16[p]}" : $"{Reg16[p]},(${nn:X4})", null, false, 2);
                }
                case 4: return ("NEG", "", null, false, 0);
                case 5: return (y == 1 ? "RETI" : "RETN", "", null, false, 0);
                case 6:
                    var im = y switch { 0 or 4 => "0", 2 or 6 => "1", 3 or 7 => "2", _ => "0/1" };
                    return ("IM", im, null, false, 0);
                default:
                    return y switch
                    {
                        0 => ("LD", "I,A", null, false, 0),
                        1 => ("LD", "R,A", null, false, 0),
                        2 => ("LD", "A,I", null, false, 0),
                        3 => ("LD", "A,R", null, false, 0),
                        4 => ("RRD", "", null, false, 0),
                        5 => ("RLD", "", null, false, 0),
                        _ => ("NOP", "", null, false, 0),
                    };
            }
        }

        if (x == 2 && y >= 4 && z <= 3)
        {
            var mn = (y, z) switch
            {
                (4, 0) => "LDI",
                (4, 1) => "CPI",
                (4, 2) => "INI",
                (4, 3) => "OUTI",
                (5, 0) => "LDD",
                (5, 1) => "CPD",
                (5, 2) => "IND",
                (5, 3) => "OUTD",
                (6, 0) => "LDIR",
                (6, 1) => "CPIR",
                (6, 2) => "INIR",
                (6, 3) => "OTIR",
                (7, 0) => "LDDR",
                (7, 1) => "CPDR",
                (7, 2) => "INDR",
                _ => "OTDR",
            };
            var isRepeat = y >= 6;
            return (mn, "", null, isRepeat, 0);
        }

        return ("ED*", $"${op:X2}", null, false, 0);
    }

    private static string FormatIndexed(string idx, sbyte disp) =>
        disp >= 0 ? $"({idx}+${disp:X2})" : $"({idx}-${-disp:X2})";

    private static DisassemblyLine BuildLine(
        Func<int, byte> readByte,
        ushort address,
        int length,
        string mnemonic,
        string operands,
        ushort? branchTarget,
        bool isCallOrBlockRepeat)
    {
        var sb = new StringBuilder(length * 3);
        for (var i = 0; i < length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append($"{readByte((address + i) & 0xFFFF):X2}");
        }

        return new DisassemblyLine(address, length, sb.ToString(), mnemonic, operands, branchTarget, isCallOrBlockRepeat);
    }
}
