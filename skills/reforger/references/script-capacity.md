# Script capacity in large mod sets

**Optimize in place first.** Preserve features, module boundaries and public contracts. For routine edits, review the code being changed. Reserve capacity experiments for a reproducible failure or a substantial change to the supported mod set. A request to diagnose a limit does not authorize a refactor.

## Identify the failure

Find the first relevant diagnostic in the compiler output, console and crash log. Check for earlier script errors, missing dependencies, duplicate addon IDs, wrong versions and invalid initializers. Neither a vanilla filename nor a generic module failure identifies the cause.

| First symptom | What to investigate | What to measure separately |
|---|---|---|
| Scripts compile, then startup fails with a null instance or access violation in `#InitGlobals` | A real initialization bug or pressure on compiled references. Compare the same loadout before and after the suspected change. | Call targets and their callers, container operations and distinct generic specializations. |
| Compilation stops with `Too many instructions per function` | Inspect the function itself. If errors spill across unrelated files, check the module's generated static initialization code. | Static arrays, maps, object construction, element counts, constructor work and complex defaults. |
| The game starts but frames are slow | Execution cost during play. | Use the [DIAG Script Profiler](performance.md) for the affected flow. |

The two capacity limits can overlap. A static collection can introduce a generic specialization and generate initialization instructions. Record which failure stopped each test. A failed static-array probe that crashed after compilation cannot establish the instruction limit. File-count diagnostics and MCP worker capacity are separate issues.

