#!/usr/bin/env bash
# Sourced by the shell scripts under tools/, from the repository root.
#
# "docker exists but does not answer" has three different causes on this project's
# machines, and they need three different fixes, so they are told apart here instead of
# every script guessing. The WSL one is the trap: the docker on the PATH of a WSL
# distro is the Windows shim, which is found by command -v but refuses to work until
# Docker Desktop's WSL integration is enabled for that distro - so the engine can be
# running perfectly well while this check fails.

docker_is_reachable() {
    command -v docker >/dev/null 2>&1 && docker info >/dev/null 2>&1
}

explain_unreachable_docker() {
    if ! command -v docker >/dev/null 2>&1; then
        echo "'docker' was not found. Install Docker Desktop, reopen the terminal and run again."
        return
    fi
    if grep -qi microsoft /proc/version 2>/dev/null; then
        echo "Docker did not answer from this WSL distro (${WSL_DISTRO_NAME:-unknown})."
        echo "The docker found here is the Windows shim, which works only once"
        echo "Docker Desktop > Settings > Resources > WSL integration is enabled for it."
        echo "Otherwise run this from Git Bash, or use the PowerShell version of this script."
        return
    fi
    echo "Docker is installed but its engine did not answer. Start Docker and run again."
}
