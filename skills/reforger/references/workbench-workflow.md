# Workbench operations

Use the connected Reforger MCP contracts for current inputs and supported states. Reuse the established process/project identity; refresh observations when a decision depends on live state. Status calls are not a routine preamble. Use semantic operations; report unsupported capabilities rather than substituting another backend.

## Session and authoring

Before opening Workbench, identify the required project, mods and dependencies. Compare them with the active session. Load the required set together and verify the mounted content before testing. Gray authorizes opening, closing and relaunching Workbench as needed without another permission request. Prefer in-place Reload. When changing mods requires a relaunch or recovery cannot succeed in place, preserve authored work and settings, close normally, reopen the intended world and verify MCP readiness.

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

## Scripted motion and video

Prefer a screenshot for static questions. Use `capture_video` only when motion, timing or a full playback review is needed. Select the intended window through `capture_windows`. Supply durationMs for ordinary real-time video of any configured editor or game window. Inspect the returned MP4 and held-frame count. Keep its review.html and frames.json alongside it.

For existing CinematicEntity scenes use `workbench_animation` with scene in embedded Play. Playing may run authored actions. For custom object events, create a clip with exact named targets or local .xob meshes, ordered keys and named cues. Check the export, then seek with clip and origin to establish a session. Inspect the actual poses. For full motion use `capture_video` with processId and animationSession. Review the MP4, frame map and key/cue timing. For isolated questions seek and inspect a screenshot. Correct only the offending keys, create a new revision and compare. Replay in real time to verify cues, then stop the session to release props. Silent video renders skip cue delivery. Keep mission triggers, physics and multiplayer authority in the owning addon.

### Record simulated motion

For a driven vehicle or a physics drop use `workbench_animation_record`. For human recording press F7 in gameplay or Game Master in embedded Play, then use the clickable Motion recorder. It stays hidden over other menus. Install the native F7 action with an additive `GlobalContext` reference (`ActionRefs +{ ... }`), preserve existing mappings and restart Workbench. Avoid a separate high-priority context that can block movement. Verify Lobby clicks and on-foot movement and look before and after closing F7. Check `available`, `bar`, `presses`, `forward` and `look` via studio status. Keep one MotionRecorder in the world with Auto Record off. Choose My vehicle, aim at an existing prop or vehicle, or create a temporary drop above the crosshair. For reusable drops edit Prop drops on MotionRecorder in Workbench. Use a .xob or .et root model. In Play choose Copy prop to sample a model and then drop it elsewhere. Use studio command sources to discover current source IDs. Use Until stopped (MCP durationMs=0) for manual capture. The original vehicle remains selected through seat changes or player loss. Driver protection requires authority. Check driverProtected during capture. Stop and save selects the new take. Long manual sessions roll into separate files at about ten minutes. RST4 captures native vehicle impact events for spatial replay. Check impacts in the recorder status, impactFrames on import and impactSounds/impactFailures on Studio playback. Test near the path with playback collisions disabled. Older vehicle takes and unreported hard stops use estimated impacts. Play, scrub, set in/out and Save cut in the menu. A cut is a separate file. Use action=takes for recent profile recordings, action=studio with command=status for selection and preview, and import with its selected $profile: path or file=latest. Do not assume the newest file belongs to the user if you ran tests. Preserve manual player movement. Export its Game component once into a test addon, attach it to a named GenericEntity such as MotionRecorder and enter embedded Play. Start with the exact entity name for AI or manual driving, or @vehicle to wait for the local occupied vehicle. Leave movement to the driver. Auto Record on the component also works without a live connection. Use drop only in a clear test area. Check mesh contact with terrain. Scenery may need an explicit box or sphere proxy.

Confirm status is saved before leaving Play. Import the absolute profile take path with a clip name, inspect sample gaps and reduction error, then use animation.clip and origin for normal preview. Retain the raw take for trimming. Compare impact, rotation, end pose and collision. For wheeled vehicles and helicopters use the actual .et prefab. RST2 and RST3 import it automatically. For drivers and passengers, use RST3 with the current recorder. Have riders seated before motion. Verify crew on import, then check native occupants after entry, on seek, at the end and after cleanup. A seat is its compartment name plus its zero-based index among duplicates. Preserve crew on edits and trims. For older clips only add known or explicitly inferred character prefabs and label assumptions. Character prefabs omit per-player appearance changes. For older RST1 takes confirm the original vehicle and supply vehicle on import. Use engine auto, on or off. Legacy inputs are estimated. Test already-running and cold starts separately. Inspect live engineOn, rpm and wheels. Native car revs settle from idle on a live start. For a helicopter check spinningRotors and secondRotorRpm as well as main rpm during real-time flight. Use a midair trim to verify fast airborne startup. Pausing, seeking and finishing stop the engine. Confirm sound, contact effects and smoothness separately. Avoid polling during motion checks. Use collision off for a visual review. Remove the authoring recorder from the release world.

