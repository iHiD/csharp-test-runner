#!/usr/bin/env sh
set -e

# Synopsis:
# Test bin/run-program.sh in the test runner Docker image, by running it against
# each program in program-tests/.
# The test runner Docker image is built automatically.

# Output:
# Outputs the diff of the expected calls and events against the ones that each program sent.

# Example:
# ./bin/run-program-tests-in-docker.sh

# Build the Docker image
docker build --rm -t exercism/csharp-test-runner .

# Run the Docker image using the settings mimicking the production environment
docker run \
    --rm \
    --network none \
    --mount type=bind,src="${PWD}/program-tests",dst=/opt/test-runner/program-tests,readonly \
    --mount type=tmpfs,dst=/tmp \
    --volume "${PWD}/bin/run-program-tests.sh:/opt/test-runner/bin/run-program-tests.sh" \
    --workdir /opt/test-runner \
    --entrypoint /opt/test-runner/bin/run-program-tests.sh \
    exercism/csharp-test-runner
