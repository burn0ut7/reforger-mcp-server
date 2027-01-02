# Script checks during development

Use `script_check` for early feedback on saved Enforce source while working. It does not require an open authoring editor or switch any existing editor's project. **For the final change test, load the actual project and intended addons in your own Workbench, reload scripts and verify the change there.** Keep using Workbench for editing resources and worlds. Use Play when the change needs runtime verification.

## Choose a check

**Default to an explicit check after a coherent change.** Finish related edits before compiling. Avoid running a full check after every file write, especially during a rename or refactor. Use lightweight previews only when the diagnostic baseline is already prepared and early feedback can guide the next edit. These tools run on request. The `auto` mode chooses a validation path for one call. It does not install a save hook.

Request checks yourself. Group related saves, keep compact replies, and report new actionable diagnostics with file and line. Correct the first confirmed error, save and recheck. Reuse a successful Reload for the same saved revision and mounted context. Skip duplicate checks unless you need a different configuration. An optional client hook should only request prepared previews after edits settle, discard obsolete results and suppress passes and repeated errors. The skill itself runs no background watcher.

### Normal Workbench through MCP

Use a normal authoring Workbench during iteration whenever the user asks, a live test is next, or the answer depends on mounted addons, resources or editor state. A private compiler is optional. When the private checker cannot represent the project, use the real editor directly.

