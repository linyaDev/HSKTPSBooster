using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace HSKPerformance
{
    /// <summary>Opens the viewer: after a recording (requested by the session, opened from the driver's Update), by Ctrl+F11 or from the settings.</summary>
    public static class ReportViewer
    {
        static string pending;

        public static void RequestOpen(string dir) { pending = dir; }

        /// <summary>Called every frame by the driver; opens a requested report once a window can be shown.</summary>
        public static void Pump()
        {
            if (pending == null || !CanOpen()) return;
            string d = pending;
            pending = null;
            Open(d);
        }

        static bool CanOpen()
        {
            try
            {
                if (LongEventHandler.ShouldWaitForEvent) return false;
                var s = Current.ProgramState;
                return (s == ProgramState.Playing || s == ProgramState.Entry) && Find.WindowStack != null;
            }
            catch { return false; }
        }

        /// <summary>Newest report, or the window with a "no reports yet" note.</summary>
        public static void OpenLatest()
        {
            var l = ReportData.ListReports();
            Open(l.Count > 0 ? l[0] : null);
        }

        public static void Open(string dir)
        {
            if (!CanOpen()) return;
            var w = Find.WindowStack.WindowOfType<Dialog_ReportViewer>();
            if (w != null) { if (dir != null) w.Select(dir); return; }
            Find.WindowStack.Add(new Dialog_ReportViewer(dir));
        }

        public static void Toggle()
        {
            if (!CanOpen()) return;
            if (Find.WindowStack.TryRemove(typeof(Dialog_ReportViewer))) return;
            OpenLatest();
        }
    }

    /// <summary>
    /// In-game profiler report: headline numbers, frame budget, frame / tick / load charts, cost per mod and the
    /// Category → Mod → Method and Kind → Mod → Def trees. Everything is read from the dump folder, so older reports open too.
    /// </summary>
    public sealed class Dialog_ReportViewer : Window
    {
        // ------------------------------------------------------------------ palette (same hues as Tools/report_tree.py)
        // Palette of the author's other mods (HSK Wealth Delta): translucent black panels that let the window theme show through,
        // a faint outline, soft ink instead of pure white, and muted colours of matched weight. Bright red only marks real trouble.
        static readonly Color CTick = new Color(0.55f, 0.78f, 0.45f);     // simulation: the muted green
        static readonly Color CUpdate = new Color(0.50f, 0.64f, 0.82f);   // frame logic and drawing: steel blue
        static readonly Color CGui = new Color(0.66f, 0.58f, 0.80f);      // interface: lavender
        static readonly Color CHarmony = new Color(0.45f, 0.72f, 0.72f);  // Harmony patches: teal
        static readonly Color CRest = new Color(0.42f, 0.44f, 0.47f);     // engine and GPU: gray
        static readonly Color CDef = new Color(0.50f, 0.64f, 0.82f);
        static readonly Color CFrame = new Color(0.50f, 0.52f, 0.55f);    // an ordinary frame: neutral, so only the spikes stand out
        static readonly Color CWarn = new Color(0.88f, 0.74f, 0.42f);
        static readonly Color CBad = new Color(0.90f, 0.58f, 0.40f);
        static readonly Color CAwful = new Color(0.90f, 0.46f, 0.42f);    // the soft red
        static readonly Color CGrid = new Color(1f, 1f, 1f, 0.07f);
        static readonly Color CSoft = new Color(0.68f, 0.70f, 0.72f);     // secondary text: axes, legends, dimmed columns
        static readonly Color Ink = new Color(0.85f, 0.85f, 0.85f);
        static readonly Color NameInk = new Color(0.92f, 0.92f, 0.92f);   // names in the trees, all levels
        // Surfaces are light overlays on the window background: stacking black layers made the tabs dark and tiring to read.
        static readonly Color PanelBg = new Color(1f, 1f, 1f, 0.05f);     // tiles, table headers, category rows
        // The window's own background follows the UI theme (blue with some themes), so the content gets its own neutral graphite:
        // the same contrast whatever the theme.
        static readonly Color WindowBg = new Color(0.115f, 0.12f, 0.125f, 1f);
        static readonly Color Divider = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color ButtonBg = new Color(0f, 0f, 0f, 0.25f);
        static readonly Color Outline = new Color(1f, 1f, 1f, 0.15f);
        static readonly Color Selected = new Color(1f, 1f, 1f, 0.16f);   // neutral, no blue tint: it clashed with the bar colours
        static readonly Color HoverBg = new Color(1f, 1f, 1f, 0.06f);

        /// <summary>A category colour for large filled areas (chart columns, the budget bar): darker and calmer than the thin table bars.</summary>
        static Color Fill(Color c) { return Color.Lerp(c, WindowBg, 0.35f); }

        static void Panel(Rect r, Color bg)
        {
            Widgets.DrawBoxSolid(r, bg);
            var c = GUI.color;
            GUI.color = Outline;
            Widgets.DrawBox(r, 1);
            GUI.color = c;
        }

        /// <summary>A flat button: dark box, faint outline, lighter when hovered, light gray when selected.</summary>
        static bool Btn(Rect r, string label, bool selected = false)
        {
            Panel(r, selected ? Selected : ButtonBg);
            if (!selected && Mouse.IsOver(r)) Widgets.DrawBoxSolid(r, HoverBg);
            var anchor = Text.Anchor;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = selected ? Color.white : Ink;
            Widgets.Label(r.ContractedBy(6f, 0f), label.Truncate(r.width - 12f));
            GUI.color = Ink;
            Text.Anchor = anchor;
            return Widgets.ButtonInvisible(r);
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static Color CatColor(string cat)
        {
            switch (cat)
            {
                case "Tick": return CTick;
                case "Update": return CUpdate;
                case "GUI": return CGui;
                case "Harmony": return CHarmony;
                default: return CDef;
            }
        }

        static string CatLabel(string cat)
        {
            switch (cat)
            {
                case "Tick": case "Update": case "GUI": case "Harmony": return ("HSKTPS.Viewer.Cat." + cat).Translate();
                default: return cat;
            }
        }

        static string F(double v, int d) { return double.IsNaN(v) ? "—" : v.ToString("F" + d, Inv); }

        /// <summary>Counts readable at a glance: 1.79M, 910K, 45.2K, 7 174, 34. The exact value is in the row's tooltip.</summary>
        static string Count(double v)
        {
            if (double.IsNaN(v)) return "—";
            double a = Math.Abs(v);
            if (a >= 1e6) return (v / 1e6).ToString("0.##", Inv) + "M";
            if (a >= 1e5) return (v / 1e3).ToString("0", Inv) + "K";
            if (a >= 1e4) return (v / 1e3).ToString("0.#", Inv) + "K";
            return v.ToString("#,0", Inv).Replace(",", " ");
        }

        /// <summary>A hint cut to one line; the whole text shows when hovered. Returns the height used.</summary>
        static float HintLine(Rect r, string hint)
        {
            var font = Text.Font;
            Text.Font = GameFont.Tiny;
            GUI.color = CSoft;
            var line = new Rect(r.x, r.y, r.width, 20f);
            Widgets.Label(line, hint.Truncate(r.width - 4f));
            GUI.color = Ink;
            Text.Font = font;
            if (Mouse.IsOver(line)) TooltipHandler.TipRegion(line, hint);
            return 20f;
        }

        // ------------------------------------------------------------------ state

        enum Tab { Overview, Mods, Methods, Defs }

        ReportData data;
        List<string> reports;
        readonly Dictionary<string, int> modHeat = new Dictionary<string, int>();
        Tab tab = Tab.Mods;
        Vector2 overviewScroll, modsScroll;
        readonly TreeView methodsTree = new TreeView(true);
        readonly TreeView defsTree = new TreeView(false);
        string hoverText;
        Vector2 overviewHeight = new Vector2(0f, 900f);

        public override Vector2 InitialSize { get { return new Vector2(Mathf.Min(UI.screenWidth - 40f, 1240f), Mathf.Min(UI.screenHeight - 40f, 880f)); } }

        public Dialog_ReportViewer(string dir)
        {
            doCloseX = true;
            draggable = true;
            resizeable = true;
            closeOnClickedOutside = false;
            closeOnAccept = false;            // Enter in the search field must not close the window
            absorbInputAroundWindow = false;
            forcePause = false;
            preventCameraMotion = false;
            onlyOneOfTypeAllowed = true;
            reports = ReportData.ListReports();
            if (dir != null) Select(dir);
        }

        public void Select(string dir)
        {
            data = ReportData.Load(dir);
            methodsTree.SetRows(data.Methods);
            // the Mods tab colours a mod by its most expensive method, as the method tree does
            modHeat.Clear();
            foreach (var m in data.Methods)
            {
                int h = m.Ms > 6.0 ? 2 : m.Ms > 3.0 ? 1 : 0;
                int was;
                if (h > 0 && (!modHeat.TryGetValue(m.Mod ?? "", out was) || was < h)) modHeat[m.Mod ?? ""] = h;
            }
            defsTree.SetRows(data.Defs);
            overviewScroll = modsScroll = Vector2.zero;
            reports = ReportData.ListReports();
        }

        // ------------------------------------------------------------------ window

        public override void DoWindowContents(Rect inRect)
        {
            hoverText = null;
            // The window clips its contents to inRect, so the graphite fills exactly inRect: keep the content off its edges.
            Widgets.DrawBoxSolid(inRect, WindowBg);
            inRect = inRect.ContractedBy(12f);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Ink;
            try
            {
                float y = inRect.y;
                DrawTopBar(new Rect(inRect.x, y, inRect.width - 30f, 30f));
                y += 34f;
                if (data == null)
                {
                    Widgets.Label(new Rect(inRect.x, y + 10f, inRect.width, 60f), "HSKTPS.Viewer.NoReports".Translate());
                    return;
                }
                if (data.Error != null)
                {
                    GUI.color = CAwful;
                    Widgets.Label(new Rect(inRect.x, y, inRect.width, 24f), "HSKTPS.Viewer.LoadFailed".Translate(data.Error));
                    GUI.color = Ink;
                    y += 24f;
                }
                // the recording's headline in the normal font and ink, like the rest of the window (it was tiny gray)
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(inRect.x, y, inRect.width, 26f), HeaderLine().CapitalizeFirst());
                Text.Anchor = TextAnchor.UpperLeft;
                y += 30f;

                var tabs = new[] { (Tab.Mods, "HSKTPS.Viewer.Tab.Mods"), (Tab.Methods, "HSKTPS.Viewer.Tab.Methods"), (Tab.Defs, "HSKTPS.Viewer.Tab.Defs"), (Tab.Overview, "HSKTPS.Viewer.Tab.Overview") };
                float tabW = Math.Min(200f, inRect.width / tabs.Length);
                for (int i = 0; i < tabs.Length; i++)
                    if (Btn(new Rect(inRect.x + i * tabW, y, tabW - 4f, 30f), tabs[i].Item2.Translate(), tab == tabs[i].Item1) && tab != tabs[i].Item1)
                    {
                        tab = tabs[i].Item1;
                        Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Click);
                    }
                y += 34f;
                var body = new Rect(inRect.x, y, inRect.width, inRect.yMax - y);
                Panel(body, new Color(0f, 0f, 0f, 0f));
                body = body.ContractedBy(10f);

                switch (tab)
                {
                    case Tab.Overview: DrawOverview(body); break;
                    case Tab.Mods: DrawMods(body); break;
                    case Tab.Methods: methodsTree.Draw(body, data, this); break;
                    case Tab.Defs: defsTree.Draw(body, data, this); break;
                }
            }
            finally
            {
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.UpperLeft;
                GUI.color = Color.white;
            }
            if (hoverText != null) DrawHoverBox(hoverText);
            GUI.color = Color.white;
        }

        void DrawTopBar(Rect r)
        {
            string label = data != null ? ReportData.Label(data.Dir) : "HSKTPS.Viewer.NoReportSelected".Translate().ToString();
            if (Btn(new Rect(r.x, r.y, 300f, r.height), label + "  ▼"))
            {
                reports = ReportData.ListReports();
                var opts = new List<FloatMenuOption>();
                foreach (var d in reports.Take(60))
                {
                    string dd = d;
                    opts.Add(new FloatMenuOption(ReportData.Label(d), () => Select(dd)));
                }
                if (opts.Count == 0) opts.Add(new FloatMenuOption("HSKTPS.Viewer.NoReports".Translate(), null));
                Find.WindowStack.Add(new FloatMenu(opts));
            }
            float x = r.x + 308f;
            if (Btn(new Rect(x, r.y, 160f, r.height), "HSKTPS.Viewer.OpenFolder".Translate()))
            {
                try { Application.OpenURL(data != null ? data.Dir : ProbeConfig.Dir); } catch { }
            }
            x += 168f;
            Text.Font = GameFont.Tiny;
            GUI.color = CSoft;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(x, r.y, r.xMax - x, r.height), "HSKTPS.Viewer.Hotkeys".Translate());
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Ink;
            Text.Font = GameFont.Small;
        }

        string HeaderLine()
        {
            var parts = new List<string>();
            double cap = data.Num("capture_s");
            if (!double.IsNaN(cap)) parts.Add("HSKTPS.Viewer.Captured".Translate(F(cap, 1), F(data.Num("frames"), 0), F(data.Num("ticks"), 0)));
            string speed = MostCommonSpeed();
            if (speed != null) parts.Add("HSKTPS.Viewer.Speed".Translate(speed));
            string stop = data.Str("stop_reason");
            if (!string.IsNullOrEmpty(stop)) parts.Add("HSKTPS.Viewer.StoppedBy".Translate(stop));
            return string.Join("   ·   ", parts);
        }

        string MostCommonSpeed()
        {
            if (data.Timeline.Count == 0) return null;
            return data.Timeline.GroupBy(s => s.Speed).OrderByDescending(g => g.Count()).First().Key;
        }

        // ------------------------------------------------------------------ overview

        void DrawOverview(Rect r)
        {
            var view = new Rect(0f, 0f, r.width - 16f, overviewHeight.y);
            Widgets.BeginScrollView(r, ref overviewScroll, view);
            float y = 0f, w = view.width;

            y = DrawTiles(new Rect(0f, y, w, 58f));
            y += 14f;
            y = DrawBudget(0f, y, w);
            y += 16f;

            if (data.FrameMs.Length > 0) y = DrawFrameChart(new Rect(0f, y, w, 170f));
            else if (data.Timeline.Count > 0) y = DrawFrameChartFallback(new Rect(0f, y, w, 170f));
            y += 16f;
            if (data.Timeline.Count > 0)
            {
                y = DrawTpsChart(new Rect(0f, y, w, 130f));
                y += 16f;
                y = DrawLoadChart(new Rect(0f, y, w, 170f));
                y += 16f;
            }
            if (data.Context.Count > 0)
            {
                Text.Font = GameFont.Small;
                Widgets.Label(new Rect(0f, y, w, 24f), "HSKTPS.Viewer.Context".Translate());
                y += 24f;
                Text.Font = GameFont.Tiny;
                GUI.color = CSoft;
                foreach (var c in data.Context)
                {
                    float h = Text.CalcHeight(c, w);
                    Widgets.Label(new Rect(0f, y, w, h), c);
                    y += h;
                }
                GUI.color = Ink;
                Text.Font = GameFont.Small;
            }
            overviewHeight.y = y + 10f;
            Widgets.EndScrollView();
        }

        float DrawTiles(Rect r)
        {
            double p99 = data.Num("frame_p99_ms");
            var tiles = new List<(string val, string cap, Color col)>
            {
                (F(data.Num("tps"), 0), "HSKTPS.Viewer.Tile.Tps".Translate(), Ink),
                (F(data.Num("fps"), 1), "HSKTPS.Viewer.Tile.Fps".Translate(), Ink),
                (F(data.Num("frame_avg_ms"), 1), "HSKTPS.Viewer.Tile.FrameAvg".Translate(), Ink),
                (F(p99, 1), "HSKTPS.Viewer.Tile.FrameP99".Translate(), double.IsNaN(p99) ? Ink : p99 > 100 ? CAwful : p99 > 50 ? CBad : p99 > 33.4 ? CWarn : Ink),
                (F(data.Num("tick_avg_ms"), 2), "HSKTPS.Viewer.Tile.TickAvg".Translate(), Ink),
                (F(data.Num("tick_worst_ms"), 1), "HSKTPS.Viewer.Tile.TickWorst".Translate(), Ink),
                (F(data.Num("overhead_ms_s"), 0), "HSKTPS.Viewer.Tile.Overhead".Translate(), CSoft),
            };
            float gap = 8f, tw = (r.width - gap * (tiles.Count - 1)) / tiles.Count;
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = new Rect(r.x + i * (tw + gap), r.y, tw, r.height);
                Panel(t, PanelBg);
                Text.Font = GameFont.Medium;
                Text.Anchor = TextAnchor.UpperCenter;
                GUI.color = tiles[i].col;
                Widgets.Label(new Rect(t.x, t.y + 4f, t.width, 32f), tiles[i].val);
                Text.Font = GameFont.Tiny;
                GUI.color = CSoft;
                Widgets.Label(new Rect(t.x + 2f, t.y + 36f, t.width - 4f, 20f), tiles[i].cap);
                GUI.color = Ink;
                Text.Anchor = TextAnchor.UpperLeft;
                TooltipHandler.TipRegion(t, ("HSKTPS.Viewer.TileTip." + i).Translate());
            }
            Text.Font = GameFont.Small;
            return r.yMax;
        }

        float DrawBudget(float x, float y, float w)
        {
            double upd = data.Num("budget_update_ms"), tick = data.Num("budget_tick_ms"), gui = data.Num("budget_gui_ms"), rest = data.Num("budget_rest_ms");
            if (double.IsNaN(upd) || double.IsNaN(gui) || double.IsNaN(rest)) return y;
            if (double.IsNaN(tick)) tick = 0;
            double updOnly = Math.Max(0, upd - tick), total = tick + updOnly + gui + rest;
            if (total <= 0) return y;

            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(x, y, w, 24f), "HSKTPS.Viewer.Budget.Title".Translate(F(total, 1)));
            y += 24f;
            var seg = new[]
            {
                (tick, CTick, "HSKTPS.Viewer.Budget.Ticks".Translate().ToString()),
                (updOnly, CUpdate, "HSKTPS.Viewer.Budget.Update".Translate().ToString()),
                (gui, CGui, "HSKTPS.Viewer.Budget.Gui".Translate().ToString()),
                (rest, CRest, "HSKTPS.Viewer.Budget.Rest".Translate().ToString()),
            };
            var bar = new Rect(x, y, w, 26f);
            float cx = bar.x;
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            foreach (var s in seg)
            {
                float sw = (float)(s.Item1 / total) * bar.width;
                if (sw <= 0f) continue;
                var sr = new Rect(cx, bar.y, sw, bar.height);
                Widgets.DrawBoxSolid(sr, Fill(s.Item2));
                string txt = F(s.Item1, 1) + " ms";
                if (Text.CalcSize(txt).x + 6f < sw) { GUI.color = Color.white; Widgets.Label(sr, txt); GUI.color = Ink; }
                if (Mouse.IsOver(sr)) hoverText = s.Item3 + ": " + F(s.Item1, 2) + " ms (" + F(s.Item1 / total * 100, 1) + " %)";
                cx += sw;
            }
            Text.Anchor = TextAnchor.UpperLeft;
            y += 30f;
            float lx = x;
            foreach (var s in seg) lx = Legend(lx, y, Fill(s.Item2), s.Item3 + " " + F(s.Item1 / total * 100, 0) + "%");
            y += 18f;
            GUI.color = CSoft;
            string hint = "HSKTPS.Viewer.Budget.Hint".Translate();
            float hh = Text.CalcHeight(hint, w);
            Widgets.Label(new Rect(x, y, w, hh), hint);
            GUI.color = Ink;
            Text.Font = GameFont.Small;
            return y + hh;
        }

        static float Legend(float x, float y, Color c, string label)
        {
            Widgets.DrawBoxSolid(new Rect(x, y + 4f, 10f, 10f), c);
            float lw = Text.CalcSize(label).x;
            GUI.color = CSoft;
            Widgets.Label(new Rect(x + 14f, y, lw + 4f, 18f), label);
            GUI.color = Ink;
            return x + 14f + lw + 16f;
        }

        // ------------------------------------------------------------------ charts

        /// <summary>Title, y axis with nice gridlines; returns the plot area.</summary>
        Rect ChartFrame(Rect r, string title, double maxY, out double top)
        {
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(r.x, r.y, r.width, 24f), title);
            var plot = new Rect(r.x + 44f, r.y + 26f, r.width - 48f, r.height - 26f - 16f);
            Panel(plot, new Color(1f, 1f, 1f, 0.03f));
            double step = Nice(Math.Max(1e-6, maxY) / 4.0);
            top = Math.Max(step, Math.Ceiling(maxY / step) * step);
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = CSoft;
            for (double v = 0; v <= top + step * 0.01; v += step)
            {
                float gy = plot.yMax - (float)(v / top) * plot.height;
                Widgets.DrawBoxSolid(new Rect(plot.x, gy, plot.width, 1f), CGrid);
                Widgets.Label(new Rect(r.x, gy - 9f, 40f, 18f), v >= 100 || step >= 1 ? v.ToString("F0", Inv) : v.ToString("0.##", Inv));
            }
            GUI.color = Ink;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            return plot;
        }

        static double Nice(double x)
        {
            double p = Math.Pow(10, Math.Floor(Math.Log10(x)));
            double m = x / p;
            return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * p;
        }

        void XAxis(Rect plot, double seconds)
        {
            if (seconds <= 0) return;
            Text.Font = GameFont.Tiny;
            GUI.color = CSoft;
            double step = Nice(seconds / 8.0);
            for (double t = 0; t <= seconds + 1e-6; t += step)
            {
                float x = plot.x + (float)(t / seconds) * plot.width;
                Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(x - 30f, plot.yMax + 1f, 60f, 16f), t.ToString("0.#", Inv) + " s");
            }
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Ink;
            Text.Font = GameFont.Small;
        }

        /// <summary>A dashed reference line with its label on a dark plate, at the right end of the plot (or the left, so two close lines do not overlap).</summary>
        void RefLine(Rect plot, double top, double v, Color c, string label, bool left = false)
        {
            if (v > top) return;
            float gy = plot.yMax - (float)(v / top) * plot.height;
            var line = new Color(c.r, c.g, c.b, 0.8f);
            for (float x = plot.x; x < plot.xMax; x += 9f) Widgets.DrawBoxSolid(new Rect(x, gy, Math.Min(5f, plot.xMax - x), 1f), line);
            Text.Font = GameFont.Tiny;
            float lw = Text.CalcSize(label).x + 8f;
            float ly = gy - 18f < plot.y ? gy + 2f : gy - 18f;
            var lr = new Rect(left ? plot.x + 4f : plot.xMax - lw - 4f, ly, lw, 16f);
            Widgets.DrawBoxSolid(lr, new Color(0.08f, 0.08f, 0.09f, 0.85f));
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = c;
            Widgets.Label(lr, label);
            GUI.color = Ink;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
        }

        /// <summary>
        /// Columns for n values in the plot: one per value while they fit, otherwise one per pixel column showing the value picked by
        /// <paramref name="pick"/> (the worst one, so spikes survive). Returns the hovered value index or -1.
        /// </summary>
        int Columns(Rect plot, int n, Func<int, double> key, Action<int, Rect> drawColumn)
        {
            if (n <= 0) return -1;
            int cols = Math.Min(n, Math.Max(1, (int)plot.width));
            float cw = plot.width / cols;
            float gap = cw >= 5f ? 1f : 0f;
            int hovered = -1;
            bool mouseIn = Mouse.IsOver(plot);
            float mx = Event.current.mousePosition.x;
            for (int c = 0; c < cols; c++)
            {
                int a = (int)((long)c * n / cols), b = Math.Max(a + 1, (int)((long)(c + 1) * n / cols));
                int best = a;
                double bv = key(a);
                for (int i = a + 1; i < b && i < n; i++) { double v = key(i); if (v > bv) { bv = v; best = i; } }
                var col = new Rect(plot.x + c * cw, plot.y, Math.Max(1f, cw - gap), plot.height);
                drawColumn(best, col);
                if (mouseIn && mx >= plot.x + c * cw && mx < plot.x + (c + 1) * cw)
                {
                    hovered = best;
                    Widgets.DrawBoxSolid(new Rect(plot.x + c * cw, plot.y, Math.Max(1f, cw), plot.height), new Color(1f, 1f, 1f, 0.10f));
                }
            }
            return hovered;
        }

        static Rect Bar(Rect col, double top, double from, double to)
        {
            float y0 = col.yMax - (float)(Math.Min(from, top) / top) * col.height;
            float y1 = col.yMax - (float)(Math.Min(to, top) / top) * col.height;
            return new Rect(col.x, y1, col.width, Math.Max(0f, y0 - y1));
        }

        float DrawFrameChart(Rect r)
        {
            var ms = data.FrameMs;
            // scale to the 99.5th percentile so one giant freeze does not flatten everything; taller columns are clipped and marked
            var sorted = (float[])ms.Clone();
            Array.Sort(sorted);
            double cap = Math.Max(20.0, sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.995))] * 1.1);
            double top;
            var plot = ChartFrame(r, "HSKTPS.Viewer.Chart.Frames".Translate(ms.Length), cap, out top);
            // what counts as a spike depends on the speed (55 ms frames are normal on Ultrafast), so it is twice this recording's average
            double avg = 0;
            foreach (var f in ms) avg += f;
            avg /= ms.Length;
            int hov = Columns(plot, ms.Length, i => ms[i], (i, col) =>
            {
                double v = ms[i];
                Color c = v > 100 ? CAwful : v > avg * 2 ? CWarn : CFrame;
                Widgets.DrawBoxSolid(Bar(col, top, 0, v), c);
                if (v > top) Widgets.DrawBoxSolid(new Rect(col.x, col.y, col.width, 3f), Ink);
            });
            RefLine(plot, top, 16.67, CTick, "16.7 ms = 60 FPS", true);
            RefLine(plot, top, 33.3, CSoft, "33.3 ms = 30 FPS");
            XAxis(plot, data.FrameT.Length > 0 ? data.FrameT[data.FrameT.Length - 1] : 0);
            if (hov >= 0) hoverText = "HSKTPS.Viewer.Hover.Frame".Translate(hov + 1, F(ms[hov], 1), F(data.FrameT.Length > hov ? data.FrameT[hov] : 0, 2));
            return r.yMax;
        }

        float DrawFrameChartFallback(Rect r)
        {
            var tl = data.Timeline;
            double max = tl.Max(s => s.MaxFrame);
            double top;
            var plot = ChartFrame(r, "HSKTPS.Viewer.Chart.FramesFallback".Translate(), Math.Max(20, max * 1.05), out top);
            int hov = Columns(plot, tl.Count, i => tl[i].MaxFrame, (i, col) =>
            {
                Widgets.DrawBoxSolid(Bar(col, top, 0, tl[i].MaxFrame), new Color(CBad.r, CBad.g, CBad.b, 0.45f));
                Widgets.DrawBoxSolid(Bar(col, top, 0, tl[i].AvgFrame), CFrame);
            });
            RefLine(plot, top, 16.67, CTick, "16.7 ms = 60 FPS", true);
            RefLine(plot, top, 33.3, CSoft, "33.3 ms = 30 FPS");
            XAxis(plot, tl[tl.Count - 1].T);
            if (hov >= 0) hoverText = SecondText(tl[hov]);
            return r.yMax;
        }

        float DrawTpsChart(Rect r)
        {
            var tl = data.Timeline;
            double max = Math.Max(60, tl.Max(s => (double)s.Ticks));
            double top;
            var plot = ChartFrame(r, "HSKTPS.Viewer.Chart.Tps".Translate(), max * 1.05, out top);
            int hov = Columns(plot, tl.Count, i => -tl[i].Ticks /* the slowest second wins when squeezed */, (i, col) =>
                Widgets.DrawBoxSolid(Bar(col, top, 0, tl[i].Ticks), Fill(CTick)));
            RefLine(plot, top, 60, CSoft, "60 TPS = 1x");
            XAxis(plot, tl[tl.Count - 1].T);
            if (hov >= 0) hoverText = SecondText(tl[hov]);
            return r.yMax;
        }

        float DrawLoadChart(Rect r)
        {
            var tl = data.Timeline;
            double max = tl.Max(s => Math.Max(s.UpdateMs, s.TickMs) + s.GuiMs);
            double top;
            var plot = ChartFrame(r, "HSKTPS.Viewer.Chart.Load".Translate(), Math.Max(100, max * 1.05), out top);
            int hov = Columns(plot, tl.Count, i => tl[i].UpdateMs + tl[i].GuiMs, (i, col) =>
            {
                var s = tl[i];
                double tick = s.TickMs, upd = Math.Max(0, s.UpdateMs - s.TickMs);
                Widgets.DrawBoxSolid(Bar(col, top, 0, tick), Fill(CTick));
                Widgets.DrawBoxSolid(Bar(col, top, tick, tick + upd), Fill(CUpdate));
                Widgets.DrawBoxSolid(Bar(col, top, tick + upd, tick + upd + s.GuiMs), Fill(CGui));
                // only the full collection is marked: small ones (GC1) happen nearly every second and drew a solid line; they are in the tooltip
                if (s.Gc2 > 0) Widgets.DrawBoxSolid(new Rect(col.x, col.y, col.width, 4f), CAwful);
            });
            RefLine(plot, top, 1000, CSoft, "1000 ms = " + "HSKTPS.Viewer.WholeSecond".Translate());
            XAxis(plot, tl[tl.Count - 1].T);
            float ly = r.yMax + 2f;
            Text.Font = GameFont.Tiny;
            float lx = plot.x;
            lx = Legend(lx, ly, Fill(CTick), "HSKTPS.Viewer.Budget.Ticks".Translate());
            lx = Legend(lx, ly, Fill(CUpdate), "HSKTPS.Viewer.Budget.Update".Translate());
            lx = Legend(lx, ly, Fill(CGui), "HSKTPS.Viewer.Budget.Gui".Translate());
            lx = Legend(lx, ly, CAwful, "HSKTPS.Viewer.Gc2".Translate());
            Text.Font = GameFont.Small;
            if (hov >= 0) hoverText = SecondText(tl[hov]);
            return r.yMax + 20f;
        }

        string SecondText(ReportData.Second s)
        {
            return "HSKTPS.Viewer.Hover.Second".Translate(F(s.T, 0), s.Ticks, s.Frames, F(s.AvgFrame, 1), F(s.MaxFrame, 1)) + "\n"
                + "HSKTPS.Viewer.Hover.SecondLoad".Translate(F(s.TickMs, 0), F(Math.Max(0, s.UpdateMs - s.TickMs), 0), F(s.GuiMs, 0)) + "\n"
                + "HSKTPS.Viewer.Hover.SecondGc".Translate(s.Gc0 + "/" + s.Gc1 + "/" + s.Gc2, F(s.HeapMb, 0), s.Speed ?? "");
        }

        // ------------------------------------------------------------------ mods

        void DrawMods(Rect r)
        {
            var rows = data.Mods.Where(m => m.Total > 0.0005 || m.Content > 0.0005).ToList();
            float y = r.y;
            Text.Font = GameFont.Tiny;
            float lx = r.x;
            lx = Legend(lx, y, CTick, "HSKTPS.Viewer.Cat.Tick".Translate());
            lx = Legend(lx, y, CUpdate, "HSKTPS.Viewer.Cat.Update".Translate());
            lx = Legend(lx, y, CGui, "HSKTPS.Viewer.Cat.GUI".Translate());
            lx = Legend(lx, y, CHarmony, "HSKTPS.Viewer.Cat.Harmony".Translate());
            y += 20f;
            y += HintLine(new Rect(r.x, y, r.width, 20f), "HSKTPS.Viewer.Mods.Hint".Translate()) + 4f;
            Text.Font = GameFont.Small;

            const float rowH = 28f, nameW = 300f, numW = 90f;
            // header
            float barW = r.width - 16f - nameW - numW * 3 - 12f;
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.DrawBoxSolid(new Rect(r.x, y + 21f, r.width - 16f, 1f), Divider);
            GUI.color = CSoft;
            float hx = r.x + nameW + barW + 8f;
            Widgets.Label(new Rect(hx, y, numW, 20f), "HSKTPS.Viewer.Col.MsS".Translate());
            Widgets.Label(new Rect(hx + numW, y, numW, 20f), "HSKTPS.Viewer.Col.Content".Translate());
            Widgets.Label(new Rect(hx + numW * 2, y, numW, 20f), "HSKTPS.Viewer.Col.Worst".Translate());
            GUI.color = Ink;
            Text.Anchor = TextAnchor.UpperLeft;
            y += 24f;

            var outR = new Rect(r.x, y, r.width, r.yMax - y);
            var view = new Rect(0f, 0f, r.width - 16f, Math.Max(outR.height, rows.Count * rowH));
            Widgets.BeginScrollView(outR, ref modsScroll, view);
            double max = rows.Count > 0 ? rows.Max(m => m.Total) : 1;
            if (max <= 0) max = 1;
            int first = Math.Max(0, (int)(modsScroll.y / rowH)), last = Math.Min(rows.Count, first + (int)(outR.height / rowH) + 2);
            for (int i = first; i < last; i++)
            {
                var m = rows[i];
                var row = new Rect(0f, i * rowH, view.width, rowH);
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(row.x + 4f, row.y, nameW - 8f, rowH), m.Mod.Truncate(nameW - 8f));
                var bar = new Rect(row.x + nameW, row.y + 8f, barW, rowH - 16f);
                float bx = bar.x;
                int heat;
                modHeat.TryGetValue(m.Mod ?? "", out heat);
                if (heat > 0)
                    // a method over 3 / 6 ms/s: the whole bar in the warning colour (the split by category is in the tooltip)
                    Widgets.DrawBoxSolid(new Rect(bx, bar.y, (float)(m.Total / max) * bar.width, bar.height), heat == 2 ? CAwful : CWarn);
                else
                    foreach (var part in new[] { (m.Tick, CTick), (m.Update, CUpdate), (m.Gui, CGui), (m.Harmony, CHarmony) })
                    {
                        float pw = (float)(part.Item1 / max) * bar.width;
                        if (pw <= 0f) continue;
                        Widgets.DrawBoxSolid(new Rect(bx, bar.y, pw, bar.height), part.Item2);
                        bx += pw;
                    }
                Text.Anchor = TextAnchor.MiddleRight;
                float nx = bar.xMax + 8f;
                GUI.color = Color.white;
                Widgets.Label(new Rect(nx, row.y, numW, rowH), F(m.Total, 2));
                GUI.color = CSoft;
                Widgets.Label(new Rect(nx + numW, row.y, numW, rowH), m.Content > 0 ? F(m.Content, 2) : "");
                Widgets.Label(new Rect(nx + numW * 2, row.y, numW, rowH), F(m.Worst, 2));
                GUI.color = Ink;
                Text.Anchor = TextAnchor.UpperLeft;
                if (Mouse.IsOver(row))
                {
                    TooltipHandler.TipRegion(row, "HSKTPS.Viewer.Mods.Tip".Translate(m.Mod, F(m.Total, 2), F(m.Tick, 2), F(m.Update, 2), F(m.Gui, 2), F(m.Harmony, 2), F(m.CallsS, 0), F(m.Worst, 2), F(m.Content, 2), m.TopHook ?? ""));
                    if (Widgets.ButtonInvisible(row))
                    {
                        methodsTree.SetQuery(m.Mod);
                        tab = Tab.Methods;
                    }
                }
            }
            Widgets.EndScrollView();
            Text.Font = GameFont.Small;
        }

        // ------------------------------------------------------------------ hover box

        void DrawHoverBox(string text)
        {
            Text.Font = GameFont.Tiny;
            var size = Text.CalcSize(text);
            float w = Mathf.Min(size.x + 16f, 520f), h = Text.CalcHeight(text, w - 12f) + 10f;
            var mp = Event.current.mousePosition;
            var r = new Rect(mp.x + 18f, mp.y + 18f, w, h);
            if (r.xMax > windowRect.width - 20f) r.x = mp.x - w - 10f;
            if (r.yMax > windowRect.height - 20f) r.y = mp.y - h - 10f;
            Widgets.DrawBoxSolid(r, new Color(0.08f, 0.08f, 0.08f, 0.92f));
            GUI.color = Outline;
            Widgets.DrawBox(r, 1);
            GUI.color = Ink;
            Widgets.Label(r.ContractedBy(6f, 5f), text);
            Text.Font = GameFont.Small;
        }

        /// <summary>Lets the trees hand a hover line to the window (it is drawn last, on top of everything).</summary>
        internal void SetHover(string s) { hoverText = s; }

        // ------------------------------------------------------------------ tree (methods / defs)

        internal sealed class TreeView
        {
            sealed class Node
            {
                public string Key, Label, Cat;
                public int Level;
                public ReportData.Row Leaf;
                public double Ms, CallsS, Worst;
                public int Count;
                public int Heat;            // 0 normal, 1 a method over 3 ms/s, 2 over 6; a group takes its hottest method's
                public List<Node> Kids;
            }

            readonly bool methods;
            List<ReportData.Row> rows = new List<ReportData.Row>();
            readonly HashSet<string> open = new HashSet<string>();
            // While searching everything starts expanded; these are the groups collapsed by hand during this search.
            readonly HashSet<string> closedInSearch = new HashSet<string>();
            readonly List<Node> visible = new List<Node>();
            readonly double[] levelMax = new double[3];
            string query = "", builtQuery;
            int sortCol;            // 0 ms/s, 1 calls/s, 2 us/call, 3 worst
            bool dirty = true;
            Vector2 scroll;
            double total;

            public TreeView(bool methods) { this.methods = methods; }

            public void SetRows(List<ReportData.Row> r) { rows = r; open.Clear(); dirty = true; scroll = Vector2.zero; }
            public void SetQuery(string q) { query = q ?? ""; dirty = true; scroll = Vector2.zero; }

            double SortKey(Node n)
            {
                switch (sortCol)
                {
                    case 1: return n.CallsS;
                    case 2: return n.Leaf != null ? n.Leaf.Us : (n.CallsS > 0 ? n.Ms * 1000.0 / n.CallsS : 0);
                    case 3: return n.Worst;
                    default: return n.Ms;
                }
            }

            void Rebuild()
            {
                dirty = false;
                if (builtQuery != query) closedInSearch.Clear();
                builtQuery = query;
                string q = query.Trim();
                bool filtering = q.Length > 0;
                var roots = new List<Node>();
                var byCat = new Dictionary<string, Node>();
                var byMod = new Dictionary<string, Node>();
                foreach (var r in rows)
                {
                    if (filtering && !Matches(r, q)) continue;
                    Node c;
                    if (!byCat.TryGetValue(r.Cat, out c))
                    {
                        c = new Node { Key = r.Cat, Label = methods ? CatLabel(r.Cat) : r.Cat, Cat = r.Cat, Level = 0, Kids = new List<Node>() };
                        byCat[r.Cat] = c; roots.Add(c);
                    }
                    string mk = r.Cat + "\u0001" + r.Mod;
                    Node m;
                    if (!byMod.TryGetValue(mk, out m))
                    {
                        m = new Node { Key = mk, Label = r.Mod, Cat = r.Cat, Level = 1, Kids = new List<Node>() };
                        byMod[mk] = m; c.Kids.Add(m);
                    }
                    var leaf = new Node { Key = mk + "\u0001" + r.Name + "\u0001" + r.Extra, Label = r.Name, Cat = r.Cat, Level = 2, Leaf = r, Ms = r.Ms, CallsS = r.CallsS, Worst = r.Worst, Count = 1 };
                    m.Kids.Add(leaf);
                    leaf.Heat = r.Ms > 6.0 ? 2 : r.Ms > 3.0 ? 1 : 0;
                    foreach (var n in new[] { m, c }) { n.Ms += r.Ms; n.CallsS += r.CallsS; n.Worst = Math.Max(n.Worst, r.Worst); n.Count++; n.Heat = Math.Max(n.Heat, leaf.Heat); }
                }
                Comparison<Node> cmp = (a, b) => SortKey(b).CompareTo(SortKey(a));
                roots.Sort(cmp);
                foreach (var c in roots) { c.Kids.Sort(cmp); foreach (var m in c.Kids) m.Kids.Sort(cmp); }
                total = roots.Sum(n => n.Ms);
                for (int i = 0; i < 3; i++) levelMax[i] = 1e-9;
                visible.Clear();
                foreach (var c in roots) Walk(c, filtering);
            }

            bool IsOpen(string key, bool filtering) { return filtering ? !closedInSearch.Contains(key) : open.Contains(key); }

            void Walk(Node n, bool forceOpen)
            {
                visible.Add(n);
                if (n.Ms > levelMax[n.Level]) levelMax[n.Level] = n.Ms;
                if (n.Kids == null || !IsOpen(n.Key, forceOpen)) return;
                foreach (var k in n.Kids) Walk(k, forceOpen);
            }

            static bool Matches(ReportData.Row r, string q)
            {
                return Has(r.Name, q) || Has(r.Mod, q) || Has(r.Extra, q) || Has(r.Family, q) || Has(r.Type, q);
            }

            static bool Has(string s, string q) { return s != null && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }

            public void Draw(Rect r, ReportData data, Dialog_ReportViewer owner)
            {
                // search + expand/collapse
                float y = r.y;
                string q = Widgets.TextField(new Rect(r.x, y, Math.Min(360f, r.width * 0.45f), 28f), query);
                if (q != query) { query = q; dirty = true; scroll = Vector2.zero; }
                if (query.Length == 0)
                {
                    Text.Font = GameFont.Tiny;
                    GUI.color = CSoft;
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(r.x + 8f, y, 300f, 28f), "HSKTPS.Viewer.Search".Translate());
                    Text.Anchor = TextAnchor.UpperLeft;
                    GUI.color = Ink;
                    Text.Font = GameFont.Small;
                }
                float bx = r.x + Math.Min(360f, r.width * 0.45f) + 8f;
                if (Btn(new Rect(bx, y, 120f, 28f), "HSKTPS.Viewer.ExpandAll".Translate()))
                {
                    foreach (var row in rows) { open.Add(row.Cat); open.Add(row.Cat + "\u0001" + row.Mod); }
                    closedInSearch.Clear();
                    dirty = true;
                }
                if (Btn(new Rect(bx + 126f, y, 120f, 28f), "HSKTPS.Viewer.CollapseAll".Translate()))
                {
                    open.Clear();
                    foreach (var row in rows) { closedInSearch.Add(row.Cat); closedInSearch.Add(row.Cat + "\u0001" + row.Mod); }
                    dirty = true;
                }
                if (query.Length > 0 && Btn(new Rect(bx + 252f, y, 90f, 28f), "HSKTPS.Viewer.ClearSearch".Translate())) { query = ""; dirty = true; }
                y += 32f;

                if (dirty || builtQuery != query) Rebuild();

                y += HintLine(new Rect(r.x, y, r.width, 20f), (methods ? "HSKTPS.Viewer.Methods.Hint" : "HSKTPS.Viewer.Defs.Hint").Translate(F(total, 1))) + 4f;
                Text.Font = GameFont.Small;

                // columns
                const float rowH = 26f, barW = 130f, numW = 92f;
                float nameW = r.width - 16f - barW - numW * 5 - 10f;
                string[] heads = { "HSKTPS.Viewer.Col.MsS", "HSKTPS.Viewer.Col.Pct", "HSKTPS.Viewer.Col.CallsS", "HSKTPS.Viewer.Col.UsCall", "HSKTPS.Viewer.Col.Worst" };
                int[] sortOf = { 0, 0, 1, 2, 3 };
                float hx = r.x + nameW + barW + 10f;
                Text.Anchor = TextAnchor.MiddleRight;
                Widgets.DrawBoxSolid(new Rect(r.x, y + 21f, r.width - 16f, 1f), Divider);
                for (int i = 0; i < heads.Length; i++)
                {
                    var hr = new Rect(hx + i * numW, y, numW, 20f);
                    bool active = sortCol == sortOf[i] && i != 1;
                    GUI.color = active ? Color.white : CSoft;
                    Widgets.Label(hr, heads[i].Translate() + (active ? " ▾" : ""));
                    if (i != 1 && Widgets.ButtonInvisible(hr)) { sortCol = sortOf[i]; dirty = true; }
                }
                GUI.color = Ink;
                Text.Anchor = TextAnchor.UpperLeft;
                y += 24f;

                var outR = new Rect(r.x, y, r.width, r.yMax - y);
                if (visible.Count == 0)
                {
                    Widgets.Label(outR, (rows.Count == 0 ? "HSKTPS.Viewer.Empty" : "HSKTPS.Viewer.NothingFound").Translate());
                    Text.Font = GameFont.Small;
                    return;
                }
                var view = new Rect(0f, 0f, r.width - 16f, Math.Max(outR.height, visible.Count * rowH));
                Widgets.BeginScrollView(outR, ref scroll, view);
                int first = Math.Max(0, (int)(scroll.y / rowH)), last = Math.Min(visible.Count, first + (int)(outR.height / rowH) + 2);
                bool toggled = false;
                for (int i = first; i < last; i++)
                {
                    var n = visible[i];
                    var row = new Rect(0f, i * rowH, view.width, rowH);
                    if (n.Level == 0 && i > 0) Widgets.DrawBoxSolid(new Rect(0f, row.y, view.width, 1f), Divider);   // a thin line between categories
                    if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                    float indent = 4f + n.Level * 18f;
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Text.Font = GameFont.Small;
                    if (n.Kids != null)
                    {
                        bool isOpen = IsOpen(n.Key, query.Trim().Length > 0);
                        GUI.color = CSoft;
                        Widgets.Label(new Rect(indent, row.y, 16f, rowH), isOpen ? "▼" : "▶");
                        GUI.color = Ink;
                    }
                    if (n.Level == 0) Widgets.DrawBoxSolid(new Rect(0f, row.y + 4f, 3f, rowH - 8f), methods ? CatColor(n.Cat) : CDef);
                    string label = n.Label + (n.Kids != null ? "  (" + n.Count + ")" : "");
                    // one colour for every level; an opened category or mod is bold, so the group heads stand out from their rows
                    GUI.color = NameInk;
                    bool bold = n.Kids != null && IsOpen(n.Key, query.Trim().Length > 0);
                    string shown = label.Truncate(nameW - indent - (bold ? 30f : 18f));   // bold is wider than Truncate measures
                    Widgets.Label(new Rect(indent + 16f, row.y, nameW - indent - 16f, rowH), bold ? "<b>" + shown + "</b>" : shown);
                    GUI.color = Ink;

                    var bar = new Rect(nameW, row.y + 8f, barW, rowH - 16f);
                    float fill = (float)Math.Min(1.0, n.Ms / levelMax[n.Level]);
                    Widgets.DrawBoxSolid(new Rect(bar.x, bar.y, bar.width * fill, bar.height), LeafBarColor(n, methods ? CatColor(n.Cat) : CDef));

                    Text.Anchor = TextAnchor.MiddleRight;
                    float nx = bar.xMax + 10f;
                    GUI.color = Color.white;
                    Widgets.Label(new Rect(nx, row.y, numW, rowH), F(n.Ms, n.Ms >= 10 ? 1 : 2));
                    GUI.color = CSoft;
                    Widgets.Label(new Rect(nx + numW, row.y, numW, rowH), total > 0 ? F(n.Ms / total * 100, 1) + "%" : "");
                    Widgets.Label(new Rect(nx + numW * 2, row.y, numW, rowH), Count(n.CallsS));
                    Widgets.Label(new Rect(nx + numW * 3, row.y, numW, rowH), n.Leaf != null ? F(n.Leaf.Us, 2) : "");
                    Widgets.Label(new Rect(nx + numW * 4, row.y, numW, rowH), F(n.Worst, 2));
                    GUI.color = Ink;
                    Text.Anchor = TextAnchor.UpperLeft;

                    if (Mouse.IsOver(row))
                    {
                        TooltipHandler.TipRegion(row, n.Leaf != null ? LeafTip(n.Leaf) : GroupTip(n));
                        if (Widgets.ButtonInvisible(row))
                        {
                            if (n.Kids != null)
                            {
                                var set = query.Trim().Length > 0 ? closedInSearch : open;
                                if (!set.Remove(n.Key)) set.Add(n.Key);
                                toggled = true;
                            }
                            else
                            {
                                GUIUtility.systemCopyBuffer = n.Leaf.Name;
                                Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Click);
                            }
                        }
                    }
                }
                Widgets.EndScrollView();
                Text.Font = GameFont.Small;
                if (toggled) dirty = true;
            }

            /// <summary>A method or def over 6 ms/s is red, over 3 yellow; a category or mod takes the colour of its hottest method, so the way to it shows while collapsed.</summary>
            static Color LeafBarColor(Node n, Color normal)
            {
                return n.Heat == 2 ? CAwful : n.Heat == 1 ? CWarn : normal;
            }

            string GroupTip(Node n)
            {
                return n.Label + "\n\n" + "HSKTPS.Viewer.Col.MsS".Translate() + ": " + F(n.Ms, 3)
                    + "\n" + "HSKTPS.Viewer.Col.CallsS".Translate() + ": " + F(n.CallsS, 0)
                    + "\n" + "HSKTPS.Viewer.Col.Worst".Translate() + ": " + F(n.Worst, 3);
            }

            string LeafTip(ReportData.Row r)
            {
                var s = r.Name;
                if (!string.IsNullOrEmpty(r.Type)) s += "\n" + r.Type;
                if (!string.IsNullOrEmpty(r.Extra)) s += "\n" + r.Extra;
                s += "\n\n" + "HSKTPS.Viewer.LeafTip".Translate(r.Mod, string.IsNullOrEmpty(r.Family) ? "—" : r.Family, F(r.Ms, 3), F(r.CallsS, 0), F(r.Us, 3), F(r.Worst, 3));
                return s;
            }
        }
    }
}
