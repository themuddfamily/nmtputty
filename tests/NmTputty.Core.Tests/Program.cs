using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Sources;
using NmTputty.Core.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PuTTY command uses structured arguments", TestPuttyArgumentsAsync),
    ("PuTTY command covers every supported protocol", TestPuttyProtocolsAsync),
    ("PuTTY command omits settings the protocol ignores", TestPuttyProtocolTraitsAsync),
    ("PuTTY command rejects unsafe connection metadata", TestPuttyArgumentBoundsAsync),
    ("PuTTY session can supply the host", TestSavedSessionAsync),
    ("Connection profile copy preserves every configuration field", TestConnectionProfileCopyAsync),
    ("Command tokenizer preserves quoted values", TestTokenizerAsync),
    ("Hotkey parser normalizes and rejects unsafe keys", TestHotkeysAsync),
    ("Command palette search is bounded and deterministic", TestCommandPaletteAsync),
    ("Custom theme palette validates and repairs colors", TestThemePaletteAsync),
    ("Automatic-login delay policy is finite and bounded", TestAutoLoginPolicyAsync),
    ("Script compiler preserves line endings and provider directives", TestScriptAsync),
    ("Workspace store round-trips data", TestWorkspaceStoreAsync),
    ("Workspace persistence enforces resource bounds", TestWorkspaceBoundsAsync),
    ("Workspace settings copy is complete and independent", TestWorkspaceSettingsCopyAsync),
    ("Workspace schema 1 migrates open sessions and dock layout", TestWorkspaceMigrationAsync),
    ("Workspace schema 2 preserves session identity and shell state", TestWorkspaceSchema2MigrationAsync),
    ("Workspace schema 3 selects and repairs the active session", TestWorkspaceSchema3MigrationAsync),
    ("Workspace schema 4 defaults script broadcast targets safely", TestWorkspaceSchema4MigrationAsync),
    ("Workspace schema 5-8 migrations default new metadata safely", TestWorkspaceSchema5MigrationAsync),
    ("Workspace schema 9 migrates feature preferences safely", TestWorkspaceSchema9MigrationAsync),
    ("Layout saving is independent of restored sessions and live layout", TestIndependentLayoutSaveAsync),
    ("Workspace store backs up and quarantines corrupt data", TestWorkspaceRecoveryAsync),
    ("Workspace store rejects unknown same-schema fields", TestWorkspaceUnknownFieldsAsync),
    ("Workspace store repairs unsafe hotkeys", TestWorkspaceHotkeysAsync),
    ("Workspace store repairs folder cycles", TestWorkspaceCycleAsync),
    ("Workspace store rejects duplicate IDs", TestWorkspaceDuplicateIdsAsync),
    ("Tree operations move items and prevent cycles", TestTreeOperationsAsync),
    ("Dock layout normalizes, removes, and repositions sessions", TestDockLayoutAsync),
    ("Dock drag targets visible panes and rejects invalid drops", TestDockDragTargetingAsync),
    ("Server-tree exchange remaps hierarchy", TestTreeExchangeAsync),
    ("Server-tree clipboard JSON creates independent copies", TestTreeClipboardAsync),
    ("Server-tree exchange rejects cycles", TestTreeCycleAsync)
};

var failures = new List<string>();
var scenarioGroups = new (string Name, Action Run)[]
{
    ("Requested shell features", NmTputty.Core.Tests.FeatureDeliveryScenarios.RunAll),
    ("Terminal lifecycle machine", NmTputty.Core.Tests.TerminalLifecycleMachineScenarios.RunAll),
    ("Terminal lifecycle coordinator", NmTputty.Core.Tests.TerminalLifecycleCoordinatorScenarios.RunAll),
    ("Application quit planner", NmTputty.Core.Tests.ApplicationQuitPlannerScenarios.RunAll),
    ("Terminal presentation", NmTputty.Core.Tests.TerminalPresentationScenarios.RunAll),
    ("Credential vault", NmTputty.Core.Tests.CredentialVaultScenarios.RunAll),
    ("Credential providers", NmTputty.Core.Tests.CredentialProviderScenarios.RunAll),
    ("Credential automation", NmTputty.Core.Tests.CredentialAutomationScenarios.RunAll),
    ("Credential bulk update", NmTputty.Core.Tests.CredentialBulkUpdateScenarios.RunAll),
    ("Credential cleanup", NmTputty.Core.Tests.CredentialCleanupScenarios.RunAll),
    ("Connection batch planner", NmTputty.Core.Tests.ConnectionBatchPlannerScenarios.RunAll),
    ("Connection batch executor", NmTputty.Core.Tests.ConnectionBatchExecutorScenarios.RunAll),
    ("Connection-tree move destinations", NmTputty.Core.Tests.ConnectionTreeMoveDestinationScenarios.RunAll),
    ("Open-session operations", NmTputty.Core.Tests.OpenSessionOperationsScenarios.RunAll),
    ("Session ordering", NmTputty.Core.Tests.SessionOrderOperationsScenarios.RunAll),
    ("Session-tree sorter", NmTputty.Core.Tests.SessionTreeSorterScenarios.RunAll),
    ("PuTTY session import", NmTputty.Core.Tests.PuttySessionImportScenarios.RunAll),
    ("PuTTY session refresh", NmTputty.Core.Tests.PuttySessionRefreshScenarios.RunAll),
    ("Connection sources", NmTputty.Core.Tests.ConnectionSourceScenarios.RunAll),
    ("Shell preferences", NmTputty.Core.Tests.ShellPreferencesScenarios.RunAll),
    ("Shell command routing", NmTputty.Core.Tests.ShellCommandRoutingScenarios.RunAll),
    ("Theme palette tokens and migration", NmTputty.Core.Tests.ThemePaletteScenarios.RunAll),
    ("Folder colour tags and schema 12 migration", NmTputty.Core.Tests.FolderColorTagScenarios.RunAll),
    ("Server-tree transfer", NmTputty.Core.Tests.ServerTreeTransferScenarios.RunAll),
    ("Server-tree files", NmTputty.Core.Tests.ServerTreeFileScenarios.RunAll),
    ("Server-tree merge", NmTputty.Core.Tests.ServerTreeMergeScenarios.RunAll),
    ("Workspace-tree commit", NmTputty.Core.Tests.WorkspaceTreeCommitScenarios.RunAll),
    ("MTPuTTY XML import", NmTputty.Core.Tests.MtputtyXmlImportScenarios.RunAll),
    ("Automation directive providers", NmTputty.Core.Tests.AutomationDirectiveProviderScenarios.RunAll),
    ("Terminal script compiler", NmTputty.Core.Tests.TerminalScriptCompilerScenarios.RunAll),
    ("Terminal script files", NmTputty.Core.Tests.TerminalScriptFileScenarios.RunAll),
    ("Terminal automation executor", NmTputty.Core.Tests.TerminalAutomationExecutorScenarios.RunAll),
    ("Named-key keypad and suggestions", NmTputty.Core.Tests.TerminalAutomationKeyCatalogScenarios.RunAll),
    ("Quick Send broadcast targeting", NmTputty.Core.Tests.QuickSendTargetingScenarios.RunAll),
    ("Terminal backend capabilities", NmTputty.Core.Tests.TerminalBackendCapabilitiesScenarios.Run),
};

foreach (var group in scenarioGroups)
{
    try
    {
        group.Run();
        Console.WriteLine($"PASS scenario group: {group.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"Scenario group {group.Name}: {exception.Message}");
        Console.Error.WriteLine(
            $"FAIL scenario group: {group.Name}: {exception}");
    }
}

foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"{test.Name}: {exception.Message}");
        Console.Error.WriteLine($"FAIL {test.Name}: {exception}");
    }
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} test(s) failed.");
    return 1;
}

Console.WriteLine(
    $"{scenarioGroups.Length} scenario groups and {tests.Length} tests passed.");
return 0;

static Task TestPuttyArgumentsAsync()
{
    var profile = new ConnectionProfile
    {
        Host = "example.net",
        Protocol = ConnectionProtocol.Ssh,
        Port = 2222,
        Username = "alex",
        ExtraArguments = "-i \"C:\\Keys\\work key.ppk\" -A"
    };
    var actual = new PuttyCommandBuilder().BuildArguments(profile);
    Equal(
        new[] { "-ssh", "example.net", "-P", "2222", "-l", "alex", "-i", "C:\\Keys\\work key.ppk", "-A" },
        actual);
    return Task.CompletedTask;
}

