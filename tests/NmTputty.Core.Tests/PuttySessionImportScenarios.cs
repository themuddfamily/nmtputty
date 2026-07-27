using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class PuttySessionImportScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("PuTTY import decodes, sorts, and ignores defaults", MapsSessions),
        ("PuTTY import repairs invalid protocol and port metadata", RepairsMetadata),
        ("PuTTY import skips duplicate, malformed, and excess entries", SkipsUnsafeEntries),
        ("Terminal session import assigns a bounded backend", AssignsBackend),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void MapsSessions()
    {
        var result = new PuttySessionImportMapper().Map(
        [
            new PuttySessionSnapshot(
                "Zulu%20SSH",
                " zulu.example.test ",
                " operator ",
                "ssh",
                2222),
            new PuttySessionSnapshot(
                "alpha",
                "alpha.example.test",
                null,
                "telnet",
                23),
            new PuttySessionSnapshot(
                "Default%20Settings",
                string.Empty,
                string.Empty,
                "ssh",
                22),
        ]);

        Equal(2, result.Profiles.Count);
        Equal("alpha", result.Profiles[0].Name);
        Equal("Zulu SSH", result.Profiles[1].Name);
        Equal("zulu.example.test", result.Profiles[1].Host);
        Equal("operator", result.Profiles[1].Username);
        Equal(ConnectionProtocol.Ssh, result.Profiles[1].Protocol);
        Equal<int?>(2222, result.Profiles[1].Port);
        Equal(1, result.IgnoredDefaultSettings);
        True(result.Profiles.All(profile => !profile.AutoLoginEnabled));
        True(result.Profiles.All(profile => profile.TerminalBackendId is null));
    }

    private static void RepairsMetadata()
    {
        var result = new PuttySessionImportMapper().Map(
        [
            new PuttySessionSnapshot(
                "Future",
                "future.example.test",
                string.Empty,
                "999",
                70_000),
            new PuttySessionSnapshot(
                "Serial",
                "COM7",
                string.Empty,
                "serial",
                null),
        ]);

        var future = result.Profiles.Single(profile => profile.Name == "Future");
        var serial = result.Profiles.Single(profile => profile.Name == "Serial");
        Equal(ConnectionProtocol.Ssh, future.Protocol);
        Equal<int?>(null, future.Port);
        Equal(ConnectionProtocol.Serial, serial.Protocol);
        Equal(1, result.DefaultedProtocols);
        Equal(1, result.ClearedInvalidPorts);
    }

    private static void SkipsUnsafeEntries()
    {
        var unsafeResult = new PuttySessionImportMapper().Map(
        [
            new(
                "Duplicate",
                "one.example.test",
                string.Empty,
                "ssh",
                22),
            new(
                "%44uplicate",
                "two.example.test",
                string.Empty,
                "ssh",
                22),
            new(
                "Line%0ABreak",
                "three.example.test",
                string.Empty,
                "ssh",
                22),
        ]);
        Equal(1, unsafeResult.Profiles.Count);
        Equal(2, unsafeResult.SkippedEntries);

        var overflowResult = new PuttySessionImportMapper().Map(
            Enumerable.Range(
                    0,
                    JsonWorkspaceStore.MaximumProfiles + 2)
                .Select(index => new PuttySessionSnapshot(
                    $"Entry-{index}",
                    "example.test",
                    string.Empty,
                    "ssh",
                    22)));

        Equal(
            JsonWorkspaceStore.MaximumProfiles,
            overflowResult.Profiles.Count);
        Equal(1, overflowResult.SkippedEntries);
        Equal(
            overflowResult.Profiles.Count,
            overflowResult.Profiles
                .Select(profile => profile.PuttySessionName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count());
    }

    private static void AssignsBackend()
    {
        var result = new PuttySessionImportMapper().Map(
        [
            new PuttySessionSnapshot(
                "KiTTY%20Production",
                "kitty.example.test",
                "operator",
                "ssh",
                22),
        ],
        " KiTTY ");

        Equal("KiTTY", result.Profiles.Single().TerminalBackendId!);

        var thrown = false;
        try
        {
            _ = new PuttySessionImportMapper().Map(
                [],
                "invalid\nbackend");
        }
        catch (ArgumentException)
        {
            thrown = true;
        }

        True(thrown);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}', but received '{actual}'.");
        }
    }

    private static void True(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException(
                "Expected condition to be true.");
        }
    }
}
