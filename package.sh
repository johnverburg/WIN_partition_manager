#!/usr/bin/env bash
# Builds every deliverable into release/
set -euo pipefail
cd "$(dirname "$0")"
V=1.0.4
./build.sh >/dev/null
rm -rf release && mkdir -p release
( cd installer && makensis -V2 setup.nsi )
mv out/JohnnyBravoPartition-Setup-$V.exe release/
( cd installer && wixl -a x64 -D Platform=x64 -D PFDir=ProgramFiles64Folder -D Win64=yes -o ../release/JohnnyBravoPartition-$V-x64.msi msi.wxs \
               && wixl -a x86 -D Platform=x86 -D PFDir=ProgramFilesFolder -D Win64=no -o ../release/JohnnyBravoPartition-$V-x86.msi msi.wxs )
P=release/JohnnyBravoPartition-$V-portable
mkdir -p $P/USB
cp out/JohnnyBravoPartition.exe README.md $P/
cp winpe/Build-JBPartitionUSB.ps1 winpe/Build-JBPartitionUSB.cmd $P/USB/
cp out/JohnnyBravoPartition.exe $P/USB/
( cd release && zip -qr JohnnyBravoPartition-$V-portable.zip JohnnyBravoPartition-$V-portable && rm -rf JohnnyBravoPartition-$V-portable )
S=release/JohnnyBravoPartition-$V-source
mkdir -p $S
cp -r src tests assets installer winpe build.sh package.sh shot.sh README.md nuget.config $S/
rm -rf $S/tests/bin $S/tests/obj
( cd release && zip -qr JohnnyBravoPartition-$V-source.zip JohnnyBravoPartition-$V-source && rm -rf JohnnyBravoPartition-$V-source )
( cd release && sha256sum * > SHA256SUMS.txt )
ls -la release