See the community reports [ARMD-154](https://report.bistudio.com/issues/ARMD-154) and [ARMD-85](https://report.bistudio.com/issues/ARMD-85), and [Ravens' measurement notes](https://github.com/ravens-arma/ravens/blob/main/docs/ADMIN.md). The [TFN field guide](https://github.com/alexisgalvez-cyber/Enfusion-script-compiler-limits) describes useful test patterns on 1.9.0.42. Its cost model explains only part of the observed behavior. Treat weights, compile-order effects and claims of zero cost as hypotheses to verify on the target build.

## Optimize existing scripts

Start with the largest measured contributor in the affected module. Make the smallest behavior-preserving change and remeasure before expanding scope. If the set loads reliably and there is no measured gain, keep the clearer implementation.

- **Calls.** Check for an existing implementation before adding a helper. Review one-use forwarding methods, generated wrappers and repeated logic. For example, one handler can select a radio preset by stable ID. Preserve boundaries for ownership, authority, validation and lifecycle. Avoid blanket inlining, large replacement functions and mechanical conversion to static methods.
- **Reachability.** Check overrides, constructors, callbacks, scheduled calls, invokers, RPCs, reflection, configuration, layouts, external consumers and extension points. No local callers does not prove a method is unused. A disabled preference or an item that never spawns can still leave its code compiled.
- **Collections.** Review new `array<ref T>`, `map<int, ref T>` and `set<T>` specializations separately from repeated use of an existing type. Check indexing, iteration and calls on locals, parameters and members. Reuse types where meaning and ownership agree. Preserve type safety, reference strength, iteration order, mutation behavior and reentrancy. Do not promote temporary data to shared state to reduce a count.
- **Initializers.** When instruction pressure is confirmed, examine large inline static tables and repeated allocations first. Consider deferred construction only where first-use timing is safe. Verify ordering, one-time initialization, reload and cleanup. Check both limits again. Moving work into a helper may add references or a first-use hitch.
- **Scope.** Keep test harnesses and development experiments out of releases. Splitting an addon saves capacity only when the affected code is absent from the loaded set or compiled elsewhere. Treat dropping features or dependencies as separate product decisions.

## Measure the change

1. Record the engine build, script module, configuration and defines (including `ENABLE_DIAG`), revisions, actual mounted paths, addon IDs, versions and load order. Reproduce the last good and first failing sets with other inputs fixed. Verify every pass reached initialization with the intended dependencies.
2. Inventory methods with bodies, referenced targets where resolvable, distinct collection types and static initializers by module and feature. Group calls by caller class, receiver and dispatch form. Deduplicate shared specializations where possible. Report the assumptions and net changes including integration code. Source counts, file sizes, lines and static memory cannot establish free capacity.
3. Compare one change at a time in the complete supported set. Prefer reversible comparisons in a private copy. Record any dependencies removed along with a feature. If the baseline already fails, report the failure without inventing a numerical deficit.
4. Verify with equivalent fresh launches for startup behavior. Use Reload for iteration and Play for affected flows. Confirm the heaviest supported combination and relevant client, peer and server configurations separately. A private script check or a successful Reload alone cannot establish cold-start behavior.

### Controlled probes when needed

A boundary test can crash the process. Use a disposable addon in [your own isolated Workbench](workbench-workflow.md#use-your-own-workbench). Never run it in a user's editor, a release addon or a live server.

- Hold files, classes, driver count, declarations, target bodies, declaration order and call-site count fixed. In each uninvoked driver, vary distinct targets while repeating **that driver's own first target** for remaining calls. For example, 160 classes with 100 calls each can name 50 or 60 local targets each. Test same-class versus cross-class calls separately.
- To isolate generic types, vary element types with fields, existing classes, methods and calls fixed. Test initializer pressure separately with a known collection type. Record the actual failure signature for each run.
- Compare how many identical probes fit with and without one change. Confirm the nearest pass and failure on equivalent clean starts. Report the probe definition and observed range for that configuration. Stop once the decision is supported, remove the probe and verify a clean launch of the intended set.

## When to investigate GameLib

Only recommend a GameLib investigation if a large supported set still has a reproducible capacity problem after measured in-place improvements, or if those improvements cannot safely recover enough room. Document the remaining problem and propose a small experiment before moving any production code.

TFN reports separate capacity in `Scripts/GameLib`. Test one self-contained data type or pure calculation with no dependency on `Game` classes. Keep gameplay components, RPCs, UI and game-specific integration in their owning module. Verify dependency direction, serialization, initialization order, both modules' capacity and behavior across supported builds. Retain the existing layout if the gain is unclear. Moving files between folders inside `Game` does not change their module.

Do not use runtime child modules as a general workaround. Bohemia documents [ScriptModule.CompileScript](https://community.bistudio.com/wikidata/external-data/arma-reforger/EnfusionScriptAPIPublic/interfaceScriptModule.html) for developer builds and headless servers. It cannot be assumed available to retail clients or player hosts.

## Evidence and limits of inference

**Build-specific evidence.** Ghidra analysis of Windows Workbench SteamDiag 1.9.0.42 (SHA-256 `a81dd4ca52ebbca584d56fe4968c4a12f2f80f2ac7a0c0a176b68ea23294c9b6`) shows a 17-bit index in the VM call path. The decoder at RVA `0x2063ee0` uses `(instruction >> 13) & 0x1ffff` for a table lookup in opcode 7. That encodes indices 0 through 131,071. The next bit is a separate flag. Six local crash dumps, including ordinary startup and controlled probes, all reached the flagged path with a null pointer at RVA `0x206585c`. This is consistent with an oversized reference index spilling into the flag. The field width is observable. The precise compiler overflow site and usable capacity of other builds have not been verified.

**Do not use 131,072 as a mod allowance.** It is the number of encodable values for this operand. Existing game and addon code share the loaded context. The affected table may have reserved entries. Keep enough room for dependency updates by checking the complete supported loadout. Recheck the evidence after an engine update. Do not apply these offsets to another binary.

TFN's roughly 4,556 additional self-typed array probes and ARMD-154's roughly 63,000 additional tiny function targets use different test units. Neither figure gives the remaining space in a modded project. Do not convert between them with a fixed ratio.

### Worked example on 1.9.0.42

A private Workbench loaded 127 addons in the same order plus one isolated test addon. The following cases used 16,000 declared targets, 160 driver methods and 16,000 call sites. The drivers had no callers.

| Distinct targets | Array fields | Distinct array types | Result |
|---:|---:|---:|---|
| 8,000 | 0 | 0 | Loaded |
| 9,000 | 0 | 0 | Failed in `#InitGlobals` |
| 4,461 | 160 | 1, 60 or 120 | Loaded in all three cases |
| 8,000 | 160 | 1 | Loaded |
| 8,000 | 160 | 120 | Failed in `#InitGlobals` |

**Correction to the call comparison.** Unique calls stayed in the driver's class, while filler calls targeted the first class. The 8,000 case used 80 classes calling their own targets and the 9,000 case used 90. The former loaded at startup and the latter failed on Reload. Both the calling pattern and launch conditions changed. These observations cannot isolate the cost of one additional target or establish 8,000 safe additions.

**Stronger collection comparison.** The final two rows used Reload in the same instance with identical calls and field counts. Changing only the number of distinct array types reproduced the failure. The 4,461-target cases show why the result depends on the rest of the compiled set. No fixed charge per type follows.
