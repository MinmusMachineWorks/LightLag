using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.UI.Screens.Flight.Dialogs;

namespace LightLag
{
    /// <summary>
    /// Science Relay's Transfer button (a button it adds to the science results dialog, Review
    /// Data, that transmits data to another vessel). Applied only when Science Relay is loaded;
    /// everything is reached by reflection, so there's no build dependency.
    ///
    /// A prefix on its <c>ScienceRelay.transferToVessel(ScienceRelayData)</c>, which only the
    /// buttons of its target list (and its transmit warning's confirm button) call, so every call
    /// is the player's. When delay applies to the sending vessel, each page it would send (one, or
    /// every page with "Transmit all") becomes a <see cref="RelayCommand"/>, the results dialog is
    /// closed as Science Relay closes it, and the call is skipped: the data stays on board until
    /// the command arrives. With no delay, or a page whose data can't be found on a part module,
    /// Science Relay runs as usual.
    /// </summary>
    internal static class ScienceRelayHooks
    {
        private const string TypeName = "ScienceRelay.ScienceRelay";

        private static FieldInfo _transferAll, _resultsDialog, _currentPage, _queuedData;
        private static MethodInfo _signalBoost;
        private static FieldInfo _dataField, _hostField, _boostField, _sourceField, _targetField;
        internal static System.Type RelayType, DataType;

        /// <summary>Patches Science Relay if it's loaded. Returns null without it, else whether the patch applied.</summary>
        internal static bool? Apply(Harmony harmony)
        {
            bool loaded = false;
            foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
                if (a.name == "ScienceRelay") { loaded = true; break; }
            if (!loaded) return null;

            RelayType = AccessTools.TypeByName(TypeName);
            DataType = AccessTools.TypeByName("ScienceRelay.ScienceRelayData");
            if (RelayType == null || DataType == null)
            {
                Log.Error("Science Relay is loaded but its types weren't found; its transfers aren't delayed");
                return false;
            }
            _transferAll = AccessTools.Field(RelayType, "transferAll");
            _resultsDialog = AccessTools.Field(RelayType, "resultsDialog");
            _currentPage = AccessTools.Field(RelayType, "currentPage");
            _queuedData = AccessTools.Field(RelayType, "queuedData");
            _signalBoost = AccessTools.Method(RelayType, "signalBoost", new[] { typeof(float), typeof(Vessel), typeof(ScienceData), typeof(float) });
            _dataField = AccessTools.Field(DataType, "_data");
            _hostField = AccessTools.Field(DataType, "_host");
            _boostField = AccessTools.Field(DataType, "_boost");
            _sourceField = AccessTools.Field(DataType, "_source");
            _targetField = AccessTools.Field(DataType, "_target");
            if (_transferAll == null || _resultsDialog == null || _currentPage == null || _queuedData == null || _signalBoost == null
                || _dataField == null || _hostField == null || _boostField == null || _sourceField == null || _targetField == null)
            {
                Log.Error("Science Relay's fields or methods weren't found; its transfers aren't delayed");
                return false;
            }
            return Bootstrap.Patch(harmony, TypeName + ":transferToVessel", parameters: new[] { DataType },
                prefix: new HarmonyMethod(typeof(ScienceRelayHooks), nameof(TransferPrefix)));
        }

