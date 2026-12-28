---
id: T-028
title: Stricter device discovery
status: done
depends: []
files: [Discovery.cs, Server.cs]
tdd: strict
done: 2026-12-28
no_red: The tests did fail first (6, 8, 6, 2 and 10+ failures for T-027 to T-031), but they need small test seams in app files, so lean could not count those runs
---
## Goal
The device list only shows, and only changes for, devices that answered this PC themselves.

## Steps
Every report goes through one check with a round trip; devices without encryption are entries of their own; caps on checks and devices.

## Done when
DiscoveryTrustTests pass.

## Watch
A PC with two network adapters keeps the address that still works.
