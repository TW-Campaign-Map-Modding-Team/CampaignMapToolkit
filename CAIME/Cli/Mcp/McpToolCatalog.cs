using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CAIME
{
    internal static class McpToolCatalog
    {
        private sealed class Behaviour
        {
            public bool ReadOnly;
            public bool Destructive;
            public bool Idempotent;
        }

        private static readonly Behaviour ReadsOnly       = new Behaviour { ReadOnly = true, Idempotent = true };
        private static readonly Behaviour OverwritesData  = new Behaviour { Destructive = true, Idempotent = true };
        private static readonly Behaviour DeletesOrChains = new Behaviour { Destructive = true };
        private static readonly Behaviour WritesFiles     = new Behaviour { Idempotent = true };

        private static readonly Dictionary<string, Behaviour> Behaviours = new Dictionary<string, Behaviour>
        {
            ["process"]       = WritesFiles,
            ["validate"]      = ReadsOnly,
            ["create"]        = DeletesOrChains,
            ["paint"]         = OverwritesData,
            ["erase"]         = OverwritesData,
            ["line"]          = OverwritesData,
            ["fill"]          = OverwritesData,
            ["pick"]          = ReadsOnly,
            ["fill-swatches"] = WritesFiles,
            ["import-layer"]  = OverwritesData,
            ["export-layer"]  = WritesFiles,
            ["query"]         = ReadsOnly,
            ["config"]        = WritesFiles,
            ["batch"]         = DeletesOrChains,
        };

        private static readonly Regex OptionLine = new Regex(
            @"^  (?<names>-[^\s,]+(?:,\s+-[^\s,]+)*)(?:\s+<[^>]*>)?\s+(?<description>\S.*)$",
            RegexOptions.Compiled);

        private static readonly Regex SectionHeader = new Regex(@"^[A-Z][A-Z ]*:$", RegexOptions.Compiled);

        private const string UsageSection    = "USAGE:";
        private const string OptionsSection  = "OPTIONS:";
        private const string ExamplesSection = "EXAMPLES:";

        private static readonly string[] DroppedSections = { UsageSection, OptionsSection, ExamplesSection };

        public static IReadOnlyList<McpTool> Create()
        {
            var tools = new List<McpTool>
            {
                CreateTaskTool("process", "Process a campaign map: generate the game's processed data files.", CliRunner.ProcessTaskFlags, CliRunner.RunProcess),
                CreateTaskTool("validate", "Validate one or more layers of a campaign map. Fails when a layer has problems.", CliRunner.ValidateTaskFlags, CliRunner.RunValidate),
            };

            tools.AddRange(CliRunner.AllCommands.Select(CreateCommandTool));
            return tools;
        }

        public static IReadOnlyDictionary<string, string> ParseOptionDescriptions(string help)
        {
            var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in ReadOptionEntries(help).ToList())
            {
                foreach (var name in entry.Names)
                {
                    descriptions[name] = string.Join(" ", entry.Lines);
                }
            }

            return descriptions;
        }

        public static string DescribeForAgents(string summary, IEnumerable<string> usage, string help, bool takesPositionals)
        {
            var text = new StringBuilder();
            text.AppendLine(summary);
            text.AppendLine();
            text.AppendLine("Forms (each option is an argument named without its dashes, followed by its value" +
                            (takesPositionals ? "; words that are not options go in positionals):" : "):"));

            foreach (var form in usage)
            {
                text.AppendLine($"  {McpTool.ForAgents(form)}");
            }

            var notes = ReadNotes(help);
            if (notes.Length > 0)
            {
                text.AppendLine();
                text.Append(McpTool.ForAgents(notes));
            }

            return text.ToString().TrimEnd();
        }

        private sealed class OptionEntry
        {
            public string[]     Names;
            public List<string> Lines;
        }

        private static IEnumerable<OptionEntry> ReadOptionEntries(string help)
        {
            var continuation = new string(' ', 29);
            OptionEntry current = null;

            foreach (var line in SplitLines(help))
            {
                var match = OptionLine.Match(line);
                if (match.Success)
                {
                    current = new OptionEntry
                    {
                        Names = match.Groups["names"].Value.Split(',').Select(n => n.Trim()).ToArray(),
                        Lines = new List<string> { match.Groups["description"].Value.TrimEnd() },
                    };

                    yield return current;
                }
                else if (current != null && line.StartsWith(continuation, StringComparison.Ordinal) && line.Trim().Length > 0)
                {
                    current.Lines.Add(line.Trim());
                }
                else
                {
                    current = null;
                }
            }
        }

        private static string ReadNotes(string help)
        {
            var notes             = new StringBuilder();
            var continuation      = new string(' ', 29);
            var section           = string.Empty;
            var previousWasOption = false;
            var pendingBlank      = false;

            foreach (var line in SplitLines(help).Skip(1))
            {
                if (SectionHeader.IsMatch(line))
                {
                    section           = line;
                    previousWasOption = false;
                    pendingBlank      = false;

                    if (DroppedSections.Contains(section) == false)
                    {
                        if (notes.Length > 0)
                        {
                            notes.AppendLine();
                        }

                        notes.AppendLine(line);
                    }

                    continue;
                }

                if (section == UsageSection || section == ExamplesSection)
                {
                    continue;
                }

                if (section == OptionsSection)
                {
                    if (OptionLine.IsMatch(line))
                    {
                        previousWasOption = true;
                        continue;
                    }

                    if (previousWasOption && line.StartsWith(continuation, StringComparison.Ordinal) && line.Trim().Length > 0)
                    {
                        continue;
                    }

                    previousWasOption = false;

                    if (line.Trim().Length == 0)
                    {
                        pendingBlank = true;
                        continue;
                    }

                    if (pendingBlank && notes.Length > 0)
                    {
                        notes.AppendLine();
                    }

                    pendingBlank = false;
                }

                notes.AppendLine(line);
            }

            return notes.ToString().Trim('\r', '\n').TrimEnd();
        }

        private static string[] SplitLines(string text)
        {
            return text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }

        private static McpTool CreateCommandTool(CliCommand command)
        {
            var help    = command.BuildHelp();
            var options = command.CreateOptions();

            return new McpTool(
                command.Name,
                DescribeForAgents(command.Summary, command.Usage, help, options.MaxPositionals > 0),
                options,
                ParseOptionDescriptions(help),
                Annotate(command.Name),
                command.Run);
        }

        private static McpTool CreateTaskTool(string name, string summary, IReadOnlyList<KeyValuePair<string, string>> taskFlags, Func<string[], int> run)
        {
            var options = new CliOptions()
                .Value(MapCommand.MapOption, "-m")
                .Flag("--all");

            var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [MapCommand.MapOption] = "Path to the project's map .hex file. Required.",
                ["--all"]              = "Run every task, in a sensible order. Cannot be combined with individual tasks.",
            };

            var help = new StringBuilder();
            help.AppendLine($"{summary} Pass all, or at least one of the task arguments below, set to true.");
            help.AppendLine();
            help.AppendLine("Tasks:");

            foreach (var flag in taskFlags)
            {
                options.Flag(flag.Key);
                descriptions[flag.Key] = flag.Value;
                help.AppendLine($"  {McpTool.ForAgents(flag.Key).PadRight(18)} {flag.Value}");
            }

            return new McpTool(name, help.ToString().TrimEnd(), options, descriptions, Annotate(name), run);
        }

        private static JObject Annotate(string toolName)
        {
            var behaviour = Behaviours[toolName];
            var annotations = new JObject
            {
                ["readOnlyHint"]  = behaviour.ReadOnly,
                ["openWorldHint"] = false,
            };

            if (behaviour.ReadOnly == false)
            {
                annotations["destructiveHint"] = behaviour.Destructive;
                annotations["idempotentHint"]  = behaviour.Idempotent;
            }

            return annotations;
        }
    }
}
