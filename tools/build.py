#!/usr/bin/env python3
"""Builds MscCoop.dll with Roslyn loaded in-process via pythonnet.

Why this exists: the mod must target .NET 3.5 (MSC ships Mono 2.x), and this
environment has neither an SDK nor Mono. Roslyn can emit net35 assemblies from
CoreCLR, so we use it for CI verification here; players/devs on Windows should
just use `dotnet build CoopMod/MscCoop.csproj` or msbuild.

Two passes:
  1. tools/stubs/*.cs  -> GameRefs.Stub.dll   (Unity/Steam/MSCLoader/PlayMaker
     surfaces, only when COOP_USE_STUBS=1)
  2. CoopMod/Source    -> MscCoop.dll         (references the stub or the real
     game assemblies from COOP_GAMEREFS_DIR)

Environment overrides:
  COOP_DOTNET_ROOT   CoreCLR host directory
  COOP_ROSLYN_DIR    directory with Microsoft.CodeAnalysis*.dll
  COOP_NET35_DIR     reference assemblies (mscorlib, System, System.Core)
  COOP_GAMEREFS_DIR  real UnityEngine.dll/Assembly-CSharp.dll/MSCLoader.dll/...
  COOP_USE_STUBS     1 to compile the mod against tools/stubs (default 1)
  COOP_OUT           output path for MscCoop.dll
  COOP_STEAMWORKS_DLL  real Steamworks.NET.dll; when set, the Steamworks stub
                       is skipped and the mod is verified against the real API
"""
import glob
import os
import sys

DOTNET_ROOT = os.environ.get("COOP_DOTNET_ROOT", "/tmp/dnc2/x/dotnetcore2/bin")
ROSLYN_DIR = os.environ.get("COOP_ROSLYN_DIR", "/tmp/hive2/hive/lib/dotnet")
NET35_DIR = os.environ.get(
    "COOP_NET35_DIR",
    "/tmp/br/mono-android/external/binary-reference-assemblies/v2.0",
)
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


def compile_to(sources, references, assembly_name, output):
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
        stubs = sorted(glob.glob(os.path.join(STUB_DIR, "*.cs")))
        if STEAMWORKS_DLL:
            # Verify against the real Steamworks.NET instead of our stub.
            stubs = [p for p in stubs if not p.endswith("Steamworks.cs")]
            refs.append(MetadataReference.CreateFromFile(STEAMWORKS_DLL))
            print("using real Steamworks.NET: %s" % STEAMWORKS_DLL)
        status = compile_to(stubs, refs, "GameRefs.Stub", STUB_OUT)
        if status:
            return status
        refs.append(MetadataReference.CreateFromFile(STUB_OUT))
    elif GAMEREFS:
        for pattern in ("UnityEngine*.dll", "Assembly-CSharp*.dll", "MSCLoader.dll",
                        "PlayMaker.dll", "Steamworks.NET.dll", "0Harmony.dll"):
            for path in glob.glob(os.path.join(GAMEREFS, pattern)):
                refs.append(MetadataReference.CreateFromFile(path))
    else:
        print("COOP_USE_STUBS=0 requires COOP_GAMEREFS_DIR pointing at the game's Managed folder")
        return 1

    return compile_to(sources, refs, "MscCoop", OUT)


if __name__ == "__main__":
    sys.exit(main())
