using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CAIME
{
    internal static class McpToolCatalog
    {
        private const string ArgumentsNote =
            "Arguments are this command's options without the leading dashes: 'map' is --map, 'hex' is --hex, " +
            "a flag is true or false and a repeatable option is a list. The command-line usage below shows the full grammar.";

        private static readonly Regex OptionLine = new Regex(
            @"^  (?<names>-[^\s,]+(?:,\s+-[^\s,]+)*)(?:\s+<[^>]*>)?\s+(?<description>\S.*)$",
            RegexOptions.Compiled);

        public static IReadOnlyList<McpTool> Create()
        {
            var tools = new List<McpTool>
            {
                CreateTaskTool("process", "Process a campaign map: generate the game's processed data files.", CliRunner.ProcessTaskFlags, CliRunner.RunProcess),
                CreateTaskTool("validate", "Validate one or more layers of a campaign map.", CliRunner.ValidateTaskFlags, CliRunner.RunValidate),
            };

            tools.AddRange(CliRunner.AllCommands.Select(CreateCommandTool));
            return tools;
        }

        public static IReadOnlyDictionary<string, string> ParseOptionDescriptions(string help)
        {
            var entries      = new List<KeyValuePair<string[], List<string>>>();
            var continuation = new string(' ', 29);
            List<string> current = null;

            foreach (var line in help.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var match = OptionLine.Match(line);
                if (match.Success)
                {
                    current = new List<string> { match.Groups["description"].Value.TrimEnd() };
                    var names = match.Groups["names"].Value.Split(',').Select(n => n.Trim()).ToArray();
                    entries.Add(new KeyValuePair<string[], List<string>>(names, current));
                }
                else if (current != null && line.StartsWith(continuation, StringComparison.Ordinal) && line.Trim().Length > 0)
                {
                    current.Add(line.Trim());
                }
                else
                {
                    current = null;
                }
            }

            var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                foreach (var name in entry.Key)
                {
                    descriptions[name] = string.Join(" ", entry.Value);
                }
            }

            return descriptions;
        }

        private static McpTool CreateCommandTool(CliCommand command)
        {
            var help = command.BuildHelp();

            return new McpTool(
                command.Name,
                $"{command.Summary}\n\n{ArgumentsNote}\n\n{help}",
                command.CreateOptions(),
                ParseOptionDescriptions(help),
                command.Run);
        }

        private static McpTool CreateTaskTool(string name, string summary, IReadOnlyList<KeyValuePair<string, string>> taskFlags, Func<string[], int> run)
        {
            var options = new CliOptions()
                .Value(MapCommand.MapOption, "-m")
                .Flag("--all");

            var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [MapCommand.MapOption] = "Path to the project's map .hex file.",
                ["--all"]              = "Run every task, in a sensible order. Cannot be combined with individual tasks.",
            };

            var help = new StringBuilder();
            help.AppendLine($"{summary} Pass --all or at least one of the task flags below.");
            help.AppendLine();
            help.AppendLine(ArgumentsNote);
            help.AppendLine();
            help.AppendLine("TASKS:");

            foreach (var flag in taskFlags)
            {
                options.Flag(flag.Key);
                descriptions[flag.Key] = flag.Value;
                help.AppendLine($"  {flag.Key.PadRight(20)} {flag.Value}");
            }

            return new McpTool(name, help.ToString().TrimEnd(), options, descriptions, run);
        }
    }
}
