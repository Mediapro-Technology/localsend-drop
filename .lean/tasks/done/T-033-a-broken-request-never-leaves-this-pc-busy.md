---
id: T-033
title: A broken request never leaves this PC busy
status: done
depends: []
files: [Server.cs]
tdd: strict
tags: [security]
done: 2026-12-28
tests: 2 runs, 0 cached, 54% less output
---
## Goal
Whatever a request contains, or whatever goes wrong while asking, the next transfer can come in.

## Steps
Refuse impossible sizes and endless file lists before the receive slot is taken; always give the slot back.

## Done when
The new SizeLimitTests pass.

## Watch
Real transfers can be many terabytes in theory; the limit is far above that.
