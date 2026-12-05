using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using RoR2;
using UnityEngine.Networking;

namespace ExactEquipmentDrop
{
    [BepInPlugin(Guid, "Exact Equipment Drop", "0.1.0")]
    [BepInDependency("BetterDropItem", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.Gorakh.ItemQualities", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.ExactEquipmentDrop";
        private Harmony harmony;
        private static ManualLogSource log;
        private static ConfigEntry<bool> diagnostics;
        private static readonly MethodInfo Read = typeof(Inventory).GetMethod("GetEquipmentIndex", Type.EmptyTypes);
        private static readonly MethodInfo Remove = typeof(Inventory).GetMethod("SetEquipmentIndex", new[] { typeof(EquipmentIndex), typeof(bool) });
        private static readonly MethodInfo ExactRead = typeof(Plugin).GetMethod(nameof(ReadExactEquipmentIndex));
        private static readonly MethodInfo ExactRemove = typeof(Plugin).GetMethod(nameof(RemoveExactEquipment));

        private void Awake()
        {
            log = Logger;
            diagnostics = Config.Bind("Diagnostics", "Log drops", true,
                "Log authoritative inventory identity and outgoing native pickup fields for load/stage regression tests.");
            try
            {
                var original = Chainloader.PluginInfos["BetterDropItem"];
                if (original.Metadata.Version != new System.Version(3, 0, 0))
                    throw new NotSupportedException("Only the inspected BetterDropItem 3.0.0 is supported.");

                // Discover generated UI lambdas as well as the console and server methods.
                var targets = new List<MethodInfo>();
                int reads = 0, removals = 0;
                foreach (var type in original.Instance.GetType().Assembly.GetTypes())
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (method.GetMethodBody() == null) continue;
                    var instructions = PatchProcessor.ReadMethodBody(method).Select(x => new CodeInstruction(x.Key, x.Value)).ToList();
                    int r = instructions.Count(x => CallReplacement.Matches(x, Read));
                    int d = instructions.Count(x => CallReplacement.Matches(x, Remove));
                    if (r + d == 0) continue;
                    reads += r;
                    removals += d;
                    targets.Add(method);
                }
                if (reads != 3 || removals != 1 || targets.Count != 3)
                    throw new NotSupportedException($"Unexpected BetterDropItem layout: reads={reads}, removals={removals}, methods={targets.Count}.");

                harmony = new Harmony(Guid);
                var transpiler = new HarmonyMethod(typeof(Plugin).GetMethod(nameof(Transpile), BindingFlags.NonPublic | BindingFlags.Static));
                foreach (var target in targets) harmony.Patch(target, transpiler: transpiler);
                var handler = original.Instance.GetType().Assembly.GetType("BetterDropItem.DropItemHandler", true);
                var drop = handler.GetMethod("DropItem", new[] { typeof(UnityEngine.Vector3), typeof(UnityEngine.Vector3), typeof(Inventory), typeof(PickupIndex) });
                var create = handler.GetMethod("CreatePickupDroplet", BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(drop, prefix: new HarmonyMethod(typeof(Plugin).GetMethod(nameof(LogDrop), BindingFlags.Static | BindingFlags.NonPublic)));
                harmony.Patch(create, prefix: new HarmonyMethod(typeof(Plugin).GetMethod(nameof(LogOutgoing), BindingFlags.Static | BindingFlags.NonPublic)));
                Logger.LogInfo("Applied: 3 exact equipment reads and 1 exact-slot removal. Original DLL unchanged. Native drop/save/network paths retained.");
            }
            catch (Exception error)
            {
                harmony?.UnpatchSelf();
                Logger.LogError("Patch inactive; no partial patch retained. " + error);
            }
        }

        public static EquipmentIndex ReadExactEquipmentIndex(Inventory inventory)
        {
            // Quality normalizes currentEquipmentIndex and GetActiveEquipment(), but not
            // GetEquipment(in EquipmentLocation). Read live state, including after load/stage.
            if (!inventory) return EquipmentIndex.None;
            var location = inventory.activeEquipmentLocation;
            return inventory.GetEquipment(in location).equipmentIndex;
        }

        public static void RemoveExactEquipment(Inventory inventory, EquipmentIndex newIndex, bool isRemoving)
        {
            if (!NetworkServer.active || !inventory) return;
            if (!isRemoving || newIndex != EquipmentIndex.None)
                throw new InvalidOperationException("Unexpected equipment mutation; drop cancelled.");
            var location = inventory.activeEquipmentLocation;
            // The old overload may select a different equipment set. Keep the precise
            // location just validated by the original server drop method.
            inventory.SetEquipmentIndex(newIndex, in location);
        }

        private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions) =>
            CallReplacement.Rewrite(instructions, Read, ExactRead, Remove, ExactRemove);

        private static void LogDrop(Inventory inventory, PickupIndex pickupIndex)
        {
            if (!diagnostics.Value || !NetworkServer.active || !inventory) return;
            var def = PickupCatalog.GetPickupDef(pickupIndex);
            var location = inventory.activeEquipmentLocation;
            var equipment = inventory.GetEquipment(in location);
            string identity = def == null ? "invalid" : def.equipmentIndex != EquipmentIndex.None
                ? "equipment=" + EquipmentCatalog.GetEquipmentDef(def.equipmentIndex)?.name
                : "item=" + ItemCatalog.GetItemDef(def.itemIndex)?.name + "; permanent=" + inventory.GetItemCountPermanent(def.itemIndex);
            log.LogInfo($"DROP_REQUEST {identity}; rawEquipment={EquipmentCatalog.GetEquipmentDef(equipment.equipmentIndex)?.name}; slot={location.slot}; set={location.set}; charges={equipment.charges}; chargeFinish={equipment.chargeFinishTime.t}; disabled={equipment.isDisabled}");
        }

        private static void LogOutgoing(GenericPickupController.CreatePickupInfo pickupInfo)
        {
            if (!diagnostics.Value || !NetworkServer.active) return;
            var pickup = pickupInfo.pickup;
            var def = PickupCatalog.GetPickupDef(pickup.pickupIndex);
            string identity = def == null ? "invalid" : def.equipmentIndex != EquipmentIndex.None
                ? EquipmentCatalog.GetEquipmentDef(def.equipmentIndex)?.name : ItemCatalog.GetItemDef(def.itemIndex)?.name;
            log.LogInfo($"DROP_OUTGOING name={identity}; decay={pickup.decayValue}; upgrade={pickup.upgradeValue}; rental={pickup.isRental}; ignoreArtifactReplacements={pickup.ignoreArtifactBasedPickupReplacements}; artifact={pickupInfo.artifactFlag}");
        }

        private void OnDestroy() => harmony?.UnpatchSelf();
    }
}
