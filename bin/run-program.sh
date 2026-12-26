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

project=$(find . -maxdepth 1 -name '*.csproj' | head -n 1)
if [ -z "${project}" ]; then
    echo "No project file found in $1" >&2
    exit 1
fi

if ! build_output=$(dotnet build "${project}" --nologo --verbosity quiet --output .build 2>&1); then
    echo "${build_output}" >&2
    exit 1
fi

exec dotnet ".build/$(basename "${project}" .csproj).dll"
