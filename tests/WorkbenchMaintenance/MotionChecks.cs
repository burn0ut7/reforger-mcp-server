using ReforgerMcp;

internal static class MotionChecks
{
    internal static void Run()
    {
        const string data = """
            RST1|{0123456789ABCDEF}Rocks/Example.xob|60|5
            0 500 3 789 179 0 0 1
            10 501 2 789 180 0 0 1
            30 503 0 789 -178 0 0 1
            50 505 1 789 -176 0 0 1
            90 509 3 789 -172 0 0 1
            """;
        static void Check(bool ok)
        {
            if (!ok) throw new Exception("Motion recording regression");
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException) { return; }
            throw new Exception("Invalid motion accepted");
        }
        var take = MotionTake.Parse(new StringReader(data), "Jump");
        var keys = take.Clip.Spec.Tracks.Single().Keys;
        Check(take.MaxGapMs == 40 && take.Samples == 5 && take.Origin.SequenceEqual([500f, 3, 789]) &&
            keys.Length == 3 && keys[1].Ms == 30 && keys[1].P[1] == -3 && keys[2].R![0] == 188 &&
            take.PositionErrorM < 0.00001 && take.AngleErrorDeg < 0.001 && take.Clip.Spec.Collision == "both");
        var trim = MotionTake.Parse(new StringReader(data), "Trim", fromMs: 9, toMs: 52, collision: "off");
        Check(trim.FirstMs == 10 && trim.Origin[0] == 501 && trim.Clip.DurationMs == 40 && trim.Clip.Spec.Collision == "off");
        var all = MotionTake.Parse(new StringReader(data), "All", positionTolerance: 0);
        Check(all.Clip.Spec.Tracks[0].Keys.Length == 5);
        var pole = MotionTake.Parse(new StringReader(data.Replace("179 0 0", "0 89 0").Replace("180 0 0", "180 89 180")), "Pole", toMs: 10);
        Check(pole.Clip.Spec.Tracks[0].Keys[1].R![1] == 91);
        foreach (var bad in new[] { data + "\nextra", data.Replace("60|5", "60|6"), data.Replace("10 501", "0 501"),
            data.Replace("501", "NaN"), data.Replace("RST1", "RST2"), data.Replace("789", "1e99") })
            Reject(() => MotionTake.Parse(new StringReader(bad), "Bad"));
        Reject(() => MotionTake.Read("relative.txt", "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(data), "Bad", fromMs: 89));
        Reject(() => MotionTake.Parse(new StringReader(data), "Bad", angleTolerance: float.NaN));
        var longTake = data.Split('\n')[0].TrimEnd().Replace("60|5", "60|513") + "\n"
            + string.Join("\n", Enumerable.Range(0, 513).Select(i => $"{i * 17} {i} 0 0 0 0 0 1"));
        Reject(() => MotionTake.Parse(new StringReader(longTake), "Full", positionTolerance: 0));
        Check(MotionTake.Parse(new StringReader(longTake), "Line").Clip.Spec.Tracks[0].Keys.Length == 2);
        const string vehicle = "{1234567890ABCDEF}Car/Blue.et";
        const string drive = """
            RST2|{0123456789ABCDEF}Car/Root.xob|60|4|{1234567890ABCDEF}Car/Blue.et|car
            0 0 0 0 0 0 0 1 0 0 0 0 0 1 0 0
            16 0 0 0 0 0 0 1 1 800 0 0 0 1 0 0
            33 0 0 0 0 0 0 1 1 1600 30 -10 0 2 100 0
            50 0 0 0 0 0 0 1 1 2000 50 -10 0 2 100 0
            """;
        var car = MotionTake.Parse(new StringReader(drive), "Blue", collision: "off").Clip;
        Check(car.Spec.Tracks[0].Vehicle == vehicle && car.Spec.Tracks[0].Mesh == null &&
            car.Spec.Tracks[0].Keys.Length == 4 && car.Spec.Tracks[0].Keys[2].Drive![3] == -10);
        Check(car.Records[0] == $"V|Recorded|{vehicle}|0|off" && car.ConfigText().Contains("m_aDrive { 1 1600 30 -10 0 2 100 0 }"));
        Check(AnimationClip.Compile(car.Json, true).Id == car.Id);
        const string actor = "{AABBCCDDEEFF1234}Characters/Example.et";
        var occupied = drive.Replace("RST2", "RST3").Replace("|car", "|car|2")
            + $"\nS|PilotCompartment|0|0|-1|{actor}\nS|Cargo|1|16|50|{actor}";
        var crash = string.Join("\n", occupied.Replace("RST3", "RST4").Split('\n').Select((row, i) =>
            i == 2 ? row + " 2 300 19000 -500 220 1000" : i is >= 1 and <= 4 ? row + " 0" : row));
        var impact = MotionTake.Parse(new StringReader(crash), "Crash", positionTolerance: 10, angleTolerance: 90).Clip;
        Check(impact.Spec.Tracks[0].Keys.Single(k => k.Ms == 16).Drive is [.., 2, 300, 19000, -500, 220, 1000]);
        Check(impact.ConfigText().Contains("2 300 19000 -500 220 1000 }") &&
            AnimationClip.Compile(impact.Json, true).Id == impact.Id);
        Check(!MotionTake.Parse(new StringReader(crash), "After", fromMs: 33).Clip.Spec.Tracks[0].Keys.Any(k => k.Drive?.Length == 14));
        Reject(() => MotionTake.Parse(new StringReader(crash.Replace("2 300 19000", "5 300 19000")), "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(crash.Replace("2 300 19000", "2 300 -12")), "Bad"));
        var seated = MotionTake.Parse(new StringReader(occupied), "Crew").Clip;
        Check(seated.Records[1] == $"S|PilotCompartment|0|0|-1|{actor}" &&
            seated.ConfigText().Contains("m_sSeat \"Cargo\"") && AnimationClip.Compile(seated.Json, true).Id == seated.Id);
        var trimmed = MotionTake.Parse(new StringReader(occupied), "Trim", fromMs: 16, toMs: 33).Clip;
        Check(trimmed.Spec.Tracks[0].Crew is [{ FromMs: 0, UntilMs: -1 }, { Index: 1, FromMs: 0, UntilMs: -1 }]);
        Check(MotionTake.Parse(new StringReader(occupied), "Shell", mesh: "{0123456789ABCDEF}Car/Root.xob").Clip.Spec.Tracks[0].Crew == null);
        var swap = occupied.Replace("Cargo|1", "PilotCompartment|0");
        Reject(() => MotionTake.Parse(new StringReader(swap), "Overlap"));
        Check(MotionTake.Parse(new StringReader(swap.Replace("|-1|", "|16|")), "Swap", fromMs: 16)
            .Clip.Spec.Tracks[0].Crew is [{ FromMs: 0, UntilMs: 34 }]);
        foreach (var invalid in new[] { "|16|16|", "|16|51|", "|16|x|" })
            Reject(() => MotionTake.Parse(new StringReader(occupied.Replace("|16|50|", invalid)), "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(occupied.Replace("Example.et", "Example.xob")), "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(occupied.Replace("|car|2", "|car|3")), "Bad"));
        Check(car.Spec.Tracks[0].Crew == null && !car.Json.Contains("\"crew\""));
        var flying = occupied.Replace("|car|2", "|heli|2").Replace("1600 30 -10", "324 100 0");
        var flight = MotionTake.Parse(new StringReader(flying), "Flight", fromMs: 33).Clip;
        Check(flight.Spec.Tracks[0].Keys[0].Drive is [1, 324, 100, 0, ..] &&
            flight.Spec.Tracks[0].Crew is [{ FromMs: 0 }, { FromMs: 0, UntilMs: 17 }] &&
            flight.ConfigText().Contains("m_aDrive { 1 324 100 0 0 2 100 0 }"));
        var retrofit = MotionTake.Parse(new StringReader(data), "Older", vehicle: vehicle, engine: "on").Clip;
        Check(retrofit.Records[0].EndsWith("|1|both") && retrofit.Spec.Tracks[0].Keys[0].Drive == null);
        var body = MotionTake.Parse(new StringReader(drive), "Shell", mesh: "{0123456789ABCDEF}Car/Root.xob").Clip;
        Check(body.Spec.Tracks[0].Vehicle == null && body.Spec.Tracks[0].Keys[1].Drive == null);
        Reject(() => MotionTake.Parse(new StringReader(drive.Replace(" 30 -10", " 110 -10")), "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(drive.Replace("Blue.et", "Blue.txt")), "Bad"));
        Reject(() => MotionTake.Parse(new StringReader(data), "Bad", engine: "on"));
        Reject(() => MotionTake.Parse(new StringReader(drive), "Bad", engine: "bad"));
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            MotionTools.Export(root);
            MotionTools.Export(root);
            var file = Path.Combine(root, "RST_Motion_123_0.txt");
            File.WriteAllText(file, data);
            Check(MotionTools.InProfile(root, "RST_Motion_123_0.txt") == file);
            Reject(() => MotionTools.InProfile(root, "../RST_Motion_123_0.txt"));
            Reject(() => MotionTools.InProfile(root, "file.txt"));
            var newest = Path.Combine(root, "RST_Motion_123_10.txt");
            File.WriteAllText(newest, drive);
            File.WriteAllText(Path.Combine(root, "RST_Motion_123_9.txt"), data);
            Check(MotionTools.Recent(root).First() == newest);
            Check(System.Text.Json.JsonSerializer.Serialize(MotionTools.Describe(newest)).Contains("Blue.et"));
            var manual = data.Split('\n')[0].Replace("60|5", "60|18001") + "\n" +
                string.Join("\n", Enumerable.Range(0, 18001).Select(i => $"{i * 17} {i} 2 3 0 0 0 1"));
            File.WriteAllText(newest, manual);
            Check(MotionTake.Read(newest, "Manual").LastMs == 306000);
            Check(System.Text.Json.JsonSerializer.Serialize(MotionTools.Describe(newest)).Contains("306000"));
            Reject(() => MotionTake.Parse(new StringReader(data.Replace("90 509", "660001 509")), "Bad"));
            var prefab = Directory.GetFiles(root, "MotionRecorder.et", SearchOption.AllDirectories).Single();
            Check(File.Exists(prefab + ".meta") && File.ReadAllText(prefab).Contains("m_aDropProps"));
            Check(MotionTools.ValidDropResource("{D7F69BF7D2DCA0A8}Prefabs/Props/Industrial/Pallets/Pallet_01.et"));
            Check(MotionTools.ValidDropResource("{A37F3027FD5051FD}Assets/Props/Industrial/Pallets/Pallet_01.xob"));
            Check(!MotionTools.ValidDropResource("{D7F69BF7D2DCA0A8}Prefabs/../Bad.et") &&
                !MotionTools.ValidDropResource("{D7F69BF7D2DCA0A8}Worlds/MotionLab.ent"));
            var input = File.ReadAllText(Directory.GetFiles(root, "chimeraInputCommon.conf", SearchOption.AllDirectories).Single());
            var panel = File.ReadAllText(Directory.GetFiles(root, "RST_MotionStudio.c", SearchOption.AllDirectories).Single());
            Check(input.Contains("keyboard:KC_F7") && input.Contains("Action RST_ToggleMotionStudio") &&
                input.Contains("ActionContext GlobalContext") && input.Contains("ActionRefs +{") &&
                !input.Contains("RST_StudioControls") && !panel.Contains(".ActivateContext(") &&
                panel.Contains("RST_CanShow()") && panel.Contains("AddActionListener(RST_TOGGLE") &&
                panel.Contains("RemoveActionListener(RST_TOGGLE") && !panel.Contains("Debug.KeyState"));
            Check(Directory.GetFiles(root, "RST_MotionStudio.layout", SearchOption.AllDirectories).Length == 1);
            Check(Directory.GetFiles(root, "RST_TimelinePlayer.c", SearchOption.AllDirectories).Length == 1);
            MotionTake.Read(file, "Jump").Save(root);
            Check(AnimationClip.Read(root, take.Clip.Id).Json == take.Clip.Json);
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine("Motion recorder checks passed.");
    }
}
