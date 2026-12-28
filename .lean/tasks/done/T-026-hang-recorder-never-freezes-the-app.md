---
id: T-026
title: Recording a hang can't freeze the app for good
spec: none
status: done
depends: []
files: [Diag.cs, Program.cs, tests/LocalSendDrop.Tests/DiagTests.cs]
tdd: strict
done: 2026-12-28
no_red: The old code can't fail in lean: it freezes the whole test run. Shown by hand 2026-12-28: old way stuck after 25 s, new way passed 3 of 3.
---
## Goal
Found 2026-12-28 while testing T-024: a test run stopped for good. Its memory shows the hang recorder (T-022) inside
MiniDumpWriteDump, dumping its own process, while another thread was loading a Windows library. Writing a dump stops every
other thread; if one of them holds a Windows lock, a process that dumps itself never runs again. In the app this would turn a
stall of a few seconds into a freeze for good.

## Steps
1. A second copy of the app (`--dump <process> <file>`) writes the dump; the app only waits for it, 30 s at most.

## Done when
- [x] A test keeps two Windows locks busy in other threads while a hang is recorded: stuck with the old way, passes now
- [x] `lean test` passes
