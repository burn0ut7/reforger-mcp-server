# Script capacity in large mod sets

Use this when a change adds a subsystem, generates many methods, introduces many distinct generic types, combines branches, or a large loadout fails during Game script initialization. For ordinary edits, use the design checks below. Do not run a stress test on every change.

## What the limit measures

Treat distinct compiled call references as a shared budget for the loaded script context. Repeating a call in a loop affects runtime work. Adding many different call targets affects what the compiler has to encode, even when the caller never runs. A method declaration, an invocation, a source file and a compiled reference are different units. There is no validated one-to-one conversion from source counts to remaining space.

**Build-specific evidence.** Ghidra analysis of Windows Workbench SteamDiag 1.9.0.42 (SHA-256 `a81dd4ca52ebbca584d56fe4968c4a12f2f80f2ac7a0c0a176b68ea23294c9b6`) shows a 17-bit index in the VM call path. The decoder at RVA `0x2063ee0` uses `(instruction >> 13) & 0x1ffff` for a table lookup in opcode 7. That encodes indices 0 through 131,071. The next bit is a separate flag. Six local crash dumps, including ordinary startup and controlled probes, all reached the flagged path with a null pointer at RVA `0x206585c`. This is consistent with an oversized reference index spilling into the flag. The field width is observable. The precise compiler overflow site and usable capacity of other builds have not been verified.

**Do not use 131,072 as a mod allowance.** It is the number of encodable values for this operand. Existing game and addon code share the loaded context. The affected table may have reserved entries. Keep enough room for dependency updates by checking the complete supported loadout. Recheck the evidence after an engine update. Do not apply these offsets to another binary.

## Design for the loaded set

- Check what the game or the owning addon already implements. Reuse a handler or data-driven table when the variation is just a label, asset, radio preset, item, or constant. For example, let one selection handler read a preset by ID instead of generating a new action method per preset. Preserve stable IDs and existing serialized contracts.
- Give a method a reason to exist. Keep meaningful boundaries for lifecycle, authority, validation, ownership, a repeated operation, or a useful abstraction. Review one-use aliases and pass-throughs. Do not mechanically inline getters, grow giant methods or merge unrelated responsibilities to satisfy a count.
- Audit new specializations such as `array<ref T>`, `map<int, ref T>` and `set<T>`. Reuse the same element or key/value type for the same concept when ownership and semantics agree. Do not erase types, substitute weak for strong references, or add casts to game the count. A second variable of the same type differs from introducing a new specialization.
- Keep tests, experiments and optional tools out of the default dependency closure when possible. Moving code into a separate addon helps only when the default set leaves it unloaded. A disabled preference, an early return, or a world that never spawns an item still leaves the code compiled. Keep optional dependencies pointing toward the base. Move the matching prefabs, inputs, UI, RPCs and registration together.
- Audit overrides, constructors, callbacks, scheduled methods, invokers, component lifecycle, RPCs, reflection, config strings, layouts, external callers and extension points before deleting a method. Search results alone cannot prove that a method is unused.

## Measure the change

1. Pin the engine build, configuration, addon IDs, versions and actual mounted roots. Record the branch and revision of the last known good set. Keep the baseline stable. Count only scripts in the affected module and configuration. Check conditional compilation, including `ENABLE_DIAG`.
2. Compare script files, methods with bodies, actually referenced targets where resolvable, and distinct collection specializations. Report what the counter includes. Count shared types once across the loaded set where possible. Source totals, line counts, call-site counts, file size and static memory cannot give remaining engine capacity. Do not turn a raw method count into a hard project quota.
3. Identify the largest changes by feature. Separate confirmed redundancy from optional behavior and from necessary glue. Give a net delta after integration changes. Never add overlapping estimates or equate removed definitions to recovered engine slots.
4. Validate the complete intended set, including the heaviest supported combination. A small editor project that loads is insufficient evidence. Use normal MCP Workbench startup, verify mounted roots, Reload, then exercise affected flows in Play. Check client or server builds separately when relevant. Use the Script Profiler for execution cost, which is a different question.

## Investigate an initialization failure

First look for earlier compile errors, invalid static initializers, missing dependencies, duplicate IDs, and different mounted versions. Preserve the complete first failure and crash log. A null instance or native fault in `#InitGlobals` on a vanilla source line is a clue, not a diagnosis. Do not patch the named vanilla class on that evidence.

On Reforger 1.9.0.42, [BI tracker ARMD-154](https://report.bistudio.com/issues/ARMD-154) reports a reproducible sensitivity to distinct referenced functions and generic specializations. It is a community measurement. Its roughly 63,000 **additional** tiny targets in a particular base-game test are neither a published engine maximum nor an allowance for a modded project. A compile error about too many instructions in one function and a file-count error are different failures.

- Reproduce the last good and first failing revisions with all other inputs fixed. Prefer a reversible feature exclusion in a private copy. Check the logs for the same failure signature. Restore the known-good set to check for stale caches. Verify every apparent pass reached initialization and did not silently drop a dependency.
- When causality still matters, use an isolated, disposable test addon in your own named Workbench. A boundary test can crash that instance. Never use a live server, the user's editor or a release addon. Keep test and control on the same build, script module, load order and configuration.
- Hold target method bodies, file count, class count, declarations and number of call sites fixed. In an uninvoked test method, vary how many different targets the calls name. Compare many calls to one target with calls to many targets. Separately vary distinct collection element types while holding field count, methods and calls fixed. A failure before gameplay cannot be explained by the frequency of those calls during play.
- Record the last passing and first failing cases as a range for that exact experiment. A matched control supports a capacity diagnosis. The threshold alone cannot establish an exact engine limit. Stop after establishing the useful range. Remove the probe from the dependency set and verify the intended project with a clean launch.

### Worked control on 1.9.0.42

A private Workbench used the same 127 addons in the same order, plus one isolated test addon. All cases declared 16,000 target methods and used 16,000 call sites in 160 driver methods. Repeated sites called the first target. The drivers had no callers.

| Distinct targets | Array fields | Distinct array types | Result |
|---:|---:|---:|---|
| 8,000 | 0 | 0 | Loaded |
| 9,000 | 0 | 0 | Failed in `#InitGlobals` |
| 4,461 | 160 | 1, 60 or 120 | Loaded in all three cases |
| 8,000 | 160 | 1 | Loaded |
| 8,000 | 160 | 120 | Failed in `#InitGlobals` |

The last two rows changed only the types used by the fields. The test supports reviewing new generic specializations, with no fixed per-type charge inferred. The 8,000 to 9,000 range applies only to this test set, configuration and probe.
