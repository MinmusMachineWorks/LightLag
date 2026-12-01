using System;

namespace LightLag
{
    /// <summary>
    /// LightLag's API for other mods, such as LightLagMechJeb and DishNet. It's stable: members
    /// are only added. A mod that doesn't want a hard dependency can call it by reflection on
    /// <c>LightLag.LightLagAPI</c>, and check for a newer member by looking it up.
    ///
    /// <para><b>Sending a command:</b> check <see cref="Applies"/>; if commands to the vessel
    /// aren't delayed, run yours at once. Otherwise check <see cref="IsConnected"/>: with no
    /// signal, refuse it, as LightLag does its own. Then <see cref="QueueCommand"/>: LightLag
    /// queues it like the player's own commands (the signal delay, the vessel's extra delay, the
    /// flight computer's countdown and Abort, saved with the vessel), and calls you back when it
    /// runs on board.</para>
    ///
    /// <para><b>Hooks:</b> while LightLag runs a queued command, <see cref="IsRunningCommand"/>
    /// is true. A hook that delays calls (as the bridge's Harmony prefixes do) should let calls
    /// made then through, or a command that fires another (an action group bound to a MechJeb
    /// action) would be delayed twice.</para>
    /// </summary>
    public static class LightLagAPI
    {
        /// <summary>1. It isn't raised when members are added.</summary>
        public const int ApiVersion = 1;

        /// <summary>Light-speed delay is on in this game and CommNet is running.</summary>
        public static bool IsEnabled()
        {
            LightLagParams settings = LightLagParams.Current;
            return settings != null && settings.delayEnabled && CommNet.CommNetScenario.CommNetEnabled;
        }

        /// <summary>
        /// Commands to the vessel are delayed (or, with no signal, refused). False under local
        /// control, with delay off, or with no signal when stock's "Require Signal for Control" is off.
        /// </summary>
        public static bool Applies(Guid vesselId) => DelayService.Applies(Find(vesselId));

        /// <summary>Crew aboard that can control it, or an EVA kerbal: commands don't cross the network.</summary>
        public static bool HasLocalControl(Guid vesselId) => LocalControl.Has(Find(vesselId));

        /// <summary>CommNet gives the vessel a control path.</summary>
        public static bool IsConnected(Guid vesselId) => Find(vesselId)?.connection?.IsConnected ?? false;

        /// <summary>
        /// Seconds a command sent now takes to reach the vessel, one way. 0 when delay doesn't
        /// apply; +Infinity with no signal when one is required. The vessel's extra delay isn't
        /// included: see <see cref="GetExtraDelay"/>.
        /// </summary>
        public static double GetDelay(Guid vesselId) => DelayService.GetDelay(Find(vesselId));

        /// <summary>The player's extra delay for the vessel, in seconds (0 for an unloaded vessel).</summary>
        public static double GetExtraDelay(Guid vesselId) => LightLagVessel.For(Find(vesselId))?.ExtraDelay ?? 0.0;

        /// <summary>
        /// Queues a command for a loaded vessel. Returns its id, or <see cref="Guid.Empty"/> if it
        /// wasn't queued: delay doesn't apply, no signal, the vessel isn't loaded, or the node
        /// lacks its callback. The node holds:
        /// <list type="bullet">
        /// <item><c>ReflectionType</c>: the callback's class, assembly-qualified or full name.</item>
        /// <item><c>ReflectionPopMethod</c>: a public static method on it taking one
        /// <see cref="ConfigNode"/>. It's called with a copy of this node when the command runs
        /// on board. Its return value is ignored (RemoteTech's "stay active" bool means nothing
        /// here). To report a failure, throw: LightLag shows the message.</item>
        /// <item><c>QueueLabel</c>: what the flight computer shows, in KSP's font (keep to plain text:
        /// a symbol such as → draws as a missing-glyph box). <c>Executor</c>: your mod's
        /// name, shown if there's no label and written to the log.</item>
        /// <item><c>ReflectionActiveMethod</c> (optional): a public static method on the same class
        /// taking one <see cref="ConfigNode"/> and returning bool, for a command that starts
        /// something lasting (an autopilot). After the command runs, LightLag keeps it in the
        /// flight computer's Executing list while this returns true. It's called each physics
        /// step with a copy of the node, while the vessel is loaded and off rails (from a second
        /// after it comes off rails, so your mod has set up after a load), and should be cheap.
        /// Return false when what the command started has ended, or was replaced by a newer
        /// command of yours.</item>
        /// <item><c>ReflectionStopMethod</c> (optional, with the active method): a public static
        /// method taking one <see cref="ConfigNode"/>. The Executing row then has a Stop button:
        /// the stop travels like a command (the signal delay, refused with no signal, at once
        /// under local control), and when it arrives LightLag calls this with a copy of the node,
        /// while <see cref="IsRunningCommand"/> is true, and drops the row.</item>
        /// <item>Anything else you need to run it, including after a reload. Executing commands
        /// are saved with the vessel too.</item>
        /// </list>
        /// The keys match RemoteTech's <c>QueueCommandToFlightComputer</c>, so the same node works for both.
        /// </summary>
        public static Guid QueueCommand(Guid vesselId, ConfigNode command)
        {
            Vessel vessel = Find(vesselId);
            if (vessel == null || command == null || !vessel.loaded) return Guid.Empty;
            ExternalCommand queued = ExternalCommand.From(command);
            if (queued == null)
            {
                Log.Warn($"API: a command from {command.GetValue("Executor") ?? "a mod"} has no ReflectionType or ReflectionPopMethod; not queued");
                return Guid.Empty;
            }
            return CommandHooks.Queue(vessel, queued) ? queued.Id : Guid.Empty;
        }