static Task TestCommandPaletteAsync()
{
    var commands = new[]
    {
        new ShellCommandDescriptor(
            "session.close",
            "Close selected session",
            "Session",
            "Close the active terminal tab.",
            "disconnect tab",
            "Ctrl+W",
            isAvailable: false,
            unavailableReason: "No session is selected.",
            changesPersistedState: true,
            requiresConfirmation: true),
        new ShellCommandDescriptor(
            "server.add",
            "Add server",
            "Server",
            "Create a saved connection profile.",
            "new connection profile",
            changesPersistedState: true),
        new ShellCommandDescriptor(
            "appearance.open",
            "Open appearance settings",
            "Tools",
            "Choose the shell theme and visible surfaces.",
            "theme light dark",
            "Ctrl+Shift+,"),
    };

    var exact = CommandPaletteSearch.Filter(commands, "add server");
    Equal(new[] { "server.add" }, exact.Select(command => command.Id));

    var tokenMatch = CommandPaletteSearch.Filter(
        commands,
        "dark theme");
    Equal(
        new[] { "appearance.open" },
        tokenMatch.Select(command => command.Id));

    var disabled = CommandPaletteSearch.Filter(commands, "close");
    Equal(new[] { "session.close" }, disabled.Select(command => command.Id));
    True(
        !disabled[0].IsAvailable &&
        disabled[0].RequiresConfirmation &&
        disabled[0].ChangesPersistedState,
        "Disabled command discovery lost execution metadata.");

    var ordered = CommandPaletteSearch.Filter(commands, string.Empty);
    Equal(
        new[] { "server.add", "appearance.open", "session.close" },
        ordered.Select(command => command.Id));

    Throws<ArgumentException>(() => CommandPaletteSearch.Filter(
        commands,
        new string('x', CommandPaletteSearch.MaximumQueryLength + 1)));
    Throws<ArgumentException>(() => CommandPaletteSearch.Filter(
        Enumerable.Range(0, CommandPaletteSearch.MaximumCatalogSize + 1)
            .Select(index => new ShellCommandDescriptor(
                $"test.command-{index}",
                $"Test command {index}",
                "Test",
                string.Empty)),
        string.Empty));
    Throws<ArgumentException>(() => new ShellCommandDescriptor(
        "Invalid ID",
        "Invalid",
        "Test",
        string.Empty));

    return Task.CompletedTask;
}

static Task TestPuttyProtocolsAsync()
{
    var builder = new PuttyCommandBuilder();
    Equal(
        new[] { "-ssh", "ssh.example.test", "-P", "22" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "ssh.example.test",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
        }));
    Equal(
        new[] { "-telnet", "telnet.example.test", "-P", "2323" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "telnet.example.test",
            Protocol = ConnectionProtocol.Telnet,
            Port = 2323,
        }));
    Equal(
        new[] { "-rlogin", "rlogin.example.test", "-P", "513" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "rlogin.example.test",
            Protocol = ConnectionProtocol.Rlogin,
            Port = 513,
        }));
    Equal(
        new[] { "-raw", "raw.example.test", "-P", "9000" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "raw.example.test",
            Protocol = ConnectionProtocol.Raw,
            Port = 9000,
        }));
    Equal(
        new[] { "-serial", "COM7" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "COM7",
            Protocol = ConnectionProtocol.Serial,
            Port = null,
        }));
    return Task.CompletedTask;
}

static Task TestPuttyProtocolTraitsAsync()
{
    True(
        ConnectionProtocolTraits.DefaultPort(ConnectionProtocol.Ssh) == 22 &&
        ConnectionProtocolTraits.DefaultPort(ConnectionProtocol.Telnet) == 23 &&
        ConnectionProtocolTraits.DefaultPort(ConnectionProtocol.Rlogin) == 513 &&
        ConnectionProtocolTraits.DefaultPort(ConnectionProtocol.Raw) is null &&
        ConnectionProtocolTraits.DefaultPort(ConnectionProtocol.Serial) is null,
        "Protocol default ports do not match PuTTY.");
    True(
        Enum.GetValues<ConnectionProtocol>().All(protocol =>
            ConnectionProtocolTraits.UsesNetworkPort(protocol) ==
                (protocol != ConnectionProtocol.Serial) &&
            ConnectionProtocolTraits.UsesUsername(protocol) ==
                (protocol is ConnectionProtocol.Ssh or ConnectionProtocol.Telnet or ConnectionProtocol.Rlogin)),
        "Protocol field applicability is wrong.");
    var builder = new PuttyCommandBuilder();
    Equal(
        new[] { "-raw", "raw.example.test", "-P", "9000" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "raw.example.test",
            Protocol = ConnectionProtocol.Raw,
            Port = 9000,
            Username = "ignored",
        }));
    Equal(
        new[] { "-serial", "COM1" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "COM1",
            Protocol = ConnectionProtocol.Serial,
            Port = 22,
            Username = "ignored",
        }));
    Equal(
        new[] { "-telnet", "telnet.example.test", "-l", "operator" },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "telnet.example.test",
            Protocol = ConnectionProtocol.Telnet,
            Port = null,
            Username = "operator",
        }));
    return Task.CompletedTask;
}

static Task TestPuttyArgumentBoundsAsync()
{
    var builder = new PuttyCommandBuilder();
    Equal(
        new[]
        {
            "-ssh",
            "höst name.example",
            "-P",
            "22",
            "-l",
            "operator name",
            "-title",
            "quoted \"value\"",
        },
        builder.BuildArguments(new ConnectionProfile
        {
            Host = "höst name.example",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
            Username = "operator name",
            ExtraArguments = "-title \"quoted \\\"value\\\"\"",
        }));

    ExpectArgumentFailure(
        new ConnectionProfile
        {
            Host = "-cleanup",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
        },
        "A leading-dash host was accepted.");
    ExpectArgumentFailure(
        new ConnectionProfile
        {
            Host = "example.test",
            Protocol = ConnectionProtocol.Ssh,
            Port = 65_536,
        },
        "An out-of-range network port was accepted.");
    ExpectArgumentFailure(
        new ConnectionProfile
        {
            Host = "line-one\nline-two",
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
        },
        "A control character was accepted in a host.");
    ExpectArgumentFailure(
        new ConnectionProfile
        {
            Host = new string(
                'h',
                JsonWorkspaceStore.MaximumConnectionFieldCharacters + 1),
            Protocol = ConnectionProtocol.Ssh,
            Port = 22,
        },
        "An overlong host was accepted.");

    return Task.CompletedTask;

    void ExpectArgumentFailure(
        ConnectionProfile profile,
        string failureMessage)
    {
        try
        {
            _ = builder.BuildArguments(profile);
            throw new InvalidOperationException(failureMessage);
        }
        catch (ArgumentException)
        {
            // Expected.
        }
    }
}

static Task TestSavedSessionAsync()
{
    var profile = new ConnectionProfile
    {
        Host = string.Empty,
        PuttySessionName = "Production SSH",
        Port = null
    };
    Equal(new[] { "-load", "Production SSH" }, new PuttyCommandBuilder().BuildArguments(profile));
    return Task.CompletedTask;
}

static Task TestConnectionProfileCopyAsync()
{
    var source = new ConnectionProfile
    {
        TerminalBackendId = "kitty",
        FolderId = Guid.NewGuid(),
        ConnectionSourceId = "inventory.test",
        ConnectionSourceItemId = "source-item-1",
        Name = "Source",
        Host = "source.example.net",
        Protocol = ConnectionProtocol.Telnet,
        Port = 2323,
        Username = "operator",
        PuttySessionName = "Saved source",
        ExtraArguments = "-A",
        StartupScript = "whoami",
        AutoLoginEnabled = true,
        AutoLoginDelaySeconds = 2.5,
        StartupScriptDelaySeconds = 4.25,
        AutoReconnect = true,
        IncludeInBatch = false,
    };
    var copy = source.Copy();
    True(copy.Id == source.Id, "A complete profile copy changed identity.");

    var target = new ConnectionProfile();
    var targetId = target.Id;
    source.CopyConfigurationTo(target);
    True(
        target.Id == targetId,
        "Copying profile configuration replaced the target identity.");

    foreach (var property in typeof(ConnectionProfile)
                 .GetProperties()
                 .Where(property =>
                     property.CanRead &&
                     property.CanWrite &&
                     property.Name != nameof(ConnectionProfile.Id)))
    {
        True(
            Equals(property.GetValue(source), property.GetValue(copy)),
            $"Complete profile copy omitted '{property.Name}'.");
        True(
            Equals(property.GetValue(source), property.GetValue(target)),
            $"Configuration copy omitted '{property.Name}'.");
    }

    return Task.CompletedTask;
}

static Task TestTokenizerAsync()
{
    Equal(
        new[] { "-title", "A useful title", "-x", string.Empty },
        CommandLineTokenizer.Tokenize("-title \"A useful title\" -x \"\""));
    return Task.CompletedTask;
}

static Task TestHotkeysAsync()
{
    var parser = new HotkeyParser();
    var gesture = parser.Parse("control + shift + pgdn");
    True(
        gesture == new HotkeyGesture(
            HotkeyModifiers.Control | HotkeyModifiers.Shift,
            "PageDown"),
        "Hotkey was not normalized.");
    True(gesture.ToString() == "Ctrl+Shift+PageDown", "Hotkey formatting changed.");
    True(parser.Parse("F24").Key == "F24", "Function key was not accepted.");
    True(
        parser.Parse("Ctrl+~").ToString() == "Ctrl+OemTilde",
        "The terminal-focus key alias was not normalized.");
    var defaults = HotkeyDefaults.Create();
    True(
        Enum.GetValues<HotkeyAction>().All(defaults.ContainsKey),
        "A hotkey action has no default binding.");
    True(
        defaults[HotkeyAction.FocusTerminal] == "Ctrl+OemTilde",
        "The terminal-focus default binding changed.");
    True(!parser.TryParse("A", out _, out _), "A bare typing key was accepted.");
    True(!parser.TryParse("Ctrl+A+B", out _, out _), "Multiple primary keys were accepted.");
    return Task.CompletedTask;
}

