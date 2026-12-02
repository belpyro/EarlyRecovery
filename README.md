# Early Recovery — 0.1.14

A KSP 1.12.5 / RP-1 mod that speeds up repeat flights of an already tested design.
After X successful **normal recoveries** of a launch configuration, subsequent
flights can be ended early. X defaults to 3.

## What counts as a successful test

Credit is awarded only when stock KSP recovery completes (`onVesselRecovered`).
The vessel must actually have flown; recovering it from the launch pad without
flying does not count. There is no requirement to wait five seconds after
touchdown, reach a minimum altitude or fly for a minimum duration. Touchdown,
saving the game or requesting recovery does not itself award credit.

Nonfatal landing damage is allowed. If KSP permits normal recovery, losing an
engine, tank or other parts does not invalidate it. Even the presence of critical
parts is not an additional condition for crediting a completed normal recovery:
critical-part restrictions apply to the **early recovery operation**.

History belongs to the original hardware configuration at launch. Vessel names
are not used as keys: renaming the same design preserves its history, while
giving a different vessel the name of a tested rocket does not transfer its
qualification. Detached stages and debris from one launch can earn at most one
credit in total.

RP-1 simulations, flights with debug mode enabled and early recoveries do not
add to the history.

RealFuels configuration variants within the same engine model share qualification.
Replacing the engine part itself still changes the design. TestFlight data
(experience, accumulated operating time and mission start time) is excluded from
the hardware fingerprint. The window shows both credits for the current
configuration and the total number of saved recoveries: zero for a new design
does not mean the career's history was lost.

Fuel and other resources are excluded from identity: quantities, initial fill,
resource types and allocated capacities may increase or decrease. SoundingPayload
may be removed entirely and tanks may be empty. Geometric dimensions, total
volume, tank material/type, volume utilization and insulation are still checked.
This applies to both the design fingerprint and in-flight configuration checks.

## Installation

Package: `dist/EarlyRecovery-0.1.14.zip`. With KSP closed, copy
`GameData/EarlyRecovery` into `/path/to/KSP/GameData`. ModuleManager and HarmonyKSP
from the installed RP-1 setup are required. To build from source:

```sh
python3 build.py --ksp-root /path/to/KSP
```

A **new launch** is required after updating to 0.1.14: this version uses
ConfigurationVersion=9 snapshots. Older snapshots and composition keys are not
reinterpreted automatically. Saved history is not deleted, but old records do
not automatically qualify the new format.

## Usage and settings

1. In the VAB/SPH, check **Required for recovery**. It is enabled by default for
   avionics and parachutes. Mark other necessary parts manually. Existing marks
   are retained. Pads and clamps with LaunchClamp are excluded automatically.
2. Fly X real flights and complete normal KSP recovery. Unloaded vessels can also
   be recovered through the Tracking Station: the launch identifier is persisted
   in their parts. A confirmation message appears when credit is awarded; the
   history is saved through the normal game save process.
3. On the next launch of the same design, open Early Recovery using the parachute
   button on the application launcher and select early recovery.

Settings are under Esc → Settings → Difficulty → Early Recovery:

- **Successful normal recoveries required**: 1–20, default 3.
- **Recovery flight phase: Any / Descent / Ascent.** The default is Any: there is
  no need to wait for descent, parachute deployment or a particular altitude.
- **Descent recovery ceiling, metres above surface**: metres AGL, applied only
  in Descent mode.
- **Require critical parts to be present**: enabled by default. A missing critical
  slot or a critical parachute cut in flight blocks early recovery.
- **Check configuration changes in all parts**: disabled by default. Normally,
  avionics, parachutes and parts marked in the VAB are compared. When enabled,
  settings of all surviving parts are compared; enable it before launch.
  Resource quantities and allocations are ignored in either mode. Losing an
  unmarked engine does not create a different tested-configuration key.
  Changing the comparison mode alone does not reset successful recovery history.
- **Debug** bypasses the recovery count, configuration, critical parts, flight
  phase and altitude requirements. A real loaded vessel is still required;
  RP-1 simulations remain excluded.

