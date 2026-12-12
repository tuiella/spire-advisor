using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace SpireAdvisor.Loader;

/// <summary>
/// Entry point of the dual-version package. ModManager loads only <c>SpireAdvisor.dll</c> from the mod folder and calls
/// <see cref="Init"/>; this picks <c>impl/v111</c> or <c>impl/v115</c> (and <c>impl/v114</c> when a package ships it) by looking at what the running game contains,
/// loads that assembly next to the game's own and hands over to its <c>SpireAdvisor.Entry.Init</c>.
/// </summary>
[ModInitializer("Init")]
public static class Loader
{
    public static void Init()
    {
        string variant = "?";
        try
        {
            Assembly self = typeof(Loader).Assembly;
            string modDir = Path.GetDirectoryName(self.Location) ?? "";
            // The beta branch (v0.114) is told apart by content the stable branch (v0.111.1) does not have.
            Assembly game = typeof(ModInitializerAttribute).Assembly;
            bool beta = game.GetType("MegaCrit.Sts2.Core.Nodes.Screens.Dread.NDreadScreen", throwOnError: false) != null;
            // v0.115.0 added a preview-timing argument to the damage pipeline; v0.114.0 does not have the type.
            bool v115 = game.GetType("MegaCrit.Sts2.Core.Entities.Creatures.DamagePreviewTiming", throwOnError: false) != null;
            variant = v115 ? "v115" : beta ? "v114" : "v111";
            string path = Path.Combine(modDir, "impl", variant, "SpireAdvisor.Impl.dll");
            if (!File.Exists(path))
            {
                GD.PrintErr(variant == "v114"
                    ? "[SpireAdvisor] loader: this package supports game v0.111.1 and v0.115.0 only; game v0.114.x is not supported (update the beta branch to v0.115.0)."
                    : $"[SpireAdvisor] loader: {path} is missing; the mod folder is incomplete (re-extract the whole package).");
                return;
            }
            AssemblyLoadContext ctx = AssemblyLoadContext.GetLoadContext(self) ?? AssemblyLoadContext.Default;
            Assembly impl = ctx.LoadFromAssemblyPath(path);
            Type entry = impl.GetType("SpireAdvisor.Entry", throwOnError: true)!;
            entry.GetField("ModDirOverride", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, modDir);
            GD.Print($"[SpireAdvisor] loader: game build {(v115 ? "beta (v0.115+)" : beta ? "beta (v0.114.x)" : "stable (v0.111.x)")}, starting impl/{variant}");
            entry.GetMethod("Init", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
        }
        catch (Exception e)
        {
            GD.PrintErr($"[SpireAdvisor] loader failed (impl/{variant}): {e}");
        }
    }
}
