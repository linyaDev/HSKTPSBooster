using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace HSKPerformance
{
    /// <summary>
    /// HSK Core's nanite shield station (SK.Building_Pawn_Upgrader) looks for player pawns within 2 cells every 10 ticks while
    /// "charge shields" is on, through SK.SK_Utility.FindPlayerPawnsWithin:
    ///     map.mapPawns.PawnsInFaction(Faction.OfPlayer).Where(p => p.Position.InHorDistOf(position, radius))
    /// PawnsInFaction goes through MapPawns.AllPawns, which also collects every pawn held inside something: it walks every
    /// thing holder of the map (ThingOwnerUtility.GetAllThingsRecursively). Measured 7.3 ms/s for one station (~0.9 ms per search).
    ///
    /// The fix takes the same pawns from the spawned pawn list the game keeps anyway (MapPawns.AllPawnsSpawned, the list AllPawns
    /// starts with, so the order is the same) with the same faction and distance check. Only difference: player pawns held inside
    /// something (a casket or pod next to the station, a downed pawn being carried) were matched by their last map position before
    /// and are not now.
    ///
    /// Not tied to one Core_SK build (it is updated too often). Instead it installs only while the method keeps its signature and
    /// still calls PawnsInFaction, and the first calls are compared with the original (spawned pawns only); a mismatch switches it off.
    /// Changes which pawns get charged, so in Multiplayer it is pinned to the default (MultiplayerPolicy): every side the same.
    /// </summary>
    static class ShieldStationFix
    {
        public static bool Installed;
        public static bool Enabled = true;
        public static string NotInstalledReason = "not checked yet";
        static bool disabled, inOriginal;
        static MethodInfo target;
        static int verifyLeft = 100, verified, mismatches;
        static long fast;

        public static void Apply(Harmony harmony, ProbeConfig cfg)
        {
            Enabled = cfg.FixShieldStation;
            try
            {
                var type = AccessTools.TypeByName("SK.SK_Utility");
                target = type == null ? null : AccessTools.Method(type, "FindPlayerPawnsWithin", new[] { typeof(IntVec3), typeof(Map), typeof(float) });
                if (target == null) { Fail("SK.SK_Utility.FindPlayerPawnsWithin not found (HSK Core not loaded or changed)"); return; }
                if (!target.IsStatic || target.ReturnType != typeof(IEnumerable<Pawn>)) { Fail("FindPlayerPawnsWithin has a different shape"); return; }
                bool callsPawnsInFaction = PatchProcessor.ReadMethodBody(target)
                    .Any(op => op.Value is MethodInfo m && m.Name == "PawnsInFaction" && m.DeclaringType == typeof(MapPawns));
                if (!callsPawnsInFaction) { Fail("FindPlayerPawnsWithin no longer calls PawnsInFaction (fixed in HSK Core?)"); return; }

                harmony.Patch(target, prefix: new HarmonyMethod(typeof(ShieldStationFix), nameof(Prefix)) { priority = Priority.First });
                Installed = true;
                NotInstalledReason = null;
                PerfFixes.Status.Add("shield station fix: " + (Enabled ? "ON" : "installed but OFF (settings / config.txt)") + " (self-check on the first " + verifyLeft + " calls)");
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
            PerfFixes.Status.Add("shield station fix: NOT patched, " + why);
        }

        static List<Pawn> Fast(IntVec3 position, Map map, float radius)
        {
            var result = new List<Pawn>();
            var spawned = map.mapPawns.AllPawnsSpawned;
            var player = Faction.OfPlayer;
            for (int i = 0; i < spawned.Count; i++)
            {
                var p = spawned[i];
                if (p.Faction == player && p.Position.InHorDistOf(position, radius)) result.Add(p);
            }
            return result;
        }

        // Positional arguments: (IntVec3 position, Map map, float radius)
        static bool Prefix(IntVec3 __0, Map __1, float __2, ref IEnumerable<Pawn> __result)
        {
            if (inOriginal || disabled || !Enabled || __1 == null) return true;
            try
            {
                var mine = Fast(__0, __1, __2);
                if (verifyLeft > 0)
                {
                    verifyLeft--;
                    verified++;
                    List<Pawn> original;
                    inOriginal = true;
                    try { original = ((IEnumerable<Pawn>)target.Invoke(null, new object[] { __0, __1, __2 }))?.Where(p => p.Spawned).ToList(); }
                    finally { inOriginal = false; }
                    if (original == null || !original.SequenceEqual(mine))
                    {
                        mismatches++;
                        Disable("result differs from the original: original " + (original == null ? "null" : string.Join(", ", original.Select(p => p.LabelShort).ToArray()))
                            + ", fast " + string.Join(", ", mine.Select(p => p.LabelShort).ToArray()));
                        return true;
                    }
                    if (verifyLeft == 0) PerfFixes.Status.Add("shield station fix: self-check finished, " + verified + " calls, no mismatches");
                }
                fast++;
                __result = mine;
                return false;
            }
            catch (Exception e)
            {
                inOriginal = false;
                Disable("exception: " + e.GetType().Name + ": " + e.Message);
                return true;
            }
        }

        static void Disable(string why)
        {
            disabled = true;
            PerfFixes.Status.Add("shield station fix: SWITCHED OFF after " + verified + " checked calls: " + why);
            PerfLog.Error("shield station fix switched off: " + why);
        }

        public static string Live()
        {
            return "shield station fix live: " + fast + " fast searches, self-check " + verified + " done / " + verifyLeft + " left" + (disabled ? ", SWITCHED OFF" : "");
        }
    }
}
