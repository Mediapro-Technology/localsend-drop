---
id: T-031
title: Requests have a size limit
status: done
depends: []
files: [Server.cs, Pairing.cs, Protocol.cs, Thumbs.cs, Notes.cs]
tdd: strict
done: 2026-12-28
no_red: The tests did fail first (6, 8, 6, 2 and 10+ failures for T-027 to T-031), but they need small test seams in app files, so lean could not count those runs
---
## Goal
One device cannot fill the memory of this PC.

## Steps
Body limits per address, one long list at a time per device, connection limits, message, thumbnail and answer limits; the same file id twice is refused.

## Done when
SizeLimitTests pass; a file over 64 MB still arrives.

## Watch
Files have no limit.
