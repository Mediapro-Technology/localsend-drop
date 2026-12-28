---
id: T-030
title: Local transfers ignore the Windows proxy
status: doing
depends: []
files: [Protocol.cs]
tdd: strict
---
## Goal
Transfers on the local network go straight to the device.

## Steps
No proxy and no redirects in LsHttp.Handler.

## Done when
ProxyTests pass.

## Watch
Update checks on the internet still use the Windows proxy.
