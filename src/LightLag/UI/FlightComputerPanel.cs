using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KSP.Localization;
using KSP.UI;
using KSP.UI.TooltipTypes;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightLag
{
    /// <summary>
    /// The flight computer: the active vessel's signal and command queue, in LightLag's own
    /// "mission console" look (black glass, monospace, signal green, amber for what's on its
    /// way). Built in code with uGUI on KSP's app canvas, so it follows the UI and app scale,
    /// hides with the UI (F2), and takes clicks over it. Opened from the signal bar
    /// (<see cref="SignalBarWidget"/>), which also drives <see cref="Refresh"/>.
    ///
    /// Shows the delay and the control path hop by hop; the <see cref="ContactPredictor"/>'s
    /// estimate of the next contact (no signal) or signal loss, with a button that warps there
    /// with stock's warp-to; whether stick and throttle input is still arriving and until when
    /// (it can't be cancelled), each queued command with its label (wrapped to three lines, with
    /// a tooltip when it's longer), its countdown, a warp button (to just before it runs) and an
    /// abort button (an abort is itself a signal, so it's allowed only if it can arrive before
    /// the command runs), the commands that
    /// have run and are still executing (an autopilot a mod's command started) with a Stop button
    /// (a stop is a signal too: it takes the delay to arrive, and needs a signal to send), and the
    /// vessel's extra delay (typed, stepped by 1 s, 10 s or a minute, or zeroed).
    /// </summary>
    internal class FlightComputerPanel
    {
        private const string InputLock = "LightLag_FlightComputer";
        private readonly ClickBlock _clicks = new ClickBlock("LightLag_FlightComputer_Clicks");
        private const float Width = 440f;
        /// <summary>The signal estimate's column, top right beside the delay and path.</summary>
        private const float EstimateWidth = 190f;

        internal static readonly Color Green = new Color(0.49f, 1f, 0.54f);
        private static readonly Color Dim = new Color(0.31f, 0.68f, 0.36f);
        private static readonly Color Amber = new Color(1f, 0.71f, 0.28f);
        private static readonly Color Red = new Color(1f, 0.48f, 0.48f);
        private static readonly Color Glass = new Color(0.043f, 0.059f, 0.047f, 0.95f);
        private static readonly Color Border = new Color(0.184f, 0.42f, 0.227f);
        private static readonly Color Line = new Color(0.118f, 0.239f, 0.141f);
        private static readonly Color RowGlass = new Color(0.063f, 0.102f, 0.071f, 1f);
        private static readonly Color AbortGlass = new Color(0.3f, 0.09f, 0.09f, 1f);
        private static readonly Color Disabled = new Color(0.35f, 0.4f, 0.36f);
        /// <summary>A hop's time in the control path: a cooler green than the names, so it reads apart from them.</summary>
        private static readonly Color HopTime = new Color(0.55f, 0.85f, 0.8f);
        private static readonly Color WarpGlass = new Color(0.07f, 0.2f, 0.1f, 1f);

        /// <summary>Warp stops this long before a contact or a command runs.</summary>
        private const double WarpLead = 10.0;
        /// <summary>Before a loss, warp also leaves time for a last command to arrive: the delay plus this.</summary>
        private const double LossLead = 30.0;

        /// <summary>Where the window sits (top-left corner, from the canvas's top-left), kept for the session.</summary>
        private static Vector2 _position = new Vector2(260f, -90f);
        private static TMP_FontAsset _font;

        private readonly Tooltip_Text _tooltipPrefab;
        private GameObject _root;
        private RectTransform _rect;
        private Image _titleIcon;
        private string _titleName;
        private TextMeshProUGUI _title, _queued, _delay, _contact, _distance, _input, _empty;
        private GameObject _contactRow;
        private Button _contactWarp;
        private TooltipController_Text _contactTip;
        private string _contactTipText;
        private ContactPredictor _predictor;
        private double _delayNow;
        private RectTransform _rows, _execRows, _path;
        private readonly List<PathNode> _pathNodes = new List<PathNode>();
        private readonly List<TextMeshProUGUI> _pathHops = new List<TextMeshProUGUI>();

        /// <summary>A node of the control path: its map icon and name.</summary>
        private sealed class PathNode
        {
            public GameObject Root;
            public Image Icon;
            public TextMeshProUGUI Name;
        }
        private GameObject _execLabel;
        private readonly Dictionary<ExternalCommand, Row> _execRowFor = new Dictionary<ExternalCommand, Row>();
        private TMP_InputField _extra;
        private readonly Dictionary<QueuedCommand, Row> _rowFor = new Dictionary<QueuedCommand, Row>();
        private Guid _vesselId;

        private sealed class Row
        {
            public GameObject Root;
            public TextMeshProUGUI Label, Countdown, AbortText, WarpText;
            public Button Abort, Warp;
            public LayoutElement LabelLayout;
            public TooltipController_Text Tip;
        }

        public FlightComputerPanel(Tooltip_Text tooltipPrefab) => _tooltipPrefab = tooltipPrefab;

        public bool Visible => _root != null && _root.activeSelf;

        public void Toggle()
        {
            if (Visible) Close();
            else Open();
        }

        public void Open()
        {
            if (_root == null && !Build()) return;
            _root.SetActive(true);
            _rect.SetAsLastSibling();
            _vesselId = Guid.Empty;
            Refresh(FlightGlobals.ActiveVessel, null);
        }

        public void Close()
        {
            if (_root != null) _root.SetActive(false);
            InputLockManager.RemoveControlLock(InputLock);
        }

        public void Destroy()
        {
            InputLockManager.RemoveControlLock(InputLock);
            _clicks.Release();
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
        }

        /// <summary>
        /// Every frame: typing in the extra delay field mustn't stage the vessel or toggle its groups,
        /// and a click on the panel mustn't reach the map's orbit under it (<see cref="ClickBlock"/>).
        /// </summary>
        public void UpdateLock()
        {
            _clicks.Update(_rect);
            if (Visible && _extra != null && _extra.isFocused)
                InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT, InputLock);
            else
                InputLockManager.RemoveControlLock(InputLock);
        }

        public void Refresh(Vessel vessel, ContactPredictor contact)
        {
            if (!Visible) return;
            LightLagVessel module = LightLagVessel.For(vessel);
            if (module == null) return;
            double now = Planetarium.GetUniversalTime();
            DelayStatus.State state = DelayStatus.Of(vessel, out double delay);

            if (vessel.id != _vesselId)
            {
                _vesselId = vessel.id;
                _titleName = vessel.vesselName;
                _title.text = Localizer.Format("#LightLag_Console_Title", InlineSpace + _titleName);
                if (!_extra.isFocused) _extra.text = module.ExtraDelay.ToString("0.###", CultureInfo.InvariantCulture);
            }
            _titleIcon.sprite = VesselIcon(vessel.vesselType);
            PlaceInlineIcon(_title, _titleIcon, _titleName);

            int queued = module.Queue.ShownCount;
            _queued.text = queued > 0 ? Localizer.Format("#LightLag_Console_Queued", queued) : "";

            switch (state)
            {
                case DelayStatus.State.Delay:
                    _delay.text = Localizer.Format("#LightLag_Console_Delay", DelayService.Format(delay));
                    _delay.color = Green;
                    break;
                case DelayStatus.State.NoSignal:
                    _delay.text = Localizer.Format("#LightLag_Console_NoSignal");
                    _delay.color = Red;
                    break;
                case DelayStatus.State.Local:
                    _delay.text = Localizer.Format("#LightLag_Console_Local");
                    _delay.color = Green;
                    break;
                default:
                    _delay.text = Localizer.Format("#LightLag_Console_NoDelay");
                    _delay.color = Green;
                    break;
            }
            SetPath(vessel, state == DelayStatus.State.Delay);
            _delayNow = delay;
            SetContact(state == DelayStatus.State.NoSignal || state == DelayStatus.State.Delay ? contact : null, now);

            // Stick and throttle are analog: holding a key sends a stream of changes, so they're
            // one line (still arriving, and until when), not a list of commands.
            FlyByWireDelay input = module.Input;
            bool arriving = input != null && input.PendingCount > 0;
            _input.gameObject.SetActive(arriving);
            if (arriving)
                _input.text = Localizer.Format("#LightLag_Console_Input", DelayService.Format(Math.Max(0, input.LastArrivalUT - now)));

            RefreshExecuting(module, now, double.IsInfinity(delay) ? double.PositiveInfinity : delay);
            RefreshRows(vessel, module, now, double.IsInfinity(delay) ? double.PositiveInfinity : delay);
            _empty.gameObject.SetActive(queued == 0);
        }

        /// <summary>
        /// The signal estimate, for the flight computer and the signal bar's tooltip (which leaves
        /// the explanation to the flight computer). With no
        /// signal: the next contact (AoS). With one: when it's lost (LoS). Or that neither is
        /// expected within the search, or that it's still looking. Null when there's nothing to
        /// say, including when the estimate is off (RealAntennas mode). The station or vessel an
        /// AoS is through is in <see cref="ContactTip"/>.
        /// </summary>
        internal static string ContactText(ContactPredictor contact)
        {
            if (contact == null) return null;
            string kind = contact.Contact ? "Contact" : "Loss";
            switch (contact.Result)
            {
                case ContactPredictor.Status.Found:
                    double wait = Math.Max(0, contact.ChangeUT - Planetarium.GetUniversalTime());
                    return Localizer.Format($"#LightLag_{kind}_Found", WholeSeconds(wait));
                case ContactPredictor.Status.NotFound:
                    return Localizer.Format($"#LightLag_{kind}_NotFound", DelayService.Format(contact.Horizon));
                default:
                    return contact.Searching ? Localizer.Format($"#LightLag_{kind}_Searching") : null;
            }
        }

        /// <summary>The estimate's time: <see cref="DelayService.Format"/>, but whole seconds under a minute.</summary>
        private static string WholeSeconds(double seconds) =>
            seconds < 60.0 ? $"{(int)seconds} s" : DelayService.Format(seconds);

        /// <summary>
        /// For the estimate's tooltip in the flight computer: the station or vessel an AoS is through, then what the estimate means
        /// (AoS or LoS) and what it assumes. Null when there's no estimate to explain.
        /// </summary>
        internal static string ContactTip(ContactPredictor contact)
        {
            if (contact == null || (contact.Result != ContactPredictor.Status.Found && contact.Result != ContactPredictor.Status.NotFound)) return null;
            string via = contact.Contact && contact.Result == ContactPredictor.Status.Found && contact.Via != null
                ? Localizer.Format("#LightLag_Contact_Via", contact.Via) + "\n" : "";
            return via + Localizer.Format(contact.Contact ? "#LightLag_Contact_Tip" : "#LightLag_Loss_Tip") + "\n" + Localizer.Format("#LightLag_Contact_Caveat");
        }

        /// <summary>
        /// Where the warp button warps to: just before the contact, or before the loss with time
        /// left for a command sent then to arrive. NaN when there's no estimate.
        /// </summary>
        private static double WarpTarget(ContactPredictor contact, double delay)
        {
            if (contact == null || contact.Result != ContactPredictor.Status.Found) return double.NaN;
            return contact.Contact ? contact.ChangeUT - WarpLead : contact.ChangeUT - delay - LossLead;
        }

        private void SetContact(ContactPredictor contact, double now)
        {
            _predictor = contact;
            string text = ContactText(contact);
            _contactRow.SetActive(text != null);
            if (text == null) return;
            _contact.text = text;
            string tip = ContactTip(contact);
            if (_contactTip != null && tip != _contactTipText)
            {
                _contactTipText = tip;
                _contactTip.SetText(Tooltips.Wrap(tip ?? ""));
                _contactTip.enabled = tip != null;
            }
            double target = WarpTarget(contact, double.IsInfinity(_delayNow) ? 0 : _delayNow);
            _contactWarp.gameObject.SetActive(!double.IsNaN(target) && target > now + 1.0);
        }

        /// <summary>Stock's warp-to, as the map's "Warp Here" uses: it speeds up and slows down by itself.</summary>
        private static void WarpTo(double ut, string what)
        {
            if (TimeWarp.fetch == null) return;
            Log.Info($"warping to {what}, {DelayService.Format(ut - Planetarium.GetUniversalTime())} ahead");
            TimeWarp.fetch.WarpTo(ut);
        }

        /// <summary>
        /// The control path, one node per line from the vessel down to the end: each node's map
        /// icon and name, and between them a line for each hop, with a bar under the icons and
        /// that hop's share of the delay to its right, in its own color so it doesn't read as
        /// part of a name. Rows are reused from refresh to refresh.
        /// </summary>
        private void SetPath(Vessel vessel, bool show)
        {
            CommNet.CommPath path = show ? DelayService.CommandPath(vessel) : null;
            bool any = path != null && path.Count > 0;
            _path.gameObject.SetActive(any);
            _distance.gameObject.SetActive(any);
            if (!any) return;

            double speed = DelayService.SpeedOfLight * (LightLagParams.Current?.lightSpeedMultiplier ?? 1.0);
            string bar = ColorUtility.ToHtmlStringRGB(Dim);
            string time = ColorUtility.ToHtmlStringRGB(HopTime);
            var nodes = new List<(string name, Sprite icon)>();
            var hops = new List<string>();
            double meters = 0;
            for (int i = 0; i < path.Count; i++)
            {
                CommNet.CommLink link = path[i];
                if (link?.a == null || link.b == null) continue;
                double hop = (link.a.position - link.b.position).magnitude;
                meters += hop;
                if (nodes.Count == 0)
                    nodes.Add(i == 0 ? (vessel.vesselName, VesselIcon(vessel.vesselType)) : (Localizer.Format(link.a.displayName), NodeIcon(link.a)));
                hops.Add($"<color=#{bar}><pos={IconBar}>|</color><color=#{time}><pos={IconSize + IconGap}>{DelayService.Format(hop / speed)}</color>");
                nodes.Add((Localizer.Format(link.b.displayName), NodeIcon(link.b)));
            }

            while (_pathNodes.Count < nodes.Count) _pathNodes.Add(NewPathNode());
            while (_pathHops.Count < hops.Count) _pathHops.Add(Text("Hop", _path, "", 11f, Green));
            int sibling = 0;
            for (int i = 0; i < _pathNodes.Count; i++)
            {
                PathNode node = _pathNodes[i];
                bool used = i < nodes.Count;
                node.Root.SetActive(used);
                if (!used) continue;
                node.Root.transform.SetSiblingIndex(sibling++);
                if (node.Name.text != nodes[i].name) node.Name.text = nodes[i].name;
                node.Icon.sprite = nodes[i].icon;
                node.Icon.enabled = nodes[i].icon != null;
                if (i < hops.Count)
                {
                    _pathHops[i].gameObject.SetActive(true);
                    _pathHops[i].transform.SetSiblingIndex(sibling++);
                    if (_pathHops[i].text != hops[i]) _pathHops[i].text = hops[i];
                }
            }
            for (int i = hops.Count; i < _pathHops.Count; i++) _pathHops[i].gameObject.SetActive(false);
            _distance.text = Localizer.Format(path.Count == 1 ? "#LightLag_Console_Distance1" : "#LightLag_Console_Distance", (meters / 1000.0).ToString("N0", CultureInfo.CurrentCulture), path.Count);
        }

        private const int IconSize = 16;
        private const int IconGap = 6;
        /// <summary>Where a hop's bar sits: under the middle of the icons.</summary>
        private const int IconBar = 6;

        /// <summary>Room left before a name in running text for its icon (<see cref="PlaceInlineIcon"/>).</summary>
        private const string InlineSpace = "<space=21>";
        private const float InlineIconSize = 14f;

        /// <summary>An icon drawn over a text, outside its layout, for <see cref="PlaceInlineIcon"/>.</summary>
        private static Image InlineIcon(TextMeshProUGUI text)
        {
            GameObject go = Group("Icon", text.transform);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            var rect = (RectTransform)go.transform;
            rect.sizeDelta = new Vector2(InlineIconSize, InlineIconSize);
            var icon = go.AddComponent<Image>();
            icon.color = Green;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            go.SetActive(false);
            return icon;
        }

        /// <summary>
        /// Puts <paramref name="icon"/> in the <see cref="InlineSpace"/> before <paramref name="name"/>
        /// in <paramref name="text"/>, wherever wrapping put it; hidden when the name isn't in the text,
        /// is cut off, or has no icon.
        /// </summary>
        private static void PlaceInlineIcon(TextMeshProUGUI text, Image icon, string name)
        {
            int source = name == null || icon.sprite == null ? -1 : text.text.IndexOf(InlineSpace + name, StringComparison.Ordinal);
            if (source < 0)
            {
                icon.gameObject.SetActive(false);
                return;
            }
            source += InlineSpace.Length;
            text.ForceMeshUpdate();
            TMP_TextInfo info = text.textInfo;
            for (int i = 0; i < info.characterCount; i++)
            {
                TMP_CharacterInfo ch = info.characterInfo[i];
                if (ch.index < source) continue;
                if (ch.index > source || !ch.isVisible)
                    break;
                TMP_LineInfo line = info.lineInfo[ch.lineNumber];
                var rect = (RectTransform)icon.transform;
                RectTransform parent = text.rectTransform;
                rect.anchorMin = rect.anchorMax = parent.pivot;
                rect.anchoredPosition = new Vector2(ch.bottomLeft.x - InlineIconSize / 2f - 4f, (line.ascender + line.descender) / 2f);
                icon.gameObject.SetActive(true);
                return;
            }
            icon.gameObject.SetActive(false);
        }

        private PathNode NewPathNode()
        {
            var node = new PathNode { Root = Group("Node", _path) };
            Horizontal(node.Root, IconGap, new RectOffset(0, 0, 0, 0)).childAlignment = TextAnchor.MiddleLeft;
            GameObject icon = Group("Icon", node.Root.transform);
            Size(icon, IconSize, IconSize);
            node.Icon = icon.AddComponent<Image>();
            node.Icon.color = Green;
            node.Icon.preserveAspect = true;
            node.Icon.raycastTarget = false;
            node.Name = Text("Name", node.Root.transform, "", 13f, Green);
            node.Name.enableWordWrapping = true;
            LayoutElement layout = node.Name.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = 0f;
            layout.flexibleWidth = 1f;
            return node;
        }

        private static Sprite[] _mapIcons;

        /// <summary>The map view's node icons (stock's <c>MapNode</c> prefab), or null outside flight.</summary>
        private static Sprite[] MapIcons
        {
            get
            {
                if (_mapIcons == null && MapView.fetch != null && MapView.UINodePrefab != null)
                    _mapIcons = HarmonyLib.Traverse.Create(MapView.UINodePrefab).Field("iconSprites").GetValue<Sprite[]>();
                return _mapIcons;
            }
        }

        private static Sprite MapIcon(int index)
        {
            Sprite[] icons = MapIcons;
            return icons != null && index >= 0 && index < icons.Length ? icons[index] : null;
        }

        /// <summary>The map view's icon for a vessel type (stock's <c>MapNode.GetIconIndex</c>).</summary>
        private static Sprite VesselIcon(VesselType type)
        {
            switch (type)
            {
                case VesselType.Debris: return MapIcon(7);
                case VesselType.SpaceObject: return MapIcon(21);
                case VesselType.Probe: return MapIcon(18);
                case VesselType.Rover: return MapIcon(19);
                case VesselType.Lander: return MapIcon(14);
                case VesselType.Ship: return MapIcon(20);
                case VesselType.Station: return MapIcon(0);
                case VesselType.Base: return MapIcon(5);
                case VesselType.EVA: return MapIcon(13);
                case VesselType.Flag: return MapIcon(11);
                case VesselType.Plane: return MapIcon(23);
                case VesselType.Relay: return MapIcon(24);
                case VesselType.DeployedScienceController: return MapIcon(28);
                case VesselType.DeployedGroundPart: return MapIcon(29);
                default: return MapIcon(22);
            }
        }

        /// <summary>A path node's icon: the KSC site icon for a ground station, else its vessel's type icon.</summary>
        private static Sprite NodeIcon(CommNet.CommNode node)
        {
            if (node.isHome) return MapIcon(27);
            foreach (Vessel v in FlightGlobals.Vessels)
                if (v != null && v.connection != null && v.connection.Comm == node) return VesselIcon(v.vesselType);
            return null;
        }

        private void RefreshRows(Vessel vessel, LightLagVessel module, double now, double delay)
        {
            List<QueuedCommand> commands = module.Queue.Commands.Where(CommandQueue.Shown).ToList();
            foreach (QueuedCommand gone in _rowFor.Keys.Where(c => !commands.Contains(c)).ToList())
            {
                UnityEngine.Object.Destroy(_rowFor[gone].Root);
                _rowFor.Remove(gone);
            }
            for (int i = 0; i < commands.Count; i++)
            {
                QueuedCommand command = commands[i];
                if (!_rowFor.TryGetValue(command, out Row row))
                {
                    row = NewRow(vessel, command);
                    _rowFor[command] = row;
                }
                row.Root.transform.SetSiblingIndex(i);
                SetLabel(row, command.Saveable ? command.Label : Localizer.Format("#LightLag_Queue_NotSaved", command.Label));

                if (command.CancelPending)
                {
                    row.Countdown.text = Localizer.Format("#LightLag_Console_Aborting", DelayService.Format(Math.Max(0, command.CancelArrivalUT - now)));
                    row.Countdown.color = Red;
                }
                else if (now < command.ArrivalUT)
                {
                    row.Countdown.text = Localizer.Format("#LightLag_Console_Arrives", DelayService.Format(command.ArrivalUT - now));
                    row.Countdown.color = Amber;
                }
                else
                {
                    row.Countdown.text = Localizer.Format("#LightLag_Console_Held", DelayService.Format(Math.Max(0, command.ExecuteUT - now)));
                    row.Countdown.color = Green;
                }
                bool canWarp = !command.CancelPending && command.ExecuteUT - WarpLead > now + 1.0;
                row.Warp.interactable = canWarp;
                row.WarpText.color = canWarp ? Green : Disabled;

                bool canAbort = CommandQueue.CanCancel(command, now, delay);
                row.Abort.interactable = canAbort;
                row.AbortText.color = canAbort ? Red : Disabled;
            }
        }

        private void RefreshExecuting(LightLagVessel module, double now, double delay)
        {
            IReadOnlyList<ExternalCommand> commands = module.Queue.Executing;
            foreach (ExternalCommand gone in _execRowFor.Keys.Where(c => !commands.Contains(c)).ToList())
            {
                UnityEngine.Object.Destroy(_execRowFor[gone].Root);
                _execRowFor.Remove(gone);
            }
            _execLabel.SetActive(commands.Count > 0);
            for (int i = 0; i < commands.Count; i++)
            {
                ExternalCommand command = commands[i];
                if (!_execRowFor.TryGetValue(command, out Row row))
                {
                    row = NewExecutingRow(command);
                    _execRowFor[command] = row;
                }
                row.Root.transform.SetSiblingIndex(i);
                SetLabel(row, command.Label);
                if (command.StopPending)
                {
                    row.Countdown.text = Localizer.Format("#LightLag_Console_Stopping", DelayService.Format(Math.Max(0, command.StopArrivalUT - now)));
                    row.Countdown.color = Red;
                }
                else
                {
                    row.Countdown.text = Localizer.Format("#LightLag_Console_Running");
                    row.Countdown.color = Green;
                }
                row.Abort.gameObject.SetActive(command.Stoppable);
                bool canStop = CommandQueue.CanStop(command, delay);
                row.Abort.interactable = canStop;
                row.AbortText.color = canStop ? Red : Disabled;
            }
        }

        /// <summary>An executing command's row: green bar, label, state, and Stop.</summary>
        private Row NewExecutingRow(ExternalCommand command)
        {
            var row = new Row();
            GameObject root = Panel("Executing", _execRows, RowGlass);
            row.Root = root;
            HorizontalLayoutGroup h = Horizontal(root, 6f, new RectOffset(0, 4, 3, 3));
            h.childAlignment = TextAnchor.MiddleLeft;

            GameObject bar = Panel("Bar", root.transform, Green);
            Size(bar, 2f, 18f);

            AddLabel(row, root.transform);

            row.Countdown = Text("State", root.transform, "", 13f, Green);
            row.Countdown.alignment = TextAlignmentOptions.MidlineRight;

            row.Abort = Button("Stop", root.transform, Localizer.Format("#LightLag_Console_Stop"), AbortGlass, Red, out row.AbortText);
            row.Abort.onClick.AddListener(() =>
            {
                Vessel v = FlightGlobals.ActiveVessel;
                double delay = DelayService.GetDelay(v);
                if (!CommandQueue.CanStop(command, delay)) return;
                command.StopArrivalUT = Planetarium.GetUniversalTime() + delay;
                Log.Info($"stop sent for '{command.Label}' on {v.vesselName}, arrives in {delay:0.###} s");
            });
            return row;
        }

        /// <summary>A row label wraps to this many lines, then ends in an ellipsis; its tooltip shows the rest.</summary>
        private const int LabelLines = 3;

        /// <summary>
        /// A row's label: it takes the width the countdown and buttons leave (its own preferred
        /// width is ignored, so a long label wraps instead of pushing them out), and its tooltip
        /// shows the whole text when it's cut short.
        /// </summary>
        private void AddLabel(Row row, Transform parent)
        {
            row.Label = Text("Label", parent, "", 13f, Green, FontStyles.UpperCase);
            row.Label.enableWordWrapping = true;
            row.Label.overflowMode = TextOverflowModes.Ellipsis;
            row.LabelLayout = row.Label.gameObject.AddComponent<LayoutElement>();
            row.LabelLayout.minWidth = 0f;
            row.LabelLayout.preferredWidth = 0f;
            row.LabelLayout.flexibleWidth = 1f;
            row.LabelLayout.minHeight = row.LabelLayout.preferredHeight = 16f; // one line until SetLabel has a width
            if (_tooltipPrefab == null) return;
            row.Label.raycastTarget = true; // the tooltip needs the pointer to hit it
            row.Tip = row.Label.gameObject.AddComponent<TooltipController_Text>();
            row.Tip.prefab = _tooltipPrefab;
            row.Tip.RequireInteractable = false;
        }

        /// <summary>
        /// Sets a row's label, as tall as its text needs up to <see cref="LabelLines"/> lines at
        /// the width it has; past that it's cut with an ellipsis and the tooltip has it all.
        /// </summary>
        private static void SetLabel(Row row, string text)
        {
            TextMeshProUGUI label = row.Label;
            float width = label.rectTransform.rect.width;
            if (label.text != text) label.text = text;
            if (width <= 0f) return; // not laid out yet: the next refresh sizes it
            float line = label.GetPreferredValues("A", width, 0f).y;
            float needed = label.GetPreferredValues(text, width, 0f).y;
            float height = Mathf.Min(needed, line * LabelLines);
            if (!Mathf.Approximately(row.LabelLayout.preferredHeight, height))
                row.LabelLayout.minHeight = row.LabelLayout.preferredHeight = height;
            if (row.Tip == null) return;
            bool cut = needed > line * LabelLines + 0.5f;
            row.Tip.enabled = cut;
            if (cut) row.Tip.SetText(Tooltips.Wrap(text));
        }

        private Row NewRow(Vessel vessel, QueuedCommand command)
        {
            var row = new Row();
            GameObject root = Panel("Command", _rows, RowGlass);
            row.Root = root;
            HorizontalLayoutGroup h = Horizontal(root, 6f, new RectOffset(0, 4, 3, 3));
            h.childAlignment = TextAnchor.MiddleLeft;

            GameObject bar = Panel("Bar", root.transform, Amber);
            Size(bar, 2f, 18f);

            AddLabel(row, root.transform);

            row.Countdown = Text("Countdown", root.transform, "", 13f, Amber);
            row.Countdown.alignment = TextAlignmentOptions.MidlineRight;

            row.Warp = Button("Warp", root.transform, Localizer.Format("#LightLag_Console_Warp"), WarpGlass, Green, out row.WarpText);
            row.Warp.onClick.AddListener(() =>
            {
                double target = command.ExecuteUT - WarpLead;
                if (!command.CancelPending && target > Planetarium.GetUniversalTime() + 1.0) WarpTo(target, $"'{command.Label}'");
            });

            row.Abort = Button("Abort", root.transform, Localizer.Format("#LightLag_Console_Abort"), AbortGlass, Red, out row.AbortText);
            row.Abort.onClick.AddListener(() =>
            {
                Vessel v = FlightGlobals.ActiveVessel;
                double now = Planetarium.GetUniversalTime();
                double delay = DelayService.GetDelay(v);
                if (!CommandQueue.CanCancel(command, now, delay)) return;
                command.CancelArrivalUT = now + delay;
                Log.Info($"cancel sent for {command.TypeName} '{command.Label}' on {v.vesselName}, arrives in {delay:0.###} s");
            });
            return row;
        }

        private bool Build()
        {
            Canvas canvas = UIMasterController.Instance?.appCanvas;
            if (canvas == null) return false;
            if (_font == null) _font = FindFont();

            // Border: a green frame one pixel around the glass.
            _root = new GameObject("LightLagFlightComputer", typeof(RectTransform));
            _root.layer = canvas.gameObject.layer;
            _rect = (RectTransform)_root.transform;
            _rect.SetParent(canvas.transform, false);
            _rect.anchorMin = _rect.anchorMax = _rect.pivot = new Vector2(0f, 1f);
            _rect.anchoredPosition = _position;
            _rect.sizeDelta = new Vector2(Width, 100f);
            _root.AddComponent<Image>().color = Border;
            Vertical(_root, 0f, new RectOffset(1, 1, 1, 1));
            _root.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            GameObject glass = Panel("Glass", _rect, Glass);
            Vertical(glass, 5f, new RectOffset(10, 10, 6, 10));

            // Header: title, queued count, close. Dragging it moves the window.
            GameObject header = Group("Header", glass.transform);
            Horizontal(header, 8f, new RectOffset(0, 0, 0, 2)).childAlignment = TextAnchor.MiddleLeft;
            header.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            header.AddComponent<WindowDrag>().Target = _rect;
            _title = Text("Title", header.transform, "", 13f, Green, FontStyles.UpperCase);
            _title.overflowMode = TextOverflowModes.Ellipsis;
            _title.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            _titleIcon = InlineIcon(_title);
            _queued = Text("Queued", header.transform, "", 13f, Amber, FontStyles.UpperCase);
            CloseButton(header.transform).onClick.AddListener(Close);
            Rule(glass.transform);

            // Top: the delay and the path on the left, the signal estimate in a column on the right.
            GameObject top = Group("Top", glass.transform);
            Horizontal(top, 10f, new RectOffset(0, 0, 0, 0)).childAlignment = TextAnchor.UpperLeft;
            GameObject signal = Group("Signal", top.transform);
            Vertical(signal, 5f, new RectOffset(0, 0, 0, 0));
            LayoutElement signalLayout = signal.AddComponent<LayoutElement>();
            signalLayout.minWidth = signalLayout.preferredWidth = 0f;
            signalLayout.flexibleWidth = 1f;
            _delay = Text("Delay", signal.transform, "", 24f, Green);
            GameObject pathList = Group("Path", signal.transform);
            Vertical(pathList, 0f, new RectOffset(0, 0, 0, 0));
            _path = (RectTransform)pathList.transform;
            _distance = Text("Distance", signal.transform, "", 11f, Dim);

            // Signal estimate: AoS or LoS above its warp button, right-aligned; the tooltip says what it's through and assumes.
            _contactRow = Group("Contact", top.transform);
            VerticalLayoutGroup contactColumn = Vertical(_contactRow, 4f, new RectOffset(0, 0, 4, 0));
            contactColumn.childForceExpandWidth = false;
            contactColumn.childAlignment = TextAnchor.UpperRight;
            LayoutElement contactLayout = _contactRow.AddComponent<LayoutElement>();
            contactLayout.minWidth = contactLayout.preferredWidth = EstimateWidth;
            contactLayout.flexibleWidth = 0f; // its text is flexible, which would widen the column
            _contact = Text("Text", _contactRow.transform, "", 13f, Amber);
            _contact.enableWordWrapping = true;
            _contact.alignment = TextAlignmentOptions.TopRight;
            _contact.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            if (_tooltipPrefab != null)
            {
                _contact.raycastTarget = true; // the tooltip needs the pointer to hit it
                _contactTip = _contact.gameObject.AddComponent<TooltipController_Text>();
                _contactTip.prefab = _tooltipPrefab;
                _contactTip.RequireInteractable = false;
            }
            _contactWarp = Button("Warp", _contactRow.transform, Localizer.Format("#LightLag_Console_Warp"), WarpGlass, Green, out _);
            _contactWarp.onClick.AddListener(() =>
            {
                double target = WarpTarget(_predictor, double.IsInfinity(_delayNow) ? 0 : _delayNow);
                if (!double.IsNaN(target) && target > Planetarium.GetUniversalTime() + 1.0)
                    WarpTo(target, _predictor.Contact ? "the next contact" : "before the signal loss");
            });
            _input = Text("Input", glass.transform, "", 13f, Amber, FontStyles.UpperCase);

            _execLabel = Text("ExecutingLabel", glass.transform, Localizer.Format("#LightLag_Console_Executing"), 11f, Dim, FontStyles.UpperCase).gameObject;
            GameObject execRows = Group("ExecutingRows", glass.transform);
            Vertical(execRows, 3f, new RectOffset(0, 0, 0, 0));
            _execRows = (RectTransform)execRows.transform;

            Text("QueueLabel", glass.transform, Localizer.Format("#LightLag_Console_Queue"), 11f, Dim, FontStyles.UpperCase);
            GameObject rows = Group("Rows", glass.transform);
            Vertical(rows, 3f, new RectOffset(0, 0, 0, 0));
            _rows = (RectTransform)rows.transform;
            _empty = Text("Empty", glass.transform, Localizer.Format("#LightLag_Queue_Empty"), 13f, Dim, FontStyles.UpperCase);
            Rule(glass.transform);

            // Extra delay.
            GameObject extraRow = Group("ExtraDelay", glass.transform);
            Horizontal(extraRow, 8f, new RectOffset(0, 0, 0, 0)).childAlignment = TextAnchor.MiddleLeft;
            TextMeshProUGUI extraLabel = Text("Label", extraRow.transform, Localizer.Format("#LightLag_Queue_ExtraDelay"), 13f, Dim, FontStyles.UpperCase);
            extraLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            // Steps before the field, down then up, with 0 (zero it) between them; tighter padding keeps the row on one line.
            GameObject steps = Group("Steps", extraRow.transform);
            Horizontal(steps, 3f, new RectOffset(0, 0, 0, 0)).childAlignment = TextAnchor.MiddleRight;
            for (int i = 0; i < ExtraSteps.Length; i++)
            {
                if (i == ExtraSteps.Length / 2)
                {
                    Button zero = Button("Zero", steps.transform, "0", AbortGlass, Red, out _, StepPad);
                    zero.onClick.AddListener(() => SetExtraDelay(0));
                }
                double delta = ExtraSteps[i].Item2;
                Button step = Button("Step", steps.transform, ExtraSteps[i].Item1, WarpGlass, Green, out _, StepPad);
                step.onClick.AddListener(() => AdjustExtraDelay(delta));
            }

            // The field and its unit on the far right.
            _extra = InputField(extraRow.transform, 56f);
            _extra.onValueChanged.AddListener(text =>
            {
                LightLagVessel module = LightLagVessel.For(FlightGlobals.ActiveVessel);
                if (module != null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds >= 0)
                    module.ExtraDelay = seconds;
            });
            Text("Unit", extraRow.transform, Localizer.Format("#LightLag_Queue_Seconds"), 13f, Dim);
            if (_tooltipPrefab != null)
            {
                // Only over the label: the buttons and field have their own meaning.
                extraLabel.raycastTarget = true; // the tooltip needs the pointer to hit it
                var tip = extraLabel.gameObject.AddComponent<TooltipController_Text>();
                tip.prefab = _tooltipPrefab;
                tip.RequireInteractable = false;
                tip.SetText(Tooltips.Wrap(Localizer.Format("#LightLag_Queue_ExtraDelay_Tip")));
            }

            _root.SetActive(false);
            return true;
        }

        /// <summary>Horizontal padding of the extra delay's step and 0 buttons.</summary>
        private const int StepPad = 4;

        /// <summary>The extra delay's step buttons, down then up: label and seconds. The red 0 (zero it) goes between the halves.</summary>
        private static readonly (string, double)[] ExtraSteps =
        {
            ("-1m", -60), ("-10", -10), ("-1", -1), ("+1", 1), ("+10", 10), ("+1m", 60),
        };

        private void AdjustExtraDelay(double delta)
        {
            LightLagVessel module = LightLagVessel.For(FlightGlobals.ActiveVessel);
            if (module != null) SetExtraDelay(module.ExtraDelay + delta);
        }

        /// <summary>Sets the active vessel's extra delay (not below 0) and shows it in the field.</summary>
        private void SetExtraDelay(double seconds)
        {
            LightLagVessel module = LightLagVessel.For(FlightGlobals.ActiveVessel);
            if (module == null) return;
            module.ExtraDelay = Math.Max(0.0, Math.Round(seconds, 3));
            _extra.text = module.ExtraDelay.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // ---- building blocks ----

        private static bool IsMono(TMP_FontAsset font) => font.name.IndexOf("mono", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The characters past ASCII the panel draws: the hop dashes, the abort ×, the ∞ of no signal, the bar's ·.</summary>
        private const string Symbols = "—×∞·";

        /// <summary>A monospace font if the game has one loaded, else the default.</summary>
        private static TMP_FontAsset FindFont()
        {
            TMP_FontAsset[] fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            TMP_FontAsset mono = fonts.FirstOrDefault(IsMono);
            TMP_FontAsset font = mono ?? UnityEngine.Object.FindObjectOfType<KSP.UI.Screens.Flight.METDisplay>()?.text?.font ?? TMP_Settings.defaultFontAsset;
            Log.Info($"flight computer: font {font?.name ?? "none"} (of {fonts.Length} loaded{(mono == null ? ", none monospace" : "")})");
            if (mono != null) AddFallbacks(mono, fonts);
            return font;
        }

        /// <summary>
        /// KSP's monospace font lacks some of <see cref="Symbols"/>, which then draw as a missing
        /// glyph box: for each, a loaded font that has it (the default first) joins the monospace
        /// font's fallbacks, which TextMeshPro searches before its own. The font asset is shared,
        /// so DishNet's panels, which use the same font, get the same fallbacks.
        /// </summary>
        private static void AddFallbacks(TMP_FontAsset font, TMP_FontAsset[] fonts)
        {
            IEnumerable<TMP_FontAsset> donors = new[] { TMP_Settings.defaultFontAsset }.Concat(fonts).Where(f => f != null && f != font);
            foreach (char c in Symbols)
            {
                if (TMP_FontUtilities.SearchForGlyph(font, c, out TMP_Glyph _) != null) continue;
                TMP_FontAsset donor = donors.FirstOrDefault(f => f.characterDictionary != null && f.characterDictionary.ContainsKey(c));
                if (donor == null)
                {
                    Log.Info($"flight computer: no loaded font has '{c}' (U+{(int)c:X4})");
                    continue;
                }
                if (font.fallbackFontAssets == null) font.fallbackFontAssets = new List<TMP_FontAsset>();
                font.fallbackFontAssets.Add(donor);
                Log.Info($"flight computer: font {font.name} lacks '{c}' (U+{(int)c:X4}), falling back to {donor.name}");
            }
        }

        private static GameObject Group(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        private static GameObject Panel(string name, Transform parent, Color color)
        {
            GameObject go = Group(name, parent);
            go.AddComponent<Image>().color = color;
            return go;
        }

        private static void Rule(Transform parent) => Size(Panel("Rule", parent, Line), -1f, 1f);

        /// <summary>
        /// The ×: a 24-point square, clear until the pointer is over it, then red glass with
        /// a red ×; darker while pressed.
        /// </summary>
        private static Button CloseButton(Transform parent)
        {
            GameObject go = Panel("Close", parent, Color.white);
            Size(go, 24f, 24f);
            Horizontal(go, 0f, new RectOffset(0, 0, 0, 0)).childAlignment = TextAnchor.MiddleCenter;
            var button = go.AddComponent<Button>();
            button.targetGraphic = go.GetComponent<Image>();
            ColorBlock colors = button.colors;
            colors.normalColor = new Color(1f, 1f, 1f, 0f);
            colors.highlightedColor = AbortGlass;
            colors.pressedColor = new Color(AbortGlass.r * 0.6f, AbortGlass.g * 0.6f, AbortGlass.b * 0.6f, 1f);
            colors.selectedColor = colors.normalColor;
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            TextMeshProUGUI text = Text("Text", go.transform, "×", 20f, Dim);
            text.alignment = TextAlignmentOptions.Center;
            var hover = go.AddComponent<HoverText>();
            hover.Text = text;
            hover.Normal = Dim;
            hover.Hover = Red;
            return button;
        }

        private static void Size(GameObject go, float width, float height)
        {
            var e = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
            if (width >= 0) e.minWidth = e.preferredWidth = width;
            if (height >= 0) e.minHeight = e.preferredHeight = height;
        }

        private static VerticalLayoutGroup Vertical(GameObject go, float spacing, RectOffset padding)
        {
            var v = go.AddComponent<VerticalLayoutGroup>();
            v.spacing = spacing;
            v.padding = padding;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            return v;
        }

        private static HorizontalLayoutGroup Horizontal(GameObject go, float spacing, RectOffset padding)
        {
            var h = go.AddComponent<HorizontalLayoutGroup>();
            h.spacing = spacing;
            h.padding = padding;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            return h;
        }

        private static TextMeshProUGUI Text(string name, Transform parent, string text, float size, Color color, FontStyles style = FontStyles.Normal)
        {
            GameObject go = Group(name, parent);
            var t = go.AddComponent<TextMeshProUGUI>();
            if (_font != null) t.font = _font;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = color;
            t.richText = true;
            t.enableWordWrapping = false;
            t.raycastTarget = false;
            t.alignment = TextAlignmentOptions.MidlineLeft;
            t.text = text;
            return t;
        }

        private static Button Button(string name, Transform parent, string label, Color background, Color textColor, out TextMeshProUGUI text, int pad = 6)
        {
            GameObject go = Panel(name, parent, background);
            Horizontal(go, 0f, new RectOffset(pad, pad, 1, 1)).childAlignment = TextAnchor.MiddleCenter;
            var button = go.AddComponent<Button>();
            button.targetGraphic = go.GetComponent<Image>();
            ColorBlock colors = button.colors;
            colors.highlightedColor = new Color(1.4f, 1.4f, 1.4f, 1f);
            colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            colors.disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.5f);
            button.colors = colors;
            text = Text("Text", go.transform, label, 12f, textColor, FontStyles.UpperCase);
            text.alignment = TextAlignmentOptions.Center;
            return button;
        }

        private static TMP_InputField InputField(Transform parent, float width = 80f)
        {
            GameObject go = Panel("Field", parent, RowGlass);
            Size(go, width, 20f);
            go.AddComponent<Outline>().effectColor = Border;

            GameObject area = Group("TextArea", go.transform);
            var areaRect = (RectTransform)area.transform;
            areaRect.anchorMin = Vector2.zero;
            areaRect.anchorMax = Vector2.one;
            areaRect.offsetMin = new Vector2(6f, 1f);
            areaRect.offsetMax = new Vector2(-6f, -1f);
            area.AddComponent<RectMask2D>();

            TextMeshProUGUI text = Text("Text", area.transform, "", 13f, Green);
            var textRect = (RectTransform)text.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = textRect.offsetMax = Vector2.zero;
            text.alignment = TextAlignmentOptions.MidlineRight;

            var field = go.AddComponent<TMP_InputField>();
            field.textViewport = areaRect;
            field.textComponent = text;
            if (_font != null) field.fontAsset = _font;
            field.pointSize = 13f;
            field.contentType = TMP_InputField.ContentType.DecimalNumber;
            field.characterLimit = 8;
            field.customCaretColor = true;
            field.caretColor = Green;
            field.selectionColor = new Color(Dim.r, Dim.g, Dim.b, 0.5f);
            field.targetGraphic = go.GetComponent<Image>();
            return field;
        }

        /// <summary>Drags the window by its header, kept on screen.</summary>
        /// <summary>Recolors a button's text while the pointer is over it.</summary>
        private sealed class HoverText : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public TextMeshProUGUI Text;
            public Color Normal, Hover;

            public void OnPointerEnter(PointerEventData eventData) { if (Text != null) Text.color = Hover; }
            public void OnPointerExit(PointerEventData eventData) { if (Text != null) Text.color = Normal; }
            public void OnDisable() { if (Text != null) Text.color = Normal; }
        }

        private sealed class WindowDrag : MonoBehaviour, IDragHandler, IEndDragHandler
        {
            public RectTransform Target;

            public void OnDrag(PointerEventData eventData)
            {
                Canvas canvas = Target.GetComponentInParent<Canvas>();
                float scale = canvas != null ? canvas.scaleFactor : 1f;
                Target.anchoredPosition += eventData.delta / scale;
                UIMasterController.ClampToScreen(Target, Vector2.zero);
            }

            public void OnEndDrag(PointerEventData eventData) => _position = Target.anchoredPosition;
        }
    }
}
