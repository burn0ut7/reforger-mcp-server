# Import source files

`workbench_import(processId, files, fbx="model")` does what "Register and Import" and "Reimport resource" do in Resource Manager. It needs no Play, no open world and no script in the addon.

- `files`: 1-32 source files such as `.fbx`, `.tif`, `.png` or `.wav`, as absolute paths or relative to the project of a named instance. Each must be inside an addon folder with a `.gproj`, and that addon must be loaded in the editor.
- A file without a `.meta` is registered: Workbench writes the `.meta` with a new GUID and imports the file. Other files are imported again with the settings of their `.meta`.
- `fbx`: Workbench asks what a new `.fbx` contains when it cannot tell. The call answers with `model` or `animation`.

`results` has one entry per file: `state` (`imported`, `reimported`, `refused` or `failed`), `resource` (the GUID-qualified name to use in prefabs, materials and configs), `output` (the written `.xob` or `.edds`) and `log` (messages of Workbench about a failure). Success means that Workbench knows the resource and wrote a new output file, not only that it accepted the request. A sound has no output file, because the game reads it directly.

The files run one after another. A call starts no further file when less than 15 seconds of its 170 are left, and lists those as `notStarted`. Message boxes of the import are answered by the call and their text goes into `log`.

The import runs in the [profile adapter](workbench-runtime.md), handler `RST_Import`. After a server update, call `workbench_runtime_setup(action="install")` once in an editor that is already open.
