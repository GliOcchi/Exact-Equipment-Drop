using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Mono.Cecil;
using ExactEquipmentDrop;

static class Program
{
    public static int Normalized(object inventory) => 0;
    public static int Exact(object inventory) => 4;
    public static void OldRemove(object inventory, int index, bool removing) { }
    public static void ExactRemove(object inventory, int index, bool removing) { }
    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }
    static MethodInfo Method(string name) => typeof(Program).GetMethod(name);
    static System.Collections.Generic.IEnumerable<TypeDefinition> Types(TypeDefinition type) =>
        new[] { type }.Concat(type.NestedTypes.SelectMany(Types));

    static void Main(string[] args)
    {
        var read = new CodeInstruction(OpCodes.Callvirt, Method(nameof(Normalized)));
        var remove = new CodeInstruction(OpCodes.Call, Method(nameof(OldRemove)));
        var other = new CodeInstruction(OpCodes.Nop);
        var label = new DynamicMethod("labels", typeof(void), Type.EmptyTypes).GetILGenerator().DefineLabel();
        read.labels.Add(label);
        read.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        var output = CallReplacement.Rewrite(new[] { read, remove, other }, Method(nameof(Normalized)),
            Method(nameof(Exact)), Method(nameof(OldRemove)), Method(nameof(ExactRemove))).ToArray();
        Check(output[0].opcode == OpCodes.Call && Equals(output[0].operand, Method(nameof(Exact))), "normalized getter replaced with exact static bridge");
        Check(output[1].opcode == OpCodes.Call && Equals(output[1].operand, Method(nameof(ExactRemove))), "removal replaced with exact-slot bridge");
        Check(ReferenceEquals(read, output[0]) && read.labels.Single().Equals(label) && read.blocks.Count == 1,
            "branch labels and exception boundaries retained");
        Check(ReferenceEquals(output[2], other) && other.opcode == OpCodes.Nop, "unrelated IL unchanged");
        Check(!CallReplacement.Matches(new CodeInstruction(OpCodes.Ldtoken, Method(nameof(Normalized))), Method(nameof(Normalized))), "method tokens are not rewritten as calls");

        using var original = AssemblyDefinition.ReadAssembly(args[0]);
        int reads = 0, removes = 0, methods = 0;
        foreach (var method in original.MainModule.Types.SelectMany(Types).SelectMany(t => t.Methods).Where(m => m.HasBody))
        {
            int r = 0, d = 0;
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code != Mono.Cecil.Cil.Code.Call && instruction.OpCode.Code != Mono.Cecil.Cil.Code.Callvirt) continue;
                if (instruction.Operand is not MethodReference call || call.DeclaringType.FullName != "RoR2.Inventory") continue;
                if (call.Name == "GetEquipmentIndex" && call.Parameters.Count == 0) r++;
                if (call.Name == "SetEquipmentIndex" && call.Parameters.Count == 2 && call.Parameters[1].ParameterType.FullName == "System.Boolean") d++;
            }
            if (r + d == 0) continue;
            reads += r; removes += d; methods++;
            Console.WriteLine($"AUDIT {method.FullName}: read={r}, remove={d}");
        }
        Check(reads == 3 && removes == 1 && methods == 3, "installed BetterDropItem matches the guarded patch layout");

        using var patch = AssemblyDefinition.ReadAssembly(args[1]);
        var plugin = patch.MainModule.GetType("ExactEquipmentDrop.Plugin");
        var exactRead = plugin.Methods.Single(m => m.Name == "ReadExactEquipmentIndex");
        var calls = exactRead.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
        Check(calls.Any(m => m.Name == "GetEquipment" && m.Parameters.Single().ParameterType.FullName == "RoR2.EquipmentLocation&")
            && !calls.Any(m => m.Name == "GetActiveEquipment" || m.Name == "get_currentEquipmentIndex" || m.Name == "GetEquipmentIndex"),
            "compiled bridge reads raw location state, bypassing Quality normalization");
        var removal = plugin.Methods.Single(m => m.Name == "RemoveExactEquipment");
        Check(removal.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Any(m => m.Name == "SetEquipmentIndex"
            && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "RoR2.EquipmentLocation&"), "compiled removal targets explicit equipment location");
        Console.WriteLine("Offline verification complete. In-game load/stage and remote multiplayer tests remain required.");
    }
}
