# KSPShipyard

A KSP 1.12 mod for building craft from other craft. A *construction craft* with an empty
docking port, resources and engineers builds an *assembled craft* onto that port, inside a
build area defined by orbital or ground marker parts.

You design it with the VAB/SPH editor tools, in a static recreation of where the
construction craft really is (the VAB/SPH building is never loaded). It costs Ore by default
(configurable) plus every resource the design contains, and takes engineer time to build.
Cancelling refunds everything in full (if storage is too full, it warns you what would be lost first).

Status: planning. [docs/PLAN.md](docs/PLAN.md) is the approved specification (read-only).
[docs/investigation.md](docs/investigation.md) covers the KSP internals it relies on.
