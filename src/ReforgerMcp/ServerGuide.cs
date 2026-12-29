namespace ReforgerMcp;

// Sent to every client at connection. Clients with tool search see only this and the tool names, so it says when to look for which tools.
// Keep it under 2,000 characters; detailed workflow belongs in the skill.
internal static class ServerGuide
{
    internal const string Text = """
        Arma Reforger modding: game source research, addon checks, Enfusion Workbench control, live testing, logs and captures. Also use the reforger skill if available.

        Which tools to look for:
        - Game scripts, prefabs, configs, layouts: script_api (class or method), pak_resolve (prefab merged with its parents), pak_search_text, pak_search, pak_read. Do not guess names.
        - Check an addon on disk for broken links, GUIDs, classes and labels: addon_check.
        - Editor: workbench_status, workbench_open_project, workbench_runtime_setup, workbench_reload_scripts (play=true), workbench_import (models, textures, sounds), workbench_open_world, workbench_play, and entity and prefab tools.
        - Live game: workbench_runtime_inspect, workbench_runtime_call (batch with calls), workbench_multiplayer, log_read, log_wait.
        - Long or automated tests: test_server runs an addon without an editor while you keep working; the result comes to you.
        - Seeing it: capture_screenshot(processId), workbench_camera. Native engine internals: engine_* tools.

        Rules:
        - Several chats share this server. Call workbench_status first. Reuse your instance or open one with workbench_open_project(instance="<addon>-<topic>", title="Radio Range Test") using a distinct short task title. Pass its processId wherever accepted. Never use, reload or close an editor this chat did not open, unless the user says so.
        - Keep World Editor ready for immediate reruns. Close idle test World Editors between batches. Retire spare Workbenches with workbench_close when reuse is distant or uncertain.
        - Actions wait and return their final result. Do not poll or loop over status tools; use log_wait for later events. If a result is pending, call its poll tool with the given arguments.
        - Batch independent reads. Answers are compact; details=true returns everything where a tool offers it.
        - Never repeat an action whose outcome is uncertain. Check the state or log first.
        """;
}
