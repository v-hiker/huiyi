namespace HuiYi.CommandLine;

/// The usage text, in English.
internal static class Help
{
    /// The overview printed by `huiyi help`.
    public const string General = """
        huiyi - the HuiYi command line

        Usage: huiyi [--data DIR] [--json] COMMAND [ARGS]

        Read (straight from the data folder, the app need not run):
          list [--group G] [--archived | --all] [--search TEXT] [--since YYYY-MM-DD] [--limit N]
          show ID
          transcript ID [--format md|txt|srt|vtt|json]
          notes ID [--format md|txt|json]
          search TEXT [--limit N]
          todos [ID] [--all]
          groups | templates
          export ID --format md|docx|html|html-images|txt|srt|vtt|json -o PATH
          audio ID

        Through the app (started in the background when it is not running, except by status, stop and follow):
          status
          start [--resume ID] | stop
          follow [--from-start]
          notes generate ID [--template T] [--no-wait]
          ask ID "QUESTION" | ask --group G "QUESTION"
          translate "TEXT" --to LANG [--from LANG]
          import FILE|URL [--title T] [--group G] [--keep-audio] [--notes]
          transcribe FILE [--format txt|srt|vtt|json]
          rename ID TITLE | move ID... --group G|none | archive ID... | restore ID... | delete ID... --yes
          todo done|undone ID INDEX
          group create NAME | group rename G NAME | group delete G

        Other: version, help. Run `huiyi COMMAND --help` for one command.

        ID is a full meeting id, a unique prefix, `latest` or `live`.
        Data folder: --data DIR or HUIYI_DATA. App to start: HUIYI_APP (.app, .dll or executable).
        --json prints one JSON document (streaming commands: one object per line).
        Exit codes: 0 ok, 1 failed, 2 usage error, 3 app not reachable, 4 not found.
        """;

    private static readonly Dictionary<string, string> Commands = new()
    {
        ["list"] = "list [--group G] [--archived | --all] [--search TEXT] [--since YYYY-MM-DD] [--limit N]\n"
            + "  Meetings, newest first: id, start, duration, group, title.",
        ["show"] = "show ID\n  One meeting's details.",
        ["transcript"] = "transcript ID [--format md|txt|srt|vtt|json]\n  The transcript (default txt).",
        ["notes"] = "notes ID [--format md|txt|json]\n  The meeting's notes (default md). Exit 4 when it has none.",
        ["search"] = "search TEXT [--limit N]\n  Matching lines across meetings.",
        ["todos"] = "todos [ID] [--all]\n  To-dos with meeting id and index; open ones unless --all.",
        ["groups"] = "groups\n  Groups: id, name, meeting count.",
        ["templates"] = "templates\n  Note templates: id, name.",
        ["export"] = "export ID --format md|docx|html|html-images|txt|srt|vtt|json -o PATH\n  Writes the file you name, nothing else.",
        ["audio"] = "audio ID\n  Local recording paths.",
        ["status"] = "status\n  Whether the app runs, whether it listens, the live meeting.",
        ["start"] = "start [--resume ID]\n  Start (or resume) listening; prints the meeting id.",
        ["stop"] = "stop\n  End listening.",
        ["follow"] = "follow [--from-start]\n  Stream live lines until the meeting ends or Ctrl-C.",
        ["notes.generate"] = "notes generate ID [--template T] [--no-wait] [--format md|txt|json]\n  Regenerate notes and print them.",
        ["ask"] = "ask ID \"QUESTION\"  |  ask --group G \"QUESTION\"\n  An AI answer about one meeting or a group.",
        ["translate"] = "translate \"TEXT\" --to LANG [--from LANG]\n  Translate with the app's translator.",
        ["import"] = "import FILE|URL [--title T] [--group G] [--keep-audio] [--notes]\n  Import media as a meeting; prints the new id.",
        ["transcribe"] = "transcribe FILE [--format txt|srt|vtt|json]\n  Recognize a file without saving a meeting.",
        ["rename"] = "rename ID TITLE", ["move"] = "move ID... --group G|none", ["archive"] = "archive ID...",
        ["restore"] = "restore ID...", ["delete"] = "delete ID... --yes\n  Removes the meetings and their recordings.",
        ["todo.done"] = "todo done ID INDEX", ["todo.undone"] = "todo undone ID INDEX",
        ["group.create"] = "group create NAME", ["group.rename"] = "group rename G NAME", ["group.delete"] = "group delete G",
    };

    /// The usage of one command (`list`, `notes.generate`), or the overview when the name is unknown.
    public static string For(string command) =>
        Commands.TryGetValue(command, out var text) ? "Usage: huiyi " + text : General;
}