        /// <summary>
        /// The command is still on its way or held on board: false once it has run, was
        /// aborted, or the vessel is gone or unloaded.
        /// </summary>
        public static bool IsQueued(Guid vesselId, Guid commandId)
        {
            LightLagVessel module = LightLagVessel.For(Find(vesselId));
            if (module == null || commandId == Guid.Empty) return false;
            foreach (QueuedCommand command in module.Queue.Commands)
                if (command is ExternalCommand external && external.Id == commandId) return true;
            return false;
        }

        /// <summary>
        /// The command has run and is in the flight computer's Executing list: its node has a
        /// <c>ReflectionActiveMethod</c> that still returns true, and no stop has arrived. False
        /// for a vessel LightLag doesn't know or that isn't loaded.
        /// </summary>
        public static bool IsExecuting(Guid vesselId, Guid commandId)
        {
            LightLagVessel module = LightLagVessel.For(Find(vesselId));
            if (module == null || commandId == Guid.Empty) return false;
            foreach (ExternalCommand command in module.Queue.Executing)
                if (command.Id == commandId) return true;
            return false;
        }

        /// <summary>
        /// The vessel's queued commands, in the order they run, each as LightLag saves it: a
        /// <c>COMMAND</c> node with <c>type</c> (<c>Method</c> for a call a window rule delayed,
        /// <c>External</c> for one queued through <see cref="QueueCommand"/>, and so on),
        /// <c>sent</c>, <c>arrival</c> and <c>execute</c> (UT; execute is later than arrival with
        /// an extra delay), <c>cancelArrival</c> when an abort is on its way, <c>text</c> (what the
        /// flight computer shows), then the command's own keys. A <c>Method</c> command has
        /// <c>class</c> and <c>method</c>, an <c>ARG</c> node per parameter (<c>type</c>, and
        /// <c>value</c> for a simple one), and a <c>TARGET</c> node naming its part module
        /// (<c>part</c>, the part's <c>persistentId</c>; <c>module</c>, its index in the part's modules; <c>moduleClass</c>).
        /// The nodes are copies, so changing them changes nothing. Empty for a vessel LightLag
        /// doesn't know.
        /// </summary>
        public static ConfigNode[] GetQueue(Guid vesselId)
        {
            LightLagVessel module = LightLagVessel.For(Find(vesselId));
            if (module == null) return new ConfigNode[0];
            var nodes = new ConfigNode[module.Queue.Count];
            for (int i = 0; i < nodes.Length; i++)
            {
                QueuedCommand command = module.Queue.Commands[i];
                var node = new ConfigNode("COMMAND");
                command.Save(node);
                node.AddValue("text", command.Label);
                nodes[i] = node;
            }
            return nodes;
        }

        /// <summary>True while LightLag runs a queued command on board (see the class notes on hooks).</summary>
        public static bool IsRunningCommand => CommandQueue.Running;

        /// <summary>
        /// Lets a CommNet replacement say which path commands to a vessel travel, when that isn't
        /// <c>ControlPath</c> (DishNet's "Commands from: Nearest station"). LightLag measures the
        /// delay, and draws the flight computer's path, along what the provider returns; a null
        /// return means <c>ControlPath</c>. One provider at a time: a later call replaces it, and
        /// null removes it.
        /// </summary>
        public static void SetCommandPathProvider(Func<Vessel, CommNet.CommPath> provider) => DelayService.CommandPathProvider = provider;

        /// <summary>
        /// Lets a CommNet replacement give the signal estimate (next contact or loss) its link rule,
        /// so the estimate covers its network (stock's own rule covers only stock's
        /// <c>CommNetwork</c>). LightLag moves every node and body to future times and keeps
        /// stock's occlusion and path rules; the provider says what each node can link with.
        /// <list type="bullet">
        /// <item><paramref name="antennas"/>: a node's antennas, read once at the start of each
        /// search, as a node with <c>omni</c> (its omni's range in meters, 0 with none),
        /// <c>relay</c> (whether paths can pass through it; true if left out) and a <c>DISH</c>
        /// node per working dish: <c>range</c> (m), <c>cosHalfAngle</c> (the cosine of half its
        /// cone) and its target, one of <c>vessel</c> (a vessel id), <c>station</c> (a ground
        /// station's <c>CommNode.name</c>) or <c>body</c> (a body's name). A dish always sees the
        /// vessel or station it targets, and any node inside its cone, centered on where the
        /// target is at that time. A dish aimed at a group that it re-aims within (a network) also
        /// lists each member as a <c>member</c> value (a vessel id): it sees any of them, so the
        /// estimate finds a link to whichever member comes into view, with its cone centered on
        /// its <c>vessel</c> target if it names one. Null leaves the node out.</item>
        /// <item><paramref name="pairRange"/>: the range two nodes reach each other at, given
        /// (omni A, dish A, omni B, dish B): each end's omni and the longest of its dishes that
        /// sees the other end (0 for none). LightLag links them when they're closer than that
        /// and no body is in the way.</item>
        /// </list>
        /// One provider at a time: a later call replaces it, and nulls remove it.
        /// </summary>
        public static void SetLinkModelProvider(Func<CommNet.CommNode, ConfigNode> antennas, Func<double, double, double, double, double> pairRange)
        {
            ContactPredictor.ProvidedAntennas = antennas;
            ContactPredictor.ProvidedRange = pairRange;
        }

        private static Vessel Find(Guid vesselId) => vesselId == Guid.Empty ? null : FlightGlobals.FindVessel(vesselId);
    }
}
