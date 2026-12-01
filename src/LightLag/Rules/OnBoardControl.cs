using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace LightLag
{
    /// <summary>Applies <see cref="OnBoardControl"/>'s rules once Module Manager and the game database have loaded.</summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, once: true)]
    public class OnBoardControlPatcher : MonoBehaviour
    {
        public void Start() => OnBoardControl.ApplyRules();
    }

    /// <summary>
    /// Lets a probe's on-board actors keep flying it without a signal, while the player still can't.
    ///
    /// With stock's "Require Signal for Control" on, a powered probe core with no signal reports
    /// "No Telemetry", so the vessel's control level is NONE. Stock then locks out every player
    /// input, which LightLag wants, but it also stops the vessel's own controls acting:
    /// <c>Vessel.FeedInputFeed</c> returns before <c>propagateControlUpdate</c>, and code that
    /// checks <c>Part.isControllable</c> or <c>Vessel.IsControllable</c> before acting does
    /// nothing (engines keep their last throttle, SAS stops, FAR's control surfaces freeze). So an
    /// autopilot started by a queued command (MechJeb executing a node behind a moon) can't fly.
    /// Reaction wheels, RCS, gimbals and stock control surfaces read <c>vessel.ctrlState</c>
    /// themselves and aren't affected.
    ///
    /// For such a vessel (<see cref="Applies"/>):
    /// <list type="bullet">
    /// <item>a postfix on <c>Vessel.FeedInputFeed</c> propagates the control update stock skipped;</item>
    /// <item>each method named in a <c>LIGHTLAG_ONBOARD_CONTROL</c> node (<c>method = Type:Method</c>,
    /// in <c>GameData/LightLag/Rules/</c>, one file per mod) gets a transpiler that replaces its
    /// calls to <c>Part.isControllable</c> and <c>Vessel.IsControllable</c> with
    /// <see cref="PartControllable"/> and <see cref="VesselControllable"/>, which are also true
    /// here. Only code that acts on the vessel is listed (engines' throttle, SAS, surfaces, wheel
    /// motors); contracts, science and UI keep seeing an uncontrollable vessel.</item>
    /// </list>
    /// The control level stays NONE, so stock's locks and LightLag's own refusal to send commands
    /// without a signal keep the player out (no stick, throttle, SAS, RCS, staging, action groups
    /// or part-menu commands). What acts is only what's on board: <see cref="SignalLoss"/> has
    /// centered the player's last stick (and cut or held the throttle) before autopilots write
    /// their output, and queued commands that arrive run as usual.
    ///
    /// Not covered: a probe core without power, enough crew or hibernation still loses control as
    /// in stock (its state isn't No Telemetry), and with "Require Signal for Control" off, stock's
    /// partial control applies instead.
    /// </summary>
    internal static class OnBoardControl
    {
        // Per vessel, refreshed each physics step: engines ask once per engine per frame.
        private static readonly Dictionary<Guid, bool> Cache = new Dictionary<Guid, bool>();
        private static float _cacheTime = -1f;

        /// <summary>
        /// The vessel is uncontrollable only for lack of a signal: no local control, "Require
        /// Signal for Control" on, no connection, and a probe core that reports No Telemetry.
        /// </summary>
        internal static bool Applies(Vessel vessel)
        {
            if (vessel == null || !vessel.loaded || vessel.IsControllable) return false;
            if (_cacheTime != Time.fixedTime)
            {
                Cache.Clear();
                _cacheTime = Time.fixedTime;
            }
            if (Cache.TryGetValue(vessel.id, out bool cached)) return cached;

            bool result = DelayService.Applies(vessel) && DelayService.SignalRequired
                          && !vessel.connection.IsConnected && HasCoreWithoutTelemetry(vessel);
            Cache[vessel.id] = result;
            return result;
        }

        private static bool HasCoreWithoutTelemetry(Vessel vessel)
        {
            foreach (Part part in vessel.parts)
            {
                ModuleCommand command = part.FindModuleImplementing<ModuleCommand>();
                if (command != null && command.ModuleState == ModuleCommand.ModuleControlState.NoControlPoint) return true;
            }
            return false;
        }

        /// <summary>Postfix on <c>Vessel.FeedInputFeed</c>: the control update stock skips at NONE.</summary>
        public static void FeedInputFeedPostfix(Vessel __instance)
        {
            if (__instance.packed || __instance.HoldPhysics || __instance.rootPart == null) return;
            if (!Applies(__instance)) return;
            __instance.rootPart.propagateControlUpdate(__instance.ctrlState);
        }

        /// <summary><c>part.isControllable</c>, or true when on-board control applies to its vessel.</summary>
        public static bool PartControllable(Part part) => part.isControllable || Applies(part.vessel);

        /// <summary><c>vessel.IsControllable</c>, or true when on-board control applies to it.</summary>
        public static bool VesselControllable(Vessel vessel) => vessel.IsControllable || Applies(vessel);

        private const string NodeName = "LIGHTLAG_ONBOARD_CONTROL";
        private static readonly MethodInfo PartGetter = AccessTools.PropertyGetter(typeof(Part), nameof(Part.isControllable));
        private static readonly MethodInfo VesselGetter = AccessTools.PropertyGetter(typeof(Vessel), nameof(Vessel.IsControllable));
        private static bool _applied;

        /// <summary>Patches every method named in <c>LIGHTLAG_ONBOARD_CONTROL</c> nodes; a missing mod's methods are skipped.</summary>
        internal static void ApplyRules()
        {
            if (_applied) return;
            _applied = true;
            var harmony = new Harmony(Bootstrap.HarmonyId);
            var transpiler = new HarmonyMethod(typeof(OnBoardControl), nameof(Transpiler));
            int patched = 0, skipped = 0;
            foreach (ConfigNode node in GameDatabase.Instance.GetConfigNodes(NodeName))
            foreach (string target in node.GetValues("method"))
            {
                MethodInfo method = AccessTools.Method(target.Trim());
                if (method == null)
                {
                    skipped++;
                    Log.Info($"on-board control: {target.Trim()} not installed, skipped");
                    continue;
                }
                try
                {
                    harmony.Patch(method, transpiler: transpiler);
                    patched++;
                }
                catch (Exception e)
                {
                    Log.Error($"on-board control: patching {target.Trim()} failed: {e}");
                }
            }
            Log.Info($"on-board control: {patched} methods patched, {skipped} not installed, from {NodeName} nodes");
        }

        /// <summary>Replaces calls to the two control getters with <see cref="PartControllable"/> and <see cref="VesselControllable"/>.</summary>
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int replaced = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) && instruction.operand is MethodInfo called)
                {
                    if (called == PartGetter)
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(OnBoardControl), nameof(PartControllable));
                        replaced++;
                    }
                    else if (called == VesselGetter)
                    {
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(OnBoardControl), nameof(VesselControllable));
                        replaced++;
                    }
                }
                yield return instruction;
            }
            if (replaced == 0) Log.Warn($"on-board control: no control check found in {original.DeclaringType?.FullName}.{original.Name}");
            else Log.Info($"on-board control: {original.DeclaringType?.FullName}.{original.Name}, {replaced} checks");
        }
    }
}
