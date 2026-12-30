# Live MCP update acceptance

Run after starting the intended server package on the configured shared HTTP endpoint:

~~~powershell
./scripts/test-mcp-features.ps1 -Configuration ./configuration.json -OutputDirectory ./work/acceptance-run-001 -ExpectedServerDllSha256 <published-ReforgerMcp.dll-sha256>
~~~

Use a new directory each time. The command connects to the existing authenticated server using the official MCP client; it does not launch a second data-store owner. It builds in a separate directory and never replaces the running server. Tokens are not written into reports.

report.html is the readable tool matrix and report.json is the automation result. Exit 0 means acceptance passed, 1 means a failed probe, contract inventory mismatch or connection error, and 2 means incomplete coverage or unverified deployment identity. Automation must require exit 0 and updateSucceeded=true. Newly advertised or missing tools fail the explicit 69-tool inventory check. Saved schemas are evidence for schema review.

The current suite is intentionally an incomplete acceptance gate: it runs safe positive smoke checks for catalogue search/read/extraction (with byte hash verification), log reading, capture (PNG dimensions and ordered timestamps), native analysis queries and Workbench observations. Every other tool remains visible as blocked or not_tested. Passing a smoke check proves only the stated assertion, not all options or all related workflows.

The exact 1.9.0.42 executable has a [versioned profile and focused live evidence](workbench-maintenance-profile.md), including entity/prefab editing, history, dynamic choices, runtime calls and multiplayer. The broad smoke suite does not import those separate receipts and continues to report its own untested workflows; it does not grant full update approval.

## Script checks

The HTTP smoke test reads `script_workers` and checks that both compiler tools are advertised. To test [script checking](../skills/reforger/references/script-checks.md) directly, run the following from the repository root. The first command is offline. The second starts private engine processes for a temporary two-addon fixture using the configured binaries. Neither starts another MCP server.

~~~powershell
dotnet run --project tests/ScriptChecks -c Release
dotnet run --project tests/ScriptChecks -c Release -- --live ./configuration.json
~~~

The live test covers invalid code on first load, a modded override, a provider change that breaks an unchanged caller, a private member that defeats the projection, revisions, cancellation, contention and cleanup. For a load test use `--scale` with the configuration followed by one to eight absolute paths to trusted source projects. The test copies the sources to separate folders and edits generated probes there. Addon initialization may execute. Use `--scale-preview` to measure prepared workers alone.

~~~powershell
dotnet run --project tests/ScriptChecks -c Release -- --scale ./configuration.json 'D:\Mods\A\addon.gproj' 'D:\Mods\B\addon.gproj'
~~~

Record distinct process IDs, request overlap and timing, diagnostics and memory. Account for available RAM and commit before starting. `--live-warm` and `--scale-warm` opt into the reusable Workbench NET API validator on trusted networks only. Its listener can bind all IPv4 interfaces. For a final comparison, load the same project and dependencies in your own authoring Workbench, Reload the saved revision and check diagnostics. Use Play for runtime behavior.

## Camera inspection

