using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ExactEquipmentDrop
{
    internal static class CallReplacement
    {
        internal static bool Matches(CodeInstruction instruction, MethodInfo method) =>
            (instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt)
            && Equals(instruction.operand, method);

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,
            MethodInfo read, MethodInfo exactRead, MethodInfo remove, MethodInfo exactRemove)
        {
            foreach (var instruction in instructions)
            {
                // Modify in place so labels and exception boundaries remain attached.
                if (Matches(instruction, read))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = exactRead;
                }
                else if (Matches(instruction, remove))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = exactRemove;
                }
                yield return instruction;
            }
        }
    }
}
