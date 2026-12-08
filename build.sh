#!/usr/bin/env bash
# Builds stack42-PartitionManager.exe (AnyCPU, .NET Framework 4.5+) with Roslyn against the
# .NET Framework 4.5 reference assemblies. Runs natively on x86, x64 and ARM64 Windows.
set -euo pipefail
cd "$(dirname "$0")"
CSC=${CSC:-$(ls /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll | tail -1)}
REF=${REF:-/usr/lib/mono/4.5-api}
mkdir -p out
refs=""
for a in mscorlib System System.Core System.Drawing System.Windows.Forms System.Management System.Runtime.Serialization System.Xml System.IO.Compression System.IO.Compression.FileSystem; do refs="$refs -r:$REF/$a.dll"; done
dotnet "$CSC" -nologo -noconfig -nostdlib+ -langversion:latest -optimize+ -deterministic \
  -target:winexe -platform:anycpu -out:out/stack42-PartitionManager.exe \
  -win32manifest:src/App/app.manifest -win32icon:assets/app.ico \
  -nowarn:CS1701,CS1702 $refs src/Core/*.cs src/App/*.cs
ls -la out/stack42-PartitionManager.exe
