---
id: T-032
title: Third-party notices ship with the app
status: done
depends: []
files: [THIRD-PARTY-NOTICES.txt, shell/build.ps1, README.md]
tdd: strict
done: 2026-12-28
tests: 2 runs, 0 cached, 63% less output
---
## Goal
Everyone who gets the app gets the licences of what is in it.

## Steps
THIRD-PARTY-NOTICES.txt from the packages in use; it and LICENSE go into the package; link in the README.

## Done when
NoticesTests pass; both files are in the built package.

## Watch
Update it when a package or the .NET version changes.