Run the camera smoke check with the managed adapter installed and an open perspective view in edit mode. The general gate reads the pose only. For a movement check, use the [camera inspection workflow](../skills/reforger/references/workbench-workflow.md#inspect-the-open-world-visually). Record the initial camera and frame, raise only Y, aim at a visible point without moving, then move and aim together from multiple sides. Include whole-number coordinates, a fractional height and a straight-down view. Confirm readback, inspect fresh PNGs and restore the original view. The camera should refuse requests during Play. No gameplay script change is required.

## Remaining acceptance fixtures

The focused authoring runner is now repeatable against the explicit disposable
`$RSTUpdateAcceptance:Worlds/Acceptance.ent` fixture:

```powershell
dotnet run --project tests/WorkbenchMaintenance -c Release --artifacts-path work/maintenance-tests -- --authoring-live configuration.json <Workbench-PID> <probe-entity-ID> <new-evidence-directory>
```

Load that fixture first with stopped Play. It must contain `RST_UpdateProbe`
with component zero exposing integer `m_iEditable` and integer-array
`m_aNumbers`. The command verifies the exact world and entity identity before
editing. It exercises scalar set, array set/insert/remove, independent readback,
undo/redo, restoration including local override presence, then save/reopen.
All 25 checks passed on 1.9.0.42. It records every original operation and polls
without replaying writes. On failure it preserves the fixture and diagnostics
for inspection instead of guessing an undo count. Use a disposable world only;
the successful run saves the entire fixture, including other fixture edits.
This focused report is separate from the broad smoke matrix.

Before this suite can certify a full update, implement isolated positive workflows for:
- analysis preparation, job polling and cancellation against an owned disposable target/data store; never cancel another job;
- catalogue replacement against fixture roots, preserving the user's catalogue;
- script compilation/reload and current compile diagnostics;
- project lifecycle, window actions and terminal polling with returned knownRevision;
- world/entity creation, inspection, edits, save/reopen, prefab inheritance and undo/redo readback;
- Play/runtime invocation and multiplayer, including cleanup and restoration of settings.

The historical .temp/tests harnesses provide examples but use stale tool contracts and launch another stdio server. They are not invoked by this command. Do not run mutation tests on the user's open world or interpret an expected rejection as positive capability coverage. Native fixture work requires a validated hook profile for the exact installed binary.

Disk hashes identify the observed listener executable's adjacent DLL before and after the run, not loaded memory. Both observations must agree on PID, process start time, executable path and DLL hash before deployment identity is marked verified. Supply the expected published DLL hash to prevent attributing an older deployment's result to a new candidate. Keep the listener stable during testing; inspect the recorded PID and start time. Evidence contains local paths, log snippets and screenshots and should be reviewed before sharing.

The offline update-native-hooks.ps1 command remains discovery/build only. Its candidates are not deployment approval. Run this acceptance command as the explicit post-deployment gate; neither command automatically bypasses unsupported native hashes.

## Server-only live validation, 2026-11-27

The requested validation scope is the generic MCP server on Workbench 1.9.0.42,
using the disposable `RSTUpdateAcceptance/Worlds/Acceptance.ent` mission.
Compilation failures in the separate GC Workshop project are outside this scope.
The test mission is left loaded, with embedded Play stopped.

Local evidence under `.local/update-19042/` records:

- `server-only-maintenance-001`: all 20 maintenance checks passed.
- `server-only-authoring-001`: all 25 authoring/history/restoration checks passed.
- `server-only-flows-001`: Reload; Play start/stop; runtime inspection, direct
  calls and prepared invocation with independent value readback and rejection
  of consumed tokens; entity creation and undo/redo; prefab export/instantiation;
  child-prefab edit/save/reopen with the base file hash unchanged; owned analysis
  job start/poll/cancel; dynamic provider population and selected-value persistence;
  and a generic extension DLL's independent PID/editor-thread initialization receipt.
- Multiplayer receipts include a dedicated server and client entering GAME,
  a client connection event and server player count 1/1, followed by stopping
  both processes and independent comparison of all restored settings.
- Catalogue preparation refreshed 200 installed archives after stale-archive
  detection. The broad smoke rerun is `server-only-smoke-002`.

The initial dedicated launch timed out while its configuration dialog was open.
After answering Run, live process handles and both logs established the outcome;
the launch was not replayed. The original error receipt remains in the evidence.
The first broad smoke run overlapped settings restoration and encountered the
native-operation lock; those observations are retained separately from the idle
rerun. Neither event is silently converted into a successful original operation.

These focused live receipts supplement the automated matrix. They do not turn
its unimplemented workflows into automated passes or certify every parameter,
error path or addon. Repeatable maintenance and authoring commands above remain
the supported automated live checks; the broader scenario receipts currently
require supervised execution.