### Reusable timeline clips

For reusable object animations, install the exported `player` and `definition` scripts once in the owning addon's Scripts/Game. Keep one version of each across all active addons. Add each exported `config` and `configMeta` under Configs/Timelines and select the returned `resource` on the mission's playback component. A new clip needs only that data pair. Preserve GUIDs and paths. After adding assets verify the saved addon resourceDatabase.rdb contains each new prefab and clip before starting fresh clients. If the editor resolves a new resource but clients report an invalid prefab GUID, save authored work and reopen Workbench with the same project and addons. Recheck the index and client logs. Server playback alone cannot verify presentation.

For multiplayer object timelines, preserve the server revision and start timestamp on a relevant anchor. Revision zero stays idle. For positive elapsed time, subtract the authored delay, seek silently, and resume only while time remains. Never replay missed cues on join. Verify the initial pose and cue counters with a fresh client after settlement. Test joining mid-clip and before activation separately. Match the final character and vehicle collision layers, and distinguish cue delivery from an audible sound.

### Collision modes

Use `collision` at clip level or override it on each spawned mesh track. New meshes default to `"both"`. Choose `"moving"` for collision only before the final frame, `"settled"` for static collision only at the end, or `"off"` for visuals only. Named world entities stay visual. Legacy track solidAtEnd true selects settled and false selects off. Replace that field to opt into a new mode. Previously saved clip IDs retain their original behavior.

A moving track reuses a movable body in SimulationState.COLLISION and drives its pose from keys. The final pose (including a silent end seek) swaps it for a static body or removes it. Inspect `solid` and `body` in preview poses. Seeking changes collision even when effects are muted. Use off for a purely visual review. Check embedded mesh geometry, trace character and vehicle layers during motion and after settlement, and leave room for the full path. This does not model momentum, impact damage or automatic AI rerouting. On a dedicated server run the same timed motion when any track has moving collision. If only settled collision is needed, bind and seek once at the deadline. Reconstruct late joins from the replicated start timestamp.

Keep audio tails short by setting each cue's lifetimeMs to clip duration plus desired tail minus cue time.

### Particle and sound cues

For varied ambience in `workbench_animation` create, supply `spec.patterns` entries with name, seed, startMs, count, minGapMs, maxGapMs and choices. Each choice is an ordinary fx object including p. The compiler bakes a single ordered cue list shared by preview and all peers. Keep the original recipe for revisions. Use tracks=[] for effects only. Add a plain final cue to define duration. Verify particle placement, audio lifetime and peak overlap. The total limit is 64 cues per clip. No client-side randomization or gameplay changes.

Add optional `fx` to a named cue. Use a GUID-qualified base-game `.ptc` for particles, a base-game `.acp` with its exact `event` for spatial audio, or both. Prefer stock sounds. Trace the ACP and event together in a vanilla prefab or script with PAK search. Verify both in Play before choosing custom assets. For example, the small brick destruction component pairs these resources.

```json
{
  "ms": 1350,
  "name": "FirstImpact",
  "fx": {
    "p": [
      0,
      -0.6,
      0
    ],
    "target": "Rock_01",
    "particle": "{B0D882F853DE2783}Particles/Enviroment/Building_Explosion_Smoke.ptc",
    "size": 0.2,
    "sound": "{53CB8C37D0722255}Sounds/Destruction/Buildings/Destruction_Buildings_Brick_Small.acp",
    "event": "SOUND_BUILDING_DESTRUCTION",
    "lifetimeMs": 5000
  }
}
```

`p` is a required world-axis offset in metres from the clip origin or the selected track at the cue. Omit target for stationary FX. Size scales particle size and velocity. Lifetime caps the one-shot in milliseconds. Use real-time Play to check particleStarts, soundStarts, effectFailures and liveParticles/liveSounds during the cue. Confirm placement visually. A handle alone does not prove audibility. Check audioOutputVolume alongside liveSounds. Report silent output separately and preserve user volume settings. Pause freezes motion only. Stop, seek and replay clear active effects. For a full FX pass use ordinary live video with durationMs. The MP4 is silent and frame-stepped renders suppress FX. For a smaller contact puff, use {2647741E60BE9355}Particles/Enviroment/Hit_dirt_enter_01.ptc from dirt.gamemat.

For GC Lobby, use the GC Missions event workflow. A server-side Area Condition targeting Players can run Play Timeline on a named replicated anchor during Match. Package the exported player once and the clip and concrete component in the mission addon. Never use a client cue to change authoritative match state.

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
