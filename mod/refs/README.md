# Compile-Time Reference Assemblies (`mod/refs/`)

Game binaries are intentionally excluded from git (`*.dll` is gitignored here).
To build `SpireAdvisor.dll` from source, place the following three assemblies from your local Slay the Spire 2 (v0.115.0) installation into this directory (or pass `-p:Sts2RefsDir=<path>` to `dotnet build`):

1. `GodotSharp.dll` — copy from `<Slay the Spire 2>/data_sts2_windows_x86_64/GodotSharp.dll`
2. `0Harmony.dll` — copy from `<Slay the Spire 2>/data_sts2_windows_x86_64/0Harmony.dll`
3. `sts2.publicized.dll` — a publicized copy of `<Slay the Spire 2>/data_sts2_windows_x86_64/sts2.dll` (used at compile time only; at runtime the game loads its own `sts2.dll` with `IgnoresAccessChecksTo("sts2")`)

## Dual-version build (`mod/refs111/`, `mod/refs115/`)

`build-dual.sh` also builds the mod for the stable branch (game v0.111.1). Fill `mod/refs111/` the same way from a
v0.111.1 installation (`sts2.publicized.dll`, `GodotSharp.dll`, `0Harmony.dll`).

The v0.115.0 build reads `mod/refs115/` when it is filled and falls back to `mod/refs/` otherwise, so either folder
may hold the v0.115.0 set. Keep them apart only if you also build the old v0.114.0 variant
(`VERSIONS="111 114 115"`), which reads `mod/refs/` with a v0.114.0 set.
