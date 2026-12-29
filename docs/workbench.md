# Direct Workbench launch

The same C# MCP server exposes launch, title and status tools for all compatible clients. No scripted bridge, UI automation, native injection, Java or Ghidra is required for caption changes. Separate [script commands](workbench-scripts.md) and [world opening](workbench-worlds.md) share one version-checked in-process dispatcher, with the same configured executable. These launch tools use accessibility only for read-only status and readiness checks. Separate [control/dialog tools](workbench-windows.md) inspect and invoke native controls.

In your `configuration.json`, set `workbench.executable` to the installed Workbench executable and `workbench.addonDirectories` to the directories containing its dependencies. Include the **game installation's** `addons` directory, plus any mod dependency roots. Paths resolve relative to the configuration file, with the same environment/`${Documents}` expansion as other settings. Commas in directory paths are rejected because Workbench treats them as separators. The directories must exist.

Workbench launch is independent of `targets.workbench`, which configures native analysis only. Neither setting substitutes for the other. `--check-config` checks the launch paths without starting Workbench. No installation paths are discovered or guessed.

## Calls

Clients that should share one server but work in different projects use
[several editors at once](#several-editors-at-once). To restrict a whole server to one editor, pin it
by setting both `workbench.processId` and `workbench.processStartedUtc` (its exact
UTC process start timestamp in ISO 8601 form). Restart the MCP connection after
changing configuration. The selector validates the executable and start time,
so an exited or reused PID fails instead of selecting another editor. A pinned
server cannot launch named instances. Launch/status still inventory all instances.

1. Call `workbench_status`.
2. If stopped, call `workbench_open_project` with `{"projectPath":"D:/Mods/MyAddon/addon.gproj"}`.
3. Inspect `workbench_status` and the editor before continuing.

The project path must be absolute and name an existing `.gproj` file. The server passes arguments directly using .NET `ProcessStartInfo.ArgumentList`, with no shell:

```text
ArmaReforgerWorkbenchSteamDiag.exe -gproj "<project.gproj>" -addonsDir "<dependency root>,<another root>"
```

The result `started` confirms only process creation. Dependency resolution and script initialization can still fail or display a dialog. The tool does not parse or validate project contents, compile mods, wait for readiness, or claim the project loaded.

`workbench_status` returns separate `workbench` and `pak` objects. By default `workbench` contains state, observed instances with their `logSource` and the `games` (servers and clients) they started, missing inputs and unverified project readiness; `pak` contains freshness, revision, source labels, project binding and searchable/excluded counts. `details=true` adds launch configuration/history and full catalogue coverage, including an explicit unavailable reason when unprepared or stale. This replaces the separate catalogue status tool; callers read process fields under `workbench` and catalogue fields under `pak`. It does not prepare the catalogue. These are sequential observations, not an atomic editor/catalogue snapshot.

`workbench` reports `not_configured`, `unavailable` (missing launch inputs and no observed instance), `stopped`, or `running`. Each instance includes its PID, window title (and the executable path with `details=true`) and Windows responsiveness observation when readable. Missing configuration inputs remain visible even when an instance is running. A responsive error dialog is still a running process. `projectReadiness` is always `unverified`; titles do not prove the active project. `lastLaunch` identifies this server session's requested project and process exit code, if exited, **not** the currently open project. It is lost on server restart; existing processes are still detected.

Any observed process with the configured executable name or an `ArmaReforgerWorkbench` prefix blocks a launch without `instance`, including other installations and unreadable instances. The launch tools never switch projects, close editors, kill an editor on disconnect, or automatically retry. A named Windows-session mutex serializes the check/start operation across cooperating MCP server processes. It cannot prevent someone independently launching Workbench at precisely the same time, and it does not inspect other Windows sessions reliably.

After an uncertain response, inspect status and the editor before another explicit request. A cancelled call before process creation does not launch; cancellation after creation does not kill Workbench. The server itself never kills the editor. **A client that forcefully terminates the entire server process tree can also terminate Workbench launched by that server.** This includes disposal of the C# SDK stdio test client in the current SDK version. Normal stdin-EOF shutdown and client-request cancellation are distinct from forced process-tree termination.

## Several editors at once

Each chat or agent can have its own Workbench with its own project, addons and NET API port:

```json
{"projectPath":"D:/Mods/MyAddon/addon.gproj","instance":"radio-actions","title":"Radio Actions"}
```

`workbench_open_project` with `instance` starts the configured executable directly, beside any editors already running, including one opened through Steam. Launching through Steam is not supported for this, because Steam may not start a second copy. The result contains the new `processId`, `runtimePort` and `logSource`. Pass that `processId` to every later call. Then call `workbench_runtime_setup(action="wait", processId)` once; the adapter is installed before startup, so no reload is needed.

The optional `title` sets the caption for a named editor. Use one to four words, up to 40 characters. Without it the first four words of the instance name are used. The taskbar shows `Radio Actions` and `Radio Actions · World`. A trailing unsaved marker stays visible. Use `workbench_title(processId, title)` to change the pair while running. Check `state` and the observed `captions`. `no_visible_editor` means the label is saved for when a window appears. `unverified` means at least one caption could not be confirmed.

The server remembers the label for that launch across server restarts. The next launch can choose another. Windows supplies the display caption independently of the addon and world files. The server tags each window with its role before changing its caption, so capture and close can still distinguish them. Unnamed editors keep their original titles.

Each name owns `<dataDirectory>/workbench-instances/instance-<name>/`:

- `settings.ini`: Workbench preferences. The first launch imports your current preferences from the registry, except window history, recent files and the last session. The editor then reads and writes this file (`-forcesettings`) and never the registry, so it cannot change the main editor's preferences or port.
- `profile/` and `logs/`: the separate engine profile and logs. Read the logs with `log_read(processId)`, or later with `log_read(source: "instance-<name>")`.
- `instance.json`: the launch record. A restarted server recognizes editors that are still running.

Reusing the name of a closed instance restores its preferences and profile. A name that is still running, or a project already open in another named instance, is refused.

### Closing unused editors

`workbench_close(processId)` closes a named editor as its own X button does, then ends the servers and clients it started. Workbench decides whether something is unsaved. In that case the save dialog is cancelled and the result is `unsaved`; `action="discard"` drops the changes. `action="keep", hours=1-24` keeps an unused editor open.

The server also closes a named editor that nothing has used for `idleCloseMinutes`. Use means: a call that names the editor, also while it is still running; a changed file in the project, in copies beside it, or in an addon it depends on; the user working in its window; or new log lines, for up to three hours after the last other use. An editor with unsaved work or an open dialog stays open, and `workbench_status` shows `idleMinutes` and the reason as `keptOpen`. The next call for a closed editor explains what happened. An editor without an instance name is never closed. After a server restart the time starts again, and an earlier `keep` no longer applies.

Optional settings under `workbench`:

- `idleCloseMinutes` (default 60, valid 10–1440, 0 turns it off): see above.
- `instancePortStart` (default 5790, valid 3500–8901): the first of 100 ports to try. Occupied ports and `runtimePort` are skipped.
- `gamePortStart` (default 2101, valid 1024–65436): the first of 100 UDP ports to try for the instance's dedicated server.
- `sharedProfileDirectory`: your normal profile, usually `${Documents}/My Games/ArmaReforgerWorkbench/profile`. Its `scripts` are copied into the instance at every launch. Set this if Workbench plugins or tools are installed there.

Operations, dialogs, focus handling and pending work are separate for each editor. Calls that omit an optional `processId` are refused while several editors run, and the error lists the candidates. Returned operation, window and control IDs already identify their editor.

Limits:

- Each editor needs roughly 1 GB of memory when idle and more with a large world. All of them share the CPU, GPU and Steam account.
- Editors on the same addon overwrite each other's files. This is refused between named instances but not detected for an editor opened by hand. Use a separate copy, such as a git worktree, for each editor. A project outside `addonDirectories` is treated as a copy: the folder that contains it is searched first, so copies beside it replace originals with the same GUID.
- The [PAK catalogue](pak-modding.md) is shared. `pak_prepare` from one chat changes the search scope for all of them.
- Dedicated servers of named instances get [separate ports and client profiles](workbench-multiplayer.md#several-editors-servers-and-clients). Embedded Play with the Peer Tool is not separated. A server and one client on a tiny world took about 1 GB.
- The script language server is disabled in named instances because its port is shared.

Verified on 2026-12-28 with Workbench 1.9.0.42: two named instances with different addons beside a Steam-launched editor, concurrent launch, reload (one failing to compile), world opening, Play and runtime inspection, a server restart, reuse of a closed name, and unchanged registry settings.

## Research and scope

Workbench launch uses `-gproj` to select the project and `-addonsDir` for additional dependency search roots. Verify dependencies against the selected installation and observed project context.

Research on 2026-10-20 used official search results and the saved browser capture of Startup Parameters, revision **379133**, captured **2026-10-20 10:56 EDT**. Direct page retrieval returned HTTP 403. The capture is historical evidence, not live editor state.

Other documented options include `-wbModule=<module> -run` for opening editors, `-logsDir` for the log location and `-wbSilent` for initialization followed by exit. They are outside the launch interface: opening a project needs only `-gproj` and dependency roots, plus `-forcesettings` and `-profile` for named instances. Arbitrary arguments, project creation, memory hooks and project-readiness detection remain outside its scope.
