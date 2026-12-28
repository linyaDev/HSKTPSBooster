using System;
using HarmonyLib;
using RimWorld;
using Verse;

namespace HSKPerformance
{
    /// <summary>
    /// MendAndRecycle (Core_SK_MendAndRecycle, Mending.dll): Mending.WorkGiver_DoBill is a copy of the vanilla bill work giver
    /// without its "retry later" pause. Vanilla skips a bill while TicksGame &lt;= bill.nextTickToSearchForIngredients and,
    /// after an ingredient search that found nothing, sets it to now + 500..600 ticks. Mending:
    ///     (TicksGame > bill.nextTickToSearchForIngredients || FloatMenuMakerMap.makingFor != pawn)   // true outside the float menu
    /// and never sets the field (its ReCheckFailedBillTicksRange is unused). So every work scan of every crafter runs, for every
    /// mend/recycle bill, GenClosest.ClosestThingReachable over all haulable things (region search up to the bill radius) with
    /// a predicate that reserves and filters each candidate; with nothing to mend it walks the whole reachable map every time.
    ///
    /// The fix gives TryFindBestBillIngredients the vanilla pause: skipped while the bill is paused, paused for 500..600 ticks
    /// after a search that found nothing. Not for the pawn the float menu is built for (same as vanilla).
    /// Side effect, the same as vanilla bills: the pause is per bill, not per pawn, so with progressive mending a low-skill
    /// pawn's failed search also delays a high-skill pawn by up to ~10 s.
    ///
    /// Changes which job is picked and when, so in Multiplayer it is pinned to the default (MultiplayerPolicy): every side the same.
    /// Temporary: only for the checked Mending.dll (SHA-256 below).
    /// </summary>
    static class MendingBillFix
    {
        // Core_SK_MendAndRecycle/Assemblies/Mending.dll, HSK development 23cd8187, checked 2026-12-28
        const string KnownSha256 = "1eacac83d427ecdee955135bcc9db378d7275a6d03731514803c798fb182e6f5";
        const string FileName = "Mending.dll";
        static readonly IntRange ReCheckFailedBillTicksRange = new IntRange(500, 600);   // vanilla WorkGiver_DoBill

        public static bool Installed;
        public static bool Enabled;          // set from config (on by default)
        public static string NotInstalledReason = "not checked yet";
        static long skipped, searched, paused;

        public static void Apply(Harmony harmony, ProbeConfig cfg)
        {
            Enabled = cfg.FixMendingBillPause;
            try
            {
                var type = AccessTools.TypeByName("Mending.WorkGiver_DoBill");
                if (type == null) { Fail("MendAndRecycle not loaded"); return; }
                string mismatch = PinnedDll.Mismatch(type, FileName, KnownSha256);
                if (mismatch != null) { Fail(mismatch); return; }

                var target = AccessTools.Method(type, "TryFindBestBillIngredients",
                    new[] { typeof(Bill), typeof(Pawn), typeof(Thing), typeof(bool), typeof(Thing).MakeByRefType() });
                if (target == null || !target.IsStatic || target.ReturnType != typeof(bool)) { Fail("TryFindBestBillIngredients missing or changed"); return; }

                harmony.Patch(target,
                    prefix: new HarmonyMethod(typeof(MendingBillFix), nameof(Prefix)) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(MendingBillFix), nameof(Postfix)));
                Installed = true;
                NotInstalledReason = null;
                PerfFixes.Status.Add("mending bill pause fix: " + (Enabled ? "ON" : "installed but OFF (settings / config.txt)") + ", Mending.dll hash matches");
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
            PerfFixes.Status.Add("mending bill pause fix: NOT patched, " + why);
        }

        // Positional arguments: (Bill bill, Pawn pawn, Thing billGiver, bool ignoreHitPoints, out Thing chosen)
        static bool Prefix(Bill __0, Pawn __1, ref Thing __4, ref bool __result, out bool __state)
        {
            __state = false;   // true = the original ran and its result may pause the bill
            if (!Enabled || __0 == null || FloatMenuMakerMap.makingFor == __1) return true;
            if (Find.TickManager.TicksGame <= __0.nextTickToSearchForIngredients)
            {
                skipped++;
                __4 = null;
                __result = false;
                return false;
            }
            searched++;
            __state = true;
            return true;
        }

        static void Postfix(Bill __0, bool __result, bool __state)
        {
            if (!__state || __result) return;
            __0.nextTickToSearchForIngredients = Find.TickManager.TicksGame + ReCheckFailedBillTicksRange.RandomInRange;
            paused++;
        }

        public static string Live()
        {
            return "mending bill pause fix live: " + skipped + " searches skipped, " + searched + " run, " + paused + " bills paused";
        }
    }
}
