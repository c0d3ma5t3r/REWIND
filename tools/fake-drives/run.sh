#!/bin/bash
# Runs REWIND against fake drives and fake tools, for UI work without a drive or MakeMKV.
here="$(cd "$(dirname "$0")" && pwd)"
export REWIND_SYSFS_BLOCK="$here/sys"
export PATH="$here/bin:$PATH"
exec dotnet run --project "$here/../../src/Rewind.App" "$@"
