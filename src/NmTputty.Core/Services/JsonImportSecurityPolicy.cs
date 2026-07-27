using System.Text.Json.Nodes;

namespace NmTputty.Core.Services;

internal static class JsonImportSecurityPolicy
{
    public static void RejectSecretFields(
        JsonNode node,
        string formatDescription)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatDescription);

        if (node is JsonObject objectNode)
        {
            foreach (var property in objectNode)
            {
                if (LooksSecret(property.Key))
                {
                    throw new InvalidDataException(
                        $"Secret-like field '{property.Key}' is not " +
                        $"permitted in {formatDescription}.");
                }

                if (property.Value is not null)
                {
                    RejectSecretFields(
                        property.Value,
                        formatDescription);
                }
            }

            return;
        }

        if (node is JsonArray arrayNode)
        {
            foreach (var item in arrayNode)
            {
                if (item is not null)
                {
                    RejectSecretFields(item, formatDescription);
                }
            }
        }
    }

    private static bool LooksSecret(string propertyName)
    {
        var normalized = propertyName
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

        return normalized.Contains(
                   "password",
                   StringComparison.Ordinal) ||
            normalized.Contains(
                "secret",
                StringComparison.Ordinal) ||
            normalized.EndsWith(
                "token",
                StringComparison.Ordinal) ||
            normalized is
                "credentialblob" or
                "credentialvalue" or
                "privatekeycontents";
    }
}
