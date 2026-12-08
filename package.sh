#!/usr/bin/env bash
# Builds every deliverable into release/
set -euo pipefail
cd "$(dirname "$0")"
V=1.0.3
./build.sh >/dev/null
rm -rf release && mkdir -p release
( cd installer && makensis -V2 setup.nsi )
mv out/stack42-PartitionManager-Setup-$V.exe release/
( cd installer && wixl -a x64 -D Platform=x64 -D PFDir=ProgramFiles64Folder -D Win64=yes -o ../release/stack42-PartitionManager-$V-x64.msi msi.wxs \
               && wixl -a x86 -D Platform=x86 -D PFDir=ProgramFilesFolder -D Win64=no -o ../release/stack42-PartitionManager-$V-x86.msi msi.wxs )
P=release/stack42-PartitionManager-$V-portable
mkdir -p $P/USB
cp out/stack42-PartitionManager.exe README.md $P/
cp winpe/Build-Stack42USB.ps1 winpe/Build-Stack42USB.cmd $P/USB/
cp out/stack42-PartitionManager.exe $P/USB/
( cd release && zip -qr stack42-PartitionManager-$V-portable.zip stack42-PartitionManager-$V-portable && rm -rf stack42-PartitionManager-$V-portable )
S=release/stack42-PartitionManager-$V-source
mkdir -p $S
cp -r src tests assets installer winpe build.sh package.sh shot.sh README.md nuget.config $S/
rm -rf $S/tests/bin $S/tests/obj
( cd release && zip -qr stack42-PartitionManager-$V-source.zip stack42-PartitionManager-$V-source && rm -rf stack42-PartitionManager-$V-source )
( cd release && sha256sum * > SHA256SUMS.txt )
ls -la release
