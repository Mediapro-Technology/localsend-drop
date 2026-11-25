---
id: 20261125-184036
type: gotcha
title: No discovery over office Ethernet is caused by Windows marking it Public while our firewall rules opened only Domain and Private
tags: [network, firewall, discovery]
links: []
created: 2026-11-25
---
Symptom: no PC lists any other when connected only by Ethernet; Wi-Fi works.
Cause: Windows makes new networks Public; the firewall is often on for Public only; AppxManifest rules were Profile=domainAndPrivate, so UDP/TCP 53317 inbound was dropped. The old warning needed ALL networks Public, so a Private Wi-Fi alongside hid it.
Fix: Profile=all in shell/AppxManifest.xml (applies on package reinstall/update); warn on ANY Public network; one-click make-Private runs a constant elevated script (no network names: SSIDs can carry curly-quote injection).
Detect: Get-NetConnectionProfile shows Public on the wired adapter; Get-NetFirewallRule shows LocalSend Drop rules lacking Public.
