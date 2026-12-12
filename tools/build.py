#!/usr/bin/env python3
"""Builds MscCoop.dll with Roslyn loaded in-process via pythonnet.

Why this exists: the mod must target .NET 3.5 (MSC ships Mono 2.x), and this
environment has neither an SDK nor Mono. Roslyn can emit net35 assemblies from
CoreCLR, so we use it for CI verification here; players/devs on Windows should
just use `dotnet build CoopMod/MscCoop.csproj` or msbuild.

Stub mode compiles each stub file into its own assembly using the *real* game
assembly names (UnityEngine, MSCLoader, PlayMaker, Assembly-CSharp-firstpass,
Steamworks.NET). That matters: the emitted MscCoop.dll records assembly
references in its metadata, so linking against a single "GameRefs.Stub" would
produce a DLL that MSC can never load. With the real names, the shipped DLL
binds to the game's own assemblies at runtime.

  1. tools/stubs/<Name>.cs -> <Name>.dll   (API surface only, ABI-compatible)
  2. CoopMod/Source        -> MscCoop.dll  (references those names)

Environment overrides:
  COOP_DOTNET_ROOT   CoreCLR host directory
  COOP_ROSLYN_DIR    directory with Microsoft.CodeAnalysis*.dll
  COOP_NET35_DIR     reference assemblies (mscorlib, System, System.Core)
  COOP_GAMEREFS_DIR  real UnityEngine.dll/Assembly-CSharp.dll/MSCLoader.dll/...
  COOP_USE_STUBS     1 to compile the mod against tools/stubs (default 1)
  COOP_OUT           output path for MscCoop.dll
  COOP_STEAMWORKS_DLL  real Steamworks.NET.dll; when set, the Steamworks stub
                       is skipped and the mod is verified against the real API
  COOP_PACKAGE         1 to also produce a distributable zip in dist/
"""
import glob
import os
import shutil
import sys
import zipfile

DOTNET_ROOT = os.environ.get("COOP_DOTNET_ROOT", "/tmp/dnc2/dotnetcore2/bin")
ROSLYN_DIR = os.environ.get("COOP_ROSLYN_DIR", "/tmp/hive2/hive/lib/dotnet")
# Real .NET 2.0/3.5 reference assemblies (mscorlib 2.0.0.0, System.Core 3.5.0.0,
# public key token b77a5c56...). Unity's Mono accepts these.
NET35_DIR = os.environ.get("COOP_NET35_DIR", "/tmp/net20")
SSL_DIR = os.environ.get("COOP_SSL_DIR", "/tmp/ssl11/lib")

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC_DIR = os.path.join(REPO, "CoopMod", "Source")
STUB_DIR = os.path.join(REPO, "tools", "stubs")
OUT = os.environ.get("COOP_OUT", os.path.join(REPO, "CoopMod", "bin", "MscCoop.dll"))
STUB_OUT = os.path.join(REPO, "CoopMod", "bin", "GameRefs.Stub.dll")
USE_STUBS = os.environ.get("COOP_USE_STUBS", "1") == "1"
GAMEREFS = os.environ.get("COOP_GAMEREFS_DIR", "")
STEAMWORKS_DLL = os.environ.get("COOP_STEAMWORKS_DLL", "")

os.environ["DOTNET_ROOT"] = DOTNET_ROOT
os.environ.setdefault("PYTHONNET_RUNTIME", "coreclr")
os.environ.setdefault("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1")
if os.path.isdir(SSL_DIR):
    os.environ["LD_LIBRARY_PATH"] = SSL_DIR + ":" + os.environ.get("LD_LIBRARY_PATH", "")

from pythonnet import load  # noqa: E402

load("coreclr", dotnet_root=DOTNET_ROOT)

import clr  # noqa: E402

for name in (
    "System.Collections.Immutable.dll",
    "System.Reflection.Metadata.dll",
    "Microsoft.CodeAnalysis.dll",
    "Microsoft.CodeAnalysis.CSharp.dll",
):
    clr.AddReference(os.path.join(ROSLYN_DIR, name))

