using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace HSKPerformance
{
    /// <summary>
    /// Options > Mod settings > HSK TPS Booster, laid out like the Camera+ settings: topics with icons on the left, the switches of
    /// the chosen topic grouped under header bars in the middle, and on the right the description of whatever the mouse is over.
    /// Everything else (recording length, hook groups, colours, speed thresholds) lives in config.txt, which the recorder and the fixes read.
    /// </summary>
    public sealed class HSKPerformanceMod : Mod
    {
        ProbeConfig cfg;
        string applied;   // the switches as last saved, to notice a click

        enum Topic { All, Fixes, FarMap, Risky, Temporary, Interface, Reports }

        sealed class TopicDef
        {
            public Topic Id; public string Key; public string Icon;
            public TopicDef(Topic id, string key, string icon) { Id = id; Key = key; Icon = icon; }
        }

        // Icons are vanilla textures (loaded without error reporting: a missing one just leaves the row without an icon).
        static readonly TopicDef[] Topics =
        {
            new TopicDef(Topic.Reports, "HSKTPS.Topic.Reports", "UI/Buttons/OpenStatsReport"),
            new TopicDef(Topic.FarMap, "HSKTPS.Topic.FarMap", "UI/Buttons/ShowWorldFeatures"),
            new TopicDef(Topic.All, "HSKTPS.Topic.All", null),
            new TopicDef(Topic.Fixes, "HSKTPS.Topic.Fixes", "UI/Buttons/AutoRebuild"),
            new TopicDef(Topic.Risky, "HSKTPS.Topic.Risky", "UI/Buttons/DevRoot/ToggleTweak"),
            new TopicDef(Topic.Temporary, "HSKTPS.Topic.Temporary", "UI/Buttons/Suspend"),
            new TopicDef(Topic.Interface, "HSKTPS.Topic.Interface", "UI/Buttons/DevRoot/ToggleLog"),
        };

        const float TopRow = 34f, Gap = 12f, NavItemPad = 8f, IconSize = 26f, CheckSize = 24f;
        static readonly Color HeaderFill = new Color(1f, 1f, 1f, 0.13f);
        static readonly Color HoverFill = new Color(1f, 1f, 1f, 0.06f);
        static readonly Color RowHoverFill = new Color(1f, 1f, 1f, 0.035f);
        static readonly Color DisabledText = new Color(0.55f, 0.55f, 0.55f);
        static readonly Color NoteColor = new Color(0.95f, 0.72f, 0.36f);

        static readonly Dictionary<string, Texture2D> icons = new Dictionary<string, Texture2D>();

        Topic selected = Topic.All;
        Vector2 scroll;
        float contentHeight = 1f;
        string helpTitle, helpBody, helpExtra;   // filled by whatever the mouse is over during this frame

        public HSKPerformanceMod(ModContentPack content) : base(content) { }

        public override string SettingsCategory() { return "HSK TPS Booster"; }

        void Ensure()
        {
            if (cfg != null) return;
            cfg = ProbeConfig.Load();
            applied = Switches();
        }

        string Switches()
        {
            bool[] b = { cfg.FixRotStorage, cfg.FixFarMap, cfg.FixPawnEffects, cfg.FixMothballHediffs, cfg.MarkerBadges, cfg.FixCameraCache, cfg.ShowFpsTps, cfg.LogVerbose,
                cfg.FixSurvivalToolCache, cfg.FixStatCache, cfg.FixStratumRoofDirty, cfg.FixMendingBillPause, cfg.FixShieldStation };
            var c = new char[b.Length];
            for (int i = 0; i < b.Length; i++) c[i] = b[i] ? '1' : '0';
            return new string(c);
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Ensure();
            MultiplayerPolicy.Apply(cfg);
            var window = Find.WindowStack.currentlyDrawnWindow;
            if (window != null && !window.draggable) window.draggable = true;
            helpTitle = helpBody = helpExtra = null;

            var font = Text.Font; var anchor = Text.Anchor; var color = GUI.color; bool enabled = GUI.enabled;
            try
            {
                Text.Font = GameFont.Small;
                var top = new Rect(inRect.x, inRect.y, inRect.width, TopRow);
                DrawTopActions(top);
                var body = new Rect(inRect.x, top.yMax + 8f, inRect.width, inRect.height - TopRow - 8f);
                float helpW = Mathf.Min(230f, Mathf.Max(190f, body.width * 0.25f));
                float navW = Mathf.Min(170f, Mathf.Max(140f, body.width * 0.19f));
                var nav = new Rect(body.x, body.y, navW, body.height);
                var content = new Rect(nav.xMax + Gap, body.y, body.width - navW - helpW - 2 * Gap, body.height);
                var help = new Rect(content.xMax + Gap, body.y, helpW, body.height);
                DrawNavigation(nav);
                DrawContent(content);
                DrawHelp(help);
            }
            finally
            {
                Text.Font = font; Text.Anchor = anchor; GUI.color = color; GUI.enabled = enabled;
            }

            string now = Switches();
            if (now != applied)
            {
                applied = now;
                cfg.Save();
                PerfFixes.Reload(cfg);
            }
        }

        // --- top row ---------------------------------------------------------------------------------------------------------

        void DrawTopActions(Rect rect)
        {
            string reset = "HSKTPS.Settings.Reset".Translate();
            string reports = "HSKTPS.Viewer.OpenButton".Translate();
            float resetW = Mathf.Min(200f, Text.CalcSize(reset).x + 24f);
            float reportsW = Mathf.Min(280f, Text.CalcSize(reports).x + 24f);
            var resetRect = new Rect(rect.xMax - resetW, rect.y + 2f, resetW, rect.height - 4f);
            var reportsRect = new Rect(resetRect.x - 8f - reportsW, resetRect.y, reportsW, resetRect.height);
            if (Widgets.ButtonText(reportsRect, reports)) ReportViewer.OpenLatest();
            if (Widgets.ButtonText(resetRect, reset))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("HSKTPS.Settings.ResetConfirm".Translate(), RestoreDefaults, destructive: true));
            if (Mouse.IsOver(resetRect)) SetHelp("HSKTPS.Settings.Reset", "HSKTPS.Settings.Reset.Desc");
        }

        /// <summary>Only the switches of this window; colours, hediff lists and other config.txt values stay as they are.</summary>
        void RestoreDefaults()
        {
            var d = new ProbeConfig();
            cfg.FixRotStorage = d.FixRotStorage; cfg.FixPawnEffects = d.FixPawnEffects; cfg.FixMothballHediffs = d.FixMothballHediffs;
            cfg.FixFarMap = d.FixFarMap; cfg.FarMapPx = d.FarMapPx; cfg.MarkerBadges = d.MarkerBadges; cfg.FixCameraCache = d.FixCameraCache;
            cfg.FixSurvivalToolCache = d.FixSurvivalToolCache; cfg.FixStatCache = d.FixStatCache;
            cfg.FixStratumRoofDirty = d.FixStratumRoofDirty; cfg.FixMendingBillPause = d.FixMendingBillPause; cfg.FixShieldStation = d.FixShieldStation;
            cfg.ShowFpsTps = d.ShowFpsTps; cfg.LogVerbose = d.LogVerbose; cfg.OpenViewerAfterReport = d.OpenViewerAfterReport;
            FarMap.ThresholdPx = cfg.FarMapPx;
            MultiplayerPolicy.Apply(cfg);
            cfg.Save();
            applied = Switches();
            PerfFixes.Reload(cfg);
        }

        // --- left: topics ----------------------------------------------------------------------------------------------------

        void DrawNavigation(Rect rect)
        {
            float y = rect.y;
            foreach (var t in Topics)
            {
                string label = t.Key.Translate();
                var icon = Icon(t.Icon);
                float textX = rect.x + NavItemPad + (icon != null ? IconSize + 8f : 0f);
                float textW = rect.xMax - NavItemPad - textX;
                float h = Mathf.Max(38f, Text.CalcHeight(label, textW) + 16f);
                var row = new Rect(rect.x, y, rect.width, h);
                if (selected == t.Id) Widgets.DrawBoxSolid(row, HeaderFill);
                else if (Mouse.IsOver(row)) Widgets.DrawBoxSolid(row, HoverFill);
                if (icon != null)
                    GUI.DrawTexture(new Rect(rect.x + NavItemPad, row.center.y - IconSize / 2f, IconSize, IconSize).ContractedBy(2f), icon, ScaleMode.ScaleToFit);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(textX, row.y, textW, h), label);
                Text.Anchor = TextAnchor.UpperLeft;
                if (Widgets.ButtonInvisible(row))
                {
                    if (selected != t.Id) { scroll = Vector2.zero; contentHeight = 1f; }
                    selected = t.Id;
                }
                if (Mouse.IsOver(row)) SetHelp(t.Key, t.Key + ".Desc");
                y += h + 2f;
            }
        }

        static Texture2D Icon(string path)
        {
            if (path == null) return null;
            if (!icons.TryGetValue(path, out var tex))
            {
                tex = ContentFinder<Texture2D>.Get(path, false);
                icons[path] = tex;
            }
            return tex;
        }

        // --- middle: groups --------------------------------------------------------------------------------------------------

        sealed class Ctx
        {
            public float X, Y, Width;
            public Rect Take(float h) { var r = new Rect(X, Y, Width, h); Y += h; return r; }
            public void Gap(float h) { Y += h; }
        }

        void DrawContent(Rect rect)
        {
            float height = Mathf.Max(contentHeight, rect.height);
            bool bar = height > rect.height;
            var view = new Rect(0f, 0f, rect.width - (bar ? 16f : 0f), height);
            Widgets.BeginScrollView(rect, ref scroll, view);
            var c = new Ctx { X = 12f, Y = 0f, Width = view.width - 24f };
            foreach (var t in Topics)
            {
                if (t.Id == Topic.All || (selected != Topic.All && selected != t.Id)) continue;
                c.Gap(6f);
                GroupTitle(c, t);
                c.Gap(10f);
                switch (t.Id)
                {
                    case Topic.Fixes: DrawFixes(c); break;
                    case Topic.FarMap: DrawFarMap(c); break;
                    case Topic.Risky: DrawRisky(c); break;
                    case Topic.Temporary: DrawTemporary(c); break;
                    case Topic.Interface: DrawInterface(c); break;
                    case Topic.Reports: DrawReports(c); break;
                }
                c.Gap(14f);
            }
            contentHeight = Mathf.Max(rect.height, c.Y + 12f);
            Widgets.EndScrollView();
        }

        void GroupTitle(Ctx c, TopicDef t)
        {
            string label = t.Key.Translate();
            var r = c.Take(Mathf.Max(28f, Text.CalcHeight(label, c.Width - 16f) + 6f));
            Widgets.DrawBoxSolid(r, HeaderFill);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(r.ContractedBy(8f, 0f), label);
            Text.Anchor = TextAnchor.UpperLeft;
            if (Mouse.IsOver(r)) SetHelp(t.Key, t.Key + ".Desc");
        }

        bool Locked => MultiplayerPolicy.Active;

        void DrawFixes(Ctx c)
        {
            if (Locked) Note(c, "HSKTPS.Multiplayer.Restricted".Translate(), NoteColor);
            Check(c, "HSKTPS.RotStorage", ref cfg.FixRotStorage, !Locked);
            Check(c, "HSKTPS.PawnEffects", ref cfg.FixPawnEffects, !Locked);
            Check(c, "HSKTPS.Mothball", ref cfg.FixMothballHediffs, !Locked);
            if (ShieldStationFix.Installed)
                Check(c, "HSKTPS.ShieldStation", ref cfg.FixShieldStation, !Locked);
            else
            {
                bool off = false;
                Check(c, "HSKTPS.ShieldStation", ref off, false, note: "HSKTPS.StratumRoof.Unavailable".Translate(ShieldStationFix.NotInstalledReason ?? "").ToString().Trim());
            }
        }

        void DrawFarMap(Ctx c)
        {
            bool before = cfg.FixFarMap;
            Check(c, "HSKTPS.FarMap", ref cfg.FixFarMap, true);
            if (cfg.FixFarMap != before && Locked) cfg.FarMapChosenInMultiplayer = true;
            if (!cfg.FixFarMap) return;
            float px = Slider(c, "HSKTPS.FarMap.Slider".Translate(cfg.FarMapPx.ToString("F0"), FarMap.CurrentPx.ToString("F0")), "HSKTPS.FarMap",
                cfg.FarMapPx, 4f, 60f, cfg.FarMapPx.ToString("F0") + " px");
            cfg.FarMapPx = Mathf.Round(px);
            FarMap.ThresholdPx = cfg.FarMapPx;
            Check(c, "HSKTPS.Badges", ref cfg.MarkerBadges, !Locked, indent: 20f);
            Check(c, "HSKTPS.CameraCache", ref cfg.FixCameraCache, !Locked, indent: 20f);
        }

        void DrawRisky(Ctx c)
        {
            Note(c, "HSKTPS.Experimental.Header".Translate(), NoteColor);
            Check(c, "HSKTPS.SurvivalTool", ref cfg.FixSurvivalToolCache, !Locked);
            Check(c, "HSKTPS.StatCache", ref cfg.FixStatCache, !Locked);
        }

        // Each temporary fix is tied to one exact build of another mod and stops working by itself when that mod is updated.
        // The Stratum one is rendering only and stays available in Multiplayer; the Mending one changes job choice and is locked there.
        void DrawTemporary(Ctx c)
        {
            Note(c, "HSKTPS.Temporary.Header".Translate(), DisabledText);
            Pinned(c, "HSKTPS.StratumRoof", ref cfg.FixStratumRoofDirty, StratumRoofFix.Installed, StratumRoofFix.NotInstalledReason, false);
            Pinned(c, "HSKTPS.MendingPause", ref cfg.FixMendingBillPause, MendingBillFix.Installed, MendingBillFix.NotInstalledReason, true);
        }

        void Pinned(Ctx c, string key, ref bool value, bool installed, string reason, bool lockedInMultiplayer)
        {
            if (!installed)
            {
                bool off = false;
                string note = "HSKTPS.StratumRoof.Unavailable".Translate(reason ?? "").ToString().Trim();
                Check(c, key, ref off, false, note: note);
                return;
            }
            bool locked = lockedInMultiplayer && Locked;
            Check(c, key, ref value, !locked, note: locked ? "HSKTPS.Settings.LockedInMultiplayer".Translate().ToString() : null);
        }

        void DrawInterface(Ctx c)
        {
            if (Locked) Note(c, "HSKTPS.Multiplayer.Restricted".Translate(), NoteColor);
            Check(c, "HSKTPS.FpsTps", ref cfg.ShowFpsTps, !Locked,
                note: FpsTpsCounter.Available ? null : "HSKTPS.FpsTps.HiddenSuffix".Translate().ToString());
            Check(c, "HSKTPS.LogVerbose", ref cfg.LogVerbose, !Locked);
        }

        void DrawReports(Ctx c)
        {
            Note(c, "HSKTPS.Recording.Note".Translate(), Color.white);
            c.Gap(4f);
            bool autoOpen = cfg.OpenViewerAfterReport;
            Check(c, "HSKTPS.Viewer.AutoOpen", ref cfg.OpenViewerAfterReport, true);
            if (cfg.OpenViewerAfterReport != autoOpen) cfg.Save();
        }

        // --- controls --------------------------------------------------------------------------------------------------------

        /// <summary>A checkbox row: key + ".Label" is the text, key + ".Desc" goes to the help panel. Click anywhere on the label to toggle.</summary>
        void Check(Ctx c, string key, ref bool value, bool enabled, string note = null, float indent = 0f)
        {
            string label = (key + ".Label").Translate();
            float textW = c.Width - indent - CheckSize - 8f;
            float h = Mathf.Max(28f, Text.CalcHeight(label, textW));
            float noteH = NoteHeight(note, textW);
            var row = c.Take(h + noteH + 8f);
            var inner = new Rect(row.x + indent, row.y, row.width - indent, row.height);
            Hover(inner, key + ".Label", key + ".Desc", note);
            Widgets.CheckboxDraw(inner.x, inner.y + (h - CheckSize) / 2f, value, !enabled, CheckSize);
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = enabled ? Color.white : DisabledText;
            Widgets.Label(new Rect(inner.x + CheckSize + 6f, inner.y, textW, h), label);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            if (enabled && Widgets.ButtonInvisible(new Rect(inner.x, inner.y, inner.width, h)))
            {
                value = !value;
                (value ? SoundDefOf.Checkbox_TurnedOn : SoundDefOf.Checkbox_TurnedOff).PlayOneShotOnCamera();
            }
            if (noteH > 0f) DrawNote(note, new Rect(inner.x + CheckSize + 6f, inner.y + h + 1f, textW, noteH), enabled ? DisabledText : NoteColor);
        }

        float Slider(Ctx c, string label, string helpKey, float value, float min, float max, string valueText)
        {
            float valueW = Mathf.Min(120f, Mathf.Max(70f, Text.CalcSize(valueText).x + 8f));
            float labelW = c.Width - valueW - 8f;
            float h = Text.CalcHeight(label, labelW);
            var row = c.Take(h + 30f + 8f);
            Hover(row, helpKey + ".Label", helpKey + ".Desc", null);
            Widgets.Label(new Rect(row.x, row.y, labelW, h), label);
            Text.Anchor = TextAnchor.UpperRight;
            Widgets.Label(new Rect(row.xMax - valueW, row.y, valueW, h), valueText);
            Text.Anchor = TextAnchor.UpperLeft;
            return GUI.HorizontalSlider(new Rect(row.x, row.y + h + 5f, row.width, 20f), value, min, max);
        }

        void Note(Ctx c, string text, Color color)
        {
            float h = Text.CalcHeight(text, c.Width);
            DrawNote(text, c.Take(h + 6f), color);
        }

        static float NoteHeight(string note, float width)
        {
            return string.IsNullOrEmpty(note) ? 0f : Text.CalcHeight(note, width);
        }

        static void DrawNote(string note, Rect rect, Color color)
        {
            GUI.color = color;
            Widgets.Label(rect, note);
            GUI.color = Color.white;
        }

        void Hover(Rect rect, string titleKey, string bodyKey, string extra)
        {
            if (!Mouse.IsOver(rect)) return;
            Widgets.DrawBoxSolid(rect, RowHoverFill);
            SetHelp(titleKey, bodyKey, extra);
        }

        void SetHelp(string titleKey, string bodyKey, string extra = null)
        {
            helpTitle = titleKey; helpBody = bodyKey; helpExtra = extra;
        }

        // --- right: help -----------------------------------------------------------------------------------------------------

        void DrawHelp(Rect rect)
        {
            string titleKey = helpTitle, bodyKey = helpBody;
            if (titleKey == null)
            {
                var t = Array.Find(Topics, x => x.Id == selected);
                titleKey = t.Key; bodyKey = t.Key + ".Desc";
            }
            float y = rect.y;
            string title = titleKey.CanTranslate() ? titleKey.Translate().ToString() : null;
            string body = bodyKey != null && bodyKey.CanTranslate() ? bodyKey.Translate().ToString() : null;
            if (title != null)
            {
                float h = Text.CalcHeight(title, rect.width);
                Widgets.Label(new Rect(rect.x, y, rect.width, h), title);
                y += h + 4f;
                Widgets.DrawLineHorizontal(rect.x, y, rect.width);
                y += 8f;
            }
            if (body != null && y < rect.yMax)
            {
                float h = Mathf.Min(Text.CalcHeight(body, rect.width), rect.yMax - y);
                GUI.color = new Color(0.85f, 0.85f, 0.85f);
                Widgets.Label(new Rect(rect.x, y, rect.width, h), body);
                GUI.color = Color.white;
                y += h + 10f;
            }
            if (!string.IsNullOrEmpty(helpExtra) && y < rect.yMax)
                DrawNote(helpExtra, new Rect(rect.x, y, rect.width, rect.yMax - y), NoteColor);
        }

        public override void WriteSettings()
        {
            if (cfg != null) cfg.Save();
            base.WriteSettings();
        }
    }
}
