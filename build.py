#!/usr/bin/env python3
"""Build Early Recovery and verify against the supplied KSP / RP-1 installation."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent
ASSEMBLIES = (
    "Assembly-CSharp", "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.IMGUIModule",
    "UnityEngine.InputLegacyModule", "UnityEngine.TextRenderingModule", "UnityEngine.UI",
    "UnityEngine.AnimationModule",
)


def build(game, install=False):
    subprocess.run([sys.executable, ROOT / "tests/LocalizationChecks.py"], check=True)
    managed = next((p for p in (game / "KSP_x64_Data/Managed", game / "KSP_Data/Managed",
                               game / "KSP.app/Contents/Resources/Data/Managed")
                    if (p / "Assembly-CSharp.dll").is_file()), None)
    harmony = game / "GameData/000_Harmony/0Harmony.dll"
    if managed is None or not harmony.is_file() or not (harmony.parent / "HarmonyInstallChecker.dll").is_file():
        raise SystemExit("KSP 1.12 and Harmony 2.2 (GameData/000_Harmony) are required.")
    compiler, mono = shutil.which("mcs"), shutil.which("mono")
    if not compiler or not mono:
        raise SystemExit("Install Mono with mcs and .NET Framework 4.8 reference assemblies.")
    flags = [compiler, "-sdk:4.8", "-langversion:7.2", "-warnaserror", "-optimize+"]
    references = [f"-r:{managed / (name + '.dll')}" for name in ASSEMBLIES] + [f"-r:{harmony}"]
    with tempfile.TemporaryDirectory(prefix="early-recovery-") as temp:
        scratch = Path(temp)
        tests = scratch / "ModelTests.exe"
        subprocess.run([*flags, f"-out:{tests}", ROOT / "src/Model.cs", ROOT / "tests/ModelTests.cs"], check=True)
        subprocess.run([mono, tests], check=True)
        plugin = scratch / "EarlyRecovery.dll"
        subprocess.run([*flags, *references, "-target:library", f"-out:{plugin}",
                        *sorted((ROOT / "src").glob("*.cs"))], check=True)
        # Do not expose the game's runtime-specific mscorlib to system Mono.
        for name in ASSEMBLIES:
            (scratch / (name + ".dll")).symlink_to(managed / (name + ".dll"))
        for assembly in [*managed.glob("UnityEngine*.dll"), managed / "Assembly-CSharp-firstpass.dll"]:
            if assembly.is_file() and not (scratch / assembly.name).exists():
                (scratch / assembly.name).symlink_to(assembly)
        (scratch / "0Harmony.dll").symlink_to(harmony)
        shutil.copy2(managed / "Mono.Cecil.dll", scratch / "Mono.Cecil.dll")
        api = scratch / "ApiTests.exe"
        subprocess.run([*flags, f"-r:{scratch / 'Mono.Cecil.dll'}", f"-out:{api}", ROOT / "tests/ApiTests.cs"], check=True)
        env = dict(os.environ, MONO_PATH=str(scratch))
        subprocess.run([mono, api, plugin, managed, game], check=True, env=env)
        craft_tests = scratch / "CraftTests.exe"
        subprocess.run([*flags, *references, f"-r:{plugin}", f"-out:{craft_tests}", ROOT / "tests/CraftTests.cs"], check=True)
        subprocess.run([mono, craft_tests, game], check=True, env=env)
        output = ROOT / "dist/GameData/EarlyRecovery"
        (output / "Plugins").mkdir(parents=True, exist_ok=True)
        shutil.copy2(plugin, output / "Plugins/EarlyRecovery.dll")
        shutil.copy2(ROOT / "GameData/EarlyRecovery/Identity.cfg", output)
        shutil.copytree(ROOT / "GameData/EarlyRecovery/Localization", output / "Localization", dirs_exist_ok=True)
        shutil.copy2(ROOT / "README.md", output)
        shutil.copy2(ROOT / "ARCHITECTURE.md", output)
        shutil.copy2(ROOT / "LICENSE", output)
        subprocess.run([sys.executable, ROOT / "scripts/package.py"], check=True)
        if install:
            shutil.copytree(output, game / "GameData/EarlyRecovery", dirs_exist_ok=True)
            print(f"Installed: {game / 'GameData/EarlyRecovery'}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    parser.add_argument("--install", action="store_true")
    args = parser.parse_args()
    build(args.ksp_root.resolve(), args.install)
