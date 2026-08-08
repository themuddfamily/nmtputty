using System.Text;
using System.Text.Json;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.Core.Tests;

internal static class MtputtyXmlImportScenarios
{
    private const string SecretCanary = "legacy-secret-canary";

    public static IReadOnlyList<(string Name, Action Test)> Cases { get; } =
    [
        (
            "MTPuTTY XML import preserves hierarchy without secrets",
            ImportsHierarchyWithoutSecrets),
        (
            "MTPuTTY complete-configuration fixture migrates safely",
            ImportsCompleteConfigurationFixture),
        (
            "MTPuTTY exported-tree fixture migrates safely",
            ImportsExportedTreeFixture),
        (
            "MTPuTTY XML import maps supported protocols",
            MapsSupportedProtocols),
        (
            "MTPuTTY XML import preserves source tree order",
            PreservesSourceTreeOrder),
        (
            "MTPuTTY XML import reports skipped and defaulted nodes",
            ReportsSkippedAndDefaultedNodes),
        (
            "MTPuTTY XML import rejects unsafe or ambiguous XML",
            RejectsUnsafeOrAmbiguousXml),
        (
            "MTPuTTY XML import enforces size and depth bounds",
            EnforcesSizeAndDepthBounds),
    ];

    public static void RunAll()
    {
        foreach (var (_, test) in Cases)
        {
            test();
        }
    }

    private static void PreservesSourceTreeOrder()
    {
        var result = new MtputtyXmlImportService().Import(
            """
            <MTPutty>
              <Servers>
                <Putty>
                  <Node Type="1">
                    <DisplayName>Zulu</DisplayName>
                    <ServerName>zulu.invalid</ServerName>
                  </Node>
                  <Node Type="1">
                    <DisplayName>Alpha</DisplayName>
                    <ServerName>alpha.invalid</ServerName>
                  </Node>
                </Putty>
              </Servers>
            </MTPutty>
            """);

        Equal(
            SessionTreeSortPreference.Manual,
            result.Workspace.ShellPreferences.TreeSort);
        True(!result.Workspace.ShellPreferences.SortFoldersFirst);
        var namesById = result.Workspace.Profiles.ToDictionary(
            profile => profile.Id,
            profile => profile.Name);
        var orderedNames = result.Workspace.ShellPreferences
            .ManualTreeItemOrder
            .Select(id => namesById[id])
            .ToArray();
        True(orderedNames.SequenceEqual(["Zulu", "Alpha"]));
    }

