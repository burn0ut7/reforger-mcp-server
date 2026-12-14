# Workbench operations

Use the connected Reforger MCP contracts for current inputs and supported states. Reuse the established process/project identity; refresh observations when a decision depends on live state. Status calls are not a routine preamble. Use semantic operations; report unsupported capabilities rather than substituting another backend.

## Session and authoring

Keep the current Workbench project, World Editor and test addons open. Preserve settings and unrelated unsaved work. When opening an existing `.gproj`, inspect `workbench_status` first; opening is not project creation. Obtain process identity through `workbench_script_status` when unknown. Process existence or a title alone does not establish readiness.

Inspect entities/components and supplying ancestors before editing. Inspection tokens define world-instance versus prefab-definition scope; refresh after edits. Save with the operation matching that scope, then verify readback/persistence. A child prefab is a detached inherited resource; exporting an entity, saving an opened prefab definition and saving the world are distinct operations. Verify variants leave their base and unrelated instances intact. An unsupported local edit is not permission to change its ancestor.

For native UI operations, use returned window/control IDs and advertised actions. Refresh selections after actions or expiry. Multiplayer peer array entries use `add_item`. Preserve settings through an unsettled launch. Keep the existing monitor, resolution, window bounds and maximized state during Play, Reload and capture. Preserve that presentation when reopening an editor.

Keep the automatic background focus policy enabled during AI work. If an observed
operation genuinely requires foreground interaction, inspect `workbench_focus_policy`
status, explain the concrete dependency, and use `disable` only for that exception.
Restore `enable` afterward, including after failure. Disabling does not itself focus
Workbench. Do not disable suppression merely because an operation is pending or
failed; inspect its outcome and dialogs first. The policy covers the supported Qt
platform, not pre-attachment startup or separate game clients.

## Inspect the open world visually

Use `workbench_camera` and `capture_screenshot` early and often for placement, clipping, terrain contact, sightlines, composition and before/after comparisons. Stay in the current World Editor perspective view. A visual check of loaded content needs no Play, world reopen, save or script reload. Use Play for runtime-only behavior. If Play is already in use, coordinate the switch to edit mode.

1. Read `workbench_camera(processId)` once. Keep the returned world, position and direction. Use an observed entity position or known world point as the target. Coordinates are [X,Y,Z] in metres, with Y up.
2. Supply `position` to move, `lookAt` to aim from the current eye, or both to frame a target. For a target [x,y,z], start at [x+12,y+6,z-12] looking at the target. Scale offsets to the subject. Move closer for detail, around to the other side for occlusion or down near ground level for contact. Keep a consistent aim point across views.
3. Check for `verified` and the expected world. If `view_mismatch`, inspect the returned pose and screenshot before adjusting. After uncertain dispatch, read the pose before deciding on another move. Pose confirmation alone cannot prove what rendered.
4. Select the matching visible World Editor window via `capture_windows` and reuse its windowId while valid. Take and inspect a `capture_screenshot` after each meaningful move. If the frame is black, stale or still streaming, allow rendering time and capture again without moving. Use `capture_sequence` for short frame comparisons. Change angle or distance to answer the actual visual question. Keep useful views as evidence.
5. For temporary inspection, restore the original `position` and `direction` together and verify readback in the same world. Leave the view in place when the user wants to see it there. Avoid overriding intervening user navigation.

For a straight-down shot, use the same X and Z for the eye and target. Very small horizontal offsets near vertical can retain the previous yaw and return `view_mismatch`. Use an exact overhead view or a clearly oblique angle.

The camera uses the managed profile adapter. For a missing or mismatched handler, check `workbench_runtime_setup(action="status")` and follow the installation workflow once if needed. Do not reinstall between shots.

## Compile and test

Build C#/Java tooling with its owning build system. For saved Enforce scripts, use one MCP Reload and inspect its fresh compilation diagnostics. Reload stops embedded Play when necessary; no separate Stop or editor close/reopen is needed. Resolve unsaved tabs/dialogs without discarding authored work. Prefer Reload for normal iteration; use the recovery guidance below when MCP or Workbench is not working.

Reload resets runtime state; start Play when the next test needs it. Play uses a saved, clean world and existing settings. Choose tests for the change after compilation passes; simple changes may need no live test. Batch related checks, noting deferred coverage for the relevant slice. Use MCP live play when verifying runtime behavior/data or in-game UI; include relevant authority and peers. A successful dispatch or running process is not a passing test. UI verification follows the [UI workflow](ui-workflow.md). Report blocked verification explicitly.

