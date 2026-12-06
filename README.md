# Yet Another Optimization Nobody Asked For

Fika.Headless turns the garbage collector off while a raid runs. On a long raid the managed heap grows by about 550 MB a minute, and on Streets my headless was past 16 GB private after 40 minutes. Nothing is really leaking, it just never gets collected until the raid ends.

This mod collects it. Fika.Headless already runs a tiny GC slice on its RAM clean interval, this just runs it often enough to matter. Yes, that's the whole joke behind the name.

## What it does

On the headless (it checks that `com.fika.headless` is loaded):

- **In-raid GC.** A full collection every 60 seconds, split into 2 ms slices so the host doesn't hitch. Almost all of the savings come from this.
- **Close loaded bundles.** Every 3 seconds it closes the file handle of asset bundles that are fully loaded and that no other bundle depends on. The assets stay loaded, only the open file goes. Frees roughly 0.85 to 1.2 GB.
- **Dead mesh filters.** Removes map mesh filters whose renderer Fika already destroyed. About 125 MB.

On the client:

- **Event cleanup.** After a raid it removes dead handlers from the `GlobalEventDispatcher` delegates, which otherwise keep the finished raid's world reachable.

There is also a "close shared bundles" option, it's off and you should leave it off (see below), plus a few logging options (census, mesh report, exact heap) that write to `BepInEx/YetAnotherOptimizationNobodyAskedFor.log`.

## Config

`BepInEx/config/com.20fpsguy.yetanotheroptimizationnobodyaskedfor.cfg`

The event cleanup is on by default. The headless stuff is off by default, so turn on what you want: `InRaidGC / Enabled`, `Trim / Close loaded bundles` and `Trim / Dead mesh filters`. The mesh filter trim kicks in from the next raid.

## Numbers

Fika headless, Streets, PMC, private memory about 12 minutes in:

| Setup | Private memory | Notes |
|---|---|---|
| Stock (GC off) | 16 GB+ after 40 min | managed heap went from 1.5 GB to 10.7 GB |
| In-raid GC only | ~11.8 GB | managed heap flat around 2 GB |
| GC + bundle close + mesh filter trim | ~10.4 GB | bundle close ~0.85 to 1.2 GB, filter trim ~125 MB |

Working set stays around 4 to 5 GB, the rest is idle and paged out. In a 40 minute raid the GC ran 31 times at about 1.8 s each, spread over roughly 95 frames. Raw logs are in `bench/`.

These are single runs on one map, so take them as a first look. I haven't measured other maps, the frame time cost of the GC slices, crash rate with and without the mod, total system RAM, or the client event leak over several raids.

## Things that didn't work

Stuff I tried that led nowhere, listed so nobody has to try it again:

- Freeing map meshes early. 1.3 GB of "mesh size" vanished from the counters but real RAM didn't move.
- Smaller Unity allocator blocks in `boot.config`. No change.
- Closing shared bundles. Frees 343 MB, but 89 reopens cost 278 MB and a 7 second stall.
- A per-object native cost model. Wrong, destroying 554k mesh filters freed about 125 MB.

## Build

You need the SPT 4.1 managed assemblies and BepInEx. Point the paths in `Spt41.Client.props` or the csproj at your install and run `dotnet build -c Release`.
