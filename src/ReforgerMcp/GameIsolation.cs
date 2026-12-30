using System.Text.RegularExpressions;

namespace ReforgerMcp;

// Arguments that keep a named instance's server and clients apart from other editors'.
// The stock plugins append their "parameters" setting last, and the engine uses the last value of a repeated option.
internal static partial class GameIsolation
{
    internal const string Marker = "reforgerMcp";
    [GeneratedRegex("\\s*-reforgerMcp \\S+(?: -nothrow)?(?: -window -nofocus -forceupdate)?(?: -addonsDir \"[^\"]*\")? -profile \"[^\"]*\"(?: -(?:addr|client) 127\\.0\\.0\\.1:[0-9]+)?")] private static partial Regex Managed();
    [GeneratedRegex("-addonsDir[ =](?:\"([^\"]*)\"|(\\S+))", RegexOptions.IgnoreCase)] private static partial Regex AddonFolders();

    internal static string Apply(string parameters, ManagedInstance instance, string profile, string? option, int port, string? editorAddons = null)
    {
        VisibleServer.CheckArguments(parameters);
        var own = Managed().Replace(parameters, "").Trim();
        // The stock plugins pass the editor's folders without quotes, so a path with a space ends early and the game
        // stops at a "Missing Addon" dialog. Saved settings can also lack the folder of a new project.
        var saved = AddonFolders().Matches(own).LastOrDefault();
        var folders = $"{editorAddons},{saved?.Groups[1].Value}{saved?.Groups[2].Value}".Replace('\\', '/').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase);
        var addons = string.IsNullOrEmpty(editorAddons) ? "" : $" -addonsDir \"{string.Join(',', folders)}\"";
        var added = $"-{Marker} {instance.Name} {GameWindows.NoThrow}{(profile == "server" ? "" : " " + GameWindows.Background)}{addons} -profile \"{Path.Combine(instance.Directory, profile).Replace('\\', '/')}\"" +
            (option is null ? "" : $" -{option} 127.0.0.1:{port}");
        return own.Length == 0 ? added : own + " " + added;
    }

    // For editors without a name, whose other launch settings stay as they are.
    internal static string Quiet(string parameters, bool client)
    {
        VisibleServer.CheckArguments(parameters);
        var present = parameters.Split(' ');
        var added = (client ? GameWindows.NoThrow + " " + GameWindows.Background : GameWindows.NoThrow).Split(' ').Except(present, StringComparer.OrdinalIgnoreCase);
        return string.Join(' ', added.Prepend(parameters)).Trim();
    }
}
