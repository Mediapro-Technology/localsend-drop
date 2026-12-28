---
id: 20261228-102933
type: gotcha
title: WinForms: ShowDialog with an owner on a monitor of another scale undoes a resize made in OnLoad (window stays 300x300)
tags: [winforms, dpi, windows]
links: []
source: T-024
created: 2026-12-28
---
Why: the dialog is made at (0,0) on the main monitor, then takes the active window as owner and its scale. Setting ClientSize in OnLoad makes Windows check the monitor again in the middle of the resize; WinForms answers WM_GETDPISCALEDSIZE with its old size and applies that.
Apply: derive every window from ScaledForm (WindowFit.cs); never set ClientSize or Location of a window yourself. WindowScaleTests fails for a window that doesn't.
