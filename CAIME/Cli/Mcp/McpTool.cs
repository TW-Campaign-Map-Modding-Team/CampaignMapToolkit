using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CAIME
{
    internal sealed class McpTool
    {
        private const string PositionalsProperty = "positionals";

        private static readonly Regex RequiredSentence = new Regex(@"(?<![\w])Required\.", RegexOptions.Compiled);
        private static readonly Regex OneOfList        = new Regex(@"One of:?\s+(?<values>[a-z0-9-]+(?:,\s*[a-z0-9-]+)*)", RegexOptions.Compiled);
        private static readonly Regex CommandLineDash  = new Regex(@"(?<![\w-])--(?=[a-z])", RegexOptions.Compiled);

        private static readonly string[] LayerOptions = { "layer", "source-layer", "as" };
        private static readonly string[] GameOptions  = { "game" };

        private readonly CliOptions _options;
        private readonly IReadOnlyDictionary<string, string> _optionDescriptions;
        private readonly Func<string[], int> _run;
        private readonly JObject _annotations;

        public McpTool(string name, string description, CliOptions options,
                       IReadOnlyDictionary<string, string> optionDescriptions, JObject annotations, Func<string[], int> run)
        {
            Name                = name;
            Description         = description.Replace("\r\n", "\n");
            _annotations        = annotations;
            _options            = options;
            _optionDescriptions = optionDescriptions;
            _run                = run;
        }

        public string Name { get; }
        public string Description { get; }

        public int Run(string[] args)
        {
            return _run(args);
        }

        public JObject Describe()
        {
            return new JObject
            {
                ["name"]        = Name,
                ["description"] = Description,
                ["inputSchema"] = BuildInputSchema(),
                ["annotations"] = _annotations,
            };
        }

        public JObject BuildInputSchema()
        {
            var properties = new JObject();
            foreach (var spec in _options.Specs)
            {
                properties[PropertyName(spec)] = BuildProperty(spec);
            }

            if (_options.MaxPositionals > 0)
            {
                properties[PositionalsProperty] = new JObject
                {
                    ["type"]        = "array",
                    ["items"]       = new JObject { ["type"] = "string" },
                    ["description"] = "Arguments that are not options, in the order the command takes them.",
                };
            }

            var schema = new JObject
            {
                ["type"]                 = "object",
                ["properties"]           = properties,
                ["additionalProperties"] = false,
            };

            var required = _options.Specs.Where(IsRequired).Select(PropertyName).ToList();
            if (required.Count > 0)
            {
                schema["required"] = new JArray(required);
            }

            return schema;
        }

        public bool TryBuildArguments(JObject arguments, out string[] args, out string error)
        {
            args  = null;
            error = null;

            var unknown = arguments?.Properties()
                .Select(p => p.Name)
                .FirstOrDefault(name => name != PositionalsProperty && FindSpec(name) == null);
            if (unknown != null)
            {
                error = $"Unknown argument '{unknown}'. Arguments: {string.Join(", ", ArgumentNames())}.";
                return false;
            }

            var built = new List<string>();

            if (TryReadPositionals(arguments, built, out error) == false)
            {
                return false;
            }

            foreach (var spec in _options.Specs)
            {
                var token = arguments?[PropertyName(spec)];
                if (token == null || token.Type == JTokenType.Null)
                {
                    continue;
                }

                if (TryAppendOption(spec, token, built, out error) == false)
                {
                    return false;
                }
            }

            args = built.ToArray();
            return true;
        }

        private static string PropertyName(string optionName)
        {
            return optionName.TrimStart('-');
        }

        private static string PropertyName(CliOptions.OptionSpec spec)
        {
            return PropertyName(spec.Name);
        }

        private IEnumerable<string> ArgumentNames()
        {
            var names = _options.Specs.Select(PropertyName);
            return _options.MaxPositionals > 0 ? names.Concat(new[] { PositionalsProperty }) : names;
        }

        private CliOptions.OptionSpec FindSpec(string propertyName)
        {
            return _options.Specs.FirstOrDefault(s => string.Equals(PropertyName(s), propertyName, StringComparison.OrdinalIgnoreCase));
        }

        private JObject BuildProperty(CliOptions.OptionSpec spec)
        {
            var property = new JObject();
            var allowed  = AllowedValues(spec);

            switch (spec.Kind)
            {
                case CliOptions.OptionKind.Flag:
                    property["type"] = "boolean";
                    break;
                case CliOptions.OptionKind.Value:
                    property["type"] = "string";
                    if (allowed != null)
                    {
                        property["enum"] = new JArray(allowed);
                    }

                    break;
                default:
                    var items = new JObject { ["type"] = "string" };
                    if (allowed != null)
                    {
                        items["enum"] = new JArray(allowed);
                    }

                    property["type"]  = "array";
                    property["items"] = items;
                    break;
            }

            property["description"] = ForAgents(RawDescription(spec));
            return property;
        }

        public static string ForAgents(string commandLineText)
        {
            return CommandLineDash.Replace(commandLineText, string.Empty);
        }

        private string RawDescription(CliOptions.OptionSpec spec)
        {
            return _optionDescriptions.TryGetValue(spec.Name, out var description) ? description : string.Empty;
        }

        private bool IsRequired(CliOptions.OptionSpec spec)
        {
            return RequiredSentence.IsMatch(RawDescription(spec));
        }

        private string[] AllowedValues(CliOptions.OptionSpec spec)
        {
            if (spec.Kind == CliOptions.OptionKind.Flag)
            {
                return null;
            }

            var listed = OneOfList.Match(RawDescription(spec));
            if (listed.Success)
            {
                return listed.Groups["values"].Value.Split(',').Select(v => v.Trim()).ToArray();
            }

            var name = PropertyName(spec);
            if (LayerOptions.Contains(name))
            {
                return CliNames.AllLayers.Select(CliNames.Layer).ToArray();
            }

            return GameOptions.Contains(name) ? CliNames.AllGames.Select(CliNames.Game).ToArray() : null;
        }

        private static bool TryReadPositionals(JObject arguments, List<string> built, out string error)
        {
            error = null;

            var token = arguments?[PositionalsProperty];
            if (token == null || token.Type == JTokenType.Null)
            {
                return true;
            }

            if (TryReadStrings(PositionalsProperty, token, out var values, out error) == false)
            {
                return false;
            }

            built.AddRange(values);
            return true;
        }

        private static bool TryAppendOption(CliOptions.OptionSpec spec, JToken token, List<string> built, out string error)
        {
            error = null;
            var name = PropertyName(spec);

            switch (spec.Kind)
            {
                case CliOptions.OptionKind.Flag:
                    if (token.Type != JTokenType.Boolean)
                    {
                        error = $"Argument '{name}' must be true or false.";
                        return false;
                    }

                    if (token.Value<bool>())
                    {
                        built.Add(spec.Name);
                    }

                    return true;

                case CliOptions.OptionKind.Value:
                    if (TryReadScalar(token, out var value) == false)
                    {
                        error = $"Argument '{name}' must be a single string.";
                        return false;
                    }

                    built.Add(spec.Name);
                    built.Add(value);
                    return true;

                default:
                    if (TryReadStrings(name, token, out var values, out error) == false)
                    {
                        return false;
                    }

                    foreach (var item in values)
                    {
                        built.Add(spec.Name);
                        built.Add(item);
                    }

                    return true;
            }
        }

        private static bool TryReadStrings(string name, JToken token, out List<string> values, out string error)
        {
            values = new List<string>();
            error  = null;

            var items = token is JArray array ? array.ToList() : new List<JToken> { token };
            foreach (var item in items)
            {
                if (TryReadScalar(item, out var text) == false)
                {
                    error = $"Argument '{name}' must be a list of strings.";
                    return false;
                }

                values.Add(text);
            }

            return true;
        }

        private static bool TryReadScalar(JToken token, out string text)
        {
            text = null;

            switch (token.Type)
            {
                case JTokenType.String:
                    text = token.Value<string>();
                    return true;
                case JTokenType.Integer:
                case JTokenType.Float:
                    text = Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture);
                    return true;
                default:
                    return false;
            }
        }
    }
}