    private static void ImportsHierarchyWithoutSecrets()
    {
        var result = new MtputtyXmlImportService().Import(
            $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <MTPutty version="1.8">
              <Servers>
                <Putty>
                  <Node Type="0">
                    <DisplayName>Production</DisplayName>
                    <Node Type="1">
                      <SavedSession>Production SSH</SavedSession>
                      <DisplayName>Web 01</DisplayName>
                      <ServerName>web01.example.net</ServerName>
                      <PuttyConType>4</PuttyConType>
                      <Port>2222</Port>
                      <UserName>operator</UserName>
                      <Password>{{SecretCanary}}</Password>
                      <PlainPassword>{{SecretCanary}}</PlainPassword>
                      <CLParams>-ssh -pw {{SecretCanary}}</CLParams>
                      <Script>echo {{SecretCanary}}</Script>
                    </Node>
                  </Node>
                </Putty>
              </Servers>
              <Internals>
                <Putty>
                  <Node Type="1">
                    <DisplayName>Must not import</DisplayName>
                    <ServerName>internal.example.net</ServerName>
                    <PuttyConType>4</PuttyConType>
                  </Node>
                </Putty>
              </Internals>
            </MTPutty>
            """);

        Equal(1, result.Workspace.Folders.Count);
        Equal(1, result.Workspace.Profiles.Count);
        var folder = result.Workspace.Folders.Single();
        var profile = result.Workspace.Profiles.Single();
        Equal("Production", folder.Name);
        Equal<Guid?>(folder.Id, profile.FolderId);
        Equal("Web 01", profile.Name);
        Equal("web01.example.net", profile.Host);
        Equal(ConnectionProtocol.Ssh, profile.Protocol);
        Equal<int?>(2222, profile.Port);
        Equal("operator", profile.Username);
        Equal("Production SSH", profile.PuttySessionName);
        Equal(string.Empty, profile.ExtraArguments);
        Equal(string.Empty, profile.StartupScript);
        True(!profile.AutoLoginEnabled);
        Equal(
            ConnectionProfile.DefaultAutoLoginDelaySeconds,
            profile.AutoLoginDelaySeconds);
        True(!profile.AutoReconnect);
        True(profile.IncludeInBatch);
        Equal(2, result.IgnoredCredentialFields);
        Equal(1, result.IgnoredCommandLineFields);
        Equal(1, result.IgnoredAutomationFields);

        var serialized = JsonSerializer.Serialize(result);
        True(!serialized.Contains(SecretCanary, StringComparison.Ordinal));
        True(!serialized.Contains("Must not import", StringComparison.Ordinal));
    }

    private static void ImportsCompleteConfigurationFixture()
    {
        var result = ImportFixture("mtputty-1.7-complete.xml");

        Equal(1, result.Workspace.Folders.Count);
        Equal(1, result.Workspace.Profiles.Count);
        var folder = result.Workspace.Folders.Single();
        var profile = result.Workspace.Profiles.Single();
        Equal("Production", folder.Name);
        Equal<Guid?>(folder.Id, profile.FolderId);
        Equal("Web 01", profile.Name);
        Equal("web01.example.test", profile.Host);
        Equal(ConnectionProtocol.Ssh, profile.Protocol);
        Equal<int?>(22, profile.Port);
        Equal("operator", profile.Username);
        Equal("Default Settings", profile.PuttySessionName);
        Equal(string.Empty, profile.ExtraArguments);
        Equal(string.Empty, profile.StartupScript);
        True(!profile.AutoLoginEnabled);
        Equal(2, result.IgnoredCredentialFields);
        Equal(1, result.IgnoredCommandLineFields);
        Equal(2, result.IgnoredAutomationFields);

        var serialized = JsonSerializer.Serialize(result);
        True(!serialized.Contains(SecretCanary, StringComparison.Ordinal));
        True(!serialized.Contains(
            "Internal cache entry",
            StringComparison.Ordinal));
        True(!serialized.Contains(
            "must-not-import.example.test",
            StringComparison.Ordinal));
    }

    private static void ImportsExportedTreeFixture()
    {
        var result = ImportFixture("mtputty-exported-tree.xml");

        Equal(1, result.Workspace.Folders.Count);
        Equal(2, result.Workspace.Profiles.Count);
        var folder = result.Workspace.Folders.Single();
        var serial = result.Workspace.Profiles.Single(
            profile => profile.Name == "Serial console");
        var inherited = result.Workspace.Profiles.Single(
            profile => profile.Name == "Saved-session endpoint");
        Equal("Lab", folder.Name);
        Equal<Guid?>(folder.Id, serial.FolderId);
        Equal(ConnectionProtocol.Serial, serial.Protocol);
        Equal("COM7", serial.Host);
        Equal<int?>(null, serial.Port);
        Equal<Guid?>(null, inherited.FolderId);
        Equal(ConnectionProtocol.Ssh, inherited.Protocol);
        Equal(string.Empty, inherited.Host);
        Equal("Inherited endpoint", inherited.PuttySessionName);
        Equal(1, result.DefaultedProtocolProfiles);
        True(result.Workspace.Profiles.All(
            profile => !profile.AutoLoginEnabled));
        True(
            result.Workspace.Folders.Select(folder => folder.Id)
                .Concat(result.Workspace.Profiles.Select(profile => profile.Id))
                .Distinct()
                .Count() == 3);
    }

    private static MtputtyXmlImportResult ImportFixture(string fileName)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory,
            "fixtures",
            "mtputty",
            fileName);
        True(File.Exists(path));
        return new MtputtyXmlImportService()
            .ImportFileAsync(path)
            .GetAwaiter()
            .GetResult();
    }

    private static void MapsSupportedProtocols()
    {
        const string xml =
            """
            <Servers>
              <Putty>
                <Node Type="1">
                  <DisplayName>Raw</DisplayName>
                  <ServerName>raw.example.net</ServerName>
                  <PuttyConType>1</PuttyConType>
                </Node>
                <Node Type="1">
                  <DisplayName>Telnet</DisplayName>
                  <ServerName>telnet.example.net</ServerName>
                  <PuttyConType>2</PuttyConType>
                  <Port>23</Port>
                </Node>
                <Node Type="1">
                  <DisplayName>Rlogin</DisplayName>
                  <ServerName>rlogin.example.net</ServerName>
                  <PuttyConType>3</PuttyConType>
                </Node>
                <Node Type="1">
                  <DisplayName>SSH</DisplayName>
                  <ServerName>ssh.example.net</ServerName>
                  <PuttyConType>4</PuttyConType>
                  <Port>0</Port>
                </Node>
                <Node Type="1">
                  <DisplayName>Serial</DisplayName>
                  <ServerName>COM7</ServerName>
                  <PuttyConType>5</PuttyConType>
                </Node>
              </Putty>
            </Servers>
            """;

        var profiles = new MtputtyXmlImportService()
            .Import(xml)
            .Workspace
            .Profiles;
        Equal(
            ConnectionProtocol.Raw,
            profiles.Single(profile => profile.Name == "Raw").Protocol);
        Equal(
            ConnectionProtocol.Telnet,
            profiles.Single(profile => profile.Name == "Telnet").Protocol);
        Equal(
            ConnectionProtocol.Rlogin,
            profiles.Single(profile => profile.Name == "Rlogin").Protocol);
        Equal(
            ConnectionProtocol.Ssh,
            profiles.Single(profile => profile.Name == "SSH").Protocol);
        Equal(
            ConnectionProtocol.Serial,
            profiles.Single(profile => profile.Name == "Serial").Protocol);
        Equal<int?>(
            null,
            profiles.Single(profile => profile.Name == "SSH").Port);
    }

    private static void ReportsSkippedAndDefaultedNodes()
    {
        const string xml =
            """
            <Servers>
              <Putty>
                <Node Type="1">
                  <DisplayName>Defaulted protocol</DisplayName>
                  <SavedSession>Saved</SavedSession>
                  <PuttyConType>0</PuttyConType>
                </Node>
                <Node Type="1">
                  <DisplayName>Unsupported protocol</DisplayName>
                  <ServerName>unsupported.example.net</ServerName>
                  <PuttyConType>99</PuttyConType>
                </Node>
                <Node Type="1">
                  <DisplayName>Missing target</DisplayName>
                  <PuttyConType>4</PuttyConType>
                </Node>
                <Node Type="27">
                  <DisplayName>Future node</DisplayName>
                </Node>
              </Putty>
            </Servers>
            """;

        var result = new MtputtyXmlImportService().Import(xml);
        Equal(1, result.Workspace.Profiles.Count);
        Equal(1, result.DefaultedProtocolProfiles);
        Equal(1, result.SkippedUnsupportedNodes);
        Equal(2, result.SkippedInvalidProfiles);
    }

    private static void RejectsUnsafeOrAmbiguousXml()
    {
        const string withDtd =
            """
            <!DOCTYPE Servers [
              <!ENTITY unsafe "expanded">
            ]>
            <Servers><Putty /></Servers>
            """;
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(withDtd)));

        const string duplicateServers =
            """
            <MTPutty>
              <Servers><Putty /></Servers>
              <Servers><Putty /></Servers>
            </MTPutty>
            """;
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(duplicateServers)));

        const string duplicateField =
            """
            <Servers>
              <Putty>
                <Node Type="1">
                  <DisplayName>One</DisplayName>
                  <DisplayName>Two</DisplayName>
                  <ServerName>example.net</ServerName>
                </Node>
              </Putty>
            </Servers>
            """;
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(duplicateField)));

        var overlongName =
            "<Servers><Putty><Node Type=\"1\">" +
            $"<DisplayName>{new string('n', JsonWorkspaceStore.MaximumNameCharacters + 1)}</DisplayName>" +
            "<ServerName>example.test</ServerName>" +
            "</Node></Putty></Servers>";
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(overlongName)));
    }

    private static void EnforcesSizeAndDepthBounds()
    {
        var tooLarge =
            "<Servers><Putty><!--" +
            new string('x', MtputtyXmlImportService.MaximumInputBytes) +
            "--></Putty></Servers>";
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(tooLarge)));

        var nested = new StringBuilder("<Servers><Putty>");
        for (var index = 0;
             index <= MtputtyXmlImportService.MaximumXmlDepth;
             index++)
        {
            nested.Append("<Node Type=\"0\"><DisplayName>Folder</DisplayName>");
        }

        for (var index = 0;
             index <= MtputtyXmlImportService.MaximumXmlDepth;
             index++)
        {
            nested.Append("</Node>");
        }

        nested.Append("</Putty></Servers>");
        True(Throws<InvalidDataException>(
            () => new MtputtyXmlImportService().Import(nested.ToString())));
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
            throw new InvalidOperationException(
                "Expected condition to be true.");
        }
    }
}