Reuse inspected logs. Request fresh `log_read` output after compilation, during gameplay tests or for a new diagnostic event; reuse returned diagnostics when sufficient. Use `log_sessions` when session identity is unknown; correlate evidence with the operation. Start compiler diagnosis with errors, then broaden for context. Keep session/revision/filters fixed when paging; omit revision for a new observation. `latest` is the default and includes the latest compilation cycle and subsequent runtime output; `tail` reads only the last lines and can miss earlier compilation errors. For a new event in the same log session, omit revision and use `startLine` after the last inspected line; after Reload, use the new `latest` cycle. Do not reread a full cycle just to check for new output; completion markers alone do not prove success. Resource-leak assertion suppression leaves logging active and does not fix leaks; preserve evidence if encountered.

## Runtime calls

Prefer `workbench_runtime_call` for immediate execution; it resolves, compile-checks and invokes once. Separate prepare/invoke serves deliberate validation-only or two-step work. Poll the original operation and verify relevant state/logs, including delayed effects. Use `workbench_operation(operationId, details=true)` for original diagnostics without rerunning; history is bounded and is not fresh observation.

Runtime inspection/calls support embedded Play through the profile-installed development adapter and local NET API. Use `workbench_runtime_setup` when setup needs inspection or repair; readiness requires the matching profile/build handshake and PID-owned listener, not just an enabled flag. Installation requires stopped Play and saved script tabs. Keep the adapter outside gameplay addons. This interface does not emulate player input or control standalone script VMs.

For multiplayer, inspect dedicated/peer settings and use the corresponding operations. Verify connection, player readiness and gameplay on the relevant peers.

## MCP recovery

Treat a broken or unavailable Reforger MCP connection as a task blocker to repair, not a reason to skip required testing or deliver an unverified change as finished. Inspect the configured transport, owning server process and logs, then the Workbench/adapter state as reachable. Use local development and process tools to restore MCP when MCP itself cannot perform the recovery; resume game/editor interaction through MCP afterward.

Take the necessary recovery actions without another permission request: start or restart the configured server, repair task-relevant configuration or owning implementation, reinstall or repair the development adapter, and restart Workbench when needed. Prefer the least disruptive effective repair. Preserve the existing transport and data owner; do not start a duplicate server, remove a live store lock or substitute another backend. A refused connection alone does not establish that Workbench needs restarting.

Before restarting Workbench, preserve authored work, current project/world, loaded test addons and settings; explain the lifecycle change, then restore that working context. Do not force termination if unsaved work cannot be preserved. Stop and report the concrete blocker only when recovery requires unavailable credentials/permissions, risks losing authored work, or remains blocked after diagnosis and reasonable repairs; state the attempted repairs and the remaining requirement.

After recovery, refresh process identities and expired tokens, confirm a successful MCP call and relevant adapter readiness, then resume the original task's compilation and live verification. Inspect uncertain mutations before replaying them. A restarted process or successful dispatch alone is not verification.

After a tool-contract upgrade, refresh the client's MCP discovery and check that its exposed inputs match the server's `tools/list`. A server restart alone may leave an open chat using an old schema. Verify `knownRevision` is exposed before claiming unchanged-poll savings; if the client cannot refresh during the chat, report that limitation rather than adding a compatibility tool or repeatedly restarting the server.

## Pending or uncertain outcomes

Follow returned `poll` instructions: semantic operations use `workbench_operation`; UI actions use `workbench_window_action_status`. Keep the same connection and use returned poll arguments, including `knownRevision`, to omit unchanged observations. `unchanged=true` refers to the result you already hold; it does not prove progress or success. Stop polling at `operationCompleted=true`; use `details=true` to retrieve original diagnostics without replay. Inspect returned `dialogInspection` or `blockerInspection`; blocked dispatch is not completion. Resolve observed prompts, then poll the original operation. Refresh expired selections; unchanged polls may retain IDs. Read correlated logs when results lack enough detail.

Never replay a mutation merely to poll, recover diagnostics or bypass an uncertain outcome. Inspect state/logs first; stop dependent work if the outcome remains unknown. Expired history does not authorize replay.

Gray authorizes task-required Workbench actions and prompts, including script authorization, access prompts and necessary project/restart changes, without another permission request. Prefer Reload, explain consequential lifecycle changes and preserve authored work. This authorization is limited to Workbench, not external services.

Workbench script permissions use the automatic Yes to All policy (`-scriptAuthorizeAll`
on MCP launches and the same native owner on attachment/dispatch). Do not spend
calls deciding each protected script/method. A Script Authorization Required dialog
that predates activation can be accepted with Yes to All once; other dialogs still
require interpreting their actual purpose. Use `workbench_script_authorization`
status only when diagnosis needs fresh permission readback, not as a routine preamble.
