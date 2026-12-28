---
id: T-025
title: A check script opens every window at several scalings and saves pictures
spec: none
status: done
depends: [T-024]
files: [WindowCheck.cs, Program.cs, tests/window-check.ps1, README.md, tests/LocalSendDrop.Tests/WindowScaleTests.cs]
tdd: after
skips_at_start: 0
done: 2026-12-28
tests: 2 runs, 0 cached, 100% less output
---
## Goal
One command that opens every window at several scalings, checks each one and saves a picture of each, so a sizing fault is seen
before a release.

## Steps
1. `LocalSendDrop.exe --window-check <folder>`: every window on pretend screens (no Windows setting changed), a picture each, exit code 1 on a fault.
2. `tests/window-check.ps1`: runs it; with -Real it sets the real display scaling and text size, runs it again and always puts them back.

## Done when
- [x] Pictures of every window at 100 to 300 percent looked at
- [x] Real run with two monitors at different scaling passes, and Windows is back as it was
