using System.Globalization;
using KSP.Localization;

namespace LightLag
{
    /// <summary>
    /// Science Relay's Transfer of one result to another vessel (<see cref="ScienceRelayHooks"/>).
    /// When it arrives, the data, found again by subject on the same part module, is sent the way
    /// Science Relay sends it, with the boost and transmit value worked out at the click.
    /// </summary>
    public class RelayCommand : QueuedCommand
    {
        public const string Name = "ScienceRelay";

        public PartRef Module;
        public string SubjectId;
        public string DataTitle;
        /// <summary>The target vessel's <c>persistentId</c>.</summary>
        public uint TargetId;
        public string TargetName;
        public float Boost;
        public float XmitScalar;

        public override string TypeName => Name;

        public override string Label => Localizer.Format("#LightLag_Command_ScienceRelay", DataTitle, TargetName);

        public override string Execute(Vessel vessel)
        {
            Part part = Module.FindPart(vessel);
            PartModule module = Module.FindModule(part);
            if (module == null) return Localizer.Format("#LightLag_Error_PartGone");
            var container = module as IScienceDataContainer;
            ScienceData data = ScienceCommand.Find(container, SubjectId);
            if (data == null) return Localizer.Format("#LightLag_Error_NoData");
            if (!FlightGlobals.FindVessel(TargetId, out Vessel target) || target == null)
                return Localizer.Format("#LightLag_Error_TargetGone", TargetName);
            return ScienceRelayHooks.Transfer(vessel, part, container, data, target, Boost, XmitScalar);
        }

        protected override void SavePayload(ConfigNode node)
        {
            node.AddValue("subject", SubjectId);
            node.AddValue("title", DataTitle);
            node.AddValue("target", TargetId);
            node.AddValue("targetName", TargetName);
            node.AddValue("boost", Boost.ToString("R", CultureInfo.InvariantCulture));
            node.AddValue("xmit", XmitScalar.ToString("R", CultureInfo.InvariantCulture));
            Module.Save(node.AddNode("TARGET"));
        }

        protected override void LoadPayload(ConfigNode node)
        {
            SubjectId = node.GetValue("subject");
            DataTitle = node.GetValue("title") ?? SubjectId;
            uint.TryParse(node.GetValue("target"), NumberStyles.Integer, CultureInfo.InvariantCulture, out TargetId);
            TargetName = node.GetValue("targetName") ?? "?";
            float.TryParse(node.GetValue("boost"), NumberStyles.Float, CultureInfo.InvariantCulture, out Boost);
            float.TryParse(node.GetValue("xmit"), NumberStyles.Float, CultureInfo.InvariantCulture, out XmitScalar);
            ConfigNode target = node.GetNode("TARGET");
            if (target != null && PartRef.TryLoad(target, out PartRef module)) Module = module;
            else Module = new PartRef { ModuleIndex = -1 };
        }

        internal override bool IsValid => !string.IsNullOrEmpty(SubjectId) && TargetId != 0 && Module.ModuleIndex >= 0;
    }
}
