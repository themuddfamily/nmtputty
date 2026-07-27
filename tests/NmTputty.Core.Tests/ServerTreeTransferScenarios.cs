using System.Text.Json;
using System.Text.Json.Nodes;
using NmTputty.Core.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class ServerTreeTransferScenarios
{
    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        ("Server tree transfer excludes workspace state", ExcludesWorkspaceState),
        ("Server tree transfer imports an empty tree", ImportsEmptyTree),
        ("Server tree sort and sidebar fixture is valid", ImportsSortAndSidebarFixture),
        ("Server tree duplicate-session fixture is valid", ImportsDuplicateSessionFixture),
        ("Server tree transfer disarms imported automatic login", DisarmsAutomaticLogin),
        ("Server tree transfer rejects secret-like fields", RejectsSecretFields),
        ("Server tree transfer rejects unknown fields", RejectsUnknownFields),
        ("Server tree transfer rejects newer versions", RejectsNewerVersion),
        ("Server tree transfer enforces item bounds", EnforcesItemBounds),
        ("Server tree transfer enforces workspace string bounds", EnforcesStringBounds),
        ("Server tree transfer bounds encoded output", EnforcesEncodedOutputBound),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void ExcludesWorkspaceState()
    {
        var document = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "Auto login metadata",
                    Host = "example.net",
                    AutoLoginEnabled = true,
                    AutoLoginDelaySeconds = 2.5,
                },
            ],
            OpenProfileIds = [Guid.NewGuid()],
            OpenSessions =
            [
                new OpenSessionState
                {
                    Id = Guid.NewGuid(),
                    ProfileId = Guid.NewGuid(),
                    Title = "Must not be exported",
                },
            ],
            ShellPreferences = new ShellPreferences
            {
                ShowToolbar = false,
            },
        };
        var json = new ServerTreeTransferService().Export(
            document,
            DateTimeOffset.UnixEpoch);
        var root = JsonNode.Parse(json)!.AsObject();
        var payload = root["payload"]!.AsObject();
        var transferredProfile = payload["profiles"]![0]!.AsObject();

        Equal(
            ServerTreeTransferService.FormatName,
            root["format"]!.GetValue<string>());
        Equal(
            "1970-01-01T00:00:00.0000000+00:00",
            root["exportedAt"]!.GetValue<string>());
        True(!root.ContainsKey("openSessions"));
        True(!root.ContainsKey("openProfileIds"));
        True(!root.ContainsKey("shellPreferences"));
        True(!json.Contains("Must not be exported", StringComparison.Ordinal));
        True(!transferredProfile["autoLoginEnabled"]!.GetValue<bool>());
        True(!json.Contains("password", StringComparison.OrdinalIgnoreCase));
        True(document.Profiles.Single().AutoLoginEnabled);

        var imported = new ServerTreeTransferService().Import(json);
        True(!imported.Profiles.Single().AutoLoginEnabled);
        Equal(2.5, imported.Profiles.Single().AutoLoginDelaySeconds);
    }

    private static void ImportsEmptyTree()
    {
        var service = new ServerTreeTransferService();
        var json = service.Export(
            new WorkspaceDocument(),
            DateTimeOffset.UnixEpoch);
        var imported = service.Import(json);
        var node = JsonSerializer.SerializeToNode(
            imported,
            new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }) as JsonObject;

        True(node is not null);
        Equal(0, (node!["folders"] as JsonArray)!.Count);
        Equal(0, (node["profiles"] as JsonArray)!.Count);
        Equal(0, imported.OpenSessions.Count);
        Equal(0, imported.OpenProfileIds.Count);
        True(imported.DockLayout is null);
    }

    private static void ImportsSortAndSidebarFixture()
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "fixtures",
            "server-tree",
            "sort-and-sidebar.nmtptree.json");
        True(File.Exists(path));

        var imported = new ServerTreeTransferService().Import(
            File.ReadAllText(path));
        Equal(3, imported.Folders.Count);
        Equal(5, imported.Profiles.Count);

        var alpha = imported.Folders.Single(
            folder => folder.Name == "Alpha Team");
        var delta = imported.Folders.Single(
            folder => folder.Name == "Delta Team");
        Equal<Guid?>(alpha.Id, delta.ParentId);
        True(alpha.IsExpanded);
        True(!delta.IsExpanded);
        Equal(
            2,
            imported.Profiles.Count(profile => profile.FolderId == alpha.Id));
        Equal(
            1,
            imported.Profiles.Count(profile => profile.FolderId == delta.Id));
        True(imported.Profiles.All(profile => !profile.AutoLoginEnabled));
    }

    private static void ImportsDuplicateSessionFixture()
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "fixtures",
            "server-tree",
            "duplicate-session.nmtptree.json");
        True(File.Exists(path));

        var imported = new ServerTreeTransferService().Import(
            File.ReadAllText(path));
        Equal(0, imported.Folders.Count);
        Equal(1, imported.Profiles.Count);

        var profile = imported.Profiles.Single();
        Equal("Duplicate Loopback", profile.Name);
        Equal("127.0.0.1", profile.Host);
        Equal(ConnectionProtocol.Raw, profile.Protocol);
        Equal<int?>(62530, profile.Port);
        Equal("putty", profile.TerminalBackendId);
        Equal("_SLEEP:200\nDUPLICATE-STARTUP\r\n", profile.StartupScript);
        True(!profile.AutoLoginEnabled);
        True(!profile.AutoReconnect);
    }

    private static void DisarmsAutomaticLogin()
    {
        var service = new ServerTreeTransferService();
        var document = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "Imported",
                    Host = "imported.example.net",
                },
            ],
        };
        var root = JsonNode.Parse(service.Export(document))!.AsObject();
        var profile = root["payload"]!["profiles"]![0]!.AsObject();
        profile["autoLoginEnabled"] = true;
        profile["autoLoginDelaySeconds"] = 999;

        var imported = service.Import(root.ToJsonString());
        var importedProfile = imported.Profiles.Single();
        True(!importedProfile.AutoLoginEnabled);
        Equal(
            ConnectionProfile.MaximumAutoLoginDelaySeconds,
            importedProfile.AutoLoginDelaySeconds);
    }

    private static void RejectsSecretFields()
    {
        const string json =
            """
            {
              "format": "NmTputty.ServerTree",
              "version": 1,
              "payload": {
                "folders": [],
                "profiles": [
                  {
                    "id": "7d61adc0-42ae-42aa-9872-bfc2ff8bd788",
                    "password": "must-not-import"
                  }
                ]
              }
            }
            """;

        True(Throws<InvalidDataException>(
            () => new ServerTreeTransferService().Import(json)));
    }

    private static void RejectsNewerVersion()
    {
        const string json =
            """
            {
              "format": "NmTputty.ServerTree",
              "version": 2,
              "payload": {
                "folders": [],
                "profiles": []
              }
            }
            """;

        True(Throws<UnsupportedServerTreeTransferVersionException>(
            () => new ServerTreeTransferService().Import(json)));
    }

    private static void RejectsUnknownFields()
    {
        var service = new ServerTreeTransferService();
        var document = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "Known",
                    Host = "known.example.test",
                },
            ],
        };

        var root = JsonNode.Parse(service.Export(document))!.AsObject();
        root["futureEnvelopeField"] = true;
        True(Throws<InvalidDataException>(
            () => service.Import(root.ToJsonString())));

        root = JsonNode.Parse(service.Export(document))!.AsObject();
        var profile = root["payload"]!["profiles"]![0]!.AsObject();
        profile["futureProfileField"] = true;
        True(Throws<InvalidDataException>(
            () => service.Import(root.ToJsonString())));
    }

    private static void EnforcesItemBounds()
    {
        var folders = new JsonArray();
        for (var index = 0;
             index <= ServerTreeTransferService.MaximumFolders;
             index++)
        {
            folders.Add(new JsonObject());
        }

        var envelope = new JsonObject
        {
            ["format"] = ServerTreeTransferService.FormatName,
            ["version"] = ServerTreeTransferService.CurrentVersion,
            ["payload"] = new JsonObject
            {
                ["folders"] = folders,
                ["profiles"] = new JsonArray(),
            },
        };

        True(Throws<InvalidDataException>(
            () => new ServerTreeTransferService().Import(
                envelope.ToJsonString())));
    }

    private static void EnforcesStringBounds()
    {
        var service = new ServerTreeTransferService();
        var document = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "Imported",
                    Host = "imported.example.test",
                },
            ],
        };
        var root = JsonNode.Parse(service.Export(document))!.AsObject();
        var profile = root["payload"]!["profiles"]![0]!.AsObject();
        profile["name"] = new string(
            'n',
            JsonWorkspaceStore.MaximumNameCharacters + 1);

        True(Throws<InvalidDataException>(
            () => service.Import(root.ToJsonString())));

        document.Profiles[0].Name = "Line one\nLine two";
        True(Throws<InvalidDataException>(
            () => service.Export(document)));
    }

    private static void EnforcesEncodedOutputBound()
    {
        var document = new WorkspaceDocument
        {
            Profiles = Enumerable.Range(0, 2)
                .Select(index => new ConnectionProfile
                {
                    Name = $"Large {index}",
                    Host = "large.example.test",
                    StartupScript = new string(
                        'x',
                        TerminalScriptCompiler.MaximumEncodedBytes),
                })
                .ToList(),
        };

        True(Throws<InvalidDataException>(
            () => new ServerTreeTransferService().Export(document)));
    }

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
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
            throw new InvalidOperationException("Expected condition to be true.");
        }
    }
}
