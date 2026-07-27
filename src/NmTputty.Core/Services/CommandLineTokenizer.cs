using System.Text;

namespace NmTputty.Core.Services;

public static class CommandLineTokenizer
{
    public static IReadOnlyList<string> Tokenize(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return [];
        }

        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var tokenStarted = false;

        for (var index = 0; index < commandLine.Length; index++)
        {
            var character = commandLine[index];
            if (char.IsWhiteSpace(character) && !inQuotes)
            {
                if (tokenStarted)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }

                continue;
            }

            if (character == '"')
            {
                inQuotes = !inQuotes;
                tokenStarted = true;
                continue;
            }

            if (character == '\\' && index + 1 < commandLine.Length &&
                commandLine[index + 1] == '"')
            {
                current.Append('"');
                index++;
                tokenStarted = true;
                continue;
            }

            current.Append(character);
            tokenStarted = true;
        }

        if (inQuotes)
        {
            throw new FormatException("Extra PuTTY arguments contain an unmatched quote.");
        }

        if (tokenStarted)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}

