namespace ReforgerMcp;

// Sent to every client at connection. Clients with tool search see only this and the tool names, so it says when to look for which tools.
// Keep it under 2,000 characters; detailed workflow belongs in the skill.
internal static class ServerGuide
{
    internal const string Text = """
        Arma Reforger modding. Use the reforger skill if available.

        Which tools to look for:
        - Game scripts, prefabs, configs, layouts: script_api (class or method), pak_resolve (prefab merged with its parents), pak_search_text, pak_search, pak_read. Do not guess names.
        - addon_check verifies resources. Use script_check for saved edits and script_workers for cleanup. Previews are advisory. Verify in Workbench with Reload and applicable Play tests.
        - Editor: workbench_status, workbench_open_project, workbench_runtime_setup, workbench_reload_scripts (play=true), workbench_import (models, textures, sounds), workbench_open_world, workbench_play, and entity and prefab tools.
        - Live game: workbench_runtime_inspect, workbench_runtime_call (batch with calls), workbench_multiplayer, log_read, log_wait.
        - test_server opens a visible, closable dedicated server console and reports the result.
        - Never run Reforger headless. Keep servers, clients, Workbench and validators visible and closable. Close your own tests when done.
        - Seeing it: capture_screenshot(processId), workbench_camera. Native engine internals: engine_* tools.

        Rules:
        - Call workbench_status first. Reuse your editor or use workbench_open_project(instance="<addon>-<topic>", title="Radio Range Test"). Pass processId. Never use or close another chat’s editor without user approval.
        - Keep World Editor ready for immediate reruns. Close idle test World Editors between batches. Use workbench_close for spare editors.
        - Actions wait and return their final result. Poll only pending results with the given arguments. Use log_wait for later events.
        - Batch independent reads. Use details=true for full output where supported.
        - Never repeat an action whose outcome is uncertain. Check the state or log first.
        """;
}
