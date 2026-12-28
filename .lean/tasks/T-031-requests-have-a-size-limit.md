---
id: T-031
title: Requests have a size limit
status: doing
depends: []
files: [Server.cs, Pairing.cs, Protocol.cs, Thumbs.cs, Notes.cs]
tdd: strict
---
## Goal
One device cannot fill the memory of this PC.

## Steps
Body limits per address, one long list at a time per device, connection limits, message, thumbnail and answer limits; the same file id twice is refused.

## Done when
SizeLimitTests pass; a file over 64 MB still arrives.

## Watch
Files have no limit.
