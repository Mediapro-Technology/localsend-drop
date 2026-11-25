---
id: T-020
title: Devices find each other over a Public (office) Ethernet
spec: none
status: done
depends: []
files: [shell/AppxManifest.xml, NetCheck.cs, Program.cs, tests/LocalSendDrop.Tests/NetCheckTests.cs]
tdd: strict
done: 2026-11-25
---
## Goal
2026-11-25: no PC discovered any other over the office Ethernet ("Network", 10.255.250.0/23). Windows marks new
networks Public; the firewall here is on for Public only, and our package rules opened Domain and Private only, so all
discovery (UDP 53317) and transfers (TCP 53317+) on Ethernet were dropped. NetCheck.OnlyPublic() was false whenever
Wi-Fi (Private) was also connected, so no warning appeared.

User decision (2026-11-25): both open the firewall on Public networks and offer one-click "make it Private".

## Steps
1. AppxManifest firewall rules: Profile="all" (values verified on learn.microsoft.com element-desktop2-rule).
2. `NetCheck.Connected()` lists connected networks (name, category); `PublicNames` picks the Public ones.
3. Program warns when any network is Public, naming it, once per change; clicking the warning runs
   Set-NetConnectionProfile -NetworkCategory Private elevated (UAC); on refusal/failure opens Settings.
4. Balloon click only acts on the Public warning, not on other notices shown afterwards.
5. Tests: mixed Public + Private returns the Public name; Private/Domain return none.

## Done when
- [ ] `lean test` passes
- [ ] NetCheckTests pass
