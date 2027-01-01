# Workbench operations

Reuse the established process and project identity, and refresh it only when a decision depends on live state. See [when to check state](#wait-for-events-do-not-poll). Use semantic operations; report an unsupported capability instead of substituting another backend.

## Session and authoring

Before opening Workbench, identify the required project, mods and dependencies, compare them with the active session, and verify the mounted content before testing. Gray authorizes opening, closing and relaunching Workbench as needed. When a relaunch is necessary, preserve authored work and settings, close normally, reopen the intended world and verify MCP readiness.

Use the least disruptive step that makes the change observable:

1. Reuse the current Play session if it already contains the change.
2. Reload saved scripts. Refresh changed resources in place.
3. Restart Play when initialization or runtime state requires it.
4. Reopen only the affected world if the loaded one stays stale.
5. Relaunch or switch projects only for a specific constraint, such as a startup-only dependency. Group every check that needs that setup, then restore the working context once. A busy response or a new test case is not a reason.

Prototype in the owning addon. Reuse a mounted test helper when isolation is required, and remove temporary probes before delivery. Preserve settings, unrelated unsaved work, and the monitor, resolution, window bounds and maximized state.

Inspect entities/components and supplying ancestors before editing. Inspection tokens define world-instance versus prefab-definition scope; refresh after edits. `serializedValue` is the stored text, `resolvedValue` includes defaults, `supplyingAncestor` is the file that set it, and `localOverride` means it is set in the current scope. Save with the operation matching that scope, then verify readback/persistence. A child prefab is a detached inherited resource; exporting an entity, saving an opened prefab definition and saving the world are distinct operations. Verify variants leave their base and unrelated instances intact. An unsupported local edit is not permission to change its ancestor.

For native UI operations, use returned window/control IDs and advertised actions. Refresh selections after actions or expiry. Multiplayer peer array entries use `add_item`. Preserve settings through an unsettled launch.

Keep the automatic background focus policy enabled. If an observed operation genuinely requires foreground interaction, explain the dependency, `disable` it with `workbench_policy(policy="focus")` only for that exception and `enable` it afterward, including after failure. A pending or failed operation alone is not a reason.

## Use your own Workbench

Several chats work at the same time. All of them share one MCP server, and each uses its own Workbench. Never start a second MCP server: the shared one keeps the editors apart by `processId`.

**Before the first Workbench step of a task**, call `workbench_status` and choose:

| What you see | Do this |
| --- | --- |
| An editor this chat opened | Keep using it. |
| No editor running | Once the task needs Workbench, open a named instance so others can run alongside it. |
| Only other editors: another instance, or one without an `instance` name | Leave them alone. When needed, open your own named instance. An unnamed editor is the user's unless they tell you to use it. |
| The addon you will edit is loaded in another editor, as its project or as a dependency (`workbench_project_context` lists both) | Do not open the same folder again; both editors would write the same files. For work that can be split, use [a separate copy](#two-editors-on-one-addon). Otherwise do the work that needs no editor, tell the user which editor has it, and ask whether to use that editor or wait. |

**Open yours**

1. `workbench_open_project(projectPath, instance="radio-actions", title="Radio Actions")`. Lead with the distinguishing task, usually two or three words. Use up to four words and 40 characters. Give parallel roles distinct labels like `Radio Authoring` and `Radio Test`. The instance name identifies the profile. If the name is taken and this chat did not open it, choose another. Reuse your own closed name to get its settings back.
2. Pass the returned `processId` to `log_read` and every Workbench call that accepts it. Selection and operation IDs already identify the instance.
3. `workbench_runtime_setup(action="wait", processId)` once. It returns when the editor is ready, its scripts fail to compile (with the errors) or a dialog needs an answer.
4. Check with `workbench_project_context(processId)` that your addon is loaded and `missingDependencies` is absent.

The instance has its own settings, profile, logs, NET API port and dedicated-server port, so reload, Play and server tests do not disturb the others. Never launch through Steam, which may not start a second copy.

Workbench shows the task alone and World Editor adds `· World`. If the job changes, use `workbench_title(processId, title)` on your own instance. Check the returned captions or `workbench_windows(processId, details=false)` once. Keep using the PID for routing. On older clients choose a readable hyphenated instance name. Give a **new disposable test addon** a short descriptive project title at creation. Never rename an existing addon, including GC projects, to label a window.

**While you work**

- Reload, Play, edit, terminate, capture and answer dialogs only in your own editor and the games it started. In `capture_windows`, those games have `game.workbenchProcessId` equal to your `processId`.
- `pak_prepare` changes the search scope for every chat. Use the prepared catalogue unless your addon is missing from it.
- If you lost the `processId`, for example after a long chat, find your instance name in `workbench_status`. If your editor crashed, open the same name again.
- Embedded Play with the Peer Tool is not separated between editors. Test several players with a dedicated server from your instance.

If `workbench_open_project` has no `instance` input, follow [MCP recovery](mcp-recovery.md).

### What to keep open

Default to one Workbench. Test in place when the result decides the next step. For independent work prefer [a test with a visible server console](#work-while-a-test-runs). Open a second Workbench for isolation or when useful overlap (at most the shorter of the test and independent work) clearly beats setup and resource contention. Keep the current setup for marginal gains.

Decide per instance after each batch, pass or fail.

- **Spare Workbench.** Keep it for a definite next use soon. If reuse is distant, uncertain or unnecessary, close the whole instance with `workbench_close(processId)` once its games are done. Skip separate window cleanup. `unsaved` leaves it open. Avoid relying on the default 60-minute idle timeout.
- **Workbench still needed.** Keep World Editor ready for active authoring and immediate reruns, including quick fixes. Close just the test World Editor when testing gives way to other work or a longer wait. Plain Reload and `test_server` need no world. For extended script work, close a clean main world if reload savings clearly outweigh closing and reopening it. Factor in memory pressure.

Only close a saved, clean world you opened. Keep its `resourceName`. Stop active embedded Play with `workbench_play(processId, action="stop")`. From `workbench_windows(processId)`, use the `windowId` of `Arma4WorkbenchApp.worldEditorMain` in `workbench_window_action(selectionId=windowId, action="close")`. Cancel unexpected save prompts. After `invoked`, verify once with `workbench_windows(processId, details=false)`. Reopen with `workbench_open_world(processId, resourceName)` when needed.

On older servers without `workbench_close`, retire a clean, game-free instance by closing `Arma4WorkbenchApp.ResourceManagerMain` the same way. Verify process exit.

**Local timing guide.** Mean MCP wall time in seconds, 2026-12-29. Minimal addon, `MpTest`, six other Workbenches running. Use recent project timings when available.

| Operation | Seconds | Runs |
| --- | ---: | ---: |
| Launch named Workbench through project check | 8.4 | 6 |
| Exit Workbench with clean world open | 3.8 | 3 |
| Open World Editor and load world | 3.9 | 6 |
| Close World Editor and verify | 2.8 | 3 |
| Start / stop Play | 3.8 / 3.1 | 3 each |
| Reload with world open / after closing | 6.2 / 5.2 | 3 each |

Closing and reopening broke even at about seven reloads here. Keep the world open near that point.

### Two editors on one addon

Two chats can work on one addon, for example models in one and scripts in the other, when each has its own copy on its own git branch. It pays off for longer work on different files. For a quick change, or when both need the same prefab, layout or world, take turns instead.

1. **Split by file.** Agree which chat owns which folders. Scripts and `.conf` text usually merge. Give each `.et`, `.layout`, `.ent`, `.xob`, texture and sound file one owner, because two edits of it rarely merge well.
2. **Make the copies** with the server repository's script: `scripts/new-addon-workspace.ps1 -Topic <topic> -Addon <addon folder>,<test project folder>`. It puts them in `Documents/My Games/ArmaReforgerWorkbench/workspaces/<topic>`, outside the addon folders. Git addons get their own branch `workspace/<topic>`; others are plain copies.
3. **Include every addon you edit or test with.** Test projects belong beside the addon they depend on; without a copy, the test project loads the original addon. If the script reports uncommitted changes, ask the user whether to commit them first. A copy without them may not even compile.
4. **Open the copied project** as your own instance. Neighbors in its `<topic>` folder win over originals with the same GUID.
5. **Verify before you edit**: in `workbench_project_context`, the `root` of every addon you copied must be in your `<topic>` folder. If not, stop.
6. **Bring it together.** Commit new resources with their `.meta` files, so their GUIDs stay the same. Do not merge `resourceDatabase.rdb`: on a conflict keep either version, because Workbench rebuilds it. Merge one branch at a time in the original folder, run `addon_check`, reload, and test the combined result once. Bring changes of plain copies back by hand. When the work is merged and the user agrees, use `git worktree remove`.

Search tools read the original folder, not the copy. Read your copy's own files directly, and pass its folder to `addon_check`.

## Inspect the open world visually

Use `workbench_camera` and `capture_screenshot` early and often for placement, clipping, terrain contact, sightlines, composition and before/after comparisons. Stay in the current World Editor perspective view. A visual check of loaded content needs no Play, world reopen, save or script reload. Use Play for runtime-only behavior. If Play is already in use, coordinate the switch to edit mode.

1. Read `workbench_camera(processId)` once. Keep the returned world, position and direction. Use an observed entity position or known world point as the target. Coordinates are [X,Y,Z] in metres, with Y up.
2. Supply `position` to move, `lookAt` to aim from the current eye, or both to frame a target. For a target [x,y,z], start at [x+12,y+6,z-12] looking at the target. Scale offsets to the subject. Move closer for detail, around to the other side for occlusion or down near ground level for contact. Keep a consistent aim point across views.
3. Check for `verified` and the expected world. If `view_mismatch`, inspect the returned pose and screenshot before adjusting. After uncertain dispatch, read the pose before deciding on another move. Pose confirmation alone cannot prove what rendered.
4. Take and inspect a `capture_screenshot(processId)` after each meaningful move. It shows only the game picture. If the tool has no `processId` input yet, select the World Editor window via `capture_windows` and pass its windowId. If the frame is black, stale or still streaming, allow rendering time and capture again without moving. Use `capture_sequence` for short frame comparisons. Change angle or distance to answer the actual visual question. Keep useful views as evidence.
5. For temporary inspection, restore the original `position` and `direction` together and verify readback in the same world. Leave the view in place when the user wants to see it there. Avoid overriding intervening user navigation.

For a straight-down shot, use the same X and Z for the eye and target. Very small horizontal offsets near vertical can retain the previous yaw and return `view_mismatch`. Use an exact overhead view or a clearly oblique angle.

The camera uses the managed profile adapter. For a missing or mismatched handler, check `workbench_runtime_setup(action="status")` and follow the installation workflow once if needed. Do not reinstall between shots.

## Import models, textures and sounds

For 3D assets, follow the [model workflow](model-workflow.md) through the required in-world review, even for a static model or material-only change. The Workbench model preview can confirm import only. Place the actual resource in a lit World Editor scene or a running game world. Check lighting, reflections and LODs there. Verify runtime-only effects and behaviour in Play or the game. Keep visual QA open until there is in-world evidence.

`workbench_import(processId, files)` registers new source files and imports changed ones again, without Play and without a script in the addon. Pass up to 32 files, textures before the materials and models that use them. Take the `resource` names it returns for prefabs, materials and sound configs; never invent a GUID. Commit the `.meta` files. To change import settings, edit the `.meta` of the result (`Phone.xob.meta`, `Phone_BCR.edds.meta`) and import the source again. After a failure read `log`, fix the source file and import again. An old server without this tool needs the update described in [MCP recovery](mcp-recovery.md).

## Compile and test

Build C#/Java tooling with its owning build system. For saved Enforce changes, choose [one check per coherent edit](script-checks.md). Use normal `workbench_reload_scripts(processId=pid)` directly in this chat's verified editor when testing there or checking the mounted context. No private check is required first. For earlier feedback without disturbing the editor, use private script checks. They work on private source copies. A preview covers a projected method, and a full check covers the selected script configuration.

**For final change verification, load the real project in your authoring Workbench** with the intended addons, confirm readiness and use MCP Reload. Read the compile errors in `diagnostics`. Read the log only when diagnostics are unavailable or need context. Reload stops embedded Play when necessary. Use `play=true` to start it again after a successful compile. Preserve authored work when resolving unsaved tabs and dialogs. Use the actual editor for authoring, resource and world checks, and Play for runtime tests even if script checks passed.

Play uses a saved, clean world and existing settings. After compilation passes, choose the tests the change needs; simple changes may need no live test. Batch related checks and note deferred coverage. Use live Play for runtime behavior/data and in-game UI, with the relevant authority and peers. A successful dispatch or running process is not a passing test. UI verification follows the [UI workflow](ui-workflow.md). Report blocked verification explicitly.

### Choose the test world

Use the base game's `{96A8AF57260A7392}worlds/MP/MpTest/MpTest.ent` unless the test needs something it lacks. It is small and has a game mode, factions, loadouts and spawn points. Measured on 2026-12-28, one reload, Play and stop took 7 seconds there and 24 on Everon, with 1.4 GB instead of 2.3 GB of editor memory.

- To place your own entities, make a small world in the test addon whose `.ent` holds only `SubScene { Parent "{96A8AF57260A7392}worlds/MP/MpTest/MpTest.ent" }`, and put the entities in `<World>_Layers/default.layer`.
- When the test needs its own game mode, use `MpTest_Empty` as described below. `MpTest` already has a game mode, and a world should have only one. `MpTest_Basic` has none either.
- `MpTest` has no AI world and no large terrain. Use Everon, Arland or the mission's own world for AI navigation, long distances, terrain or radio range, map and location data, streaming, performance, or when that world is what is being tested. Say why and return to `MpTest` when the next test permits.

**Your own game mode.** Use `SubScene { Parent "{049B18BF1CE2A44C}worlds/MP/MpTest/MpTest_Empty.ent" }` and put these in the layer:

| Entity | Base game prefab |
| --- | --- |
| Game mode | Your own prefab, see below |
| Factions | `{589540B35EBA8CDC}Prefabs/MP/Managers/Factions/FactionManager_USxUSSR.et` |
| Loadouts | `{97EF4C1A41F63DDB}Prefabs/MP/Managers/Loadouts/LoadoutManager_USxUSSR.et` |
| Time and weather | `{A3BAF78F6F03315B}Prefabs/World/Game/TimeAndWeatherManager.et` |
| Spawn point, one for each faction in use | `{5A2220DD0C16958B}Prefabs/MP/Spawning/SpawnPoint_US.et`, placed on the ground |

- Make the game mode a prefab in the addon that starts with your class, `MyGameMode : "{1B76F75A3175E85C}Prefabs/MP/Modes/Plain/GameMode_Plain.et" {`, and place that prefab. Naming your class only on the placed entity has no effect: the world loads the prefab's class, without an error.
- `GameMode_Plain` spawns players by itself. With only a game mode and no managers, every join repeats script errors and nobody spawns.
- Check in the log that the game mode entity has your class and that a player controls a character. This setup was tested on 2026-12-28 with a dedicated server and one client.
- Add other managers only when the feature needs them. The base game lists the usual ones per mode in `Configs/Workbench/GameModeSetup`.

### Work while a test runs

`test_server(action="start", projectPath)` runs the saved addon in a dedicated server with its own visible, closable console. It compiles scripts once at start, so you can go on editing and reloading the same addon in your Workbench while it runs. It is also the fastest compile check: about 1.5 seconds without an editor.

Measured on 2026-12-28 with 60-second tests: eight script changes with one test took 136 seconds one after another and 77 with `test_server`. Eight changes that were all tested took 144 seconds overlapped, with the coding done after 84; one after another that is about 9 minutes. A server uses about 0.7 GB, another Workbench 1.4 GB or more.

1. **Make the test run itself.** In the test addon, start it only when `System.IsCLIParam("MYTEST")` is true. Print what you will want to know as `MYTEST <name>=<value>` lines while it runs, then one last line: `MYTEST PASS` or `MYTEST FAIL <reason>`. That line ends the test and stops the server. Give every wait inside the test its own time limit, so a stuck test fails with a reason.
2. **Start it** with `test="MYTEST"` and `workbenchProcessId=<your editor>`. Fix `scriptErrors` from the start before going on.
3. **Let it wake you.** If your client continues when a background command ends, run the returned `wake` command in the background. It ends with the test and prints the report. Do not add other watchers, and do not spend a subagent on waiting.
4. **Keep working.** Start the next change at once. Without the wake command the report still arrives: it is attached as `finishedTests` to your next call with your editor's `processId`.
5. **Act on each report when it arrives.** If `no_result` says the MCP server may have been restarted, start the test again. On `fail`, another `no_result` or new `scriptErrors`, finish the current edit, then fix that before starting more tests. Results of later changes that contain the same fault do not count.
6. **When nothing is left to do**, call `test_server(action="wait", processIds=[...])` once per outstanding result instead of asking for status. Never report work as done with a test outstanding.

**One test per change.** Each server keeps the version it started with, so do not wait for test 1 before making change 2. Reload, check quickly, start that change's test, and go on. The tool refuses a start when memory is short. Do not wait then: make the next change, and let the next test cover both. Print a version or feature word in the result line, so each report names what it tested. Combine changes in one test when they are small or belong together, and shorten a test when a few seconds prove the same.

| Situation | Do this |
| --- | --- |
| The result decides what to build next | Test in place. |
| Independent work can overlap the test | Use `test_server` when it covers the check. Run independent checks together if memory allows. |
| Functional checks or rough comparisons | Parallel runs are fine. Keep conditions comparable. |
| Reliable performance numbers or exact timing | Run in isolation. Avoid concurrent reloads and tests. For profiling, use the [DIAG Script Profiler workflow](performance.md). |
| The next work changes prefabs, layouts or worlds the test uses | Wait, or test [a separate copy](#two-editors-on-one-addon). Resources load when first used, unlike scripts. |
| The test needs a screen, input, sound, a local player or editor tools | Use Play. If [parallel work pays off](#what-to-keep-open), test a separate copy in a second instance while editing and reloading the main one. |

A pass applies to the version the server started with. If you changed the tested code meanwhile, run the test again on the final version.

### Stay out of the user's way

The user works or plays on the same PC. Keep each test window visible and closable without stealing focus or capturing the mouse on startup. Never launch hidden or headless Reforger processes.

- Use `test_server` with its visible console when an editor is unnecessary. Start a client only when the test needs a player or a picture, and close it when the test ends.
- `workbench_open_project(instance=...)` opens Workbench behind the user's windows, without its splash screen. `workbench_multiplayer` keeps server consoles visible and opens clients in inactive, closable windows. If neither fits, for example for a benchmark with its own command line, start the game with `scripts/start-game.ps1 server|client -Profile <folder> -GameArguments ...` from the server repository. Never start a server or client executable directly: without `-nothrow`, a script that fails on every frame opens a dialog on every frame. Never pass `-nothrow` to Workbench: it then starts no servers or clients. Without `-forceupdate` an inactive client stands still.
- Never bring a client or Workbench to the front, click in it or send it keys. `capture_screenshot` works on covered windows, and runtime calls need no focus.
- Launches with `-nothrow` open no dialog for a missing addon either. `scriptErrors` then has `Addon '...' not found`: fix the addon folders or dependencies first, because the game goes on without that addon.
- Script errors go to the log and the game continues. The MCP server turns error dialogs off in every server and client, and answers the first exception of a Workbench Play with `Ignore All`. If you see one yourself, press `Ignore All`, never `Ignore`. So no dialog does not mean no error: always read `scriptErrors` or the log.
- Clients and named Workbenches leave the mouse free during automated startup. The user can click into a play view to take control. For a separate diagnostic client, selection ends startup protection for the rest of that process. Let the game handle menus, pause and resume. Keep all main windows visible and accessible.
- This works only on the diagnostic client. Never hook, patch or open the normal game (`ArmaReforgerSteam.exe`): anti-cheat protects it.

`Dedicated server is not correctly configured to connect to the BI backend` comes from the base game on every local dedicated server when a script asks for a player's identity. Ignore it there. The identity is then empty, so code that stores data by player identity needs a fallback for local tests.

If a client is refused because the script protocol or source code checksum does not match, compare the launch parameters. On a local test server, passing `-scrDefine ENABLE_DIAG` to both the server and the client fixed it.

### Logs

Read a log with `log_read(processId)`. Use `log_sessions(source)` only for older sessions.

- `latest` (default) covers the newest compilation cycle and everything after it. `tail` reads only the last lines and can miss compile errors.
- Start with `severity="error"`, then broaden for context.
- For new events in the same session, omit `revision` and set `startLine` after the last line you read. After Reload, use the new `latest` cycle. Do not reread a full cycle to check for new output.
- When paging, keep session, revision and filters fixed.
- Completion markers alone do not prove success. Suppressing resource-leak assertions does not fix leaks.

## Runtime calls

Prefer `workbench_runtime_call`; it resolves, compile-checks and invokes once. Put a sequence, such as set up, act and read back, in one request with `calls` (up to 16). `waitMs` pauses after a step, and `until` repeats a getter until its result matches, so a test with delays needs no script of your own. It stops at the first call that fails and says which one. Verify relevant state/logs, including delayed effects.

Runtime calls support embedded Play through the profile-installed development adapter and local NET API. They do not emulate player input or control standalone servers and clients. Use `workbench_runtime_setup` when setup needs inspection or repair. Installation requires stopped Play and saved script tabs. Keep the adapter outside gameplay addons.

For multiplayer, use `workbench_multiplayer` and its settings. Then check in `workbench_status` that your clients show `serverLink: confirmed` with your server's `serverProcessId`. That proves the connection, not player readiness or gameplay; verify those on the relevant peers.

## Wait for events, do not poll

Every action already returns its final state, so do not confirm it with a status call. Never write a loop that sleeps and asks again, including inside a script or helper function. One waiting call replaces it.

| You want to know | Do this |
| --- | --- |
| Did the reload, Play, world or edit work? | Read the action's own result. Reload lists compile errors. Play lists script errors from startup. |
| What did my runtime call print or break? | Read `log` in its result. |
| When does a delayed effect, a mission start or a player join happen? | `log_wait(processId, query, startLine=<nextLine of the action>)`. If nothing prints it, add a temporary `Print` with a unique word. |
| Is the new editor ready? | `workbench_runtime_setup(action="wait")` |
| Is a `pending` action finished? | Call its `poll` tool once. It holds the request until something changes. |
| What did `test_server` report? | [Collect the result](#work-while-a-test-runs) on your next call or wait for it. |

A status call is right in four cases: at the start of a task with unknown state, after someone else may have changed the editor, after an uncertain or failed result, and before a step that would be harmful in the wrong state.

`log_wait` also ends on a script error, on exit and on timeout. Read `state` before assuming success. If a known error repeats, pass `stopOnScriptError=false`. After `timeout`, continue with the returned `nextLine`, but first ask why the event is late.

**Background watch.** For a wait longer than a minute, or to be told about every match, run this as a background command or monitor if your client can wake you when one reports. It prints one line per match and per script error, and always reports when the process ends. `--once` ends it at the first event.

`<ReforgerMcp.exe> --config <configuration.json> --watch-log <processId> --match "<regex>" [--start-line <n>] [--once]`

Take both paths from the running server process. Clients without background commands use `log_wait`.

## Pending or uncertain outcomes

Operations wait on the server and normally return their final result in the first response. If one returns `pending`, resolve any window in `dialogInspection`, then call the returned `poll` tool with its exact arguments. `unchanged=true` refers to the result you already hold. Stop at `operationCompleted=true`; `details=true` retrieves the original diagnostics without a rerun. A blocked dispatch is not completion.

Never replay a mutation to poll, recover diagnostics or bypass an uncertain outcome. Inspect state/logs first and stop dependent work if the outcome remains unknown. Expired history does not authorize replay.

The user authorizes task-required Workbench actions and prompts, including script authorization and access prompts. This is limited to Workbench, not external services. Script permissions are accepted automatically; accept a dialog that predates this with Yes to All once, and interpret every other dialog by its actual purpose.