static Task TestThemePaletteAsync()
{
    True(ThemePaletteValidator.IsValidColor("#102030"), "RGB color was rejected.");
    True(ThemePaletteValidator.IsValidColor("#80102030"), "ARGB color was rejected.");
    True(!ThemePaletteValidator.IsValidColor("#12345G"), "Invalid hex color was accepted.");
    var normalized = ThemePaletteValidator.Normalize(new ThemePalette
    {
        Window = "#a1b2c3",
        Accent = "blue",
        Success = "#22aa44",
        Warning = "amber"
    });
    True(normalized.Window == "#A1B2C3", "Valid custom color was not normalized.");
    True(normalized.Accent == new ThemePalette().Accent, "Invalid custom color was not repaired.");
    True(normalized.Success == "#22AA44", "Success color was not normalized.");
    True(
        normalized.Warning == new ThemePalette().Warning,
        "Invalid warning color was not repaired.");
    return Task.CompletedTask;
}

static Task TestAutoLoginPolicyAsync()
{
    True(
        ConnectionProfile.NormalizeAutoLoginDelaySeconds(double.NaN) ==
            ConnectionProfile.DefaultAutoLoginDelaySeconds,
        "A non-finite automatic-login delay did not use the safe default.");
    True(
        ConnectionProfile.NormalizeAutoLoginDelaySeconds(-1) == 0,
        "A negative automatic-login delay was not clamped.");
    True(
        ConnectionProfile.NormalizeAutoLoginDelaySeconds(999) ==
            ConnectionProfile.MaximumAutoLoginDelaySeconds,
        "An excessive automatic-login delay was not clamped.");
    True(
        ConnectionProfile.NormalizeAutoLoginDelaySeconds(2.5) == 2.5,
        "A valid automatic-login delay changed.");
    return Task.CompletedTask;
}

static Task TestScriptAsync()
{
    const string script = "uname -a\r\n_SLEEP:250\n_KEY:Escape\nwhoami";
    var actual = new TerminalScriptCompiler().Compile(script);
    True(actual.Steps.Count == 5, "Expected five typed script steps.");
    True(
        actual.Steps[0] is SendTerminalText { Text: "uname -a" } &&
        actual.Steps[1] is SendTerminalKey
        {
            Key: TerminalAutomationKey.Enter,
        },
        "Text and CRLF were not preserved as typed steps.");
    True(
        actual.Steps[2] is DelayTerminalAutomation
        {
            Delay.TotalMilliseconds: 250,
        },
        "The composed sleep directive was not compiled.");
    True(
        actual.Steps[3] is SendTerminalKey
        {
            Key: TerminalAutomationKey.Escape,
        },
        "The composed key directive was not compiled.");
    True(
        actual.Steps[4] is SendTerminalText { Text: "whoami" },
        "Final unterminated text was not preserved.");
    return Task.CompletedTask;
}

static async Task TestWorkspaceStoreAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        var store = new JsonWorkspaceStore(path);
        var expected = new WorkspaceDocument();
        var profile = new ConnectionProfile
        {
            TerminalBackendId = " kitty ",
            ConnectionSourceId = " inventory.test ",
            ConnectionSourceItemId = " source-item-1 ",
            Name = "Example",
            Host = "example.net",
            Protocol = ConnectionProtocol.Ssh,
            AutoLoginEnabled = true,
            AutoLoginDelaySeconds = 2.5,
            StartupScriptDelaySeconds = 4.25,
            IncludeInBatch = false
        };
        expected.Profiles.Add(profile);
        var pendingCredentialDeletion = Guid.NewGuid();
        expected.PendingCredentialDeletionProfileIds.Add(
            pendingCredentialDeletion);
        var openSession = new OpenSessionState
        {
            ProfileId = profile.Id,
            Title = "Renamed tab",
            IncludeInBroadcast = false,
        };
        expected.OpenSessions.Add(openSession);
        expected.ActiveSessionId = openSession.Id;
        expected.DockLayout = TerminalDockLayoutNode.Leaf(openSession.Id);
        expected.Settings.TerminalLayout = TerminalLayoutMode.Grid;
        expected.Settings.FollowTerminalWindowTitle = true;
        expected.Settings.CloseTabsOnUnexpectedExit = true;
        expected.Settings.WindowLeft = 120;
        expected.Settings.WindowTop = 80;
        expected.Settings.WindowWidth = 1440;
        expected.Settings.WindowHeight = 900;
        expected.Settings.ServerTreeWidth = 340;
        expected.Settings.ReconnectMaxAttempts = 5;
        expected.Settings.ReconnectInitialDelaySeconds = 1.5;
        expected.Settings.TerminalBackendPaths[" KiTTY "] =
            @" C:\Tools\kitty.exe ";
        expected.Settings.Hotkeys[HotkeyAction.CloseSession] = "Ctrl+Q";
        expected.Settings.TerminalPaneLayouts[TerminalLayoutMode.Grid] = new TerminalPaneLayout
        {
            ColumnWeights = [0.25, 0.75],
            RowWeights = [0, -2, 0.5]
        };
        expected.ShellPreferences = expected.ShellPreferences with
        {
            ShowSessionNavigator = false,
            TreeSort = SessionTreeSortPreference.Manual,
            SortFoldersFirst = false,
            ManualTreeItemOrder = [profile.Id],
            ToolbarCommandIds =
            [
                ShellCommandIds.ToolsAppearance,
                "plugin.example-action",
                ShellCommandIds.ServerAdd,
            ],
        };

        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();
        True(actual.Profiles.Count == 1, "Profile was not restored.");
        True(actual.Profiles[0].Host == "example.net", "Profile host changed.");
        True(
            actual.Profiles[0].TerminalBackendId == "kitty",
            "Profile backend identifier was not normalized.");
        True(
            actual.Profiles[0].ConnectionSourceId == "inventory.test" &&
            actual.Profiles[0].ConnectionSourceItemId == "source-item-1",
            "Connection-source provenance changed.");
        True(
            !actual.Profiles[0].IncludeInBatch,
            "Profile batch-inclusion preference changed.");
        True(
            actual.Profiles[0].AutoLoginEnabled &&
            actual.Profiles[0].AutoLoginDelaySeconds == 2.5,
            "Profile automatic-login preferences changed.");
        True(actual.Profiles[0].StartupScriptDelaySeconds == 4.25,
            "Independent startup script delay did not round-trip.");
        True(
            actual.PendingCredentialDeletionProfileIds.SequenceEqual(
                [pendingCredentialDeletion]),
            "Pending credential cleanup was not restored.");
        True(
            actual.Settings.FollowTerminalWindowTitle,
            "Terminal-title tracking preference changed.");
        True(
            actual.Settings.CloseTabsOnUnexpectedExit,
            "Unexpected-exit tab policy changed.");
        True(
            !actual.ShellPreferences.ShowSessionNavigator,
            "Session navigator visibility preference changed.");
        Equal(
            expected.ShellPreferences.ToolbarCommandIds,
            actual.ShellPreferences.ToolbarCommandIds);
        Equal(
            expected.ShellPreferences.ManualTreeItemOrder,
            actual.ShellPreferences.ManualTreeItemOrder);
        True(
            actual.Settings.TerminalBackendPaths.Count == 1
            && actual.Settings.TerminalBackendPaths["kitty"] == @"C:\Tools\kitty.exe",
            "Terminal backend paths were not normalized.");
        True(
            actual.OpenSessions.Single().Id == openSession.Id &&
            actual.OpenSessions.Single().Title == "Renamed tab" &&
            !actual.OpenSessions.Single().IncludeInBroadcast,
            "Open session identity, title, or broadcast choice changed.");
        True(
            actual.ActiveSessionId == openSession.Id,
            "Active session identity changed.");
        True(actual.DockLayout?.SessionId == openSession.Id, "Dock layout leaf changed.");
        True(actual.Settings.TerminalLayout == TerminalLayoutMode.Grid, "Layout mode changed.");
        True(actual.Settings.WindowLeft == 120 && actual.Settings.WindowTop == 80,
            "Window position changed.");
        True(actual.Settings.WindowWidth == 1440 && actual.Settings.WindowHeight == 900,
            "Window size changed.");
        True(actual.Settings.ServerTreeWidth == 340, "Server tree width changed.");
        True(
            actual.Settings.ReconnectMaxAttempts == 5 &&
            actual.Settings.ReconnectInitialDelaySeconds == 1.5,
            "Reconnect limits changed.");
        True(actual.Settings.Hotkeys[HotkeyAction.CloseSession] == "Ctrl+Q", "Hotkey changed.");
        var paneLayout = actual.Settings.TerminalPaneLayouts[TerminalLayoutMode.Grid];
        Equal(new[] { 0.25, 0.75 }, paneLayout.ColumnWeights);
        Equal(new[] { 1d, 1d, 0.5 }, paneLayout.RowWeights);
        True(File.Exists(path), "Workspace was not saved.");
        True(
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "Temporary workspace remained.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceBoundsAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        Directory.CreateDirectory(root);
        var store = new JsonWorkspaceStore(path);

        await using (var oversized = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None))
        {
            oversized.SetLength(JsonWorkspaceStore.MaximumEncodedBytes + 1L);
        }

        await ExpectInvalidDataAsync(
            () => store.LoadAsync(),
            "An oversized workspace file was deserialized.");
        File.Delete(path);

        var tooManyProfiles = new WorkspaceDocument
        {
            SchemaVersion = 1,
            Profiles = Enumerable.Range(
                    0,
                    JsonWorkspaceStore.MaximumProfiles + 1)
                .Select(index => new ConnectionProfile
                {
                    Name = $"Profile {index}",
                    Host = "example.test",
                })
                .ToList(),
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(tooManyProfiles),
            "An oversized profile collection was saved.");
        True(
            tooManyProfiles.SchemaVersion == 1,
            "A rejected save changed the in-memory schema version.");

        var tooManyPendingCredentialDeletions = new WorkspaceDocument
        {
            PendingCredentialDeletionProfileIds = Enumerable.Range(
                    0,
                    JsonWorkspaceStore.MaximumProfiles + 1)
                .Select(_ => Guid.NewGuid())
                .ToList(),
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(tooManyPendingCredentialDeletions),
            "An oversized credential-cleanup queue was saved.");

        var overlongName = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder
                {
                    Name = new string(
                        'n',
                        JsonWorkspaceStore.MaximumNameCharacters + 1),
                },
            ],
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(overlongName),
            "An overlong workspace string was saved.");

        var controlCharacterName = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder { Name = "Line one\nLine two" },
            ],
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(controlCharacterName),
            "A control character was accepted in a display name.");

        var tooManyToolbarCommands = new WorkspaceDocument
        {
            ShellPreferences = new ShellPreferences
            {
                ToolbarCommandIds = Enumerable.Range(
                        0,
                        ToolbarCommandPreferences.MaximumCommandCount + 1)
                    .Select(index => $"plugin.command-{index}")
                    .ToArray(),
            },
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(tooManyToolbarCommands),
            "An oversized toolbar-command collection was saved.");

        var tooManyManualTreeItems = new WorkspaceDocument
        {
            ShellPreferences = new ShellPreferences
            {
                ManualTreeItemOrder = Enumerable.Range(
                        0,
                        ShellPreferencesNormalizer.MaximumManualTreeItems + 1)
                    .Select(_ => Guid.NewGuid())
                    .ToArray(),
            },
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(tooManyManualTreeItems),
            "An oversized manual tree-order collection was saved.");

        var overlongToolbarCommand = new WorkspaceDocument
        {
            ShellPreferences = new ShellPreferences
            {
                ToolbarCommandIds =
                [
                    new string(
                        'a',
                        ShellCommandDescriptor.MaximumIdLength + 1),
                ],
            },
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(overlongToolbarCommand),
            "An overlong toolbar command identifier was saved.");

        var overlongConnectionSource = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    ConnectionSourceId = new string(
                        'a',
                        ConnectionSourceDescriptor.MaximumIdentifierLength + 1),
                    ConnectionSourceItemId = "item",
                },
            ],
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(overlongConnectionSource),
            "An overlong connection-source identifier was saved.");

        var overlongSourceItem = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    ConnectionSourceId = "inventory.test",
                    ConnectionSourceItemId = new string(
                        'i',
                        ConnectionSourceItem.MaximumItemIdLength + 1),
                },
            ],
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(overlongSourceItem),
            "An overlong connection-source item identifier was saved.");

        await store.SaveAsync(new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder { Name = "Preserved baseline" },
            ],
        });
        var baselineJson = await File.ReadAllTextAsync(path);

        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try
            {
                await store.SaveAsync(
                    new WorkspaceDocument
                    {
                        Folders =
                        [
                            new ConnectionFolder
                            {
                                Name = "Cancelled replacement",
                            },
                        ],
                    },
                    cancellation.Token);
                throw new InvalidOperationException(
                    "A cancelled workspace save committed its replacement.");
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }
        }

        True(
            await File.ReadAllTextAsync(path) == baselineJson,
            "A cancelled workspace save changed the primary file.");

        var outputTooLarge = new WorkspaceDocument
        {
            Profiles = Enumerable.Range(0, 8)
                .Select(index => new ConnectionProfile
                {
                    Name = $"Scripted {index}",
                    Host = "example.test",
                    StartupScript = new string(
                        'x',
                        TerminalScriptCompiler.MaximumEncodedBytes),
                })
                .ToList(),
        };
        await ExpectInvalidDataAsync(
            () => store.SaveAsync(outputTooLarge),
            "A serialized workspace exceeded its byte budget.");

        True(
            await File.ReadAllTextAsync(path) == baselineJson,
            "A rejected workspace changed the primary file.");
        True(
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "A rejected workspace left a temporary file.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    static async Task ExpectInvalidDataAsync(
        Func<Task> action,
        string failureMessage)
    {
        try
        {
            await action();
            throw new InvalidOperationException(failureMessage);
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }
}

