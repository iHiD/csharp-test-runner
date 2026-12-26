#!/usr/bin/env sh

# Synopsis:
# Build the program in a folder and run it once.

# Arguments:
# $1: path to the folder that holds the program and its project file

# Environment:
# INTEROP_CALLS and INTEROP_REPLIES are the paths of two named pipes, set by the caller.
# The program inherits them, and its library uses them to talk to the caller.

# Output:
# The program's output, error output and exit code.
# If the program doesn't build, the compiler's errors go to the error output and the exit code is 1.
# The script and the program also send events to the caller on the calls pipe.
# The first is "launched", which lists the runner's features.
# The program then sends "line" for each line of Program.cs that it runs (see docs/programs/executed_lines.md).

# Example:
# INTEROP_CALLS=/tmp/calls INTEROP_REPLIES=/tmp/replies ./bin/run-program.sh path/to/program/folder/

if [ "$#" -lt 1 ]; then
    echo "usage: ./bin/run-program.sh path/to/program/folder/" >&2
    exit 1
fi

line_trace_dir="$(cd "$(dirname "$0")/.." && pwd)/line-trace"

cd "$1" || exit 1

project=$(find . -maxdepth 1 -name '*.csproj' | head -n 1)
if [ -z "${project}" ]; then
    echo "No project file found in $1" >&2
    exit 1
fi

# The pipe stays open from here until the program ends, so the caller never sees it close in between
if [ -n "${INTEROP_CALLS}" ]; then
    exec 3>"${INTEROP_CALLS}"
    printf '@launched\t0\t{"features":{"tests":["results_per_test","task_ids"],"programs":["stdout","executed_lines"]}}\n' >&3
fi

# Everything the build writes goes to a folder of its own, so the input folder is only read.
# The folder is named after the input folder, so a second run of the same program finds nothing to compile.
build_dir="${TMPDIR:-/tmp}/run-program$(pwd -P)"

# By default a build leaves an MSBuild process and a compiler server running for the next build.
# These settings turn both off, so that no process outlives this script.
export MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_USE_MSBUILD_SERVER=0

# The extra targets file makes the build rewrite the compiled program, so that it reports each line of Program.cs
if ! build_output=$(dotnet build "${project}" --nologo --verbosity quiet --output "${build_dir}/bin" \
    -p:BaseIntermediateOutputPath="${build_dir}/obj/" -p:UseSharedCompilation=false \
    -p:CustomAfterMicrosoftCommonTargets="${line_trace_dir}/LineTrace.targets" \
    -p:LineTraceFile="$(pwd -P)/Program.cs" 2>&1 3>&-); then
    echo "${build_output}" >&2
    exit 1
fi

exec dotnet "${build_dir}/bin/$(basename "${project}" .csproj).dll"
