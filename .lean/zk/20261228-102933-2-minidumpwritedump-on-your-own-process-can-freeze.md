---
id: 20261228-102933-2
type: gotcha
title: MiniDumpWriteDump on your own process can freeze it for good
tags: [windows, diagnostics]
links: []
source: T-026
created: 2026-12-28
---
Why: it stops all other threads first; if one of them holds a Windows lock (heap, loader) the call never comes back.
Apply: let a second process write the dump, and never end that process halfway, or the threads stay stopped.
