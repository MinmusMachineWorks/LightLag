using System;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using KSP.Localization;

namespace LightLag
{
    /// <summary>
    /// A command another mod sent through <see cref="LightLagAPI.QueueCommand"/>. It's the mod's
    /// node, saved as it is; when it runs, LightLag calls the node's
    /// <c>ReflectionType.ReflectionPopMethod(ConfigNode)</c> with a copy of it.
    ///
    /// A node that also names <c>ReflectionActiveMethod</c> starts something that goes on after
    /// it runs (an autopilot): the command then stays in the queue's executing list while that
    /// method returns true, and the flight computer shows it with a Stop button. Stop sends a
    /// signal like an abort (<see cref="StopArrivalUT"/>); when it reaches the vessel, LightLag
    /// calls <c>ReflectionStopMethod</c>.
    /// </summary>
    public class ExternalCommand : QueuedCommand
    {
        public const string Name = "External";

        /// <summary>What <see cref="LightLagAPI.QueueCommand"/> returned; saved with it.</summary>
        public Guid Id;
        public ConfigNode Data;

        public override string TypeName => Name;

        public override string Label =>
            Data?.GetValue("QueueLabel") is string label && label.Length > 0 ? label
            : Data?.GetValue("Executor") ?? Data?.GetValue("ReflectionPopMethod") ?? Name;

        private string TypeText => Data?.GetValue("ReflectionType");
        private string MethodText => Data?.GetValue("ReflectionPopMethod");
        private string ActiveText => Data?.GetValue("ReflectionActiveMethod");
        private string StopText => Data?.GetValue("ReflectionStopMethod");

        /// <summary>When a stop reaches the vessel, or NaN if none was sent. Only while executing.</summary>
        public double StopArrivalUT = double.NaN;

        public bool StopPending => !double.IsNaN(StopArrivalUT);

        /// <summary>The node names a method that says whether what it started is still going.</summary>
        internal bool Lasting => !string.IsNullOrEmpty(ActiveText);

        /// <summary>The node names a stop method, so the flight computer offers Stop.</summary>
        internal bool Stoppable => !string.IsNullOrEmpty(StopText);

        private MethodInfo _active, _stop;
        private ConfigNode _activeData;

        /// <summary>A command for <paramref name="node"/> with a new id, or null if it names no callback.</summary>
        internal static ExternalCommand From(ConfigNode node)
        {
            var command = new ExternalCommand { Id = Guid.NewGuid(), Data = node.CreateCopy() };
            return command.IsValid ? command : null;
        }

        internal override bool IsValid => Id != Guid.Empty && !string.IsNullOrEmpty(TypeText) && !string.IsNullOrEmpty(MethodText);

        private MethodInfo Find(string name, Type returns)
        {
            Type type = Type.GetType(TypeText) ?? AccessTools.TypeByName(TypeText);
            MethodInfo method = type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ConfigNode) }, null);
            return method != null && (returns == null || method.ReturnType == returns) ? method : null;
        }

        /// <summary>
        /// What the command started is still going: <c>ReflectionActiveMethod</c> returns true.
        /// False if it returns false, is missing or throws.
        /// </summary>
        internal bool IsActive()
        {
            if (!Lasting) return false;
            if (_active == null) _active = Find(ActiveText, typeof(bool));
            if (_active == null)
            {
                Log.Warn($"API: {TypeText}.{ActiveText}(ConfigNode) returning bool not found for '{Label}'");
                return false;
            }
            if (_activeData == null) _activeData = Data.CreateCopy();
            try { return (bool)_active.Invoke(null, new object[] { _activeData }); }
            catch (TargetInvocationException e)
            {
                Log.Warn($"API: {TypeText}.{ActiveText} threw: {e.InnerException}");
                return false;
            }
        }

        /// <summary>Calls <c>ReflectionStopMethod</c>. Returns null, or why it couldn't.</summary>
        internal string Stop()
        {
            if (_stop == null && Stoppable) _stop = Find(StopText, null);
            if (_stop == null)
            {
                Log.Warn($"API: {TypeText}.{StopText}(ConfigNode) not found for '{Label}'");
                return Localizer.Format("#LightLag_Error_Unavailable");
            }
            try
            {
                _stop.Invoke(null, new object[] { Data.CreateCopy() });
                return null;
            }
            catch (TargetInvocationException e)
            {
                Log.Warn($"API: {TypeText}.{StopText} threw: {e.InnerException}");
                return Localizer.Format("#LightLag_Error_Exception", e.InnerException?.Message);
            }
        }

        public override string Execute(Vessel vessel)
        {
            MethodInfo method = Find(MethodText, null);
            if (method == null)
            {
                Log.Warn($"API: {TypeText}.{MethodText}(ConfigNode) not found for '{Label}'");
                return Localizer.Format("#LightLag_Error_Unavailable");
            }
            try
            {
                method.Invoke(null, new object[] { Data.CreateCopy() });
                return null;
            }
            catch (TargetInvocationException e)
            {
                Log.Warn($"API: {TypeText}.{MethodText} threw: {e.InnerException}");
                return Localizer.Format("#LightLag_Error_Exception", e.InnerException?.Message);
            }
        }

        protected override void SavePayload(ConfigNode node)
        {
            node.AddValue("id", Id.ToString());
            if (StopPending) node.AddValue("stopArrival", StopArrivalUT.ToString("R", CultureInfo.InvariantCulture));
            if (Data != null) node.AddNode("DATA").AddNode(Data.CreateCopy());
        }

        protected override void LoadPayload(ConfigNode node)
        {
            Guid.TryParse(node.GetValue("id"), out Id);
            string stop = node.GetValue("stopArrival");
            if (stop != null && double.TryParse(stop, NumberStyles.Float, CultureInfo.InvariantCulture, out double ut)) StopArrivalUT = ut;
            ConfigNode[] data = node.GetNode("DATA")?.GetNodes();
            Data = data != null && data.Length > 0 ? data[0].CreateCopy() : null;
        }
    }
}
