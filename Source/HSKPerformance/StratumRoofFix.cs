using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using HarmonyLib;
using Verse;

namespace HSKPerformance
{
    /// <summary>
    /// Stratum (Core_SK_Stratum), PlaySettings_Patch.DoMapControls_Postfix, at its end:
    ///     bool showRoofOverlay = Find.PlaySettings.showRoofOverlay;
    ///     ... toggle showRoofOverlay by the key ...
    ///     if (Find.CurrentMap != null &amp;&amp; showRoofOverlay != RoofBuildings.showRoofBuildings)
    ///         RoofBuildings.DirtyAllRoofBuildingCells(Find.CurrentMap);
    /// The condition compares the roof overlay with the "show roof buildings" toggle instead of with its own value after the key,
    /// so while exactly one of the two is on it runs on every GUI pass (once a frame): a walk over every Thing of the map
    /// (~1 ms with 69k things, measured 15 ms/s) plus a Things mesh rebuild of every visible section with a roof building.
    ///
    /// RoofBuildingTracker.MapComponentUpdate already calls DirtyAllRoofBuildingCells when the overlay, the toggle or
    /// "placing roofs" really changes, for every map. Skipping the call here only delays the redraw after a toggle by one frame.
    /// Rendering only, nothing in the simulation changes.
    ///
    /// Temporary: patched only for the exact Stratum DLL it was checked against (SHA-256 below). When Stratum is updated the
    /// hash no longer matches and nothing is patched, so a fixed or changed Stratum is never touched blindly.
    /// </summary>
    static class StratumRoofFix
    {
        // Core_SK_Stratum/1.6/Assemblies/SolarWeb.Stratum.dll, HSK development 1d1ca736 (2026-10-21), checked 2026-12-28
        const string KnownSha256 = "ba9b933cd9f4930bf839f2cc3490e6beb6c9e16d7f88ed64dd671d7d9691f579";
        const string FileName = "SolarWeb.Stratum.dll";

        public static bool Installed;
        public static bool Enabled;          // off by default (set from config)
        /// <summary>Why it is not installed, for the settings window; null when installed.</summary>
        public static string NotInstalledReason = "not checked yet";
        static MethodInfo original;
        static Action<Map> callOriginal;
        static long skipped, passed;

        public static void Apply(Harmony harmony, ProbeConfig cfg)
        {
            Enabled = cfg.FixStratumRoofDirty;
            try
            {
                var patchType = AccessTools.TypeByName("SolarWeb.Stratum.Patches.PlaySettings_Patch");
                var buildings = AccessTools.TypeByName("SolarWeb.Stratum.Utilities.RoofBuildings");
                if (patchType == null || buildings == null) { Fail("Stratum not loaded"); return; }

                string path = FindDll(patchType.Assembly);
                if (path == null) { Fail(FileName + " not found in the Stratum mod folders"); return; }
                string sha = Sha256(path);
                if (!string.Equals(sha, KnownSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Fail("Stratum DLL differs from the checked one (sha256 " + sha.Substring(0, 12) + "…, expected " + KnownSha256.Substring(0, 12) + "…; Stratum updated?)");
                    return;
                }

                original = AccessTools.Method(buildings, "DirtyAllRoofBuildingCells", new[] { typeof(Map) });
                var target = AccessTools.Method(patchType, "DoMapControls_Postfix");
                if (original == null || target == null || original.ReturnType != typeof(void)) { Fail("DoMapControls_Postfix or DirtyAllRoofBuildingCells missing"); return; }

                callOriginal = AccessTools.MethodDelegate<Action<Map>>(original);
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(StratumRoofFix), nameof(Transpiler)));
                if (!Installed) { Fail("the DirtyAllRoofBuildingCells call was not found in DoMapControls_Postfix"); return; }
                NotInstalledReason = null;
                PerfFixes.Status.Add("stratum roof redraw fix: " + (Enabled ? "ON" : "installed but OFF (settings / config.txt)") + ", Stratum DLL hash matches");
            }
            catch (Exception e)
            {
                Installed = false;
                Fail("exception: " + e.GetType().Name + ": " + e.Message);
            }
        }

        static void Fail(string why)
        {
            NotInstalledReason = why;
            PerfFixes.Status.Add("stratum roof redraw fix: NOT patched, " + why);
        }

        static string FindDll(Assembly asm)
        {
            foreach (var mod in LoadedModManager.RunningModsListForReading)
            {
                if (mod.assemblies == null || !mod.assemblies.loadedAssemblies.Contains(asm)) continue;
                // the same file list the game loads the assemblies from, so the hash is of the DLL that is actually running
                var files = ModContentPack.GetAllFilesForModPreserveOrder(mod, "Assemblies/", e => e.ToLower() == ".dll");
                var hit = files.Select(t => t.Item2).LastOrDefault(f => string.Equals(f.Name, FileName, StringComparison.OrdinalIgnoreCase));
                return hit?.FullName;
            }
            return null;
        }

        static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var list = code.ToList();
            int hits = list.Count(c => c.Calls(original));
            if (hits != 1) return list;   // unexpected shape: leave Stratum as it is (Installed stays false)
            var replacement = AccessTools.Method(typeof(StratumRoofFix), nameof(MaybeDirty));
            foreach (var c in list)
                if (c.Calls(original)) { c.opcode = OpCodes.Call; c.operand = replacement; }
            Installed = true;
            return list;
        }

        static void MaybeDirty(Map map)
        {
            if (Enabled) { skipped++; return; }
            passed++;
            callOriginal(map);
        }

        public static string Live()
        {
            return "stratum roof redraw fix live: skipped " + skipped + " full-map redraws" + (passed > 0 ? ", passed " + passed + " while off" : "");
        }
    }
}