        /// <summary>Prefix on <c>transferToVessel</c>: false when the transfer was queued or blocked.</summary>
        public static bool TransferPrefix(object __instance, object RelayData)
        {
            var source = _sourceField.GetValue(RelayData) as Vessel;
            var target = _targetField.GetValue(RelayData) as Vessel;
            var host = _hostField.GetValue(RelayData) as Part;
            var data = _dataField.GetValue(RelayData) as ScienceData;
            if (source == null || target == null || host == null || data == null || !DelayService.Applies(source)) return true;

            // The pages Science Relay would send, worked out as it does.
            var dialog = _resultsDialog.GetValue(__instance) as ExperimentsResultDialog;
            var pages = new List<RelayCommand>();
            if ((bool)_transferAll.GetValue(__instance))
            {
                if (dialog == null) return true;
                float boost = (float)_boostField.GetValue(RelayData);
                for (int i = dialog.pages.Count - 1; i >= 0; i--)
                {
                    ExperimentResultDialogPage page = dialog.pages[i];
                    if (page?.pageData == null || page.host == null) continue;
                    float pageBoost = (float)_signalBoost.Invoke(__instance, new object[] { boost + 1f, target, page.pageData, page.xmitDataScalar });
                    RelayCommand command = Create(page.host, page.pageData, target, pageBoost, page.xmitDataScalar);
                    if (command == null) return true;
                    pages.Add(command);
                }
            }
            else
            {
                var page = _currentPage.GetValue(__instance) as ExperimentResultDialogPage;
                if (page == null) return true;
                RelayCommand command = Create(host, data, target, (float)_boostField.GetValue(RelayData), page.xmitDataScalar);
                if (command == null) return true;
                pages.Add(command);
            }
            if (pages.Count == 0) return true;

            if (!CommandHooks.TryQueue(source, pages[0])) return true;
            for (int i = 1; i < pages.Count; i++) CommandHooks.TryQueue(source, pages[i]);
            if (dialog != null) dialog.Dismiss();
            return false;
        }

        private static RelayCommand Create(Part host, ScienceData data, Vessel target, float boost, float xmitScalar)
        {
            List<IScienceDataContainer> containers = host.FindModulesImplementing<IScienceDataContainer>();
            foreach (IScienceDataContainer container in containers)
            {
                if (!(container is PartModule module) || ScienceCommand.Find(container, data.subjectID) == null) continue;
                return new RelayCommand
                {
                    Module = PartRef.Of(host, module),
                    SubjectId = data.subjectID,
                    DataTitle = string.IsNullOrEmpty(data.title) ? data.subjectID : data.title,
                    TargetId = target.persistentId,
                    TargetName = target.GetDisplayName(),
                    Boost = boost,
                    XmitScalar = xmitScalar,
                };
            }
            Log.Warn($"Science Relay: {data.subjectID} isn't on a part module of {host.partInfo?.name}; transferring it now");
            return null;
        }

        /// <summary>
        /// Science Relay's transfer of one page, done on board when a <see cref="RelayCommand"/>
        /// arrives: the steps of its <c>transferToVessel</c> for that page, so its own completion
        /// handler (<c>GameEvents.OnTriggeredDataTransmission</c>) delivers the data to the target.
        /// Like Science Relay's list, it doesn't check the target is still reachable. Returns an
        /// error text, or null.
        /// </summary>
        internal static string Transfer(Vessel source, Part host, IScienceDataContainer container, ScienceData data,
            Vessel target, float boost, float xmitScalar)
        {
            // Science Relay delivers the data only if the sender is still the active vessel when
            // the transmission ends; otherwise it's lost. So the transfer stays on board instead.
            if (source != FlightGlobals.ActiveVessel) return KSP.Localization.Localizer.Format("#LightLag_Error_RelayNotActive");
            object relay = RelayType != null ? UnityEngine.Object.FindObjectOfType(RelayType) : null;
            if (relay == null) return KSP.Localization.Localizer.Format("#LightLag_Error_Unavailable");

            IScienceDataTransmitter transmitter = ScienceUtil.GetBestTransmitter(source);
            if (transmitter == null) return KSP.Localization.Localizer.Format("#LightLag_Error_NoTransmitter");

            object entry = System.Activator.CreateInstance(DataType);
            _dataField.SetValue(entry, data);
            _hostField.SetValue(entry, host);
            _boostField.SetValue(entry, boost);
            _sourceField.SetValue(entry, source);
            _targetField.SetValue(entry, target);

            data.baseTransmitValue = xmitScalar;
            data.triggered = true;
            transmitter.TransmitData(new List<ScienceData> { data });
            (_queuedData.GetValue(relay) as IList)?.Add(entry);
            container.DumpData(data);
            return null;
        }
    }
}
