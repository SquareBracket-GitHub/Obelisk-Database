#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
containers=()
cleanup() {
    for id in "${containers[@]}"; do
        docker rm -fv "$id" >/dev/null
    done
}
trap cleanup EXIT
start() {
    local port=$1
    shift
    local id
    id=$(docker run -d -p "127.0.0.1::$port" "$@")
    containers+=("$id")
    mapped=$(docker port "$id" "$port/tcp" | cut -d: -f2)
}
secret=$(openssl rand -hex 24)
export MYSQL_RANDOM_ROOT_PASSWORD=yes MYSQL_DATABASE=game MYSQL_USER=game MYSQL_PASSWORD="$secret"
export POSTGRES_USER=game POSTGRES_PASSWORD="$secret" POSTGRES_DB=game
start 3306 -e MYSQL_RANDOM_ROOT_PASSWORD -e MYSQL_DATABASE -e MYSQL_USER -e MYSQL_PASSWORD mysql:8.4
export OBELISK_MYSQL="Server=127.0.0.1;Port=$mapped;Database=game;User ID=game;Password=$secret"
start 5432 -e POSTGRES_USER -e POSTGRES_PASSWORD -e POSTGRES_DB postgres:16-alpine
export OBELISK_POSTGRES="Host=127.0.0.1;Port=$mapped;Database=game;Username=game;Password=$secret"
start 6379 redis:7.4-alpine
export OBELISK_REDIS="127.0.0.1:$mapped"
for attempt in {1..60}; do
    if docker exec "${containers[0]}" mysqladmin ping -h 127.0.0.1 --silent >/dev/null 2>&1 &&
       docker exec "${containers[1]}" pg_isready -h 127.0.0.1 -U game >/dev/null &&
       docker exec "${containers[2]}" redis-cli ping | grep -q PONG; then
        OBELISK_DISPOSABLE_DATABASES=1 dotnet test -m:1
        exit 0
    fi
    sleep 1
done
echo 'Temporary databases failed to start' >&2
exit 1