from Microsoft.CodeAnalysis import MetadataReference, OutputKind, SyntaxTree  # noqa: E402
from Microsoft.CodeAnalysis.CSharp import (  # noqa: E402
    CSharpCompilation,
    CSharpCompilationOptions,
    CSharpParseOptions,
    CSharpSyntaxTree,
    LanguageVersion,
)
from System.Collections.Generic import List  # noqa: E402
from System.IO import MemoryStream  # noqa: E402

# Stub file -> assembly name it must pretend to be. These are the exact names
# the game and MSCLoader load at runtime.
STUB_ASSEMBLIES = {
    "UnityEngine.cs": "UnityEngine",
    # MSC has no standalone Steamworks.NET.dll: the Steamworks types live
    # inside the game's Assembly-CSharp-firstpass.dll, which is what MSCLoader
    # itself compiles against. Emitting the stub under "Steamworks.NET" made
    # the mod reference an assembly that does not exist in the game, so Mono
    # refused to load the module ("The classes in the module cannot be loaded").
    "Steamworks.cs": "Assembly-CSharp-firstpass",
    "PlayMaker.cs": "PlayMaker",
    "MSCLoader.cs": "MSCLoader",
}

# Stub dependencies must be built before the assemblies that reference them.
STUB_ORDER = [
    "UnityEngine.cs",
    "Steamworks.cs",
    "PlayMaker.cs",
    "MSCLoader.cs",
]

FRAMEWORK = ("mscorlib.dll", "System.dll", "System.Core.dll", "System.Xml.dll")


FRAMEWORK_DIR = NET35_DIR


def framework_references():
    refs = []
    for name in FRAMEWORK:
        path = os.path.join(FRAMEWORK_DIR, name)
        if os.path.exists(path):
            refs.append(MetadataReference.CreateFromFile(path))
        else:
            print("warning: missing framework reference %s" % path)
    return refs


# MSC's Mono 2.x toolchain and the csproj pin C# 5; compiling with the same
# language version here catches accidental C# 6+ syntax before it ships.
LANG_VERSION = os.environ.get("COOP_LANGVERSION", "5")


def parse_options():
    symbol_set = List[str]()
    return CSharpParseOptions(LanguageVersion.CSharp5 if LANG_VERSION == "5" else LanguageVersion.Default,
                              None, symbol_set) if False else CSharpParseOptions().WithLanguageVersion(
        LanguageVersion.CSharp5 if LANG_VERSION == "5" else LanguageVersion.Default)


def compile_to(sources, references, assembly_name, output, module_name=None):
    trees = List[SyntaxTree]()
    options_parse = parse_options()
    for path in sources:
        text = open(path, encoding="utf-8-sig").read()
        tree = CSharpSyntaxTree.ParseText(text, options_parse, path)
        trees.Add(tree)
        for d in tree.GetDiagnostics():
            if str(d.Severity) == "Error":
                print(d)
                return 1

    refs = List[MetadataReference]()
    for r in references:
        refs.Add(r)

    options = CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
    # Roslyn's second argument is the module name; the assembly name comes from
    # the first. Keeping them equal matches what msbuild produces.
    compilation = CSharpCompilation.Create(assembly_name, trees, refs, options)
    stream = MemoryStream()
    result = compilation.Emit(stream)

    errors = warnings = 0
    for d in result.Diagnostics:
        severity = str(d.Severity)
        if severity == "Error":
            errors += 1
            print(d)
        elif severity == "Warning":
            warnings += 1
            print(d)

    if not result.Success or errors:
        print("%s: FAILED (%d errors)" % (assembly_name, errors))
        return 2

    os.makedirs(os.path.dirname(output), exist_ok=True)
    with open(output, "wb") as handle:
        handle.write(bytes(stream.ToArray()))
    print("%s: ok (%d bytes, %d warnings)" % (assembly_name, os.path.getsize(output), warnings))
    return 0


