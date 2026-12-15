using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace ReforgerMcp;

[McpServerToolType]
public sealed class MotionTools(Configuration configuration, WorkbenchSession workbench)
{
    [McpServerTool(Name = "workbench_animation_record", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Record real game root poses for TimelineKit. export saves the recorder plus optional Workbench studio and shared player. takes lists recent local profile recordings. studio controls the in-game take browser and preview. In embedded Play with its named component, start observes a target, drop creates a temporary dynamic mesh that can affect the world, status reads progress, finish writes a profile file, cancel discards unsaved motion. Only the temporary drop is deleted. import offline converts a local take to a reusable workbench_animation clip, editable config and measured reduction errors.")]
    public async Task<object> Record(string action, int? processId = null, string recorder = "MotionRecorder",
        [Description("start: exact world name (including AI-driven objects) or @vehicle for the local occupied vehicle.")] string target = "@vehicle",
        [Description("studio: status, panel, latest, take (value 0=newest), sources (list available choices), source (0=occupied, 1=aimed, 2=boulder, 3=crate, 4=copy aimed model on record, 5+=configured props or target), record (toggle, drops affect world), play (toggle), replay, pause, stop, seek, in, out, reset or save (new trimmed take). Time values are absolute take ms, snapped to frames.")] string command = "status", int value = 0,
        int fps = 60,
        [Description("0 waits for finish (default). 100-120000 sets a timed take. The original vehicle stays selected if its driver leaves. Authority protects the driver by default.")] int durationMs = 0,
        bool waitForMotion = true,
        [Description("Drop uses a GUID-qualified .xob or the root mesh of a .et prop prefab. Import accepts only a .xob replacement.")] string? mesh = null,
        [Description("drop: world [x,y,z] in metres.")] float[]? position = null,
        float[]? angles = null, float[]? velocity = null, float[]? spin = null, float mass = 100,
        [Description("drop: mesh for dynamic-compatible assets, box or sphere for fitted stone proxies. YPR degrees, m/s, rad/s, kg.")] string shape = "mesh",
        [Description("import: latest, $profile:RST_Motion_...txt or absolute local recording path. takes/latest use profile beside configured Workbench logs.")] string? file = null,
        string? name = null, int fromMs = 0, int? toMs = null,
        [Description("import: max position error in metres and summed Euler error in degrees. Set either to zero to retain all frames.")] float positionTolerance = 0.01f,
        float angleTolerance = 0.5f, string collision = "both",
        [Description("import: full GUID-qualified vehicle .et for older takes. RST2+ use the recorded vehicle. RST3+ restore occupants. RST4 restores impact audio. Explicit mesh selects body-only playback.")] string? vehicle = null,
        [Description("import: vehicle engine auto (recorded, otherwise on), on or off.")] string? engine = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (action == "export") return Export(configuration.DataDirectory);
            if (action == "takes")
                return Recent(Profile()).Take(30).Select(Describe).ToArray();
            if (action == "import")
            {
                if (file == null) throw new ArgumentException("Supply a take path or latest.");
                if (file == "latest")
                    file = Recent(Profile()).FirstOrDefault() ?? throw new ArgumentException("No saved Workbench takes.");
                else if (file.StartsWith("$profile:", StringComparison.Ordinal))
                    file = InProfile(Profile(), file[9..]);
                name ??= Path.GetFileNameWithoutExtension(file);
                return MotionTake.Read(file, name, mesh, fromMs, toMs, positionTolerance, angleTolerance, collision, vehicle, engine).Save(configuration.DataDirectory);
            }
            if (processId is null or <= 0) throw new ArgumentException("Live actions require the Workbench processId.");
            if (action is "start" or "drop" && (fps is < 1 or > 120 || durationMs != 0 && durationMs is < 100 or > 120000))
                throw new ArgumentException("Use 1-120 fps and 0 (manual stop) or 100-120000 ms.");
            static JsonElement Arg(string type, object value) => JsonSerializer.SerializeToElement(new { type, value });
            JsonElement[] args = [];
            string method;
            switch (action)
            {
                case "studio":
                    if (command is not ("status" or "sources" or "panel" or "latest" or "take" or "source" or "record" or "play" or "replay" or "pause" or "stop" or "seek" or "in" or "out" or "reset" or "save"))
                        throw new ArgumentException("Unknown studio command.");
                    method = "Studio";
                    args = [Arg("string", command), Arg("int", value)];
                    break;
                case "status": method = "Status"; break;
                case "finish": method = "Finish"; break;
                case "cancel": method = "Cancel"; break;
                case "start":
                    if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("Supply target.");
                    method = "StartRecording";
                    args = [Arg("string", target), Arg("int", fps), Arg("int", durationMs), Arg("bool", waitForMotion)];
                    break;
                case "drop":
                    if (mesh == null || !ValidDropResource(mesh) || shape is not ("mesh" or "sphere" or "box")
                        || position is not { Length: 3 } || mass is < 0.01f or > 100000)
                        throw new ArgumentException("Use a GUID-qualified .xob or .et prop, world position, 0.01-100000 kg and mesh|box|sphere.");
                    method = "Drop";
                    args = [Arg("string", mesh), Arg("vector", position), Arg("vector", angles ?? [0, 0, 0]),
                        Arg("vector", velocity ?? [0, 0, 0]), Arg("vector", spin ?? [0, 0, 0]), Arg("float", mass),
                        Arg("int", fps), Arg("int", durationMs), Arg("string", shape)];
                    break;
                default: throw new ArgumentException("Use export, takes, studio, start, drop, status, finish, cancel or import.");
            }
            return await workbench.Runtime("call", processId.Value, null, recorder, "RST_MotionRecorderComponent",
                method, cancellationToken, arguments: args, returnType: "string");
        }
        catch (Exception e) when (e is not (OperationCanceledException or McpException)) { throw new McpException(e.Message); }
    }

    internal static bool ValidDropResource(string asset) =>
        AnimationClip.ResourcePath(asset, "xob") || AnimationClip.ResourcePath(asset, "et");

    private string Profile()
    {
        if (!configuration.LogDirectories.TryGetValue("workbench", out var logs) || Directory.GetParent(Path.TrimEndingDirectorySeparator(logs)) is not { } parent)
            throw new ArgumentException("Configure the workbench logs directory or use an absolute take path.");
        var profile = Path.Combine(parent.FullName, "profile");
        RuntimeAdapter.CheckPath(profile);
        return profile;
    }

    private static bool ValidName(string s) => Regex.IsMatch(s, @"\ARST_Motion_[0-9]{1,12}_[0-9]{1,10}\.txt\z");
    internal static string InProfile(string profile, string name) => ValidName(name)
        ? Path.Combine(profile, name) : throw new ArgumentException("Use a recorder filename in the profile root.");

    internal static IEnumerable<string> Recent(string profile) =>
        Directory.EnumerateFiles(profile, "RST_Motion_*.txt").Where(p => ValidName(Path.GetFileName(p)))
            .OrderByDescending(p => long.Parse(Path.GetFileNameWithoutExtension(p).Split('_')[2]))
            .ThenByDescending(p => long.Parse(Path.GetFileNameWithoutExtension(p).Split('_')[3]));

    internal static object Describe(string path)
    {
        RuntimeAdapter.CheckPath(path);
        if (new FileInfo(path).Length > MotionTake.MaxBytes) return new { file = Path.GetFileName(path), state = "oversized" };
        using var reader = new StreamReader(path);
        var fields = reader.ReadLine()?.Split('|') ?? [];
        var file = "$profile:" + Path.GetFileName(path);
        if (fields.Length is not (4 or 6 or 7) || !int.TryParse(fields[3], out int samples) || samples is < 2 or > MotionTake.MaxSamples)
            return new { file, state = "invalid" };
        string? last = null;
        for (int i = 0; i < samples; i++)
        {
            if ((last = reader.ReadLine()) == null) return new { file, state = "incomplete" };
        }
        return new { file, samples, fps = fields[2], durationMs = last!.Split(' ')[0],
            asset = fields.Length > 4 ? fields[4] : fields[1], kind = fields.Length > 4 ? fields[5] : "mesh" };
    }

    internal static object Export(string root)
    {
        var files = new Dictionary<string, string>
        {
            ["Scripts/Game/RST_TimelinePlayer.c"] = AnimationClip.PlayerSource()
        };
        foreach (var (resource, relative) in new Dictionary<string, string>
        {
            ["MotionRecorder"] = "Scripts/Game/RST_MotionRecorderComponent.c",
            ["RecorderPrefab"] = "Prefabs/Logic/MotionRecorder.et",
            ["RecorderPrefabMeta"] = "Prefabs/Logic/MotionRecorder.et.meta",
            ["StudioInput"] = "Configs/System/chimeraInputCommon.conf",
            ["StudioInputMeta"] = "Configs/System/chimeraInputCommon.conf.meta",
            ["StudioDialog"] = "Scripts/Game/RST_StudioDialog.c",
            ["StudioTake"] = "Scripts/Game/RST_StudioTake.c",
            ["MotionStudio"] = "Scripts/Game/RST_MotionStudio.c",
            ["StudioLayout"] = "UI/layouts/RST_MotionStudio.layout",
            ["StudioMeta"] = "UI/layouts/RST_MotionStudio.layout.meta"
        })
        {
            using var source = typeof(MotionTools).Assembly.GetManifestResourceStream("ReforgerMcp." + resource)
                ?? throw new InvalidOperationException($"Missing {resource}.");
            using var reader = new StreamReader(source);
            files.Add(relative, reader.ReadToEnd());
        }
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\0", files.Values))));
        var folder = Path.Combine(root, "recorders", hash);
        foreach (var (relative, content) in files)
        {
            var file = Path.Combine(folder, relative);
            RuntimeAdapter.CheckPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file))
            {
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(System.Text.Encoding.UTF8.GetBytes(content));
            }
            if (File.ReadAllText(file) != content) throw new IOException("Preserved modified output at " + file);
        }
        var path = Path.Combine(folder, "Scripts", "Game", "RST_MotionRecorderComponent.c");
        return new { path, folder, component = "RST_MotionRecorderComponent", entityName = "MotionRecorder",
            controls = "F7 toggles the recorder in gameplay or Game Master in Workbench Play. Close it to resume game controls. Configure Prop drops on the recorder in Workbench or select Copy prop in Play. In chimeraInputCommon.conf merge the action and append its GlobalContext reference using ActionRefs +{ ... }. Remove any old RST_StudioControls block. Restart Workbench after binding changes." };
    }
}
