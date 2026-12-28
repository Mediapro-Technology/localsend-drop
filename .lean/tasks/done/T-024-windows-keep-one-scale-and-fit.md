---
id: T-024
title: Every window opens whole, at one scale, inside its screen
spec: none
status: done
depends: []
files: [WindowFit.cs, Theme.cs, SettingsForm.cs, QrForm.cs, NotesForm.cs, IncomingCard.cs, Pairing.cs, ScreenShare.cs, DropPanel.cs, Mouth.cs, Visitor.cs, KvmLook.cs, KvmDrag.cs, Kvm.cs, LayoutEditor.cs, PcList.cs, Identity.cs, Effects.cs, Snapshot.cs, tests/LocalSendDrop.Tests/WindowFitTests.cs, tests/LocalSendDrop.Tests/WindowScaleTests.cs]
tdd: strict
done: 2026-12-28
tests: 2 runs, 1 cached, 79% less output
---
## Goal
2026-12-26, reported on 2.7.9: Settings opened as a 300x300 stub with cut text and could not be used.
Cause (reproduced, primary 150%, drop panel on a 100% monitor, click the gear): ShowDialog creates the form at (0,0) on the
primary, then hands it to our active window (the panel) on the other monitor, so it takes that monitor's scale while still at (0,0).
The `ClientSize = ...` in OnLoad makes Windows re-check the monitor in the middle of the resize; WinForms answers
WM_GETDPISCALEDSIZE with its cached size (still the default 300x300) and applies that, undoing the resize. The cards were then
laid out at 150%, painted at 100%, with fonts at the scale the app started with.

## Rule
A window has one scale (`Dpi`). Size, layout, drawing and fonts all come from it, and only the fit code changes it, always
together with a new layout. A size Windows or WinForms suggests is never taken. Every window is placed whole inside the
working area; if the screen is too small for it, it scrolls, and below its smallest size it is drawn smaller.

## Steps
1. WindowFit: the size logic without a window (scale for a screen, clamp inside, absurd values).
2. ExactForm (keeps the bounds it was given) and ScaledForm (fits, refits after a scale, screen or working-area change).
3. Fonts take the window's scale; the old properties are gone, so a font without a scale does not compile.
4. Move every window onto them. Damaged settings.json values fall back to defaults.

## Done when
- [x] The regression test fails on the old code and passes now
- [x] Every window at 100 to 300 percent on small and large screens: inside the working area, no text taller than its box
- [x] `lean test` passes