def main():
    global FRAMEWORK_DIR
    if STEAMWORKS_DLL and not os.environ.get("COOP_NET35_DIR"):
        # The real Steamworks.NET is compiled against .NET 4.x; verify against
        # the same profile so the API check is meaningful. This mode is for
        # verification only, the shipped mod targets net35.
        import re
        net45 = os.path.join(os.path.dirname(NET35_DIR), "v4.5")
        if os.path.isdir(net45):
            FRAMEWORK_DIR = net45
            print("verification mode: referencing .NET 4.5 assemblies")

    sources = sorted(glob.glob(os.path.join(SRC_DIR, "**", "*.cs"), recursive=True))
    if not sources:
        print("no sources found under %s" % SRC_DIR)
        return 1

    refs = framework_references()

    if USE_STUBS:
        stub_dir = os.path.join(os.path.dirname(OUT), "stubs")
        ordered = [os.path.join(STUB_DIR, n) for n in STUB_ORDER
                   if os.path.exists(os.path.join(STUB_DIR, n))]
        extras = [p for p in sorted(glob.glob(os.path.join(STUB_DIR, "*.cs")))
                  if p not in ordered]
        for path in ordered + extras:
            file_name = os.path.basename(path)
            assembly = STUB_ASSEMBLIES.get(file_name)
            if assembly is None:
                print("warning: no assembly name mapped for %s, skipping" % file_name)
                continue
            if assembly == "Steamworks.NET" and STEAMWORKS_DLL:
                # Verify against the real Steamworks.NET instead of our stub.
                refs.append(MetadataReference.CreateFromFile(STEAMWORKS_DLL))
                print("using real Steamworks.NET: %s" % STEAMWORKS_DLL)
                continue

            stub_out = os.path.join(stub_dir, assembly + ".dll")
            status = compile_to([path], refs, assembly, stub_out)
            if status:
                return status
            refs.append(MetadataReference.CreateFromFile(stub_out))
    elif GAMEREFS:
        for pattern in ("UnityEngine*.dll", "Assembly-CSharp*.dll", "MSCLoader.dll",
                        "PlayMaker.dll", "Steamworks.NET.dll", "0Harmony.dll"):
            for path in glob.glob(os.path.join(GAMEREFS, pattern)):
                refs.append(MetadataReference.CreateFromFile(path))
    else:
        print("COOP_USE_STUBS=0 requires COOP_GAMEREFS_DIR pointing at the game's Managed folder")
        return 1

    status = compile_to(sources, refs, "MscCoop", OUT)
    if status:
        return status
    if os.environ.get("COOP_PACKAGE") == "1":
        return package()
    return 0

def package():
    """Builds the player-facing zip: MscCoop.dll plus Russian install notes."""
    dist = os.path.join(REPO, "dist")
    os.makedirs(dist, exist_ok=True)
    version = read_version()
    staging = os.path.join(dist, "MscCoop-" + version)
    if os.path.isdir(staging):
        shutil.rmtree(staging)
    os.makedirs(staging)

    shutil.copyfile(OUT, os.path.join(staging, "MscCoop.dll"))
    readme = os.path.join(staging, "INSTALL-ru.txt")
    template = open(INSTALL_TEMPLATE, encoding="utf-8").read()
    with open(readme, "w", encoding="utf-8") as handle:
        handle.write(template.replace("{version}", version))

    archive = os.path.join(dist, "MscCoop-" + version + ".zip")
    with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.write(os.path.join(staging, "MscCoop.dll"), "MscCoop/MscCoop.dll")
        zf.write(readme, "MscCoop/INSTALL-ru.txt")
    shutil.rmtree(staging)
    print("packaged %s (%d bytes)" % (archive, os.path.getsize(archive)))
    return 0


def read_version():
    path = os.path.join(SRC_DIR, "CoopMod.cs")
    with open(path, encoding="utf-8-sig") as handle:
        for line in handle:
            marker = 'return "'
            if "override string Version" in line and marker in line:
                start = line.index(marker) + len(marker)
                return line[start:line.index('"', start)]
    return "0.0.0"


INSTALL_TEMPLATE = os.path.join(REPO, "tools", "INSTALL-ru.txt.template")





if __name__ == "__main__":
    sys.exit(main())
