using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;

namespace IndustrialFrontier.CompatCheck;

/// <summary>Decodes instruction boundaries and branch targets used to prove protected instance receivers.</summary>
internal static class IlMemberUses
{
    private static readonly Dictionary<short, OpCode> Opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .GroupBy(code => code.Value)
        .ToDictionary(group => group.Key, group => group.First());

    internal readonly record struct Instruction(int Offset, OpCode OpCode, int Operand)
    {
        internal int? LoadedArgument => OpCode == OpCodes.Ldarg_0 ? 0
            : OpCode == OpCodes.Ldarg_1 ? 1
            : OpCode == OpCodes.Ldarg_2 ? 2
            : OpCode == OpCodes.Ldarg_3 ? 3
            : OpCode == OpCodes.Ldarg || OpCode == OpCodes.Ldarg_S ? Operand
            : null;

        internal bool UsesMemberToken => OpCode.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineTok;
    }

    internal static bool TryRead(ReadOnlySpan<byte> il, out List<Instruction> instructions, out HashSet<int> branchTargets, out bool thisMayBeChanged)
    {
        instructions = [];
        branchTargets = [];
        thisMayBeChanged = false;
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

            var valueAtOperand = code.OperandType switch
            {
                OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok
                    or OperandType.InlineType or OperandType.InlineSig => BinaryPrimitives.ReadInt32LittleEndian(operand),
                OperandType.ShortInlineVar => operand[0],
                OperandType.InlineVar => BinaryPrimitives.ReadUInt16LittleEndian(operand),
                _ => 0
            };
            if (valueAtOperand == 0 && (code == OpCodes.Starg_S || code == OpCodes.Starg || code == OpCodes.Ldarga_S || code == OpCodes.Ldarga))
                thisMayBeChanged = true;
            instructions.Add(new Instruction(instruction, code, valueAtOperand));
            offset = next;
        }
        return true;
    }
}
