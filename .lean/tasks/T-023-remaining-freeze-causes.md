---
id: T-023
title: Clipboard, stuck transfers and server calls can no longer freeze or block the app
spec: none
status: doing
depends: [T-022]
files: [Clip.cs, Kvm.cs, KvmRemote.cs, Server.cs, Program.cs, Thumbs.cs, tests/LocalSendDrop.Tests/ServerIdleTests.cs]
tdd: strict
---
## Goal
Open items left by T-022's review (2026-12-18).

## Steps
1. Clipboard sync (crossing) runs on its own STA thread with a bounded queue, never on the UI thread.
2. An accepted transfer where nothing arrives for 2 minutes (no upload open, no reconnect pending) is ended, so the PC stops answering 409.
3. Server request handlers reach the UI with BeginInvoke + a task, not Control.Invoke.
4. Thumbnails release the shell COM object; the preview cache is capped at 300.

## Done when
- [ ] `lean test` passes
- [ ] ServerIdleTests pass
