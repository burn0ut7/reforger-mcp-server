using System.Globalization;
using System.Text.Json;
using ReforgerMcp;

internal static class AnimationChecks
{
    internal static void Run()
    {
        const string input = """
        {"name":"Slope","tracks":[{"target":"Rock_01","mesh":"{0123456789ABCDEF}Rocks/Example.xob","keys":[
        {"ms":0,"p":[0,4.25,-2],"ease":"in"},{"ms":1000,"p":[1,0,0],"r":[30,90,540],"scale":0.8}]}],
        "cues":[{"ms":0,"name":"Start"},{"ms":1100,"name":"Impact"},{"ms":1100,"name":"Dust"}]}
        """;
        static void Check(bool condition) { if (!condition) throw new Exception("Animation regression"); }
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidDataException or IOException) { return; }
            throw new Exception("Invalid animation accepted");
        }
        Check(WorkbenchSession.PreviewPoses(JsonElement.Parse("{}")).GetArrayLength() == 0);
        Check(WorkbenchSession.PreviewPoses(JsonElement.Parse("""{"poses":[{}]}""")).GetArrayLength() == 1);
        const string pattern = """
        {"name":"Ambient","tracks":[],"cues":[{"ms":0,"name":"Ready"},{"ms":2000,"name":"End"}],
        "patterns":[{"name":"Puff","seed":42,"startMs":100,"count":6,"minGapMs":100,"maxGapMs":200,"choices":[
        {"p":[1,0,0],"particle":"{0123456789ABCDEF}A.ptc"},{"p":[2,0,0],"particle":"{0123456789ABCDEF}B.ptc"}]}]}
        """;
        var ambient = AnimationClip.Compile(pattern);
        var puffs = ambient.Spec.Cues!.Where(c => c.Name == "Puff").ToArray();
        Check(ambient.Spec.Patterns == null && ambient.DurationMs == 2000 && puffs.Length == 6 && puffs[0].Ms == 100);
        Check(AnimationClip.Compile(ambient.Json, true).Id == ambient.Id && AnimationClip.Compile(pattern).Id == ambient.Id);
        Check(AnimationClip.Compile(pattern.Replace("42", "43")).Id != ambient.Id);
        for (int i = 1; i < puffs.Length; i++)
            Check(puffs[i].Ms - puffs[i - 1].Ms is >= 100 and <= 200 && puffs[i].Fx!.Particle != puffs[i - 1].Fx!.Particle);
        Reject(() => AnimationClip.Compile(pattern.Replace("A.ptc", "A.et")));
        Reject(() => AnimationClip.Compile(pattern.Replace("\"count\":6", "\"count\":63")));
        Reject(() => AnimationClip.Compile(pattern.Replace("\"maxGapMs\":200", "\"maxGapMs\":50")));
        Reject(() => AnimationClip.Compile(pattern.Replace("\"startMs\":100", "\"startMs\":3600000")));
        var before = CultureInfo.CurrentCulture;
        AnimationClip clip;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            clip = AnimationClip.Compile(input);
            Check(clip.Records.SequenceEqual(["T|Rock_01|{0123456789ABCDEF}Rocks/Example.xob|both",
                "K|0|0,4.25,-2,0,0,0|1|in", "K|1000|1,0,0,30,90,540|0.8|linear",
                "C|0|Start", "C|1100|Impact", "C|1100|Dust"]));
        }
        finally { CultureInfo.CurrentCulture = before; }
        Check(clip.DurationMs == 1100 && clip.Id == AnimationClip.Compile(clip.Json).Id);
        Check(clip.Export().Contains("static RST_TimelinePlayer Create()") &&
            AnimationClip.PlayerSource().Contains("class RST_TimelinePlayer") &&
            !AnimationClip.PlayerSource().Contains("Workbench"));
        Check(clip.Id != AnimationClip.Compile(input.Replace("4.25", "4.5")).Id);
        Check(AnimationClip.Compile("""{"name":"Signal","tracks":[],"cues":[{"ms":10,"name":"Done"}]}""").DurationMs == 10);
        foreach (var invalid in new[]
        {
            "{}", """{"name":"A","tracks":[]}""", """{"name":"A","tracks":[null]}""",
            """{"name":"A","tracks":[{"target":"a","keys":[{"ms":2,"p":[0,0,0]}]},{"target":"A","keys":[]}]}""",
            input.Replace("1000", "0"), input.Replace("1000", "-1"), input.Replace("1100", "3600001"),
            input.Replace("4.25", "1e100"), input.Replace("0.8", "0"), input.Replace("0,4.25,-2", "0,1"),
            input.Replace("Slope", "A;Print()"), input.Replace("Rocks/", "../"), input.Replace(".xob", ".et"),
            input.Replace("Rock_01", "a|b"), input.Replace("Start", "a\\\"b"), input.Replace("\"in\"", "\"random\""),
            input.Replace("\"p\":", "\"p\":[1,2,3],\"p\":"), input.Replace("\"keys\"", "\"keyz\""),
            input.Replace("1100,\"name\":\"Dust", "9,\"name\":\"Dust")
        }) Reject(() => AnimationClip.Compile(invalid));

        var solid = AnimationClip.Compile(input.Replace("\"keys\":", "\"solidAtEnd\":true,\"keys\":"));
        Check(solid.Records.First().EndsWith("|static") && solid.Id != clip.Id);
        Check(AnimationClip.Compile(solid.Json).Id == solid.Id);
        var legacyOff = AnimationClip.Compile(input.Replace("\"keys\":", "\"solidAtEnd\":false,\"keys\":"));
        Check(legacyOff.Id != clip.Id && legacyOff.Records[0].EndsWith(".xob"));
        var old = AnimationClip.Compile(input, stored: true);
        Check(old.Records[0] == legacyOff.Records[0] && old.Id != clip.Id);
        Check(AnimationClip.Compile(old.EditableJson).Records.SequenceEqual(old.Records));
        foreach (var (mode, suffix) in new[] { ("both","|both"), ("moving","|moving"), ("settled","|static"), ("off","") })
        {
            var json = input.Replace("\"tracks\":", $"\"collision\":\"{mode}\",\"tracks\":");
            var selected = AnimationClip.Compile(json);
            Check(selected.Records[0] == old.Records[0] + suffix);
            Check(AnimationClip.Compile(selected.Json).Id == selected.Id);
            var overridden = AnimationClip.Compile(json.Replace("\"keys\":", "\"collision\":\"off\",\"keys\":"));
            Check(overridden.Records[0] == old.Records[0]);
        }
        Reject(() => AnimationClip.Compile(input.Replace("\"keys\":", "\"collision\":\"never\",\"keys\":")));
        Reject(() => AnimationClip.Compile(input.Replace("\"tracks\":", "\"collision\":\"bad\",\"tracks\":")));
        Reject(() => AnimationClip.Compile(input.Replace("\"keys\":", "\"collision\":\"both\",\"solidAtEnd\":true,\"keys\":")));
        Reject(() => AnimationClip.Compile("""{"name":"N","tracks":[{"target":"A","collision":"both","keys":[{"ms":2,"p":[0,0,0]}]}]}"""));
        Check(AnimationClip.Compile("""{"name":"N","collision":"both","tracks":[{"target":"A","keys":[{"ms":2,"p":[0,0,0]}]}]}""").Records[0] == "T|A|-");
        Reject(() => AnimationClip.Compile("""{"name":"N","tracks":[{"target":"A","solidAtEnd":true,"keys":[{"ms":2,"p":[0,0,0]}]}]}"""));

        const string effect = """
        {"name":"Fx","tracks":[],"cues":[{"ms":100,"name":"Hit","fx":{"p":[1,0,2],"particle":"{0123456789ABCDEF}Particles/Dust.ptc","size":0.2,"sound":"{0123456789ABCDEF}Sounds/Rocks.acp","event":"SOUND_HIT"}}]}
        """;
        var fx = AnimationClip.Compile(effect);
        Check(fx.Records.Single() == "C|100|Hit|1,0,2|{0123456789ABCDEF}Particles/Dust.ptc|0.2|{0123456789ABCDEF}Sounds/Rocks.acp|SOUND_HIT|8000|-");
        Check(AnimationClip.Compile(fx.Json).Id == fx.Id);
        foreach (var bad in new[] { effect.Replace(".ptc", ".et"), effect.Replace(".acp", ".wav"),
            effect.Replace("SOUND_HIT", "BAD|NAME"), effect.Replace("0.2,", "0,"),
            effect.Replace("\"size\"", "\"target\":\"Missing\",\"size\""), effect.Replace(",\"event\":\"SOUND_HIT\"", "") })
            Reject(() => AnimationClip.Compile(bad));

        var id = Guid.NewGuid().ToString("N");
        AnimationCommand.Validate("play", clip.Id, null, null, [1, 2, 3], null);
        AnimationCommand.Validate("check", clip.Id, null, null, null, null);
        Reject(() => AnimationCommand.Validate("check", null, null, null, null, null));
        AnimationCommand.Validate("seek", null, id, 0, null, null);
        AnimationCommand.Validate("status", null, null, null, null, "SceneA");
        Reject(() => AnimationCommand.Validate("pause", null, null, null, null, null));
        Reject(() => AnimationCommand.Validate("play", clip.Id, id, null, null, null));
        Reject(() => AnimationCommand.Validate("seek", null, id, -1, null, null));
        Reject(() => AnimationCommand.Validate("stop", null, id, null, null, "SceneA"));
        Reject(() => AnimationCommand.Validate("seek", null, null, 100, null, "SceneA"));
        Reject(() => AnimationCommand.Validate("status", null, null, 10, null, null));
        Reject(() => AnimationCommand.Validate("play", clip.Id, null, null, [1, 2], null));
        var dir = Directory.CreateTempSubdirectory("rst-animation-");
        try
        {
            var output = JsonSerializer.SerializeToElement(clip.Save(dir.FullName));
            clip.Save(dir.FullName);
            string FileText(string name) => File.ReadAllText(output.GetProperty(name).GetString()!);
            Check(FileText("config") == clip.ConfigText() && FileText("config").Contains("m_vPosition 1 0 0"));
            Check(FileText("configMeta").Contains(output.GetProperty("resource").GetString()!));
            Check(FileText("definition").Contains("class RST_TimelineClip"));
            Check(fx.ConfigText().Contains("m_sEvent \"SOUND_HIT\"") && fx.ConfigText().Contains("m_fSize 0.2"));
            Check(legacyOff.ConfigText().Contains("   m_iCollision 4") && solid.ConfigText().Contains("   m_iCollision 3"));
            Check(old.ConfigText().Contains("   m_iCollision 4"));
            Check(AnimationClip.Read(dir.FullName, clip.Id).Id == clip.Id);
            old.Save(dir.FullName);
            Check(AnimationClip.Read(dir.FullName, old.Id).Records.SequenceEqual(old.Records));
            Reject(() => AnimationClip.Read(dir.FullName, "../invalid"));
            var path = Path.Combine(dir.FullName, "animations", clip.Id, "clip.json");
            File.WriteAllText(path, input.Replace("Slope", "Changed"));
            Reject(() => AnimationClip.Read(dir.FullName, clip.Id));
            Reject(() => clip.Save(dir.FullName));
            Check(File.ReadAllText(path).Contains("Changed"));
        }
        finally { dir.Delete(true); }
        Console.WriteLine("PASS animation wire format, timing, cues, export, validation, revisions and session guards");
    }
}
