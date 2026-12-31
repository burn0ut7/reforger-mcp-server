# Performance profiling

Use this workflow whenever the user requests performance profiling, asks what is slow, or wants a measured optimization. **Use DIAG Menu → Statistics → Script Profiler for every profiling request.** Pair the profiler with reproducible workload measurements and focused logs. Respect explicit limits on running tests. If the user requests only a source review, label predictions as hypotheses.

## Establish the workload

1. Define the symptom and the unit of work. Examples include opening a populated inventory, processing a wave of AI, updating a HUD for 60 seconds or handling a replicated event. Identify the affected role and the target metric. Distinguish frame time, server simulation time, event latency and memory growth.
2. Follow [Workbench ownership](workbench-workflow.md#use-your-own-workbench) and the skill's visible-window policy. Load the intended addon revision, verify dependencies and exercise the actual feature in Play or a suitable diagnostic game session. A script validation worker cannot measure gameplay. Use the affected world, camera, entity counts, network roles and graphics settings. For server symptoms, collect evidence on the authority. Client timings cannot establish server cost.
3. Record build, revision, process or role, settings, workload and duration. Isolate timed runs from compiles, other tests and capture overhead. Release your unneeded workers. Leave other chats' sessions alone and report unavoidable contention. Warm up first, except when measuring first-use latency. Separate idle, startup and active windows.

## Capture DIAG evidence

Use the [Bohemia DIAG Menu](https://community.bistudio.com/wiki/Arma_Reforger%3ADiag_Menu) in the relevant 3D viewport. The documented manual shortcut is **Win + Alt**. Under **Statistics → Script Profiler**, verify the selected mode and that the overlay shows data for the target session. See [Script Profiling](https://community.bistudio.com/wiki/Arma_Reforger%3AScript_Profiling).

- Use **average** on 1.9.0.42, or **continuous** where offered, to identify sustained work over a repeatable interval. Separate the idle baseline and active workload. Start a fresh sample for each comparison and verify the measurement window before interpreting totals.
- Use **frame** to investigate a hitch or a burst of work. Repeat the triggering action and capture the expensive frame alongside an ordinary frame. A single spike does not establish sustained cost. For mixed symptoms, use both modes.
- Use supported Reforger MCP operations for the target process. If the profiler is already visible, inspect it directly. Capture legible rows with `capture_screenshot(processId=...)` when the overlay is included, or use a verified profiler export. Record the mode, interval and exact labels and units. Check the evidence actually contains the table. A menu selection, an empty capture or general FPS alone cannot establish function costs.
- Check available capabilities before attempting activation. Never invent menu IDs, commands, hotkeys or counters. If the current session cannot expose DIAG, try an authorized diagnostic session that reproduces the same workload. If manual activation is needed, give the exact menu path and request a capture or export. Continue useful logging and source analysis. State **DIAG profiling incomplete**, why, and which conclusions remain unverified. Never present a logs-only run as a completed profile.

### Read the installed profiler

Check labels on the running build. Workbench 1.9.0.42 registers `off`, `frame`, `average` and `memory`. In timing modes compare **Time per class (us)**, **Time per function (us)** and **Count per function**. Values in microseconds divide by 1,000 to give milliseconds. Match by qualified function and context across tables, never by row rank. Capture several updates during the event. A missing row may fall outside the visible list. For allocation questions use **memory**, compare **Class count** and **Class allocations** before, during and after repeated operations, and verify retained growth separately.

### External profiler

Keep **Script prof. external** optional. On the inspected 1.9.0.42 Workbench and diagnostic game builds, static analysis found menu registration but no direct reads of that switch. The shipped `SCR_TracyPlugin` launches a viewer. Its presence alone cannot establish trace support. Keep using the regular DIAG Script Profiler for every profiling request.

For a build with a working external collector, verify the target process and capture a known scripted action. Confirm that its expected function or named zone appears and changes with the workload. Use a short trace to investigate call nesting, spikes or thread overlap where recorded. An exported [Tracy CSV](https://github.com/wolfpld/tracy/blob/master/manual/tracy.tex) can support automated before-and-after comparisons. Check the export units and self versus inclusive time. A trace with only native zones cannot attribute time to individual Enforce functions. Avoid installing a viewer or changing startup flags based solely on the menu label.

## Find the expensive code

1. Rank the visible functions by measured time and inspect call counts where available. Record the class and function, owning script or addon, measured cost, units, calls, sample window and evidence location. Include expensive engine or base-game rows that your scripts trigger. Identify the largest change from idle as well as the largest total.
2. Distinguish frequent cheap work from rare expensive calls. For example, 300 calls consuming 6 ms in one frame average 0.02 ms per invocation. Divide only values covering the same interval. Preserve the profiler's distinction between self and inclusive time when present. Avoid adding nested inclusive totals or guessing absent counters.
3. Use `script_api` to resolve base classes and modded overrides, then inspect saved addon sources and use `pak_search_text` and `pak_read` for installed callers. Trace a costly row to its trigger, such as a per-frame update, duplicate subscription, full entity scan, repeated allocation or replication fan-out. Verify the actual call path before attributing cause.
4. If the script rows do not explain the symptom, investigate the relevant rendering, simulation, streaming, memory or network evidence. Distinguish wall time from CPU time and script cost from native work. Do not infer GPU cost from the script table.

## Corroborate and retest

- Add temporary, gated timing and counters around the suspected operation. Count calls, items processed and elapsed time across a bounded interval. Emit one summary per interval or action. Avoid per-frame or per-entity prints. Use `log_read` or `log_wait` with the correct process and run marker. Record errors, warnings and relevant events. Keep profiler captures separate from clean timing runs.
- Change one cause at a time. Repeat the same DIAG mode and workload before and after. Confirm the function cost or call count changed and check the user-visible outcome with profiling and temporary logging off. Repeat comparable runs, giving sample counts and median plus p95 or worst observed frame where supported. Report uncertainty if variation is comparable to the improvement.
- Verify behavior and authority still match. Restore the prior DIAG settings, remove temporary probes and release your temporary processes. Report the baseline, top functions with source locations, change, measured delta, remaining bottleneck and evidence. Clearly identify missing roles, unavailable counters and unverified results.
