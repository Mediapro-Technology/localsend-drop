---
id: T-027
title: Stricter checks on incoming transfers
status: doing
depends: []
files: [Server.cs, Program.cs, Discovery.cs, Identity.cs]
tdd: strict
---
## Goal
Settings that skip the question only apply to a sender whose identity is confirmed by the connection.

## Steps
ReceiveRules decides in one testable place; the receiver marks each request as confirmed or not; the plain port serves only QR pages.

## Done when
SenderCheckTests pass.

## Watch
Older LocalSend apps without a certificate are asked about every time.
