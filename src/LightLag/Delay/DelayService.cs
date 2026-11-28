using CommNet;

namespace LightLag
{
    /// <summary>
    /// Signal delay for a vessel, read from the path commands travel: CommNet's control path,
    /// or the path a CommNet replacement gives through <see cref="CommandPathProvider"/>. Works
    /// with any CommNet implementation that fills <c>vessel.connection</c> (stock, RealAntennas,
    /// DishNet).
    /// </summary>
    public static class DelayService
    {
        /// <summary>Set through <see cref="LightLagAPI.SetCommandPathProvider"/>; null uses <c>ControlPath</c>.</summary>
        internal static System.Func<Vessel, CommPath> CommandPathProvider;

        /// <summary>
        /// The path commands to the vessel travel: the provider's, if one is set and returns a
        /// path, otherwise <c>ControlPath</c>. Null with no connection module.
        /// </summary>
        public static CommPath CommandPath(Vessel vessel)
        {
            if (vessel?.connection == null) return null;
            if (CommandPathProvider != null)
            {
                try
                {
                    CommPath path = CommandPathProvider(vessel);
                    if (path != null) return path;
                }
                catch (System.Exception e)
                {
                    Log.Error($"command path provider failed, using ControlPath: {e}");
                    CommandPathProvider = null;
                }
            }
            return vessel.connection.ControlPath;
        }

        /// <summary>Speed of light in m/s, before the settings multiplier.</summary>
        public const double SpeedOfLight = 299792458.0;

        /// <summary>
        /// True when commands to this vessel are delayed: delay is enabled, CommNet is running,
        /// the vessel has no local control, and it either has a connection or stock CommNet's
        /// "Require Signal for Control" is on. With that setting off, a vessel without a signal
        /// is controlled at once, as stock allows.
        /// </summary>
        public static bool Applies(Vessel vessel)
        {
            LightLagParams settings = LightLagParams.Current;
            if (settings == null || !settings.delayEnabled) return false;
            if (!CommNetScenario.CommNetEnabled) return false;
            if (vessel == null || vessel.connection == null) return false;
            if (LocalControl.Has(vessel)) return false;
            return vessel.connection.IsConnected || SignalRequired;
        }

        /// <summary>
        /// Stock CommNet's "Require Signal for Control" (<c>CommNetParams.requireSignalForControl</c>).
        /// True when there's no game, so the stricter rule holds by default.
        /// </summary>
        public static bool SignalRequired =>
            HighLogic.CurrentGame?.Parameters?.CustomParams<CommNetParams>()?.requireSignalForControl ?? true;

        /// <summary>
        /// True when the vessel has no signal but stock doesn't require one, so it's controlled
        /// without delay. False under local control.
        /// </summary>
        public static bool NoSignalNeeded(Vessel vessel)
        {
            if (vessel?.connection == null || vessel.connection.IsConnected || SignalRequired) return false;
            return !LocalControl.Has(vessel);
        }

        /// <summary>
        /// Seconds until a command sent now reaches the vessel: one way, along <see cref="CommandPath"/>.
        /// 0 when delay doesn't apply (including no signal with "Require Signal for Control" off),
        /// <see cref="double.PositiveInfinity"/> when there's no connection and a signal is required.
        /// </summary>
        public static double GetDelay(Vessel vessel)
        {
            if (!Applies(vessel)) return 0.0;
            CommNetVessel connection = vessel.connection;
            if (!connection.IsConnected) return double.PositiveInfinity;

            double meters = PathLength(CommandPath(vessel));
            LightLagParams settings = LightLagParams.Current;
            return meters / (SpeedOfLight * settings.lightSpeedMultiplier);
        }

        /// <summary>Sum of the link lengths along a CommNet path, in meters.</summary>
        public static double PathLength(CommPath path)
        {
            if (path == null) return 0.0;
            double meters = 0.0;
            for (int i = 0; i < path.Count; i++)
            {
                CommLink link = path[i];
                if (link?.a == null || link.b == null) continue;
                meters += (link.a.position - link.b.position).magnitude;
            }
            return meters;
        }

        /// <summary>"0.42 s", "12.3 s", "4m 05s", "1h 02m", "3d 04h" (in the game's days), or "∞".</summary>
        public static string Format(double seconds)
        {
            if (double.IsInfinity(seconds) || double.IsNaN(seconds)) return "∞";
            if (seconds < 10.0) return $"{seconds:0.00} s";
            if (seconds < 60.0) return $"{seconds:0.0} s";
            if (seconds < 3600.0)
            {
                int s = (int)seconds;
                return $"{s / 60}m {s % 60:00}s";
            }
            long m = (long)(seconds / 60.0);
            long day = KSPUtil.dateTimeFormatter.Day;
            if (day <= 0 || seconds < day) return $"{m / 60}h {m % 60:00}m";
            long h = (long)(seconds / 3600.0);
            long hoursPerDay = day / 3600;
            return $"{(long)(seconds / day)}d {h % hoursPerDay:00}h";
        }
    }
}
