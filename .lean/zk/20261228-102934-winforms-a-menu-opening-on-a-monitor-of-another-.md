---
id: 20261228-102934
type: gotcha
title: WinForms: a menu opening on a monitor of another scale multiplies fonts set on its items
tags: [winforms, dpi, menu]
links: []
source: T-025
created: 2026-12-28
---
Why: ContextMenuStrip.SetVisibleCore makes its window again when the scale differs, and ToolStrip.RescaleConstantsForDpi multiplies each item's own font.
Apply: set the font again after base.RescaleConstantsForDpi (AppMenu in Theme.cs). Only two real monitors at different scalings show it: tests/window-check.ps1 -Real.
