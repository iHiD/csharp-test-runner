#!/usr/bin/env sh

# Synopsis:
# Test bin/run-program.sh by running it against each program in program-tests/,
# with a stand-in for the caller on the other end of the two named pipes.
# The stand-in answers every call with "ok". An event, which starts with "@", gets no answer.

# Output:
# Outputs the diff of the expected calls and events against the ones that the stand-in received.

# Example:
# ./bin/run-program-tests.sh

exit_code=0

for test_dir in program-tests/*; do
    test_dir_name=$(basename "${test_dir}")
    work_dir=$(mktemp -d)
    cp -R "${test_dir}" "${work_dir}/program"
    mkfifo "${work_dir}/calls" "${work_dir}/replies"

    # Opening both pipes for reading and writing means that neither open waits for the program
    exec 3<>"${work_dir}/calls" 4<>"${work_dir}/replies"
    (
        while IFS= read -r call <&3; do
            [ "${call}" = "end" ] && break
            echo "${call}" >>"${work_dir}/calls.txt"
            case "${call}" in
                @*) ;;
                *) echo "ok" >&4 ;;
            esac
        done
    ) &
    caller=$!

    INTEROP_CALLS="${work_dir}/calls" INTEROP_REPLIES="${work_dir}/replies" \
        bin/run-program.sh "${work_dir}/program" >"${work_dir}/stdout.txt"
    program_exit_code=$?
    echo "end" >&3
    wait "${caller}"
    exec 3>&- 4>&-

    echo "${test_dir_name}: comparing the calls and events to expected_calls.txt"
    if ! diff "${work_dir}/calls.txt" "${test_dir}/expected_calls.txt"; then
        exit_code=1
    fi
    if [ "${program_exit_code}" -ne 0 ]; then
        echo "${test_dir_name}: the program exited with ${program_exit_code}"
        exit_code=1
    fi
done

exit ${exit_code}
