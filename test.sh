#!/bin/sh
# 跑自動測試；還沒編過就先編。
set -e
cd "$(dirname "$0")"
[ -f out/tests.exe ] || sh build.sh
./out/tests.exe "$@"
