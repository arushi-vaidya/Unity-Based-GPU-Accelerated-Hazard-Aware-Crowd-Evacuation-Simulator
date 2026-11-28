// Builds the uGUI hierarchies (saved in the scenes): desktop dashboard, VR wrist dashboard, main menu.
// Dark, low-contrast panels with rounded corners; values are bright, labels muted; one accent per state
// (green safe / amber warning / red danger / blue info). EvacDashboard and MainMenuController find the
// elements by name (Val_*, Btn_*, Sld_*), so the layout can be refined in the Editor without code changes.
using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Evac.EditorTools
{
    public static class EvacUIBuilder
    {
        static readonly Color PanelBg = new Color(0.055f, 0.07f, 0.095f, 0.9f), CardBg = new Color(0.085f, 0.105f, 0.135f, 0.94f),
            Line = new Color(1, 1, 1, 0.06f), Muted = new Color(0.56f, 0.63f, 0.71f), Text = new Color(0.93f, 0.95f, 0.97f),
            Accent = new Color(0.18f, 0.9f, 0.62f), BtnBg = new Color(0.16f, 0.2f, 0.26f, 0.95f), BtnPrimary = new Color(0.1f, 0.5f, 0.38f, 0.95f), BtnDanger = new Color(0.55f, 0.13f, 0.12f, 0.95f);
        static Sprite rounded;
        static TMP_FontAsset font;

        static void Init() { rounded = EvacAssetFactory.RoundedSpriteAsset(); font = TMP_Settings.defaultFontAsset; }

        // ------------------------------------------------------------------ primitives
        static RectTransform RT(string name, Transform parent)
        {
            var g = new GameObject(name, typeof(RectTransform)); g.transform.SetParent(parent, false); g.layer = 5;
            return (RectTransform)g.transform;
        }
        static RectTransform Place(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos, Vector2 size) { rt.anchorMin = aMin; rt.anchorMax = aMax; rt.pivot = pivot; rt.anchoredPosition = pos; rt.sizeDelta = size; return rt; }

        static Image Panel(RectTransform rt, Color c, bool roundedCorners = true)
        {
            var im = rt.gameObject.AddComponent<Image>(); im.color = c; if (roundedCorners && rounded) { im.sprite = rounded; im.type = Image.Type.Sliced; im.pixelsPerUnitMultiplier = 1.6f; }
            im.raycastTarget = true; return im;
        }

        static VerticalLayoutGroup V(RectTransform rt, int pad, float spacing, bool fit = true)
        {
            var v = rt.gameObject.AddComponent<VerticalLayoutGroup>(); v.padding = new RectOffset(pad, pad, pad, pad); v.spacing = spacing;
            v.childControlHeight = true; v.childControlWidth = true; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
            if (fit) rt.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return v;
        }
        static HorizontalLayoutGroup H(RectTransform rt, int padH, int padV, float spacing)
        {
            var h = rt.gameObject.AddComponent<HorizontalLayoutGroup>(); h.padding = new RectOffset(padH, padH, padV, padV); h.spacing = spacing;
            h.childControlHeight = true; h.childControlWidth = true; h.childForceExpandHeight = true; h.childForceExpandWidth = false; h.childAlignment = TextAnchor.MiddleLeft;
            return h;
        }
        static LayoutElement LE(Component c, float prefH = -1, float prefW = -1, float flexW = -1, float minW = -1)
        {
            var le = c.gameObject.GetComponent<LayoutElement>() ?? c.gameObject.AddComponent<LayoutElement>();
            if (prefH >= 0) le.preferredHeight = prefH; if (prefW >= 0) le.preferredWidth = prefW; if (flexW >= 0) le.flexibleWidth = flexW; if (minW >= 0) le.minWidth = minW;
            return le;
        }

        static TextMeshProUGUI Label(Transform parent, string name, string text, float size, Color c, FontStyles style = FontStyles.Normal, TextAlignmentOptions align = TextAlignmentOptions.Left)
        {
            var rt = RT(name, parent);
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>(); t.font = font; t.text = text; t.fontSize = size; t.color = c; t.fontStyle = style; t.alignment = align;
            t.textWrappingMode = TMPro.TextWrappingModes.NoWrap; t.overflowMode = TextOverflowModes.Truncate; t.raycastTarget = false; t.richText = true;
            return t;
        }

        static TextMeshProUGUI Header(Transform parent, string text)
        {
            var t = Label(parent, "Header", text, 12.5f, Muted, FontStyles.Bold); t.characterSpacing = 8; LE(t, 20);
            return t;
        }

        static RectTransform Card(Transform parent, string name, string title, int pad = 14)
        {
            var rt = RT(name, parent); Panel(rt, CardBg); V(rt, pad, 6);
            Header(rt, title);
            var line = RT("Rule", rt); var li = line.gameObject.AddComponent<Image>(); li.color = Line; li.raycastTarget = false; LE(li, 1);
            return rt;
        }

        static void Row(Transform parent, string label, string key, string initial = "-")
        {
            var r = RT("Row_" + key, parent); H(r, 0, 0, 8); LE(r, 24);
            var l = Label(r, "Label", label, 15, Muted); LE(l, -1, -1, 1);
            var v = Label(r, "Val_" + key, initial, 15.5f, Text, FontStyles.Bold, TextAlignmentOptions.Right); LE(v, -1, 170, 0);
        }

        static Button Btn(Transform parent, string key, string label, Color bg, float h = 34, float fontSize = 14.5f)
        {
            var rt = RT("Btn_" + key, parent);
            var im = Panel(rt, bg);
            var b = rt.gameObject.AddComponent<Button>(); b.targetGraphic = im;
            var cb = b.colors; cb.normalColor = Color.white; cb.highlightedColor = new Color(1.18f, 1.18f, 1.18f); cb.pressedColor = new Color(0.8f, 0.8f, 0.8f); cb.fadeDuration = 0.08f; b.colors = cb;
            var t = Label(rt, "Label", label, fontSize, Text, FontStyles.Bold, TextAlignmentOptions.Center);
            Place(t.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            LE(rt, h);
            return b;
        }

        static Slider SliderCtl(Transform parent, string name, float min, float max, float value, bool whole)
        {
            var rt = RT(name, parent); LE(rt, 22);
            var bg = RT("Background", rt); Place(bg, new Vector2(0, 0.35f), new Vector2(1, 0.65f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero); Panel(bg, new Color(1, 1, 1, 0.08f));
            var fa = RT("Fill Area", rt); Place(fa, new Vector2(0, 0.35f), new Vector2(1, 0.65f), new Vector2(0.5f, 0.5f), new Vector2(-5, 0), new Vector2(-20, 0));
            var fill = RT("Fill", fa); Place(fill, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(10, 0)); var fi = Panel(fill, Accent);
            var ha = RT("Handle Slide Area", rt); Place(ha, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-20, 0));
            var handle = RT("Handle", ha); Place(handle, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(20, 0)); var hi = Panel(handle, Color.white);
            var s = rt.gameObject.AddComponent<Slider>(); s.fillRect = fill; s.handleRect = handle; s.targetGraphic = hi; s.direction = Slider.Direction.LeftToRight;
            s.minValue = min; s.maxValue = max; s.wholeNumbers = whole; s.value = value;
            return s;
        }

        static Canvas MakeCanvas(Transform parent, string name, bool world)
        {
            var rt = RT(name, parent);
            var c = rt.gameObject.AddComponent<Canvas>();
            if (world) { c.renderMode = RenderMode.WorldSpace; }
            else
            {
                c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 10;
                var cs = rt.gameObject.AddComponent<CanvasScaler>(); cs.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; cs.referenceResolution = new Vector2(1920, 1080); cs.matchWidthOrHeight = 0.6f;
                rt.gameObject.AddComponent<GraphicRaycaster>();
            }
            return c;
        }

        // ------------------------------------------------------------------ desktop dashboard
        public static EvacDashboard BuildDesktopDashboard(Transform parent, List<EvacBuildingGenerator.ExitDef> exits, bool analysis)
        {
            Init();
            var canvas = MakeCanvas(parent, "Dashboard (Desktop)", false);
            var root = (RectTransform)canvas.transform;

            // top bar
            var top = Place(RT("TopBar", root), new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(0, 58));
            Panel(top, PanelBg, false); var th = H(top, 22, 8, 14); th.childAlignment = TextAnchor.MiddleLeft;
            var dot = RT("Logo", top); var di = Panel(dot, Accent); LE(di, 14, 14);
            var titles = RT("Titles", top); V(titles, 0, 0, false); LE(titles, -1, 470);
            var t1 = Label(titles, "Title", analysis ? "EVACUATION ANALYSIS" : "EVACUATION SIMULATION", 21, Text, FontStyles.Bold); t1.characterSpacing = 3; LE(t1, 26);
            LE(Label(titles, "Subtitle", "GPU social-force model  ·  Northgate Research Centre, Level 1", 13, Muted), 18);
            var chip = RT("Chip_Status", top); var ci = Panel(chip, new Color(0.18f, 0.9f, 0.62f, 0.18f)); LE(ci, 32, 140);
            var st = Label(chip, "Val_Status", "CONNECTING", 15, Accent, FontStyles.Bold, TextAlignmentOptions.Center); Place(st.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            LE(Label(top, "Val_SimTime", "T+ 0.0 s", 19, Text, FontStyles.Bold), -1, 130);
            LE(Label(top, "Val_Speed", "x1", 16, Muted, FontStyles.Bold), -1, 50);
            var spacer = RT("Spacer", top); LE(spacer, -1, -1, 1);
            LE(Label(top, "Val_Connection", "Connecting ...", 13.5f, Muted, FontStyles.Normal, TextAlignmentOptions.Right), -1, 420);
            LE(Btn(top, "ViewMode", "View: Walk", BtnBg, 34, 13.5f), -1, 130);
            LE(Btn(top, "Collapse", "Panels", BtnBg, 34, 13.5f), -1, 90);
            LE(Btn(top, "Menu", "Menu", BtnBg, 34, 13.5f), -1, 80);

            var panels = Place(RT("Panels", root), Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);

            // left column
            var left = Place(RT("Left Column", panels), new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1), new Vector2(16, -72), new Vector2(350, 0));
            V(left, 0, 10);
            var sim = Card(left, "Card_Simulation", "SIMULATION");
            Row(sim, "Total agents", "TotalAgents"); Row(sim, "Evacuated", "Evacuated"); Row(sim, "Remaining", "Remaining"); Row(sim, "Casualty flags", "Casualties");
            Row(sim, "Active exits", "ActiveExits"); Row(sim, "Hazard", "Hazard"); Row(sim, "Evacuation time", "EvacTime");
            var barBg = RT("EvacBar", sim); Panel(barBg, new Color(1, 1, 1, 0.07f)); LE(barBg, 8);
            var bar = Place(RT("Bar_Evac", barBg), Vector2.zero, Vector2.one, new Vector2(0, 0.5f), Vector2.zero, Vector2.zero);
            var bi = Panel(bar, Accent); bi.type = Image.Type.Filled; bi.fillMethod = Image.FillMethod.Horizontal; bi.fillAmount = 0; bi.sprite = null;

            var ex = Card(left, "Card_Exits", "EMERGENCY EXITS");
            for (int i = 0; i < exits.Count; i++)
            {
                var r = RT("ExitRow_" + i, ex); H(r, 0, 0, 6); LE(r, 28);
                LE(Label(r, "Name", $"<b>{exits[i].id}</b>  <color=#8FA3B8>{exits[i].name}</color>", 14.5f, Text), -1, 150);
                LE(Label(r, $"Val_Exit{i}State", "OPEN", 13, Accent, FontStyles.Bold), -1, 72);
                LE(Label(r, $"Val_Exit{i}Count", "0", 14, Text, FontStyles.Bold, TextAlignmentOptions.Right), -1, 34);
                LE(Btn(r, $"Exit{i}", "Close", BtnBg, 26, 12.5f), -1, 62);
            }
            var den = Card(left, "Card_Density", "CROWD DENSITY");
            Row(den, "Peak density", "Peak"); Row(den, "Bottlenecks", "Bottleneck");

            // right column
            var right = Place(RT("Right Column", panels), new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-16, -72), new Vector2(330, 0));
            V(right, 0, 10);
            var ctl = Card(right, "Card_Controls", "CONTROLS");
            var grid = RT("Buttons", ctl); var gl = grid.gameObject.AddComponent<GridLayoutGroup>(); gl.cellSize = new Vector2(146, 34); gl.spacing = new Vector2(8, 8); gl.constraint = GridLayoutGroup.Constraint.FixedColumnCount; gl.constraintCount = 2;
            LE(grid, 6 * 34 + 5 * 8);
            Btn(grid, "Start", "Start", BtnPrimary); Btn(grid, "Pause", "Pause", BtnBg);
            Btn(grid, "Reset", "Reset", BtnBg); Btn(grid, "Demo", "Guided demo", BtnPrimary);
            Btn(grid, "Heatmap", "Heat-map", BtnBg); Btn(grid, "Hazard", "Hazard FX", BtnBg);
            Btn(grid, "Routes", "Routes", BtnBg); Btn(grid, "Flow", "Flow: routes", BtnBg);
            Btn(grid, "Analysis", "Analysis view", BtnBg); Btn(grid, "FirePlace", "Click = fire", BtnBg);
            Btn(grid, "ScenarioFire", "Office fire", BtnDanger); Btn(grid, "Extinguish", "Extinguish", BtnBg);
            LE(Label(ctl, "SpeedLabel", "Simulation speed  <color=#8FA3B8>[ ]</color>", 14, Muted), 20);
            SliderCtl(ctl, "Sld_Speed", 0.25f, 3f, 1f, false);
            var ag = RT("AgentsRow", ctl); H(ag, 0, 0, 8); LE(ag, 22);
            LE(Label(ag, "AgentsLabel", "Occupants", 14, Muted), -1, -1, 1);
            LE(Label(ag, "Val_Agents", "600", 15, Text, FontStyles.Bold, TextAlignmentOptions.Right), -1, 80);
            SliderCtl(ctl, "Sld_Agents", 50, 3000, 600, true);
            Btn(ctl, "ApplyAgents", "Respawn with this many", BtnBg, 30, 13.5f);

            var perf = Card(right, "Card_Performance", "PERFORMANCE");
            Row(perf, "FPS", "Fps"); Row(perf, "Frame time (mean)", "FrameMs"); Row(perf, "Frame time (p95)", "P95"); Row(perf, "Dropped frames", "Dropped");
            Row(perf, "Agents rendered", "Rendered"); Row(perf, "Crowd draw calls", "DrawCalls"); Row(perf, "LOD near / mid / far", "Lods");
            Row(perf, "Sim step (engine)", "StepMs"); Row(perf, "Route rebuild", "RouteMs");
            Btn(perf, "Benchmark", "Run crowd scaling benchmark", BtnBg, 30, 13.5f);
            var bs = Label(perf, "Val_Benchmark", "idle", 12.5f, Muted); LE(bs, 18);

            // event log (bottom left)
            var log = Place(RT("Event Log", panels), new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), new Vector2(16, 44), new Vector2(560, 0));
            Panel(log, CardBg); V(log, 12, 4); Header(log, "EVENTS");
            var evt = Label(log, "Val_Events", "<color=#6F8296>waiting for the simulator</color>", 13.5f, Text); evt.textWrappingMode = TMPro.TextWrappingModes.Normal; LE(evt, 96);

            // legend (bottom right)
            var legend = Place(RT("Legend", root), new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0), new Vector2(-16, 44), new Vector2(330, 0));
            Panel(legend, CardBg); V(legend, 12, 4); Header(legend, "CROWD DENSITY  (persons / m²)");
            var grad = RT("Gradient", legend); var gi = grad.gameObject.AddComponent<Image>(); gi.sprite = EvacAssetFactory.LegendSpriteAsset(); gi.raycastTarget = false; LE(gi, 12);
            var lr = RT("Ticks", legend); H(lr, 0, 0, 0); LE(lr, 16);
            LE(Label(lr, "t0", "0", 12, Muted), -1, -1, 1); LE(Label(lr, "t1", "1", 12, Muted, FontStyles.Normal, TextAlignmentOptions.Center), -1, -1, 1);
            LE(Label(lr, "t2", "2", 12, Muted, FontStyles.Normal, TextAlignmentOptions.Center), -1, -1, 1); LE(Label(lr, "t3", "3", 12, Muted, FontStyles.Normal, TextAlignmentOptions.Center), -1, -1, 1);
            LE(Label(lr, "t4", "4+", 12, Muted, FontStyles.Normal, TextAlignmentOptions.Right), -1, -1, 1);

            // caption (guided demo) under the top bar
            var cap = Place(RT("Caption", root), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, -70), new Vector2(960, 54));
            Panel(cap, new Color(0.04f, 0.05f, 0.07f, 0.88f));
            var ct = Label(cap, "Val_Caption", "", 18, Text, FontStyles.Normal, TextAlignmentOptions.Center); ct.textWrappingMode = TMPro.TextWrappingModes.Normal;
            Place(ct.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-32, -10));
            cap.gameObject.SetActive(false);

            // hint bar
            var hint = Place(RT("HintBar", root), new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.5f, 0), Vector2.zero, new Vector2(0, 32));
            Panel(hint, PanelBg, false);
            var ht = Label(hint, "Val_Hint", "", 13.5f, Text, FontStyles.Normal, TextAlignmentOptions.Center); Place(ht.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-24, 0));

            // crosshair (shown while mouse-look is locked)
            var cross = Place(RT("Crosshair", root), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(8, 8));
            var cim = Panel(cross, new Color(1, 1, 1, 0.85f)); cim.raycastTarget = false; cross.gameObject.SetActive(false);

            var dash = canvas.gameObject.AddComponent<EvacDashboard>();
            dash.collapsible = panels.gameObject;
            return dash;
        }

        // ------------------------------------------------------------------ VR wrist dashboard
        public static EvacDashboard BuildWristDashboard(Transform leftHand, List<EvacBuildingGenerator.ExitDef> exits)
        {
            Init();
            var canvas = MakeCanvas(leftHand, "Wrist Dashboard (VR)", true);
            var root = (RectTransform)canvas.transform;
            root.sizeDelta = new Vector2(560, 700); root.localScale = Vector3.one * 0.00055f;
            root.localPosition = new Vector3(0.02f, 0.11f, 0.06f); root.localRotation = Quaternion.Euler(50, 0, 0);
            Panel(root, PanelBg); V(root, 18, 8, false);
            var tt = Label(root, "Title", "EVACUATION · VR", 22, Text, FontStyles.Bold); tt.characterSpacing = 4; LE(tt, 30);
            var sr = RT("StatusRow", root); H(sr, 0, 0, 10); LE(sr, 30);
            LE(Label(sr, "Val_Status", "CONNECTING", 18, Accent, FontStyles.Bold), -1, 170);
            LE(Label(sr, "Val_SimTime", "T+ 0 s", 18, Text, FontStyles.Bold), -1, 140);
            LE(Label(sr, "Val_Fps", "-", 18, Text, FontStyles.Bold, TextAlignmentOptions.Right), -1, -1, 1);
            var card = Card(root, "Card", "STATUS", 12);
            Row(card, "Evacuated", "Evacuated"); Row(card, "Remaining", "Remaining"); Row(card, "Active exits", "ActiveExits"); Row(card, "Hazard", "Hazard");
            var g = RT("Controls", root); var gl = g.gameObject.AddComponent<GridLayoutGroup>(); gl.cellSize = new Vector2(168, 46); gl.spacing = new Vector2(8, 8); gl.constraint = GridLayoutGroup.Constraint.FixedColumnCount; gl.constraintCount = 3; LE(g, 3 * 46 + 2 * 8);
            foreach (var (k, l, c) in new[] { ("Pause", "Pause", BtnBg), ("Reset", "Reset", BtnBg), ("Demo", "Guided demo", BtnPrimary), ("Heatmap", "Heat-map", BtnBg), ("Routes", "Routes", BtnBg), ("Hazard", "Hazard FX", BtnBg), ("ScenarioFire", "Office fire", BtnDanger), ("Extinguish", "Extinguish", BtnBg), ("FirePlace", "Grip = fire", BtnBg) })
                Btn(g, k, l, c, 46, 17).gameObject.AddComponent<WorldButton>();
            LE(Header(root, "EXITS  (point at a door or use these)"), 20);
            var eg = RT("Exits", root); var egl = eg.gameObject.AddComponent<GridLayoutGroup>(); egl.cellSize = new Vector2(168, 40); egl.spacing = new Vector2(8, 8); egl.constraint = GridLayoutGroup.Constraint.FixedColumnCount; egl.constraintCount = 3; LE(eg, 2 * 40 + 8);
            for (int i = 0; i < exits.Count; i++)
            {
                var b = Btn(eg, $"Exit{i}", "Close", BtnBg, 40, 15); b.gameObject.AddComponent<WorldButton>();
                var lbl = b.GetComponentInChildren<TextMeshProUGUI>(); lbl.alignment = TextAlignmentOptions.Right; lbl.margin = new Vector4(0, 0, 10, 0);
                var n = Label(b.transform, $"Val_Exit{i}State", "OPEN", 13, Accent, FontStyles.Bold); Place(n.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), new Vector2(10, 0), new Vector2(-20, 0));
                var id = Label(b.transform, "Id", exits[i].id, 18, Text, FontStyles.Bold); Place(id.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), new Vector2(8, 0), new Vector2(-16, 0));
                id.alignment = TextAlignmentOptions.Left; n.alignment = TextAlignmentOptions.Center;
            }
            var cap = RT("CaptionBox", root); Panel(cap, CardBg); LE(cap, 70);
            var ct = Label(cap, "Val_Caption", "", 15, Text); ct.textWrappingMode = TMPro.TextWrappingModes.Normal; Place(ct.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-20, -10));
            var hint = Label(root, "Val_Hint", "", 14, Muted); hint.textWrappingMode = TMPro.TextWrappingModes.Normal; LE(hint, 40);
            var dash = canvas.gameObject.AddComponent<EvacDashboard>();
            return dash;
        }

        // ------------------------------------------------------------------ main menu
        public static void BuildMainMenu(Transform parent)
        {
            Init();
            var canvas = MakeCanvas(parent, "Main Menu", false);
            var root = (RectTransform)canvas.transform;
            // left gradient panel
            var side = Place(RT("Side Panel", root), new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0.5f), Vector2.zero, new Vector2(700, 0));
            Panel(side, new Color(0.035f, 0.045f, 0.065f, 0.93f), false);
            var col = Place(RT("Content", side), new Vector2(0, 0.5f), new Vector2(1, 0.5f), new Vector2(0, 0.5f), new Vector2(80, 0), new Vector2(-150, 0));
            V(col, 0, 14);
            var kick = Label(col, "Kicker", "PAGP + CGVR  ·  HAZARD-AWARE CROWD EVACUATION", 14, Accent, FontStyles.Bold); kick.characterSpacing = 6; LE(kick, 22);
            var t = Label(col, "Title", "Evacuation\nSimulator", 72, Text, FontStyles.Bold); t.lineSpacing = -18; LE(t, 170);
            var sub = Label(col, "Subtitle", "Thousands of occupants on a GPU social-force model, a spreading fire,\nand live exit control from inside VR.", 19, Muted); sub.textWrappingMode = TMPro.TextWrappingModes.Normal; LE(sub, 56);
            var bridge = Label(col, "Val_Bridge", "Checking the simulator bridge ...", 15, Muted); LE(bridge, 24);
            var sp = RT("Gap", col); LE(sp, 10);
            Btn(col, "Desktop", "Start simulation  ·  desktop", BtnPrimary, 58, 20).name = "Btn_Desktop";
            Btn(col, "VR", "Start in VR  ·  OpenXR headset", BtnBg, 58, 20).name = "Btn_VR";
            Btn(col, "Analysis", "Analysis view  ·  heat-map and routes", BtnBg, 58, 20).name = "Btn_Analysis";
            var set = Card(col, "Card_Scenario", "SCENARIO", 18);
            var r1 = RT("AgentsRow", set); H(r1, 0, 0, 8); LE(r1, 26);
            LE(Label(r1, "L", "Occupants", 16, Muted), -1, -1, 1); LE(Label(r1, "Val_Agents", "600", 17, Text, FontStyles.Bold, TextAlignmentOptions.Right), -1, 90);
            SliderCtl(set, "Sld_Agents", 50, 3000, 600, true);
            var r2 = RT("SpeedRow", set); H(r2, 0, 0, 8); LE(r2, 26);
            LE(Label(r2, "L", "Simulation speed", 16, Muted), -1, -1, 1); LE(Label(r2, "Val_Speed", "x1", 17, Text, FontStyles.Bold, TextAlignmentOptions.Right), -1, 90);
            SliderCtl(set, "Sld_Speed", 0.25f, 2f, 1f, false);
            // guided demo toggle
            var tg = RT("Tgl_Demo", set); H(tg, 0, 0, 10); LE(tg, 30);
            var box = RT("Box", tg); var bim = Panel(box, new Color(1, 1, 1, 0.1f)); LE(bim, 24, 24);
            var check = Place(RT("Check", box), Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-8, -8)); var cim = Panel(check, Accent);
            LE(Label(tg, "Label", "Guided demonstration (fire, rerouting, exit closure, heat-map)", 15, Text), -1, -1, 1);
            var toggle = tg.gameObject.AddComponent<Toggle>(); toggle.targetGraphic = bim; toggle.graphic = cim; toggle.isOn = true;
            Btn(col, "Quit", "Quit", new Color(1, 1, 1, 0.05f), 40, 16).name = "Btn_Quit";
            var foot = Label(col, "Footer", "Unity 6 · URP · GPU instancing · OpenXR · simulator bridge ws://localhost:8790", 13, new Color(0.4f, 0.46f, 0.53f)); LE(foot, 22);
            canvas.gameObject.AddComponent<MainMenuController>();
        }
    }
}
