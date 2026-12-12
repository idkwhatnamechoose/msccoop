#!/usr/bin/env python3
"""Compiles and runs tools/tests/TestMain.cs against the built stub assembly.

The test harness is compiled with Roslyn against CoreCLR reference assemblies
(the pure-logic code has no dependency on the old framework), then executed
with `dotnet exec` so the NetWriter/NetReader/Registry code paths run for real.
"""
import glob
import json
import os
import subprocess
import sys

DOTNET_ROOT = os.environ.get("COOP_DOTNET_ROOT", "/tmp/dnc2/dotnetcore2/bin")
ROSLYN_DIR = os.environ.get("COOP_ROSLYN_DIR", "/tmp/hive2/hive/lib/dotnet")
SSL_DIR = os.environ.get("COOP_SSL_DIR", "/tmp/ssl11/lib")
OUT_DIR = os.environ.get("COOP_TEST_DIR", "/tmp/msccoop-tests")

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SRC_DIR = os.path.join(REPO, "CoopMod", "Source")
STUB_DIR = os.path.join(REPO, "CoopMod", "bin", "stubs")
TEST_SRC = os.path.join(REPO, "tools", "tests", "TestMain.cs")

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
    CSharpSyntaxTree,
)
from System.Collections.Generic import List  # noqa: E402
from System.IO import MemoryStream  # noqa: E402

NET35_DIR = os.environ.get("COOP_NET35_DIR", "/tmp/net20")


def core_references():
    # The mod and its stubs are net35 assemblies; compile the harness against
    # the same profile. CoreCLR loads such assemblies fine (mscorlib unifies).
    refs = []
    for name in ("mscorlib.dll", "System.dll", "System.Core.dll"):
        path = os.path.join(NET35_DIR, name)
        if os.path.exists(path):
            refs.append(MetadataReference.CreateFromFile(path))
    return refs


def main():
    if not os.path.isdir(STUB_DIR):
        print("build the mod first: tools/build.py")
        return 1

    sources = sorted(glob.glob(os.path.join(SRC_DIR, "**", "*.cs"), recursive=True))
    sources.append(TEST_SRC)

    trees = List[SyntaxTree]()
    for path in sources:
        text = open(path, encoding="utf-8-sig").read()
        trees.Add(CSharpSyntaxTree.ParseText(text, None, path))

    refs = List[MetadataReference]()
    for r in core_references():
        refs.Add(r)
    for name in ("UnityEngine.dll", "MSCLoader.dll", "PlayMaker.dll", "Assembly-CSharp-firstpass.dll"):
        path = os.path.join(STUB_DIR, name)
        if os.path.exists(path):
            refs.Add(MetadataReference.CreateFromFile(path))

    options = CSharpCompilationOptions(OutputKind.ConsoleApplication)
    compilation = CSharpCompilation.Create("CoopTests", trees, refs, options)
    stream = MemoryStream()
    result = compilation.Emit(stream)

    errors = 0
    for d in result.Diagnostics:
        if str(d.Severity) == "Error":
            print(d)
            errors += 1
    if errors:
        print("test build failed: %d error(s)" % errors)
        return 2

    os.makedirs(OUT_DIR, exist_ok=True)
    # Runtime dependencies must sit next to the test assembly.
    import shutil
    for name in ("UnityEngine.dll", "MSCLoader.dll", "PlayMaker.dll", "Assembly-CSharp-firstpass.dll"):
        path = os.path.join(STUB_DIR, name)
        if os.path.exists(path):
            shutil.copyfile(path, os.path.join(OUT_DIR, name))
    dll = os.path.join(OUT_DIR, "CoopTests.dll")
    with open(dll, "wb") as handle:
        handle.write(bytes(stream.ToArray()))

    runtimeconfig = {
        "runtimeOptions": {
            "tfm": "netcoreapp3.1",
            "framework": {"name": "Microsoft.NETCore.App", "version": "3.1.0"},
            "configProperties": {"System.Globalization.Invariant": True},
        }
    }
    with open(os.path.join(OUT_DIR, "CoopTests.runtimeconfig.json"), "w") as handle:
        json.dump(runtimeconfig, handle)

    print("running %s" % dll)
    env = dict(os.environ)
    env["DOTNET_ROOT"] = DOTNET_ROOT
    env["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1"
    proc = subprocess.run([os.path.join(DOTNET_ROOT, "dotnet"), "exec", dll], cwd=OUT_DIR, env=env)
    return proc.returncode


if __name__ == "__main__":
    sys.exit(main())