static Task TestWorkspaceSettingsCopyAsync()
{
    var source = new WorkspaceSettings
    {
        PuttyPath = @"C:\Tools\putty.exe",
        TerminalBackendPaths =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["kitty"] = @"C:\Tools\kitty.exe",
            },
        Theme = "Custom",
        ConfirmBeforeClosingSessions = false,
        RestoreOpenSessions = true,
        CloseTabsOnNormalExit = true,
        CloseTabsOnUnexpectedExit = true,
        FollowTerminalWindowTitle = true,
        ReconnectMaxAttempts = 7,
        ReconnectInitialDelaySeconds = 3.5,
        TerminalLayout = TerminalLayoutMode.Grid,
        TerminalPaneLayouts = new Dictionary<TerminalLayoutMode, TerminalPaneLayout>
        {
            [TerminalLayoutMode.Grid] = new TerminalPaneLayout
            {
                ColumnWeights = [0.25, 0.75],
                RowWeights = [0.4, 0.6],
            },
        },
        WindowLeft = 42,
        WindowTop = 84,
        WindowWidth = 1500,
        WindowHeight = 900,
        IsWindowMaximized = true,
        ShowServerTree = false,
        ServerTreeWidth = 360,
        Hotkeys = new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.CloseSession] = "Ctrl+Q",
        },
        CustomTheme = new ThemePalette
        {
            Accent = "#123456",
        },
    };

    var copy = source.Copy();
    True(
        JsonSerializer.Serialize(copy) == JsonSerializer.Serialize(source),
        "Workspace settings copy changed a value.");
    True(
        !ReferenceEquals(copy.TerminalBackendPaths, source.TerminalBackendPaths) &&
        !ReferenceEquals(copy.TerminalPaneLayouts, source.TerminalPaneLayouts) &&
        !ReferenceEquals(
            copy.TerminalPaneLayouts[TerminalLayoutMode.Grid],
            source.TerminalPaneLayouts[TerminalLayoutMode.Grid]) &&
        !ReferenceEquals(copy.Hotkeys, source.Hotkeys) &&
        !ReferenceEquals(copy.CustomTheme, source.CustomTheme),
        "Workspace settings copy retained mutable child objects.");
    return Task.CompletedTask;
}

static async Task TestWorkspaceRecoveryAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        var store = new JsonWorkspaceStore(path);
        var first = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "First",
                    Host = "first.example.net"
                }
            ]
        };
        await store.SaveAsync(first);

        var second = new WorkspaceDocument
        {
            Profiles =
            [
                new ConnectionProfile
                {
                    Name = "Second",
                    Host = "second.example.net"
                }
            ]
        };
        await store.SaveAsync(second);
        True(File.Exists(store.BackupFilePath), "Previous workspace backup was not created.");
        var backup = await store.LoadBackupAsync();
        True(backup.Profiles.Single().Host == "first.example.net",
            "Backup did not preserve the previous complete workspace.");

        const string corruptWorkspace = "{ invalid";
        await File.WriteAllTextAsync(path, corruptWorkspace);
        try
        {
            await store.SaveAsync(new WorkspaceDocument
            {
                Profiles =
                [
                    new ConnectionProfile
                    {
                        Name = "Must not replace",
                        Host = "replacement.example.net",
                    },
                ],
            });
            throw new InvalidOperationException(
                "A save replaced an externally corrupted primary workspace.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        True(
            await File.ReadAllTextAsync(path) == corruptWorkspace,
            "A rejected save changed the corrupted primary workspace.");
        var preservedBackup = await store.LoadBackupAsync();
        True(
            preservedBackup.Profiles.Single().Host == "first.example.net",
            "A rejected save replaced the last valid workspace backup.");
        True(
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "A rejected save left a primary or backup staging file.");

        try
        {
            await store.LoadAsync();
            throw new InvalidOperationException("Malformed workspace JSON was accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        var quarantinePath = store.QuarantineCorruptFile();
        True(File.Exists(quarantinePath), "Corrupt workspace was not quarantined.");
        True(!File.Exists(path), "Corrupt workspace remained at the active path.");
        await store.SaveAsync(backup);
        var restored = await store.LoadAsync();
        True(restored.Profiles.Single().Host == "first.example.net",
            "Workspace backup could not be restored.");
        True(
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "Temporary workspace remained after recovery.");

        const string forwardWorkspace = """{"schemaVersion":999}""";
        await File.WriteAllTextAsync(path, forwardWorkspace);
        try
        {
            await store.LoadAsync();
            throw new InvalidOperationException("A newer workspace schema was accepted.");
        }
        catch (UnsupportedWorkspaceVersionException exception)
        {
            True(exception.SchemaVersion == 999, "Unsupported schema version was not reported.");
        }

        try
        {
            await store.SaveAsync(new WorkspaceDocument());
            throw new InvalidOperationException(
                "A save replaced a forward-version workspace.");
        }
        catch (UnsupportedWorkspaceVersionException exception)
        {
            True(
                exception.SchemaVersion == 999,
                "A save did not report the forward workspace version.");
        }

        True(
            await File.ReadAllTextAsync(path) == forwardWorkspace,
            "A rejected save changed a forward-version workspace.");
        True(
            (await store.LoadBackupAsync()).Profiles.Single().Host ==
                "first.example.net",
            "A rejected forward-version save replaced the last valid backup.");
        True(
            !Directory.EnumerateFiles(root, "*.tmp").Any(),
            "A rejected forward-version save left a staging file.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceUnknownFieldsAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        Directory.CreateDirectory(root);
        var input = $$"""
            {
              "schemaVersion": {{WorkspaceDocument.CurrentSchemaVersion}},
              "settings": {
                "theme": "System",
                "futurePreference": true
              }
            }
            """;
        await File.WriteAllTextAsync(path, input);

        await ExpectInvalidDataAsync(
            () => new JsonWorkspaceStore(path).LoadAsync(),
            "An unknown same-schema workspace field was silently ignored.");
        True(
            await File.ReadAllTextAsync(path) == input,
            "Rejecting an unknown workspace field changed the primary file.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    static async Task ExpectInvalidDataAsync(
        Func<Task> action,
        string failureMessage)
    {
        try
        {
            await action();
            throw new InvalidOperationException(failureMessage);
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }
}

static async Task TestWorkspaceSchema9MigrationAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path,
            """{"schemaVersion":9,"profiles":[{"name":"Legacy","host":"legacy.example","startupScript":"echo legacy"}]}""");
        var store = new JsonWorkspaceStore(path);
        var migrated = await store.LoadAsync();
        True(migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion, "Schema 9 did not migrate.");
        True(migrated.Profiles.Single().StartupScriptDelaySeconds == 0 &&
            migrated.Profiles.Single().StartupScript == "echo legacy", "Migration changed legacy startup timing/text.");
        True(!migrated.Settings.GlobalAutoReconnect && migrated.Settings.GlobalReconnectIntervalSeconds == 30,
            "Migration enabled global reconnect unexpectedly.");
        True(migrated.Settings.SaveProgramLayout && migrated.ShellPreferences.TabPlacement == SessionTabPlacement.Top,
            "Migration changed the default layout-saving or tab-placement choices.");
        migrated.Profiles.Single().StartupScriptDelaySeconds = 1.75;
        migrated.Settings.GlobalAutoReconnect = true;
        migrated.Settings.GlobalReconnectIntervalSeconds = 75;
        migrated.ShellPreferences = migrated.ShellPreferences with { TabPlacement = SessionTabPlacement.Bottom };
        await store.SaveAsync(migrated);
        var restored = await store.LoadAsync();
        True(restored.Profiles.Single().StartupScriptDelaySeconds == 1.75 && restored.Settings.GlobalAutoReconnect &&
            restored.Settings.GlobalReconnectIntervalSeconds == 75, "Feature settings did not survive a schema-10 round trip.");
        True(restored.ShellPreferences.TabPlacement == SessionTabPlacement.Bottom, "Bottom tabs were not persisted.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}

static async Task TestIndependentLayoutSaveAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    try
    {
        var document = new WorkspaceDocument();
        var profile = new ConnectionProfile { Host = "layout.example" };
        document.Profiles.Add(profile);
        var session = new OpenSessionState { ProfileId = profile.Id, Title = "Layout" };
        document.OpenSessions.Add(session);
        document.Settings.RestoreOpenSessions = true;
        document.Settings.SaveProgramLayout = false;
        document.Settings.TerminalLayout = TerminalLayoutMode.Rows;
        document.Settings.WindowWidth = 1500;
        document.Settings.WindowLeft = 700;
        document.DockLayout = TerminalDockLayoutNode.Leaf(session.Id);
        var liveDock = document.DockLayout;
        var store = new JsonWorkspaceStore(Path.Combine(root, "workspace.json"));
        await store.SaveAsync(document);
        var restored = await store.LoadAsync();
        True(!restored.Settings.SaveProgramLayout && restored.OpenSessions.Single().Id == session.Id,
            "Disabling layout saving lost the saved session.");
        True(restored.Settings.TerminalLayout == TerminalLayoutMode.Single && restored.Settings.WindowLeft is null,
            "Disabled layout saving preserved geometry.");
        True(document.Settings.WindowWidth == 1500 && document.Settings.WindowLeft == 700 && ReferenceEquals(document.DockLayout, liveDock),
            "Saving without layouts mutated the active workspace.");
        document.Settings.SaveProgramLayout = true;
        await store.SaveAsync(document);
        restored = await store.LoadAsync();
        True(restored.Settings.TerminalLayout == TerminalLayoutMode.Rows && restored.Settings.WindowWidth == 1500,
            "Enabling layout saving did not persist the active layout.");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}

static async Task TestWorkspaceMigrationAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    var profileId = Guid.NewGuid();
    try
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 1,
              "settings": {
                "restoreOpenSessions": true
              },
              "profiles": [
                {
                  "id": "{{profileId}}",
                  "name": "Migrated",
                  "host": "migrated.example.net",
                  "protocol": "ssh",
                  "port": 22
                }
              ],
              "openProfileIds": [
                "{{profileId}}",
                "{{profileId}}"
              ]
            }
            """);

        var loaded = await new JsonWorkspaceStore(path).LoadAsync();
        True(
            loaded.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
            "Workspace schema was not migrated in memory.");
        True(
            loaded.Profiles.Single().IncludeInBatch,
            "Legacy profiles did not retain default batch inclusion.");
        True(loaded.OpenSessions.Count == 2, "Duplicate open profile instances were not migrated.");
        True(
            loaded.OpenSessions.Select(session => session.Id).Distinct().Count() == 2,
            "Migrated session instances did not receive unique IDs.");
        True(
            loaded.OpenSessions.All(session => session.ProfileId == profileId),
            "Migrated session profile changed.");
        True(
            loaded.ActiveSessionId == loaded.OpenSessions[^1].Id,
            "Schema 1 migration did not select the final restored session.");
        var layoutIds = new TerminalDockLayoutOperations().EnumerateSessionIds(loaded.DockLayout);
        Equal(loaded.OpenSessions.Select(session => session.Id), layoutIds);
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceSchema2MigrationAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        Directory.CreateDirectory(root);
        var folder = new ConnectionFolder
        {
            Name = "Expanded",
            IsExpanded = true,
        };
        var profile = new ConnectionProfile
        {
            Name = "Shared profile",
            Host = "shared.example.net",
            FolderId = folder.Id,
        };
        var first = new OpenSessionState
        {
            ProfileId = profile.Id,
            Title = "First tab",
        };
        var second = new OpenSessionState
        {
            ProfileId = profile.Id,
            Title = "Second tab",
        };
        var legacy = new WorkspaceDocument
        {
            SchemaVersion = 2,
            Settings = new WorkspaceSettings
            {
                ShowServerTree = false,
                ServerTreeWidth = 410,
                ConfirmBeforeClosingSessions = false,
            },
            Folders = [folder],
            Profiles = [profile],
            OpenSessions = [first, second],
            DockLayout = new TerminalDockLayoutNode
            {
                Orientation = TerminalSplitOrientation.Columns,
                Ratio = 0.3,
                First = TerminalDockLayoutNode.Leaf(first.Id),
                Second = TerminalDockLayoutNode.Leaf(second.Id),
            },
        };
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
            },
        };
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(legacy, options));

        var loaded = await new JsonWorkspaceStore(path).LoadAsync();
        True(
            loaded.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
            "Schema 2 was not migrated in memory.");
        Equal(
            new[] { first.Id, second.Id },
            loaded.OpenSessions.Select(session => session.Id));
        Equal(
            new[] { "First tab", "Second tab" },
            loaded.OpenSessions.Select(session => session.Title));
        True(
            loaded.ActiveSessionId == second.Id,
            "Schema 2 migration did not select the final restored session.");
        Equal(
            new[] { first.Id, second.Id },
            new TerminalDockLayoutOperations().EnumerateSessionIds(
                loaded.DockLayout));
        True(
            !loaded.ShellPreferences.ShowSidebar &&
            loaded.ShellPreferences.SidebarWidth == 410 &&
            !loaded.ShellPreferences.ConfirmQuitWithOpenSessions &&
            loaded.ShellPreferences.ExpandedFolderIds.Contains(folder.Id),
            "Legacy shell preferences were not migrated.");
        True(
            !loaded.Profiles.Single().AutoLoginEnabled &&
            !loaded.Settings.CloseTabsOnUnexpectedExit,
            "New security/lifecycle settings did not use safe defaults.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceSchema3MigrationAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    var profileId = Guid.NewGuid();
    var firstSessionId = Guid.NewGuid();
    var secondSessionId = Guid.NewGuid();
    try
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 3,
              "settings": {
                "restoreOpenSessions": true
              },
              "profiles": [
                {
                  "id": "{{profileId}}",
                  "name": "Schema 3",
                  "host": "schema3.example.net",
                  "protocol": "ssh",
                  "port": 22
                }
              ],
              "openSessions": [
                {
                  "id": "{{firstSessionId}}",
                  "profileId": "{{profileId}}",
                  "title": "First"
                },
                {
                  "id": "{{secondSessionId}}",
                  "profileId": "{{profileId}}",
                  "title": "Second"
                }
              ]
            }
            """);

        var store = new JsonWorkspaceStore(path);
        var migrated = await store.LoadAsync();
        True(
            migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
            "Schema 3 was not migrated in memory.");
        True(
            migrated.ActiveSessionId == secondSessionId,
            "Schema 3 migration did not select the final restored session.");
        Equal(
            new[] { firstSessionId, secondSessionId },
            new TerminalDockLayoutOperations().EnumerateSessionIds(
                migrated.DockLayout));

        migrated.ActiveSessionId = Guid.NewGuid();
        await store.SaveAsync(migrated);
        var repaired = await store.LoadAsync();
        True(
            repaired.ActiveSessionId == secondSessionId,
            "A stale active-session reference was not repaired.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceSchema4MigrationAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    var profileId = Guid.NewGuid();
    var sessionId = Guid.NewGuid();
    try
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 4,
              "settings": {
                "restoreOpenSessions": true
              },
              "profiles": [
                {
                  "id": "{{profileId}}",
                  "name": "Schema 4",
                  "host": "schema4.example.net",
                  "protocol": "ssh",
                  "port": 22
                }
              ],
              "openSessions": [
                {
                  "id": "{{sessionId}}",
                  "profileId": "{{profileId}}",
                  "title": "Legacy broadcast target"
                }
              ],
              "activeSessionId": "{{sessionId}}"
            }
            """);

        var store = new JsonWorkspaceStore(path);
        var migrated = await store.LoadAsync();
        True(
            migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
            "Schema 4 was not migrated in memory.");
        True(
            migrated.OpenSessions.Single().IncludeInBroadcast,
            "A legacy broadcast target did not use the safe checked default.");

        await store.SaveAsync(migrated);
        using var json = JsonDocument.Parse(
            await File.ReadAllTextAsync(path));
        var rootElement = json.RootElement;
        True(
            rootElement.GetProperty("schemaVersion").GetInt32() ==
                WorkspaceDocument.CurrentSchemaVersion,
            "The migrated workspace did not write the current schema.");
        True(
            rootElement
                .GetProperty("openSessions")[0]
                .GetProperty("includeInBroadcast")
                .GetBoolean(),
            "The migrated broadcast choice was not serialized explicitly.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceSchema5MigrationAsync()
{
    var root = Path.Combine(
        Path.GetTempPath(),
        "nmtputty-tests",
        Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    var profileId = Guid.NewGuid();
    try
    {
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 5,
              "profiles": [
                {
                  "id": "{{profileId}}",
                  "name": "Schema 5",
                  "host": "schema5.example.net",
                  "protocol": "ssh",
                  "port": 22
                }
              ]
            }
            """);

        var store = new JsonWorkspaceStore(path);
        var migrated = await store.LoadAsync();
        var profile = migrated.Profiles.Single();
        True(
            migrated.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion,
            "Schema 5 was not migrated in memory.");
        True(
            profile.ConnectionSourceId is null &&
            profile.ConnectionSourceItemId is null,
            "Legacy profiles invented connection-source provenance.");

        await store.SaveAsync(migrated);
        using var json = JsonDocument.Parse(
            await File.ReadAllTextAsync(path));
        True(
            json.RootElement
                .GetProperty("schemaVersion")
                .GetInt32() == WorkspaceDocument.CurrentSchemaVersion,
            "The migrated workspace did not write the current schema.");

        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 6,
              "profiles": [
                {
                  "id": "{{profileId}}",
                  "name": "Schema 6",
                  "host": "schema6.example.net",
                  "protocol": "ssh",
                  "port": 22
                }
              ],
              "shellPreferences": {
                "treeSort": "manual",
                "sortFoldersFirst": true
              }
            }
            """);
        var schema6 = await store.LoadAsync();
        True(
            schema6.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion &&
            schema6.ShellPreferences.ManualTreeItemOrder.Count == 0,
            "Schema 6 invented a manual tree order during migration.");

        await File.WriteAllTextAsync(
            path,
            """
            {
              "schemaVersion": 7,
              "settings": {
                "serverTreeWidth": 280
              },
              "shellPreferences": {
                "sidebarWidth": 280
              }
            }
            """);
        var schema7Default = await store.LoadAsync();
        True(
            schema7Default.SchemaVersion ==
                WorkspaceDocument.CurrentSchemaVersion &&
            schema7Default.Settings.ServerTreeWidth == 320 &&
            schema7Default.ShellPreferences.SidebarWidth == 320,
            "Schema 7 did not migrate the legacy default sidebar width.");

        await File.WriteAllTextAsync(
            path,
            """
            {
              "schemaVersion": 7,
              "settings": {
                "serverTreeWidth": 300
              },
              "shellPreferences": {
                "sidebarWidth": 300
              }
            }
            """);
        var schema7Custom = await store.LoadAsync();
        True(
            schema7Custom.Settings.ServerTreeWidth == 300 &&
            schema7Custom.ShellPreferences.SidebarWidth == 300,
            "Schema 7 migration replaced a user-resized sidebar width.");

        await File.WriteAllTextAsync(
            path,
            """
            {
              "schemaVersion": 8
            }
            """);
        var schema8 = await store.LoadAsync();
        True(
            schema8.SchemaVersion == WorkspaceDocument.CurrentSchemaVersion &&
            schema8.PendingCredentialDeletionProfileIds.Count == 0,
            "Schema 8 did not default the credential cleanup queue safely.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestTreeExchangeAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "tree.json");
    try
    {
        var parent = new ConnectionFolder { Name = "Production" };
        var child = new ConnectionFolder { Name = "Web", ParentId = parent.Id };
        var profile = new ConnectionProfile
        {
            TerminalBackendId = "kitty",
            Name = "web-01",
            Host = "web-01.example.net",
            FolderId = child.Id,
            AutoLoginEnabled = true,
            AutoLoginDelaySeconds = 2.5
        };
        var exchange = new ConnectionTreeExchangeService();
        await exchange.ExportAsync(path, new[] { parent, child }, new[] { profile });
        var baseline = await File.ReadAllTextAsync(path);

        var targetId = Guid.NewGuid();
        var imported = await exchange.ImportAsync(path, targetId);
        True(imported.Folders.Count == 2, "Folder count changed.");
        True(imported.Profiles.Count == 1, "Profile count changed.");
        True(imported.Folders.All(folder => folder.Id != parent.Id && folder.Id != child.Id),
            "Imported folder IDs were not remapped.");
        True(imported.Profiles[0].Id != profile.Id, "Imported profile ID was not remapped.");
        True(
            imported.Profiles[0].TerminalBackendId == "kitty",
            "Imported profile backend changed.");
        True(
            !imported.Profiles[0].AutoLoginEnabled &&
            imported.Profiles[0].AutoLoginDelaySeconds == 2.5,
            "Imported profile did not safely disarm automatic login.");

        var importedParent = imported.Folders.Single(folder => folder.Name == "Production");
        var importedChild = imported.Folders.Single(folder => folder.Name == "Web");
        True(importedParent.ParentId == targetId, "Imported root was not attached to the target.");
        True(importedChild.ParentId == importedParent.Id, "Imported hierarchy changed.");
        True(imported.Profiles[0].FolderId == importedChild.Id, "Imported profile folder changed.");

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                await exchange.ExportAsync(
                    path,
                    [new ConnectionFolder { Name = "Must not replace" }],
                    [],
                    cancelled.Token);
                throw new InvalidOperationException(
                    "A cancelled tree export committed its replacement.");
            }
            catch (OperationCanceledException)
            {
                // Expected.
            }
        }

        True(
            await File.ReadAllTextAsync(path) == baseline,
            "A cancelled tree export changed the primary file.");
        True(
            Directory.GetFiles(root, "*.tmp").Length == 0,
            "A cancelled tree export left a temporary file.");

        await File.WriteAllBytesAsync(path, [0xC3, 0x28]);
        try
        {
            await exchange.ImportAsync(path);
            throw new InvalidOperationException(
                "Malformed UTF-8 tree data was accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static Task TestTreeOperationsAsync()
{
    var root = new ConnectionFolder { Name = "Root" };
    var child = new ConnectionFolder { Name = "Child", ParentId = root.Id };
    var leaf = new ConnectionFolder { Name = "Leaf", ParentId = child.Id };
    var profile = new ConnectionProfile
    {
        Name = "Server",
        Host = "example.net",
        FolderId = root.Id,
        AutoLoginEnabled = true,
    };
    var folders = new List<ConnectionFolder> { root, child, leaf };
    var profiles = new List<ConnectionProfile> { profile };
    var operations = new ConnectionTreeOperations();

    True(!operations.CanMoveFolder(root.Id, leaf.Id, folders), "A parent could move into its descendant.");
    try
    {
        operations.MoveFolder(root.Id, leaf.Id, folders);
        throw new InvalidOperationException("A cyclic move was accepted.");
    }
    catch (InvalidOperationException)
    {
        // Expected.
    }

    operations.MoveFolder(leaf.Id, null, folders);
    True(leaf.ParentId is null, "Folder did not move to the root.");
    operations.MoveProfile(profile.Id, child.Id, profiles, folders);
    True(profile.FolderId == child.Id, "Profile did not move to the target folder.");

    var duplicate = operations.DuplicateFolderTree(root.Id, folders, profiles);
    True(duplicate.Folders.Count == 2, "Folder subtree size changed while duplicating.");
    True(duplicate.Profiles.Count == 1, "Subtree profile was not duplicated.");
    True(duplicate.Folders.All(folder => folder.Id != root.Id && folder.Id != child.Id),
        "Duplicated folders reused source IDs.");
    var duplicateRoot = duplicate.Folders.Single(folder => folder.ParentId == root.ParentId);
    var duplicateChild = duplicate.Folders.Single(folder => folder.ParentId == duplicateRoot.Id);
    True(duplicate.Profiles[0].FolderId == duplicateChild.Id, "Duplicated profile hierarchy changed.");
    True(
        !duplicate.Profiles[0].AutoLoginEnabled,
        "A duplicated saved profile retained armed automatic login without its vault entry.");
    return Task.CompletedTask;
}

static Task TestDockLayoutAsync()
{
    var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
    var operations = new TerminalDockLayoutOperations();
    var layout = operations.CreateBalanced(ids);
    Equal(ids, operations.EnumerateSessionIds(layout));

    for (var sessionCount = 1; sessionCount <= 32; sessionCount++)
    {
        var balancedIds = Enumerable
            .Range(0, sessionCount)
            .Select(_ => Guid.NewGuid())
            .ToArray();
        var balanced = operations.CreateBalanced(balancedIds);
        var leafAreas = MeasureDockLeafAreas(balanced);
        Equal(balancedIds, operations.EnumerateSessionIds(balanced));
        True(
            leafAreas.Count == sessionCount &&
            leafAreas.Values.All(area =>
                Math.Abs(area - (1d / sessionCount)) < 0.0000000001),
            $"Balanced layout did not allocate equal area for {sessionCount} sessions.");
        True(
            MeasureDockDepth(balanced) ==
                (int)Math.Ceiling(Math.Log2(sessionCount)),
            $"Balanced layout was deeper than necessary for {sessionCount} sessions.");
    }

    var duplicateId = Guid.NewGuid();
    Equal(
        new[] { duplicateId },
        operations.EnumerateSessionIds(
            operations.CreateBalanced(
                [Guid.Empty, duplicateId, duplicateId])));

    layout = operations.Dock(layout, ids[3], ids[1], TerminalDockEdge.Left);
    Equal(
        new[] { ids[0], ids[3], ids[1], ids[2] },
        operations.EnumerateSessionIds(layout));

    layout = operations.Remove(layout, ids[0]);
    Equal(
        new[] { ids[3], ids[1], ids[2] },
        operations.EnumerateSessionIds(layout));

    var malformed = new TerminalDockLayoutNode
    {
        Orientation = (TerminalSplitOrientation)999,
        Ratio = double.NaN,
        First = TerminalDockLayoutNode.Leaf(ids[1]),
        Second = new TerminalDockLayoutNode
        {
            Ratio = -4,
            First = TerminalDockLayoutNode.Leaf(ids[1]),
            Second = TerminalDockLayoutNode.Leaf(Guid.NewGuid())
        }
    };
    var normalized = operations.Normalize(malformed, ids);
    var normalizedIds = operations.EnumerateSessionIds(normalized);
    True(normalizedIds.Count == ids.Length, "Normalization lost allowed sessions.");
    True(normalizedIds.Distinct().Count() == ids.Length, "Normalization retained duplicate leaves.");
    True(ids.All(normalizedIds.Contains), "Normalization retained an unknown session.");
    AssertDockRatios(normalized);
    True(
        operations.FindNearestEdge(2, 50, 100, 100) == TerminalDockEdge.Left,
        "Left dock target changed.");
    True(
        operations.FindNearestEdge(98, 50, 100, 100) == TerminalDockEdge.Right,
        "Right dock target changed.");
    True(
        operations.FindNearestEdge(50, 2, 100, 100) == TerminalDockEdge.Top,
        "Top dock target changed.");
    True(
        operations.FindNearestEdge(50, 98, 100, 100) == TerminalDockEdge.Bottom,
        "Bottom dock target changed.");

    var soakIds = Enumerable
        .Range(0, 8)
        .Select(_ => Guid.NewGuid())
        .ToArray();
    var soakLayout = operations.CreateBalanced(soakIds);
    var edges = Enum.GetValues<TerminalDockEdge>();
    for (var iteration = 0; iteration < 512; iteration++)
    {
        var movedIndex = iteration % soakIds.Length;
        var targetIndex = (iteration * 3 + 1) % soakIds.Length;
        if (targetIndex == movedIndex)
        {
            targetIndex = (targetIndex + 1) % soakIds.Length;
        }

        soakLayout = operations.Dock(
            soakLayout,
            soakIds[movedIndex],
            soakIds[targetIndex],
            edges[iteration % edges.Length]);
        if (iteration % 11 == 0)
        {
            soakLayout = operations.Normalize(
                soakLayout,
                soakIds);
        }

        var leaves = operations.EnumerateSessionIds(soakLayout);
        True(
            leaves.Count == soakIds.Length &&
            leaves.Distinct().Count() == soakIds.Length &&
            soakIds.All(leaves.Contains),
            $"Dock soak corrupted its leaves at iteration {iteration}.");
        AssertDockRatios(soakLayout);
    }

    foreach (var sessionId in soakIds)
    {
        soakLayout = operations.Remove(soakLayout, sessionId);
    }

    True(
        soakLayout is null,
        "Dock soak retained an empty split branch.");
    return Task.CompletedTask;
}

static Task TestDockDragTargetingAsync()
{
    var draggedId = Guid.NewGuid();
    var leftId = Guid.NewGuid();
    var nestedTopId = Guid.NewGuid();
    var nestedBottomId = Guid.NewGuid();
    var operations = new TerminalDockLayoutOperations();
    var panes = new[]
    {
        new TerminalDockPaneBounds(draggedId, 0, 0, 300, 600),
        new TerminalDockPaneBounds(leftId, 305, 0, 300, 600),
        new TerminalDockPaneBounds(nestedTopId, 610, 0, 390, 295),
        new TerminalDockPaneBounds(nestedBottomId, 610, 300, 390, 300)
    };

    var left = operations.FindDropTarget(
        draggedId,
        307,
        300,
        panes);
    True(
        left is { SessionId: var leftTarget, Edge: TerminalDockEdge.Left } &&
        leftTarget == leftId &&
        left.Value.Bounds == panes[1],
        "A visible pane's left edge was not targeted.");

    var right = operations.FindDropTarget(
        draggedId,
        998,
        450,
        panes);
    True(
        right is { SessionId: var rightTarget, Edge: TerminalDockEdge.Right } &&
        rightTarget == nestedBottomId,
        "A nested pane's right edge was not targeted.");

    var top = operations.FindDropTarget(
        draggedId,
        805,
        2,
        panes);
    True(
        top is { SessionId: var topTarget, Edge: TerminalDockEdge.Top } &&
        topTarget == nestedTopId,
        "A nested pane's top edge was not targeted.");

    var bottom = operations.FindDropTarget(
        draggedId,
        805,
        293,
        panes);
    True(
        bottom is { SessionId: var bottomTarget, Edge: TerminalDockEdge.Bottom } &&
        bottomTarget == nestedTopId,
        "A nested pane's bottom edge was not targeted.");

    var fallback = new TerminalDockPaneBounds(leftId, 0, 0, 1000, 600);
    True(
        operations.FindDropTarget(
            draggedId,
            150,
            300,
            panes,
            fallback) is null,
        "Dropping over the dragged pane incorrectly used the fallback target.");
    True(
        operations.FindDropTarget(
            draggedId,
            607,
            300,
            panes,
            fallback) is null,
        "Dropping over a splitter gap incorrectly used the fallback target.");

    var singlePaneFallback = operations.FindDropTarget(
        draggedId,
        998,
        300,
        [panes[0]],
        fallback);
    True(
        singlePaneFallback is
        {
            SessionId: var fallbackTarget,
            Edge: TerminalDockEdge.Right
        } &&
        fallbackTarget == leftId,
        "Single-pane dragging did not use the full-surface fallback target.");
    True(
        operations.FindDropTarget(
            Guid.Empty,
            1,
            1,
            panes) is null &&
        operations.FindDropTarget(
            draggedId,
            double.NaN,
            1,
            panes) is null,
        "Invalid drag input produced a dock target.");
    return Task.CompletedTask;
}

static void AssertDockRatios(TerminalDockLayoutNode? node)
{
    if (node is null || node.SessionId is not null)
    {
        return;
    }

    True(node.Ratio is >= 0.05 and <= 0.95, "Dock ratio was not repaired.");
    AssertDockRatios(node.First);
    AssertDockRatios(node.Second);
}

static Dictionary<Guid, double> MeasureDockLeafAreas(
    TerminalDockLayoutNode? node)
{
    var result = new Dictionary<Guid, double>();
    AccumulateDockLeafAreas(node, 1, result);
    return result;
}

static void AccumulateDockLeafAreas(
    TerminalDockLayoutNode? node,
    double area,
    IDictionary<Guid, double> result)
{
    if (node is null)
    {
        return;
    }

    if (node.SessionId is Guid sessionId)
    {
        result.Add(sessionId, area);
        return;
    }

    AccumulateDockLeafAreas(node.First, area * node.Ratio, result);
    AccumulateDockLeafAreas(
        node.Second,
        area * (1 - node.Ratio),
        result);
}

static int MeasureDockDepth(TerminalDockLayoutNode? node)
{
    return node is null || node.SessionId is not null
        ? 0
        : 1 + Math.Max(
            MeasureDockDepth(node.First),
            MeasureDockDepth(node.Second));
}

static Task TestTreeClipboardAsync()
{
    var root = new ConnectionFolder { Name = "Production" };
    var child = new ConnectionFolder { Name = "Web", ParentId = root.Id };
    var profile = new ConnectionProfile
    {
        TerminalBackendId = "kitty",
        Name = "web-01",
        Host = "web-01.example.net",
        FolderId = child.Id,
        AutoLoginEnabled = true,
        AutoLoginDelaySeconds = 2.5
    };
    var exchange = new ConnectionTreeExchangeService();
    var json = exchange.ExportToJson([root, child], [profile]);
    var firstTarget = Guid.NewGuid();
    var secondTarget = Guid.NewGuid();
    var first = exchange.ImportFromJson(json, firstTarget);
    var second = exchange.ImportFromJson(json, secondTarget);

    var firstRoot = first.Folders.Single(folder => folder.Name == root.Name);
    var firstChild = first.Folders.Single(folder => folder.Name == child.Name);
    True(firstRoot.ParentId == firstTarget, "Clipboard root did not attach to the target.");
    True(firstChild.ParentId == firstRoot.Id, "Clipboard folder hierarchy changed.");
    True(first.Profiles.Single().FolderId == firstChild.Id, "Clipboard profile hierarchy changed.");
    True(
        first.Profiles.Single().TerminalBackendId == "kitty",
        "Clipboard profile backend changed.");
    True(
        !first.Profiles.Single().AutoLoginEnabled &&
        first.Profiles.Single().AutoLoginDelaySeconds == 2.5,
        "Clipboard paste did not safely disarm automatic login.");
    True(
        !first.Folders.Select(folder => folder.Id).Intersect(second.Folders.Select(folder => folder.Id)).Any(),
        "Separate clipboard pastes reused folder IDs.");
    True(first.Profiles.Single().Id != second.Profiles.Single().Id,
        "Separate clipboard pastes reused profile IDs.");

    var secretCanary = "clipboard-secret-canary";
    var secretNode = JsonNode.Parse(json)
        ?? throw new InvalidOperationException(
            "The clipboard fixture could not be parsed.");
    var secretProfile = secretNode["profiles"]?[0] as JsonObject
        ?? throw new InvalidOperationException(
            "The clipboard fixture profile is missing.");
    secretProfile["password"] = secretCanary;
    try
    {
        _ = exchange.ImportFromJson(secretNode.ToJsonString());
        throw new InvalidOperationException(
            "Clipboard import accepted a secret-shaped field.");
    }
    catch (InvalidDataException exception)
    {
        True(
            !exception.ToString().Contains(
                secretCanary,
                StringComparison.Ordinal),
            "Clipboard rejection exposed a secret value.");
    }

    var unknownNode = JsonNode.Parse(json)
        ?? throw new InvalidOperationException(
            "The clipboard fixture could not be parsed.");
    unknownNode["futureSetting"] = true;
    try
    {
        _ = exchange.ImportFromJson(unknownNode.ToJsonString());
        throw new InvalidOperationException(
            "Clipboard import silently ignored an unknown field.");
    }
    catch (InvalidDataException)
    {
        // Expected.
    }

    try
    {
        _ = exchange.ImportFromJson(json + "\uD800");
        throw new InvalidOperationException(
            "Clipboard import accepted invalid Unicode.");
    }
    catch (InvalidDataException)
    {
        // Expected.
    }

    profile.Name = new string(
        'n',
        JsonWorkspaceStore.MaximumNameCharacters + 1);
    try
    {
        _ = exchange.ExportToJson([root, child], [profile]);
        throw new InvalidOperationException(
            "Clipboard export accepted an overlong profile name.");
    }
    catch (InvalidDataException)
    {
        // Expected.
    }

    var outputTooLarge = Enumerable.Range(0, 8)
        .Select(index => new ConnectionProfile
        {
            Name = $"Large {index}",
            Host = "example.test",
            StartupScript = new string(
                'x',
                TerminalScriptCompiler.MaximumEncodedBytes),
        })
        .ToArray();
    try
    {
        _ = exchange.ExportToJson([], outputTooLarge);
        throw new InvalidOperationException(
            "Clipboard export exceeded its encoded byte limit.");
    }
    catch (InvalidDataException)
    {
        // Expected.
    }

    return Task.CompletedTask;
}

static async Task TestWorkspaceCycleAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        var first = new ConnectionFolder { Name = "One" };
        var second = new ConnectionFolder { Name = "Two", ParentId = first.Id };
        first.ParentId = second.Id;
        var document = new WorkspaceDocument { Folders = [first, second] };
        var store = new JsonWorkspaceStore(path);
        await store.SaveAsync(document);

        var loaded = await store.LoadAsync();
        True(loaded.Folders.Any(folder => folder.ParentId is null), "Cycle was not attached to the root.");
        var byId = loaded.Folders.ToDictionary(folder => folder.Id);
        foreach (var folder in loaded.Folders)
        {
            var seen = new HashSet<Guid>();
            var current = folder;
            while (current.ParentId is Guid parentId)
            {
                True(seen.Add(current.Id), "A folder cycle remained after normalization.");
                current = byId[parentId];
            }
        }
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceHotkeysAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    try
    {
        var document = new WorkspaceDocument();
        document.Settings.Hotkeys[HotkeyAction.NextSession] = "Ctrl+Q";
        document.Settings.Hotkeys[HotkeyAction.PreviousSession] = "Ctrl+Q";
        document.Settings.Hotkeys[HotkeyAction.CloseSession] = "A";
        var store = new JsonWorkspaceStore(path);
        await store.SaveAsync(document);

        var loaded = await store.LoadAsync();
        True(loaded.Settings.Hotkeys[HotkeyAction.NextSession] == "Ctrl+Q",
            "The first valid hotkey changed.");
        True(loaded.Settings.Hotkeys[HotkeyAction.PreviousSession] == "Ctrl+Shift+Tab",
            "A duplicate hotkey was not repaired.");
        True(loaded.Settings.Hotkeys[HotkeyAction.CloseSession] == "Ctrl+W",
            "An unsafe hotkey was not repaired.");
        True(
            loaded.Settings.Hotkeys[HotkeyAction.FocusTerminal] ==
                "Ctrl+OemTilde",
            "The terminal-focus default was not added to the workspace.");
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestWorkspaceDuplicateIdsAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "workspace.json");
    Directory.CreateDirectory(root);
    try
    {
        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        var id = Guid.NewGuid();
        var document = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder { Id = id, Name = "One" },
                new ConnectionFolder { Id = id, Name = "Two" }
            ]
        };
        var store = new JsonWorkspaceStore(path);
        try
        {
            await store.SaveAsync(document);
            throw new InvalidOperationException(
                "A workspace with duplicate folder IDs was saved.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        True(
            !File.Exists(path),
            "A rejected duplicate-ID save created a primary workspace.");
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(document, serializerOptions));
        try
        {
            await store.LoadAsync();
            throw new InvalidOperationException("Duplicate folder IDs were accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        var duplicateIdPrimary = await File.ReadAllTextAsync(path);
        var crossKindId = Guid.NewGuid();
        var crossKindDocument = new WorkspaceDocument
        {
            Folders =
            [
                new ConnectionFolder { Id = crossKindId, Name = "Folder" },
            ],
            Profiles =
            [
                new ConnectionProfile
                {
                    Id = crossKindId,
                    Name = "Profile",
                    Host = "example.net",
                },
            ],
        };
        try
        {
            await store.SaveAsync(crossKindDocument);
            throw new InvalidOperationException(
                "A workspace with a cross-kind ID collision was saved.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }

        Equal(
            duplicateIdPrimary,
            await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(crossKindDocument, serializerOptions));
        try
        {
            await store.LoadAsync();
            throw new InvalidOperationException(
                "A folder/profile cross-kind ID collision was accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static async Task TestTreeCycleAsync()
{
    var root = Path.Combine(Path.GetTempPath(), "nmtputty-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(root, "cycle.json");
    Directory.CreateDirectory(root);
    try
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await File.WriteAllTextAsync(
            path,
            $$"""
            {
              "schemaVersion": 1,
              "folders": [
                { "id": "{{firstId}}", "parentId": "{{secondId}}", "name": "One", "isExpanded": true },
                { "id": "{{secondId}}", "parentId": "{{firstId}}", "name": "Two", "isExpanded": true }
              ],
              "profiles": []
            }
            """);

        try
        {
            await new ConnectionTreeExchangeService().ImportAsync(path);
            throw new InvalidOperationException("Cyclic folders were accepted.");
        }
        catch (InvalidDataException)
        {
            // Expected.
        }
    }
    finally
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }
}

static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual)
{
    if (!expected.SequenceEqual(actual))
    {
        throw new InvalidOperationException(
            $"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }
}

static void True(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void Throws<TException>(Action action)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(
        $"Expected {typeof(TException).Name}.");
}
