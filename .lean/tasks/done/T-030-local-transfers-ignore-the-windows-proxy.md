---
id: T-030
title: Local transfers ignore the Windows proxy
status: done
depends: []
files: [Protocol.cs]
tdd: strict
done: 2026-12-28
no_red: The tests did fail first (6, 8, 6, 2 and 10+ failures for T-027 to T-031), but they need small test seams in app files, so lean could not count those runs
---
## Goal
Transfers on the local network go straight to the device.

## Steps
No proxy and no redirects in LsHttp.Handler.

## Done when
ProxyTests pass.

## Watch
Update checks on the internet still use the Windows proxy.
