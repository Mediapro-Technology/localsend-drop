---
id: T-027
title: Stricter checks on incoming transfers
status: done
depends: []
files: [Server.cs, Program.cs, Discovery.cs, Identity.cs]
tdd: strict
done: 2026-12-28
no_red: The tests did fail first (6, 8, 6, 2 and 10+ failures for T-027 to T-031), but they need small test seams in app files, so lean could not count those runs
tests: 20 runs, 0 cached, 58% less output
---
## Goal
Settings that skip the question only apply to a sender whose identity is confirmed by the connection.

## Steps
ReceiveRules decides in one testable place; the receiver marks each request as confirmed or not; the plain port serves only QR pages.

## Done when
SenderCheckTests pass.

## Watch
Older LocalSend apps without a certificate are asked about every time.
