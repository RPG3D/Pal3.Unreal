using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pal3.Core.Command;
using Pal3.Core.Command.SceCommands;
using Pal3.Core;
using Pal3.Game.Command.Extensions;
using System.Text;

namespace Pal3.Runtime
{
    public sealed class Pal3CommandCodec(Pal3Profile profile)
    {
        private static readonly Regex ArgumentPattern = new("""\G\s*("(?:\\.|[^"\\])*"|[^\s"]+)""");
        private readonly Dictionary<string, Type> _commandTypes = new[] { typeof(SceneLoadCommand).Assembly, typeof(Pal3CommandCodec).Assembly }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && !type.IsAbstract && type.Name.EndsWith("Command", StringComparison.Ordinal) &&
                typeof(ICommand).IsAssignableFrom(type) && profile.Supports(type))
            .ToDictionary(type => type.Name, StringComparer.OrdinalIgnoreCase);

        public ICommand[] Parse(string text) =>
            text.Split('\n').Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .Select(ParseLine)
                .ToArray();

        internal ICommand ParseLine(string line)
        {
            var tokens = new List<string>();
            int offset = 0;
            foreach (Match match in ArgumentPattern.Matches(line))
            {
                string value = match.Groups[1].Value;
                tokens.Add(value.StartsWith('"') ? JsonSerializer.Deserialize<string>(value)! : value);
                offset += match.Length;
            }
            if (offset != line.Length || tokens.Count == 0 ||
                !_commandTypes.TryGetValue(tokens[0] + "Command", out Type? type))
            {
                throw new FormatException($"Invalid PAL3 command: {line}");
            }

            var constructor = type.GetConstructors()
                .SingleOrDefault(candidate => candidate.GetParameters().Length == tokens.Count - 1)
                ?? throw new FormatException($"Invalid PAL3 command arguments: {line}");

            object[] arguments = constructor.GetParameters()
                .Select((parameter, index) => ConvertArgument(tokens[index + 1], parameter.ParameterType))
                .ToArray();
            return (ICommand)constructor.Invoke(arguments);
        }

        private static object ConvertArgument(string value, Type type)
        {
            if (type == typeof(float))
            {
                return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number)
                    ? number : float.Parse(value, NumberStyles.Float, CultureInfo.CurrentCulture);
            }
            if (type.IsEnum) return Enum.Parse(type, value, ignoreCase: true);
            return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }

        public (ICommand[] Commands, SceneLoadCommand Scene) ParseSave(string content)
        {
            var commands = Parse(content);
            if (commands.Length == 0 || commands[0] is not ResetGameStateCommand ||
                commands.Skip(1).Any(command => command is ResetGameStateCommand))
            {
                throw new FormatException("The save must begin with one ResetGameState command.");
            }

            var scenes = commands.OfType<SceneLoadCommand>().ToArray();
            if (scenes.Length != 1 || commands.LastOrDefault(command => command is PlayerEnableInputCommand)
                    is not PlayerEnableInputCommand { Enable: 1 })
            {
                throw new FormatException("The save must identify one PAL3 scene and restore player input.");
            }
            if (commands.OfType<ActorSetWorldPositionCommand>()
                .Any(position => !float.IsFinite(position.XPosition) || !float.IsFinite(position.ZPosition)))
            {
                throw new FormatException("The save contains a non-finite actor position.");
            }
            return (commands, scenes[0]);
        }

        public string Format(ICommand command)
        {
            StringBuilder builder = new();
            Type type = command.GetType();

            builder.Append(type.Name[..^"Command".Length]);
            builder.Append(' ');

            foreach (var propertyInfo in type.GetProperties())
            {
                if (!profile.Supports(propertyInfo)) continue;
                object? value = propertyInfo.GetValue(command);
                string text = value switch
                {
                    string s when s.Length == 0 || s.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '"' }) >= 0
                        => JsonSerializer.Serialize(s),
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value?.ToString() ?? ""
                };
                builder.Append(text);
                builder.Append(' ');
            }

            return builder.ToString().TrimEnd();
        }
    }
}
