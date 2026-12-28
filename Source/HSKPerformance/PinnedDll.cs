using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Verse;

namespace HSKPerformance
{
    /// <summary>
    /// The "temporary" fixes patch another mod's code that was read and checked in one exact build. They install only while the
    /// DLL the game actually loaded has that SHA-256, so an updated mod (fixed, or changed in a way the patch does not expect)
    /// is never patched blindly: the fix just stays unavailable until it is checked again.
    /// </summary>
    static class PinnedDll
    {
        /// <summary>Null when the loaded file has the expected hash, otherwise why not.</summary>
        public static string Mismatch(Type typeInDll, string fileName, string expectedSha256)
        {
            string path = Find(typeInDll.Assembly, fileName);
            if (path == null) return fileName + " not found in its mod folders";
            string sha = Sha256(path);
            if (string.Equals(sha, expectedSha256, StringComparison.OrdinalIgnoreCase)) return null;
            return fileName + " differs from the checked one (sha256 " + sha.Substring(0, 12) + "…, expected " + expectedSha256.Substring(0, 12) + "…; mod updated?)";
        }

        static string Find(Assembly asm, string fileName)
        {
            foreach (var mod in LoadedModManager.RunningModsListForReading)
            {
                if (mod.assemblies == null || !mod.assemblies.loadedAssemblies.Contains(asm)) continue;
                // the same file list the game loads assemblies from, so the hash is of the DLL that is actually running
                var files = ModContentPack.GetAllFilesForModPreserveOrder(mod, "Assemblies/", e => e.ToLower() == ".dll");
                var hit = files.Select(t => t.Item2).LastOrDefault(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase));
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
    }
}
