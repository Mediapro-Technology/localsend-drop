---
id: T-028
title: Stricter device discovery
status: doing
depends: []
files: [Discovery.cs, Server.cs]
tdd: strict
---
## Goal
The device list only shows, and only changes for, devices that answered this PC themselves.

## Steps
Every report goes through one check with a round trip; devices without encryption are entries of their own; caps on checks and devices.

## Done when
DiscoveryTrustTests pass.

## Watch
A PC with two network adapters keeps the address that still works.
