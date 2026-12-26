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

# Example:
# INTEROP_CALLS=/tmp/calls INTEROP_REPLIES=/tmp/replies ./bin/run-program.sh path/to/program/folder/

if [ "$#" -lt 1 ]; then
    echo "usage: ./bin/run-program.sh path/to/program/folder/" >&2
    exit 1
fi

cd "$1" || exit 1
input_dir=$(pwd -P)

# The program is built from a copy of the input folder, so the input folder is only read.
# The copy is named after the input folder and keeps each file's time, so a second run of
# the same program finds nothing to compile.
build_dir="${TMPDIR:-/tmp}/run-program${input_dir}"
mkdir -p "${build_dir}"
find . -mindepth 1 -maxdepth 1 ! -name bin ! -name obj ! -name '.*' -exec cp -Rp {} "${build_dir}/" \;

project=$(find "${build_dir}" -maxdepth 1 -name '*.csproj' | head -n 1)
if [ -z "${project}" ]; then
    echo "No project file found in $1" >&2
    exit 1
fi

# By default a build leaves an MSBuild process and a compiler server running for the next build.
# These settings turn both off, so that no process outlives this script.
export MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_USE_MSBUILD_SERVER=0

# PathMap makes the program's stack traces name the files in the input folder, and the compiler's
# errors are changed to do the same.
if ! build_output=$(dotnet build "${project}" --nologo --verbosity quiet --output "${build_dir}/.build" \
    -p:UseSharedCompilation=false -p:PathMap="${build_dir}=${input_dir}" 2>&1); then
    echo "${build_output}" | sed "s|${build_dir}/|${input_dir}/|g" >&2
    exit 1
fi

exec dotnet "${build_dir}/.build/$(basename "${project}" .csproj).dll"
