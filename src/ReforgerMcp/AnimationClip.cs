using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ReforgerMcp;

internal sealed record AnimationKey(int Ms, float[] P, float[]? R = null, float Scale = 1, string Ease = "linear",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int[]? Drive = null);
internal sealed record AnimationRider(string Seat, string Character, int Index = 0, int FromMs = 0, int UntilMs = -1);
internal sealed record AnimationTrack(string Target, AnimationKey[] Keys, string? Mesh = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SolidAtEnd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Collision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Vehicle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Engine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AnimationRider[]? Crew = null);
internal sealed record AnimationCue(int Ms, string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AnimationEffect? Fx = null);
internal sealed record AnimationEffect(float[] P, string? Particle = null, float Size = 1,
    string? Sound = null, string? Event = null, int LifetimeMs = 8000, string? Target = null);
internal sealed record AnimationPattern(string Name, int Seed, int StartMs, int Count, int MinGapMs, int MaxGapMs,
    AnimationEffect[] Choices);
internal sealed record AnimationSpec(string Name, AnimationTrack[] Tracks, AnimationCue[]? Cues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Collision = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AnimationPattern[]? Patterns = null);

internal sealed record AnimationClip(string Id, AnimationSpec Spec, int DurationMs, string[] Records, string Json)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private static bool Identifier(string? name) => name != null && Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z");
    internal static void ValidateCrew(AnimationRider[] crew, int endMs)
    {
        if (crew.Length > 128) throw new ArgumentException("Maximum 128 seat intervals.");
        for (int i = 0; i < crew.Length; i++)
        {
            var r = crew[i];
            if (r == null || r.Seat == null || !Regex.IsMatch(r.Seat, @"\A[A-Za-z0-9_. /()-]{1,128}\z") ||
                r.Character == null || !ResourcePath(r.Character, "et") || r.Index is < 0 or > 255 ||
                r.FromMs < 0 || r.FromMs > endMs || (r.UntilMs != -1 && (r.UntilMs <= r.FromMs || r.UntilMs > endMs)))
                throw new ArgumentException($"Invalid seat interval {i}. Use a named compartment, character .et and valid times.");
            for (int j = 0; j < i; j++)
            {
                var p = crew[j];
                if (p.Seat == r.Seat && p.Index == r.Index && (p.UntilMs < 0 || r.FromMs < p.UntilMs)
                    && (r.UntilMs < 0 || p.FromMs < r.UntilMs))
                    throw new ArgumentException($"Overlapping occupants of {r.Seat} index {r.Index}.");
            }
        }
    }

    internal static bool ResourcePath(string path, string extension) =>
        path.Length <= 240 && Regex.IsMatch(path, @"\A\{[0-9A-Fa-f]{16}\}[A-Za-z0-9_-][A-Za-z0-9_./ -]*\." + extension + @"\z")
        && !path.Contains("..");

    // Enforce ToFloat consumes plain decimals. Preserve single precision without exponent notation.
    private static string Number(float value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('E') ? ((double)value).ToString("0.###############", CultureInfo.InvariantCulture) : text;
    }
    private static string Vector(float[]? value, float limit, string label)
    {
        if (value is not { Length: 3 } || value.Any(v => !float.IsFinite(v) || Math.Abs(v) > limit))
            throw new ArgumentException($"{label} requires [x,y,z] within ±{limit}.");
        return string.Join(',', value.Select(Number));
    }

    private static int EngineMode(string? mode) => mode switch { "on" => 1, "off" => 2, _ => 0 };
    internal static bool ValidDrive(int[] d) => d is [0 or 1, >= 0 and <= 100000, >= 0 and <= 100,
        >= -100 and <= 100, >= 0 and <= 100, >= -1 and <= 64, >= 0 and <= 100, 0 or 1, ..] &&
        (d.Length == 8 || d.Length == 9 && d[8] == 0 ||
        d.Length == 14 && d[8] is >= 1 and <= 4 && d[10] is >= 1 and <= 100000000 &&
        d[11] is >= -100000 and <= 100000 && d[12] is >= -100000 and <= 100000 && d[13] is >= -100000 and <= 100000);
    private static string DriveText(int[] d, string separator) =>
        string.Join(separator, d.Select(n => n.ToString(CultureInfo.InvariantCulture)));

    private static void ValidateCollision(string? mode)
    {
        if (mode is not (null or "both" or "moving" or "settled" or "off"))
            throw new ArgumentException("collision must be both, moving, settled or off.");
    }

    // Author-time variability. Clients, offline review and late joiners use the same baked cue list.
    private static AnimationSpec ExpandPatterns(AnimationSpec spec)
    {
        if (spec.Patterns == null) return spec;
        var cues = (spec.Cues ?? []).ToList();
        int previous = 0;
        foreach (var cue in cues)
        {
            if (cue == null || cue.Ms < previous) throw new ArgumentException("Order explicit cues by time.");
            previous = cue.Ms;
        }
        if (spec.Patterns.Length > 16) throw new ArgumentException("At most 16 patterns.");
        foreach (var pattern in spec.Patterns)
        {
            if (pattern == null || !Identifier(pattern.Name) || pattern.StartMs is < 0 or > 3600000
                || pattern.Count is < 1 or > 64 || pattern.MinGapMs is < 1 or > 3600000
                || pattern.MaxGapMs < pattern.MinGapMs || pattern.MaxGapMs > 3600000
                || pattern.Choices is not { Length: >= 1 and <= 32 } || cues.Count + pattern.Count > 64)
                throw new ArgumentException("Use named patterns with 1-32 effect choices, positive ordered gaps and ≤64 total cues.");
            foreach (var choice in pattern.Choices)
                EffectRecord(spec, pattern.Name, choice ?? throw new ArgumentException("Missing effect choice."));
            var random = new Random(pattern.Seed);
            int ms = pattern.StartMs, last = -1;
            for (int i = 0; i < pattern.Count; i++)
            {
                if (i > 0) ms += random.Next(pattern.MinGapMs, pattern.MaxGapMs + 1);
                int n = pattern.Choices.Length;
                int index = random.Next(last < 0 || n == 1 ? n : n - 1);
                if (last >= 0 && n > 1 && index >= last) index++;
                cues.Add(new(ms, pattern.Name, pattern.Choices[index]));
                last = index;
            }
        }
        return spec with { Patterns = null, Cues = cues.OrderBy(c => c.Ms).ToArray() };
    }

    private static string EffectRecord(AnimationSpec spec, string name, AnimationEffect fx)
    {
        if (fx.Particle == null && fx.Sound == null ||
            fx.Particle != null && !ResourcePath(fx.Particle, "ptc") ||
            fx.Size is < 0.01f or > 10f || fx.Particle == null && fx.Size != 1 ||
            fx.LifetimeMs is < 1 or > 60000 ||
            fx.Target != null && !spec.Tracks.Any(t => t.Target == fx.Target))
            throw new ArgumentException($"Invalid effect for {name}. Use an exact track, .ptc, size 0.01–10 and lifetimeMs 1–60000.");
        if ((fx.Sound == null) != (fx.Event == null) ||
            fx.Sound != null && (!ResourcePath(fx.Sound, "acp") || !Identifier(fx.Event)))
            throw new ArgumentException($"Supply a GUID-qualified .acp and event name together for {name}.");
        var p = Vector(fx.P, 1_000_000, "fx.p");
        return FormattableString.Invariant($"|{p}|{fx.Particle ?? "-"}|{Number(fx.Size)}|{fx.Sound ?? "-"}|{fx.Event ?? "-"}|{fx.LifetimeMs}|{fx.Target ?? "-"}");
    }

    // Old immutable IDs omitted the default collision setting. Their original default was off.
    internal static AnimationClip Compile(string json, bool stored = false)
    {
        if (json.Length > 131072) throw new ArgumentException("Animation input exceeds 128 KiB.");
        var spec = JsonSerializer.Deserialize<AnimationSpec>(json, Options) ?? throw new ArgumentException("Missing spec.");
        if (!Identifier(spec.Name) || spec.Tracks.Length > 32 || spec.Cues?.Length > 64)
            throw new ArgumentException("Use a name starting with a letter (letters, digits, underscores, max 64), ≤32 tracks and ≤64 cues.");
        ValidateCollision(spec.Collision);
        if (!stored && spec.Collision == null && spec.Tracks.Any(t => (t?.Mesh != null || t?.Vehicle != null) && t.Collision == null && t.SolidAtEnd == null))
            spec = spec with { Collision = "both" };
        HashSet<string> targets = new(StringComparer.OrdinalIgnoreCase);
        List<string> records = [];
        int count = 0, duration = 0, intervals = 0;
        foreach (var track in spec.Tracks)
        {
            if (track == null || !Identifier(track.Target) || !targets.Add(track.Target) || track.Keys.Length == 0)
                throw new ArgumentException("Each track needs a unique identifier target and at least one key.");
            if (track.Mesh != null && !ResourcePath(track.Mesh, "xob"))
                throw new ArgumentException($"Expected a GUID-qualified relative .xob mesh for {track.Target}.");
            if (track.Vehicle != null && (track.Mesh != null || !ResourcePath(track.Vehicle, "et")) ||
                track.Engine != null && (track.Vehicle == null || track.Engine is not ("auto" or "on" or "off")))
                throw new ArgumentException("Use either a vehicle .et with engine auto|on|off or a mesh .xob.");
            ValidateCollision(track.Collision);
            if (track.SolidAtEnd != null && track.Collision != null)
                throw new ArgumentException($"Use collision or legacy solidAtEnd, not both on {track.Target}.");
            var mode = track.Collision ?? (track.SolidAtEnd switch
            {
                true => "settled",
                false => "off",
                null => track.Mesh == null && track.Vehicle == null ? "off" : spec.Collision ?? "off"
            });
            if (mode != "off" && track.Mesh == null && track.Vehicle == null)
                throw new ArgumentException($"Collision requires a spawned mesh for {track.Target}.");
            var suffix = mode switch { "off" => "", "settled" => "|static", _ => "|" + mode };
            if (track.Vehicle != null)
                records.Add($"V|{track.Target}|{track.Vehicle}|{EngineMode(track.Engine)}|{mode}");
            else
                records.Add($"T|{track.Target}|{track.Mesh ?? "-"}" + suffix);
            if (track.Crew is { Length: > 0 } crew)
            {
                if (track.Vehicle == null || (intervals += crew.Length) > 128)
                    throw new ArgumentException("Use crew only on vehicles, up to 128 seat intervals per clip.");
                ValidateCrew(crew, track.Keys[^1]?.Ms ?? -1);
                foreach (var r in crew)
                    records.Add(FormattableString.Invariant($"S|{r.Seat}|{r.Index}|{r.FromMs}|{r.UntilMs}|{r.Character}"));
            }
            int previous = -1;
            foreach (var key in track.Keys)
            {
                if (key == null || key.Ms <= previous || key.Ms > 3_600_000 || ++count > 512)
                    throw new ArgumentException($"{track.Target} needs strictly increasing 0–3600000 ms keys. Max 512 keys per clip.");
                if (key.Ease is not ("hold" or "linear" or "in" or "out" or "smooth") || key.Scale is < 0.001f or > 1000)
                    throw new ArgumentException($"{track.Target} at {key.Ms} ms needs hold|linear|in|out|smooth and scale 0.001–1000.");
                var p = Vector(key.P, 1_000_000, "p");
                var r = Vector(key.R ?? [0, 0, 0], 360_000, "r");
                if (track.Vehicle != null && (Math.Abs(key.Scale - 1) > 0.001f || (key.Drive == null) != (track.Keys[0].Drive == null)))
                    throw new ArgumentException("Vehicle tracks require unit scale and consistent control samples.");
                if (key.Drive != null && (track.Vehicle == null || !ValidDrive(key.Drive)))
                    throw new ArgumentException("Invalid vehicle control sample.");
                string drive = key.Drive == null ? "" : "|" + DriveText(key.Drive, ",");
                records.Add(FormattableString.Invariant($"K|{key.Ms}|{p},{r}|{Number(key.Scale)}|{key.Ease}") + drive);
                previous = key.Ms;
                duration = Math.Max(duration, key.Ms);
            }
        }
        spec = ExpandPatterns(spec);
        int last = 0;
        foreach (var cue in spec.Cues ?? [])
        {
            if (cue == null || !Identifier(cue.Name) || cue.Ms < last || cue.Ms > 3_600_000)
                throw new ArgumentException("Use named cues ordered by time, 0–3600000 ms.");
            var record = FormattableString.Invariant($"C|{cue.Ms}|{cue.Name}");
            if (cue.Fx is { } fx) record += EffectRecord(spec, cue.Name, fx);
            records.Add(record);
            last = cue.Ms;
            duration = Math.Max(duration, last);
        }
        int limit = spec.Tracks.Any(t => t.Vehicle != null) ? 48000 : 30000;
        if (duration == 0 || string.Join(';', records).Length > limit)
            throw new ArgumentException($"Clip needs positive duration and at most {limit} encoded bytes. Split long sequences at a cue.");
        var canonical = JsonSerializer.Serialize(spec, Options);
        if (canonical.Length > 131072) throw new ArgumentException("Canonical clip exceeds 128 KiB.");
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(id, spec, duration, records.ToArray(), canonical);
    }

    internal static AnimationClip Read(string root, string? id)
    {
        if (id == null || !Regex.IsMatch(id, @"\A[0-9A-F]{64}\z"))
            throw new ArgumentException("Use the clip ID returned by create.");
        var path = Path.Combine(root, "animations", id, "clip.json");
        RuntimeAdapter.CheckPath(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 131072) throw new InvalidDataException("Clip missing or oversized.");
        var clip = Compile(File.ReadAllText(path), stored: true);
        if (clip.Id != id) throw new InvalidDataException("Clip contents changed. Create a new revision.");
        return clip;
    }

    internal string EditableJson => Spec.Collision == null &&
        Spec.Tracks.Any(t => t.Mesh != null && t.Collision == null && t.SolidAtEnd == null)
            ? JsonSerializer.Serialize(Spec with { Collision = "off" }, Options) : Json;

    internal string Factory => $"RST_Clip_{Spec.Name}";
    internal static string PlayerSource()
    {
        using var stream = typeof(AnimationClip).Assembly.GetManifestResourceStream("ReforgerMcp.AnimationPlayer")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("RST_Anim", "RST_Timeline", StringComparison.Ordinal).ReplaceLineEndings("\n");
    }

    internal string Export()
    {
        const string player = "RST_TimelinePlayer";
        var code = new StringBuilder();
        code.Append($"class {Factory}\n{{\n\t//{new string('-', 96)}\n\tstatic {player} Create()\n\t{{\n");
        code.Append($"\t\t{player} player = new {player}();\n");
        foreach (var record in Records)
            code.Append($"\t\tplayer.AddRecord(\"{record}\");\n");
        code.Append("\t\treturn player;\n\t}\n}\n");
        return code.ToString();
    }

    internal static string DefinitionSource()
    {
        using var stream = typeof(AnimationClip).Assembly.GetManifestResourceStream("ReforgerMcp.AnimationDefinition")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    // Workbench-native, data-only resource. Only validated identifiers and resource paths enter quoted fields.
    internal string ConfigText()
    {
        static int Mode(string? mode) => mode switch
        {
            "both" => 1, "moving" => 2, "settled" => 3, "off" => 4, null => 0,
            _ => throw new InvalidDataException("Unknown collision mode.")
        };
        static string Coordinates(float[]? v) => v == null ? "0 0 0" : string.Join(' ', v.Select(Number));
        int next = 0;
        string RowId() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Id}:{++next}")))[..16];
        var text = new StringBuilder();
        void Line(string value) => text.Append(value).Append('\n');
        Line("RST_TimelineClip {");
        Line($" m_iCollision {Mode(Spec.Collision ?? "both")}");
        Line(" m_aTracks {");
        foreach (var track in Spec.Tracks)
        {
            Line($"  RST_ObjectTrack \"{{{RowId()}}}\" {{");
            Line($"   m_sTarget \"{track.Target}\"");
            if (track.Mesh != null) Line($"   m_sMesh \"{track.Mesh}\"");
            if (track.Vehicle != null)
            {
                Line($"   m_sVehicle \"{track.Vehicle}\"");
                Line($"   m_iEngine {EngineMode(track.Engine)}");
            }
            var mode = track.SolidAtEnd switch { true => 3, false => 4, _ => Mode(track.Collision) };
            // Pre-mode, immutable clips must remain visual when re-exported.
            if (Spec.Collision == null && track.Mesh != null && mode == 0) mode = 4;
            Line($"   m_iCollision {mode}");
            if (track.Crew is { Length: > 0 } crew)
            {
                Line("   m_aCrew {");
                foreach (var rider in crew)
                {
                    Line($"    RST_SeatInterval \"{{{RowId()}}}\" {{");
                    Line($"     m_sSeat \"{rider.Seat}\"");
                    Line($"     m_iIndex {rider.Index}");
                    Line($"     m_sCharacter \"{rider.Character}\"");
                    Line($"     m_iFrom {rider.FromMs}");
                    Line($"     m_iUntil {rider.UntilMs}");
                    Line("    }");
                }
                Line("   }");
            }
            Line("   m_aKeys {");
            foreach (var key in track.Keys)
            {
                var ease = key.Ease switch { "linear" => 0, "smooth" => 1, "in" => 2, "out" => 3, "hold" => 4,
                    _ => throw new InvalidDataException("Unknown interpolation.") };
                Line($"    RST_Keyframe \"{{{RowId()}}}\" {{");
                Line($"     m_iTime {key.Ms}");
                Line($"     m_vPosition {Coordinates(key.P)}");
                Line($"     m_vRotation {Coordinates(key.R)}");
                Line($"     m_fScale {Number(key.Scale)}");
                Line($"     m_iEase {ease}");
                if (key.Drive != null) Line($"     m_aDrive {{ {DriveText(key.Drive, " ")} }}");
                Line("    }");
            }
            Line("   }");
            Line("  }");
        }
        Line(" }");
        Line(" m_aCues {");
        foreach (var cue in Spec.Cues ?? [])
        {
            Line($"  RST_SequenceCue \"{{{RowId()}}}\" {{");
            Line($"   m_iTime {cue.Ms}");
            Line($"   m_sName \"{cue.Name}\"");
            if (cue.Fx is { } fx)
            {
                if (fx.Target != null) Line($"   m_sTarget \"{fx.Target}\"");
                Line($"   m_vOffset {Coordinates(fx.P)}");
                if (fx.Particle != null) Line($"   m_sParticle \"{fx.Particle}\"");
                Line($"   m_fSize {Number(fx.Size)}");
                if (fx.Sound != null)
                {
                    Line($"   m_sSound \"{fx.Sound}\"");
                    Line($"   m_sEvent \"{fx.Event}\"");
                }
                Line($"   m_iLifetime {fx.LifetimeMs}");
            }
            Line("  }");
        }
        Line(" }");
        Line("}");
        return text.ToString();
    }

    internal static string ConfigMeta(string resource)
    {
        var text = new StringBuilder($"MetaFileClass {{\n Name \"{resource}\"\n Configurations {{\n  CONFResourceClass PC {{\n  }}\n");
        foreach (var platform in new[] { "XBOX_ONE", "XBOX_SERIES", "PS4", "PS5", "HEADLESS", "Xbox" })
            text.Append($"  CONFResourceClass {platform} : PC {{\n  }}\n");
        return text.Append(" }\n}\n").ToString();
    }

    internal object Save(string root)
    {
        var directory = Path.Combine(root, "animations", Id);
        var runtime = PlayerSource();
        var factoryCode = Export();
        var definitionCode = DefinitionSource();
        var configText = ConfigText();
        var guid = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configText)))[..16];
        var relative = $"Configs/Timelines/{Spec.Name}_{guid}.conf";
        var resource = $"{{{guid}}}{relative}";
        var meta = ConfigMeta(resource);
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(runtime + factoryCode + definitionCode + configText + meta)))[..16];
        var export = Path.Combine(directory, version);
        var definition = Path.Combine(export, "RST_TimelineClip.c");
        var config = Path.Combine(export, relative.Replace('/', Path.DirectorySeparatorChar));
        var configMeta = config + ".meta";
        var source = Path.Combine(export, Factory + ".c");
        var player = Path.Combine(export, "RST_TimelinePlayer.c");
        var path = Path.Combine(directory, "clip.json");
        void SaveOnce(string file, string content)
        {
            RuntimeAdapter.CheckPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file))
            {
                var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, content);
                    try { File.Move(temp, file); }
                    catch (IOException) when (File.Exists(file)) { }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            if (File.ReadAllText(file) != content)
                throw new IOException($"Preserved modified output at {file}. Choose a new clip name.");
        }
        SaveOnce(path, Json);
        SaveOnce(player, runtime);
        SaveOnce(source, factoryCode);
        SaveOnce(definition, definitionCode);
        SaveOnce(config, configText);
        SaveOnce(configMeta, meta);
        return new { state = "created", clip = Id, durationMs = DurationMs, tracks = Spec.Tracks.Length,
            cues = Spec.Cues?.Length ?? 0, path, source, player, definition, config, configMeta, resource, factory = Factory + ".Create()" };
    }
}
