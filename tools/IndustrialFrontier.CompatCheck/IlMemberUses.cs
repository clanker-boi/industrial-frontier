using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;

namespace IndustrialFrontier.CompatCheck;

/// <summary>Locates exact IL member uses and branches that can enter an instance use without loading its receiver.</summary>
internal static class IlMemberUses
{
    private static readonly Dictionary<short, OpCode> Opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .GroupBy(code => code.Value)
        .ToDictionary(group => group.Key, group => group.First());

    internal readonly record struct Use(int Offset, OpCode OpCode, bool PrecededByLoadThis);

    internal static bool TryRead(ReadOnlySpan<byte> il, HashSet<int> tokens, out List<Use> uses, out HashSet<int> branchTargets, out bool thisMayBeChanged)
    {
        uses = [];
        branchTargets = [];
        thisMayBeChanged = false;
        var previousLoadThis = false;
        var offset = 0;
        while (offset < il.Length)
        {
            var instruction = offset;
            short value = il[offset++];
            if (value == 0xFE)
            {
                if (offset == il.Length) return false;
                value = unchecked((short)(0xFE00 | il[offset++]));
            }
            if (!Opcodes.TryGetValue(value, out var code)) return false;

            var operand = il[offset..];
            var size = code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineBrTarget or OperandType.InlineField or OperandType.InlineI or OperandType.InlineMethod
                    or OperandType.InlineSig or OperandType.InlineString or OperandType.InlineTok or OperandType.InlineType
                    or OperandType.ShortInlineR => 4,
                _ => -1
            };
            if (code.OperandType == OperandType.InlineSwitch)
            {
                if (operand.Length < 4) return false;
                var count = BinaryPrimitives.ReadInt32LittleEndian(operand);
                if (count < 0 || count > (operand.Length - 4) / 4) return false;
                size = 4 + 4 * count;
                for (var i = 4; i < size; i += 4)
                    branchTargets.Add(offset + size + BinaryPrimitives.ReadInt32LittleEndian(operand[i..]));
            }
            if (size < 0 || operand.Length < size) return false;

            var next = offset + size;
            if (code.OperandType == OperandType.ShortInlineBrTarget)
                branchTargets.Add(next + unchecked((sbyte)operand[0]));
            else if (code.OperandType == OperandType.InlineBrTarget)
                branchTargets.Add(next + BinaryPrimitives.ReadInt32LittleEndian(operand));
            else if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok
                && tokens.Contains(BinaryPrimitives.ReadInt32LittleEndian(operand)))
                uses.Add(new Use(instruction, code, previousLoadThis));

            if (((code == OpCodes.Starg_S || code == OpCodes.Ldarga_S) && operand[0] == 0)
                || ((code == OpCodes.Starg || code == OpCodes.Ldarga) && BinaryPrimitives.ReadUInt16LittleEndian(operand) == 0))
                thisMayBeChanged = true;
            previousLoadThis = code == OpCodes.Ldarg_0
                || (code == OpCodes.Ldarg_S && operand[0] == 0)
                || (code == OpCodes.Ldarg && BinaryPrimitives.ReadUInt16LittleEndian(operand) == 0);
            offset = next;
        }
        return true;
    }
}
