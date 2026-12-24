#!/bin/sh
set -eu
umask 077
export PGCONNECT_TIMEOUT=10
while :; do
    if [ ! -f /queue/pending ]; then
        sleep 2
        continue
    fi

    # Keep pending visible until the result is final. No arguments from the API.
    rm -f /queue/done
    name="splitterdb_$(date +%Y-%m-%d_%H-%M-%S)_manual"
    tmp="/backups/.$name.partial"
    dest="/backups/$name.dump"
    if pg_dump -Fc -f "$tmp" && pg_restore --list "$tmp" >/dev/null &&
        [ -s "$tmp" ] && [ ! -e "$dest" ] && mv "$tmp" "$dest"; then
        mv /queue/pending /queue/done
        echo "Created $name.dump"
    else
        echo "Backup failed" >&2
        rm -f "$tmp"
        rm -f /queue/pending
    fi
    sleep 5
done
