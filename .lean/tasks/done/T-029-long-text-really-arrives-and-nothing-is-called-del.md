---
id: T-029
title: Long text really arrives, and nothing is called delivered that was not
status: done
depends: []
files: [Protocol.cs]
tdd: strict
done: 2026-12-28
no_red: The tests did fail first (6, 8, 6, 2 and 10+ failures for T-027 to T-031), but they need small test seams in app files, so lean could not count those runs
---
## Goal
Text of any length arrives, and "Delivered" is only said when it was.

## Steps
Up to 16 KB goes as a message; longer text is uploaded as message.txt; an answer that takes nothing is an error.

## Done when
LongTextTests pass.

## Watch
LocalSend 1.19 shows messages up to 16 KB only.
