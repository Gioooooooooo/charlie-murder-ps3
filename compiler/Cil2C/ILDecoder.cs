using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;

namespace Cil2C;

public sealed class Instr
{
    public int Offset, Next;
    public ILOpCode Op;
    public long I;          // integer operand / variable index
    public double R;        // ldc.r4 / ldc.r8
    public int Token;       // metadata token operand
    public int Target = -1; // branch target
    public int[] Targets;   // switch targets
}

/// <summary>Decodes a CIL byte stream (ECMA-335 Partition III) into instructions.</summary>
public static class ILDecoder
{
    static readonly Dictionary<int, OperandType> operandTypes = Build();

    static Dictionary<int, OperandType> Build()
    {
        var d = new Dictionary<int, OperandType>();
        foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var oc = (OpCode)f.GetValue(null)!;
            d[(ushort)oc.Value] = oc.OperandType;
        }
        return d;
    }

    public static List<Instr> Decode(byte[] il)
    {
        var list = new List<Instr>();
        int p = 0;
        while (p < il.Length)
        {
            var ins = new Instr { Offset = p };
            int code = il[p++];
            if (code == 0xFE) code = 0xFE00 | il[p++];
            ins.Op = (ILOpCode)code;
            if (!operandTypes.TryGetValue(code, out var ot)) throw new CompileError($"invalid opcode 0x{code:X} at IL_{ins.Offset:X4}");
            var s = il.AsSpan();
            switch (ot)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget: { int d = (sbyte)il[p]; p += 1; ins.Target = p + d; break; }
                case OperandType.InlineBrTarget: { int d = BinaryPrimitives.ReadInt32LittleEndian(s[p..]); p += 4; ins.Target = p + d; break; }
                case OperandType.ShortInlineI: ins.I = ins.Op == ILOpCode.Ldc_i4_s ? (sbyte)il[p] : il[p]; p += 1; break;
                case OperandType.ShortInlineVar: ins.I = il[p]; p += 1; break;
                case OperandType.InlineVar: ins.I = BinaryPrimitives.ReadUInt16LittleEndian(s[p..]); p += 2; break;
                case OperandType.InlineI: ins.I = BinaryPrimitives.ReadInt32LittleEndian(s[p..]); p += 4; break;
                case OperandType.InlineI8: ins.I = BinaryPrimitives.ReadInt64LittleEndian(s[p..]); p += 8; break;
                case OperandType.ShortInlineR: ins.R = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(s[p..])); p += 4; break;
                case OperandType.InlineR: ins.R = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(s[p..])); p += 8; break;
                case OperandType.InlineSwitch:
                    {
                        int n = BinaryPrimitives.ReadInt32LittleEndian(s[p..]); p += 4;
                        int baseOff = p + 4 * n;
                        ins.Targets = new int[n];
                        for (int i = 0; i < n; i++) { ins.Targets[i] = baseOff + BinaryPrimitives.ReadInt32LittleEndian(s[p..]); p += 4; }
                        break;
                    }
                default: ins.Token = BinaryPrimitives.ReadInt32LittleEndian(s[p..]); p += 4; break; // field/method/type/string/sig/tok
            }
            ins.Next = p;
            list.Add(ins);
        }
        return list;
    }
}
