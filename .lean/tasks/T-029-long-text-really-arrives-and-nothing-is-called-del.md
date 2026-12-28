---
id: T-029
title: Long text really arrives, and nothing is called delivered that was not
status: doing
depends: []
files: [Protocol.cs]
tdd: strict
---
## Goal
Text of any length arrives, and "Delivered" is only said when it was.

## Steps
Up to 16 KB goes as a message; longer text is uploaded as message.txt; an answer that takes nothing is an error.

## Done when
LongTextTests pass.

## Watch
LocalSend 1.19 shows messages up to 16 KB only.