New avionics parameters are checked independently of whether their menu is
visible. Current hibernation, kOS power consumption and AG Timer operating state
are not design changes. Avionics type, technology level, controllable mass and
other actual configuration settings are still compared for early recovery.

## Saves, rollback and RP-1

History and pending normal recoveries are stored in the current save's SCENARIO;
launch markers are persisted in part modules. Quickload/revert restores the
corresponding state. Other careers are independent. There is no external database
or import from old logs.

Before early recovery, `EarlyRecovery-backup.sfs` is created. Loading it restores
the game immediately before that operation. After recovery completes, stock
Revert Flight is unavailable at the KSC; reverting the entire launch requires a
snapshot from before launch.

Early recovery uses standard crew, science and value processing. The RP-1 adapter
completes only the general ReturnHome requirement for the selected vessel. It
does not replace landings at a specific airfield. Recovery into the KCT warehouse
is not implemented. Position and calendar time are neither predicted nor advanced
to a future landing.

## Local validation

The build script runs fingerprint and qualification tests, checks API references
against installed KSP/RP-1/RealChute, tests stock
ProtoScenarioModule/ProtoPartModuleSnapshot serialization, reads 100 real .craft
files and checks source language/localization conventions.

Coverage includes repeat launches with different TestFlight data, variants of one
engine model, empty/full tanks, removing SoundingPayload, dimension and material
changes, engine loss, retaining qualification for the next intact rocket,
renaming, different designs with the same name, duplicate recovery, simulations,
debug mode, saving and rollback. Running the installed mod inside the game remains
a separate check.

Source identifiers, comments and diagnostics are English. Russian UI text is
stored only in `Localization/ru.cfg`.

## Release packages and CKAN metadata

`release.json` defines version 0.1.14, KSP 1.12.5 compatibility, dependencies
and the exact list of packaged files. A successful build automatically runs
`scripts/package.py`. Its outputs are:

- `dist/EarlyRecovery-0.1.14.zip`
- `dist/EarlyRecovery-0.1.14.zip.sha256`
- `dist/EarlyRecovery-0.1.14.ckan`
- `dist/EarlyRecovery.version`

CKAN installs only `GameData/EarlyRecovery` from the ZIP. It contains this mod's DLLs,
resources, version file, README and MIT license. Game and third-party mod
libraries, working settings, saves and backups are excluded.
`NetKAN/EarlyRecovery.netkan` is prepared for GitHub Releases; its presence alone
does not add the mod to the public CKAN catalog. Metadata URLs use the
`v0.1.14` release tag and are available once that release is published.

After changing `release.json`, synchronize source metadata before building:

```sh
python3 scripts/package.py --sync-metadata
```

## CI/CD

`.github/workflows/ci.yml` runs on pushes, pull requests and manual workflow
runs. It uses GitHub-hosted Ubuntu 24.04, Python 3.12 and Mono/.NET Framework
4.8 references. Official Actions are pinned to verified commit SHAs. Public KSP
API archives, mod dependencies and CKAN schemas are pinned by SHA-256 in `ci.json`.
No private game DLLs or personal access token are required for the build.

To run the same pipeline locally, install Mono (`mcs`, `mono`, `monodis`) and run:

```sh
python3 -m pip install -r requirements-ci.txt
python3 scripts/ci.py check
```

The pipeline recreates `dist/`, runs checks that do not require a live game,
validates metadata and ZIP contents, and writes `dist/ci-report.json`. The report
separately lists integration checks that require real KSP/Unity. The Actions
artifact contains the ZIP, SHA-256 file, `.ckan`, `.version` and report.

To release, update `release.json` and assembly versions, synchronize metadata
with `python3 scripts/package.py --sync-metadata`, commit the changes and push
a matching `vX.Y.Z` tag. The tag must exactly match the manifest version.
Publication requires a successful build triggered by a tag push to this mod's
`belpyro` repository; PRs, forks and manual checks do not publish releases.
A draft is created first, all uploaded file hashes are checked, and only then
is the release made public. Retries may repair a draft but never replace files
in an existing public release.
