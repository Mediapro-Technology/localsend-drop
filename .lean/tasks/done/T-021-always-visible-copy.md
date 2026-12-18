---
id: T-021
title: Every message in the conversation window shows a copy button
spec: none
status: done
depends: []
files: [NotesForm.cs]
tdd: none
done: 2026-12-18
no_tests: UI-only painting in MessagesView
tests: 1 runs, 0 cached, 100% less output
---
## Goal
2026-12-18: the T-019 copy icon appeared only on hover, so it looked missing. Show it beside every bubble.

## Done when
- [ ] `lean test` passes
- [ ] Each bubble has a visible copy button that shows a check after copying
