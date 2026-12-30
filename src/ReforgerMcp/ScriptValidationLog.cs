using System.Text.RegularExpressions;

namespace ReforgerMcp;

// The command line and NET API both invoke Workbench's script configuration validator.
// The CLI logs other startup and shutdown errors. Only the explicitly delimited validation
// cycle describes the requested check. A partial log, extra cycle or contradictory exit fails closed.
internal static partial class ScriptValidationLog
{
    [GeneratedRegex(@"^\s*\d+:\d+:\d+\.\d+\s+SCRIPT\s+:\s*Validating script for configuration (\w+)\.\.\.\s*$")]
    private static partial Regex Begin();
    [GeneratedRegex(@"^\s*\d+:\d+:\d+\.\d+\s+SCRIPT\s+:\s*Script validation (successful|failed)\.\s*$")]
    private static partial Regex End();
    [GeneratedRegex(@"^\s*\d+:\d+:\d+\.\d+\s+SCRIPT\s+\(([EW])\):\s*(.*)$")]
    private static partial Regex Diagnostic();
    [GeneratedRegex(@"^(.+)\((\d+)\):\s*(?:error|warning):\s*(.*)$")]
    private static partial Regex Location();

    internal static Validation Parse(string log, int exit, string configuration, ScriptSnapshot snapshot, int maximum)
    {
        var paths = snapshot.Files.ToLookup(f => f.Relative, ScriptInput.Paths);
        var projects = snapshot.Projects.ToDictionary(p => p.Guid);
        List<ScriptDiagnostic> errors = [], warnings = [];
        int errorCount = 0, warningCount = 0;
        bool started = false;
        bool? success = null;
        using var reader = new StringReader(log);
        while (reader.ReadLine() is { } line)
        {
            if (Begin().Match(line) is { Success: true } begin)
            {
                if (started || begin.Groups[1].Value != configuration)
                    throw new InvalidDataException("Unexpected or repeated script validation configuration.");
                started = true;
                continue;
            }
            if (End().Match(line) is { Success: true } end)
            {
                if (!started || success.HasValue) throw new InvalidDataException("Unexpected script validation end.");
                success = end.Groups[1].Value == "successful";
                continue;
            }
            if (!started || success.HasValue || Diagnostic().Match(line) is not { Success: true } row) continue;
            bool error = row.Groups[1].Value == "E";
            if (error) errorCount++; else warningCount++;
            var output = error ? errors : warnings;
            if (output.Count >= maximum) continue;
            string message = row.Groups[2].Value;
            string? path = null, addon = null;
            int? number = null;
            if (Location().Match(message) is { Success: true } location)
            {
                path = location.Groups[1].Value;
                if (int.TryParse(location.Groups[2].Value, out int parsed)) number = parsed;
                message = location.Groups[3].Value;
                var matches = paths[path.Replace('/', '\\')].Take(2).ToArray();
                if (matches.Length == 1)
                {
                    path = matches[0].Path;
                    addon = projects[matches[0].Guid].Id;
                }
            }
            output.Add(new(error ? "error" : "warning", path, number, addon, message[..Math.Min(message.Length, 2000)]));
        }
        if (!started || !success.HasValue || exit != (success.Value ? 0 : -1) || success.Value && errorCount != 0)
            throw new InvalidDataException($"Unverified {configuration} validation result (exit {exit}).");
        return new(success.Value, errorCount, warningCount, [.. errors.Concat(warnings).Take(maximum)]);
    }
}
