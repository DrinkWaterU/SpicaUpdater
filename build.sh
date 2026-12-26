#!/bin/sh
# 編譯更新器。之後加 .cs 不用改這支。
set -e
cd "$(dirname "$0")"
export MSYS2_ARG_CONV_EXCL="*"   # 不讓 Git Bash 改寫給 csc 的參數

DOTNET="C:/Program Files/dotnet"
CSC=$(ls -d "$DOTNET"/sdk/*/Roslyn/bincore/csc.dll | sort -V | tail -n 1)
REF="C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8"

csc() {
  "$DOTNET/dotnet.exe" "$CSC" -nologo -noconfig -nostdlib -langversion:latest -utf8output -codepage:65001 \
    -optimize+ -deterministic \
    -r:"$REF/mscorlib.dll" -r:"$REF/System.dll" -r:"$REF/System.Core.dll" -r:"$REF/System.Web.Extensions.dll" \
    -r:"$REF/System.IO.Compression.dll" -r:"$REF/System.IO.Compression.FileSystem.dll" \
    -r:"$REF/System.Windows.Forms.dll" -r:"$REF/System.Drawing.dll" -r:"$REF/System.Management.dll" "$@"
}

SRC=""
for f in src/*.cs src/ui/*.cs; do if [ -f "$f" ]; then SRC="$SRC $f"; fi; done
RES=""
if [ -f src/ui/crest.png ]; then RES="-resource:src/ui/crest.png,crest.png"; fi

mkdir -p out
if [ -f src/Program.cs ]; then
  ICON="-win32icon:src/ui/crest.ico"
  csc -target:winexe -win32manifest:app.manifest $ICON $RES -out:out/SpicaUpdater.exe $SRC
  csc -target:winexe -win32manifest:app.manifest $ICON $RES -define:TEST -out:out/SpicaUpdater-test.exe $SRC
else
  # 還沒有進入點時，至少確認不帶 TEST 也編得過
  csc -target:library -out:out/core-check.dll $SRC
fi
csc -target:exe -define:TEST -main:SpicaUpdater.Tests.Runner $RES -out:out/tests.exe $SRC test/*.cs
echo "build ok"