1. Follow [editor ownership](workbench-workflow.md#use-your-own-workbench). Call `workbench_status`, reuse this chat's matching editor or open the intended project with `workbench_open_project` and a distinct instance name. Use a user-designated existing editor only when authorized. Never target a private compiler PID.
2. For a new editor, wait with `workbench_runtime_setup(action="wait", processId=pid)`. Verify the project and dependencies with `workbench_project_context(processId=pid)` before relying on the loaded context.
3. Call `workbench_reload_scripts(processId=pid)` on saved code and inspect fresh diagnostics. Reload can stop embedded Play. Use `play=true` when a suitable world is ready and behavior needs testing. Verify the outcome in Play. If Reload already checked the final revision in the intended editor, proceed with the remaining tests.

### Private checks and supporting tools

| Situation | Action | What the result covers |
| --- | --- | --- |
| First check, broken code, a one-off fix, multiple files, a new method, a signature, inheritance or a `modded class` declaration | `script_check(projectPath=project)` | Full PC validation of the private source copy and its declared dependencies. Includes callers checked by the compiler. |
| Many edits to one existing Game method, including an override in a modded class | Before editing clean saved code, call `script_check(projectPath=project, mode="prepare")` once | A diagnostic process loads the current project as the baseline. `prepared` establishes no validation verdict. |
| Quick feedback on a saved edit to one method | `script_check(projectPath=project, mode="preview", filePath="Scripts/Game/Example.c")` | Only tries an existing preview worker. Returns `preview` or `needs_full` without launching a full compiler. |
| Let one request decide whether full validation is needed | `script_check(projectPath=project, mode="auto", filePath="Scripts/Game/Example.c")` | Tries the same preview. A missing baseline, rejected projection or broader change goes to full validation. Allow several seconds. |
| Editor-only scripts or `WORKBENCH` conditional code | `script_check(projectPath=project, configuration="WORKBENCH")` | Workbench configuration only. Also check PC for shared or gameplay changes. |
| Resource links, GUIDs and declarations | `addon_check` | Static addon checks. These cannot grant a script compile pass. |
| Server behavior needing a live test | `test_server` for a suitable test world and trusted source project | Starts the diagnostic server and runs the saved addon. Use it for [server tests](workbench-workflow.md#work-while-a-test-runs), not each edit. |
| Ready to finish | [Load the real project and Reload](workbench-workflow.md#compile-and-test). Add a separate full check when you need a configuration-specific verdict. | Actual editor Reload, resource checks and applicable Play tests provide separate evidence. |

Use the **absolute** path to the intended saved source `.gproj` as `project`. A relative `filePath` starts in that project's folder. Keep the same project and dependency paths across calls. The tool looks for a dependency beside its owner first, then in configured addon folders. To select another checkout or resolve duplicate GUIDs, supply `dependencyPaths` with the exact absolute source `.gproj` paths. Check `projects` with `details=true` when verifying the resolved paths. Only declared dependencies are included. Use the actual editor for additional loaded addons, packed-only dependencies, custom module paths, assets, unsaved buffers and effective resource overrides.

For repeated previews in a folder with many neighboring addons, pin the known source dependencies to avoid rediscovering them on every scan. Pass the same `dependencyPaths=[libraryProject]` to `prepare`, each `preview` or `auto`, and the subsequent full check. Changing that selection uses a different worker. Preparing a project takes seconds, so skip it for a single edit unless you expect to iterate.

Use only trusted projects and dependencies. The workers copy manifests and scripts into private folders. A preview starts the diagnostic server, which can execute addon initialization. The preview compiles a derived copy of the method and invokes only a generated receipt. Access rules, `super`, platform defines and the original class context can differ.

A full check validates the selected configuration in a separate visible Workbench with its own profile. Preview workers must show a closable server console. By default the NET API is disabled and it exits once validation completes. For repeated full checks on a trusted network, `warmFull=true` opts into a reusable Workbench via its native NET API. The MCP connects locally but Workbench can listen on all IPv4 interfaces. Leave it off on a shared or untrusted network. The checker makes no firewall changes. Neither path reloads your authoring editor.

## Read the result

- **preview** means only the projected method compiled. Never report a project pass from a preview. The baseline stays frozen so repeated edits can be compared with it. After changing another file, finish a full check and use `prepare` again on clean saved code if more previews will be useful.
- **needs_full** is an advisory result. Read `reason` and any `previewDiagnostic`. Confirm the issue with a full check before changing valid code to work around a preview. Private access in the original class can be legal even when a derived copy rejects it.
- **passed** or **failed** comes from full validation. Read the configuration, error and warning counts and up to five errors in the compact reply. Use `details=true` when you need warnings, `projects`, `revision`, timing, memory or more diagnostics. Raise `maxDiagnostics` up to 200 when needed. Check the source paths and correct the first relevant problem before chasing cascading errors.
- **stale** means there is no usable verdict. Reconcile the saved edits, then check the current snapshot. To confirm a specific saved revision, pass its `revision` as `expectedRevision` on the next call without further edits. A changed file gives a different revision.
- **busy** or **capacity** means no work was queued. Continue unrelated work or release an idle worker you used. Avoid polling or opening another editor just to defeat the limit.
- **unsupported**, **invalid** or **unavailable** means there is no verdict. Read `reason`, fix the input or missing dependency, or verify directly in Workbench. Report any remaining gap. If the tools are missing after an update, follow [MCP recovery](mcp-recovery.md).

For `Too many instructions per function` or a startup crash in `#InitGlobals`, [identify the failure](script-capacity.md#identify-the-failure) before changing code. Check the first diagnostic and the actual mounted set. The checker’s `capacity` response describes worker availability only. It says nothing about the game’s compiled script limits.

## Share the server

Send checks for different project paths independently. For concurrent edits of the same addon, use [separate working copies](workbench-workflow.md#two-editors-on-one-addon) with their corresponding dependencies. A checkout has one exclusive full slot and one exclusive preview slot. The default full process exits after one check. Warm processes retire after five idle minutes or sooner under memory pressure. The pool admits up to eight workers of each kind subject to available RAM and commit. Contention can still affect latency.

Use `script_workers()` for an occasional memory or ownership check. To release a worker you used, pass `script_workers(action="release", workerId=...)` with the ID returned by your check. Release unneeded workers before memory-sensitive measurements. Never target a compiler PID with editor tools. Never close another chat's worker or authoring editor.

For the final change, [use your own Workbench](workbench-workflow.md#use-your-own-workbench), confirm the actual project, mounted content and readiness, and run `workbench_reload_scripts` with that editor's process ID. Fix diagnostics and repeat as necessary. Use `play=true` for reload and Play when appropriate. Verify the behavior or changed resource in context. Distinguish exactly what passed in script checks, Reload and Play. If a user requests script checks only, report that narrower scope and leave live verification explicitly outstanding.
