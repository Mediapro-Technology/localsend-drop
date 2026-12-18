---
id: T-022
title: The app no longer freezes or dies silently
spec: none
status: done
depends: []
files: [Diag.cs, Input.cs, Kvm.cs, KvmRemote.cs, AdminHelper.cs, ScreenShare.cs, Discovery.cs, IncomingCard.cs, Packaging.cs, Program.cs, BeamerWatch.cs, tests/LocalSendDrop.Tests/FrameQueueTests.cs]
tdd: strict
done: 2026-12-18
no_tests: Covered by FrameQueueTests and DiagTests; the hook, timer, viewer and lock fixes are exception-handling and threading changes with no seam to test without the live app
tests: 1 runs, 0 cached, 100% less output
---
## Goal
2026-12-18: LocalSendDrop.exe hung (Application Hang 1002) at 16:14, 17:20 and 17:22 on 2.7.8/2.7.9, no log. Code review found:
no exception handler anywhere (a throw on a hook/timer/pool thread ended the app silently); admin-helper pipe written
synchronously from the UI and hook threads with a reader that could die silently; a lock-order deadlock on KVM reconnect;
the screen viewer decoded every frame on the UI thread with an unbounded callback queue; first-run certificate prompt
waited on the UI thread; network-list COM call on the UI thread; discovery loops could die or spin.

## Steps
1. Diag: crash.log for unhandled exceptions (UI keeps running); hang watch writes a small dump to hangs\ and a log line when the UI is silent 8 s.
2. Hook callbacks, heartbeat timer, Beamer watch, startup lambda: catch and log.
3. FrameQueue: one writer task per pipe side; callers only enqueue; gives up at a backlog limit. Reader catches every exception.
4. KvmRemote.Enter: never take the old session's lock while holding Lock.
5. ScreenViewer: decode off the UI thread, keep only the newest frame.
6. Certificate trust and network-list calls off the UI thread; Discovery loops survive errors; card Post guard.

## Done when
- [ ] `lean test` passes
- [ ] FrameQueueTests pass
