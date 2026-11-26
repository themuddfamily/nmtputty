using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.IsolatedDesktopSoak;

internal static partial class Program
{
    private const string CreatedProfileName = "CRUD Alpha";
    private const string CreatedProfileHost = "alpha.example.invalid";
    private const string EditedProfileName = "CRUD Beta";
    private const string EditedProfileHost = "beta.example.invalid";

    private static async Task<ProfileCrudEvidence>
        ExerciseProfileCrudAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            string puttyPath,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        await WriteProfileCrudWorkspaceAsync(
            appDirectory,
            puttyPath);
        return await RunOnDesktopStaThreadAsync(
            desktop,
            () => RunProfileCrudLifecycleAsync(
                desktop,
                harnessDesktop,
                desktopName,
                appPath,
                appDirectory,
                appIdentities));
    }

    private static async Task<ProfileCrudEvidence>
        RunProfileCrudLifecycleAsync(
            IntPtr desktop,
            IntPtr harnessDesktop,
            string desktopName,
            string appPath,
            string appDirectory,
            IDictionary<int, ProcessIdentity> appIdentities)
    {
        if (NativeMethods.GetThreadDesktop(
                NativeMethods.GetCurrentThreadId()) != desktop)
        {
            throw new InvalidOperationException(
                "The profile CRUD UI Automation worker is not on the " +
                "isolated desktop.");
        }

        var workspacePath = Path.Combine(
            appDirectory,
            "nmtputty.json");
        var evidence = new ProfileCrudEvidence
        {
            UsedIsolatedDesktop = true,
        };
        await RequireEmptyProfileCrudWorkspaceAsync(
            workspacePath,
            "initial");

        var first = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(first.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.CreateEditApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.CreateEditMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            RequireProfileCrudIsolation(
                desktop,
                harnessDesktop,
                mainWindow,
                "create/edit");
            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromMilliseconds(500));
            await ExerciseHelpUpdateDialogsAsync(desktop, app.Id, mainWindow);
            await OpenQuickConnectFlyoutAsync(mainWindow);
            evidence.QuickConnectProtocolLabels =
                await RequireCanonicalProtocolLabelsAsync(
                    mainWindow,
                    app.Id,
                    "QuickProtocolComboBox",
                    LaunchTimeout);

            var add = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "AddServerButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.AddButtonName = add.Current.Name;
            evidence.AddButtonHelpText = add.Current.HelpText;
            if (!string.Equals(
                    evidence.AddButtonName,
                    "Add server",
                    StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(
                    evidence.AddButtonHelpText))
            {
                throw new InvalidOperationException(
                    "The Add server entry point lost its accessible name or " +
                    "help text.");
            }

            InvokeAutomationElement(add);
            var addDialog = await WaitForOwnedDialogAsync(
                desktop,
                app.Id,
                mainWindow,
                "Add server",
                LaunchTimeout);
            evidence.AddDialogHandle =
                NativeMethods.FormatHandle(addDialog);
            evidence.AccessibleFieldNames =
                await ReadProfileEditorFieldNamesAsync(
                    addDialog,
                    LaunchTimeout);
            evidence.ProfileEditorProtocolLabels =
                await RequireCanonicalProtocolLabelsAsync(
                    addDialog,
                    app.Id,
                    "ProfileProtocolComboBox",
                    LaunchTimeout);
            await PopulateProfileEditorAsync(
                addDialog,
                app.Id,
                CreatedProfileName,
                CreatedProfileHost,
                ConnectionProtocol.Rlogin,
                port: 2201,
                username: "alice",
                arguments: "-v",
                startupScript: "CREATE",
                autoReconnect: true,
                includeInBatch: false,
                LaunchTimeout);
            evidence.AddBackendSelection =
                await ReadProfileComboSelectionAsync(
                    addDialog,
                    "ProfileBackendComboBox",
                    LaunchTimeout);
            if (!evidence.AddBackendSelection.SequenceEqual(
                    ["PuTTY"],
                    StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "A new profile did not visibly default to PuTTY. " +
                    $"Selected automation items: " +
                    $"'{string.Join("', '", evidence.AddBackendSelection)}'.");
            }

            var addSave = await WaitForAutomationElementByIdAsync(
                addDialog,
                "ProfileSaveButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.SaveButtonName = addSave.Current.Name;
            evidence.SaveButtonHelpText =
                addSave.Current.HelpText;
            InvokeAutomationElement(addSave);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(addDialog),
                LaunchTimeout,
                "The Add server dialog did not close after Save.");

            var created = await WaitForProfileAsync(
                workspacePath,
                profile => ProfileMatches(
                    profile,
                    CreatedProfileName,
                    CreatedProfileHost,
                    ConnectionProtocol.Rlogin,
                    port: 2201,
                    username: "alice",
                    arguments: "-v",
                    startupScript: "CREATE",
                    autoReconnect: true,
                    includeInBatch: false),
                LaunchTimeout,
                "created");
            evidence.ProfileId = created.Id;
            evidence.CreatedProfile =
                ProfileCrudProfileEvidence.From(created);

            var createdItem = await WaitForAutomationElementAsync(
                mainWindow,
                CreatedProfileName,
                ControlType.TreeItem,
                LaunchTimeout);
            evidence.CreatedTreeItemHelpText =
                createdItem.Current.HelpText;
            if (!evidence.CreatedTreeItemHelpText.Contains(
                    CreatedProfileHost,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The created tree item did not expose its endpoint to " +
                    "assistive technology.");
            }

            SelectAutomationElement(createdItem);
            var edit = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "EditTreeItemButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.EditButtonName = edit.Current.Name;
            evidence.EditButtonHelpText = edit.Current.HelpText;
            InvokeAutomationElement(edit);

            var editDialog = await WaitForOwnedDialogAsync(
                desktop,
                app.Id,
                mainWindow,
                "Edit server",
                LaunchTimeout);
            evidence.EditDialogHandle =
                NativeMethods.FormatHandle(editDialog);
            await RequireProfileEditorValuesAsync(
                editDialog,
                CreatedProfileName,
                CreatedProfileHost,
                ConnectionProtocol.Rlogin,
                port: 2201,
                username: "alice",
                arguments: "-v",
                startupScript: "CREATE",
                autoReconnect: true,
                includeInBatch: false,
                LaunchTimeout);
            await PopulateProfileEditorAsync(
                editDialog,
                app.Id,
                EditedProfileName,
                EditedProfileHost,
                ConnectionProtocol.Telnet,
                port: 2202,
                username: "bob",
                arguments: "-no-antispoof",
                startupScript: "UPDATED",
                autoReconnect: false,
                includeInBatch: true,
                LaunchTimeout);

            var editSave = await WaitForAutomationElementByIdAsync(
                editDialog,
                "ProfileSaveButton",
                ControlType.Button,
                LaunchTimeout);
            InvokeAutomationElement(editSave);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(editDialog),
                LaunchTimeout,
                "The Edit server dialog did not close after Save.");

            var edited = await WaitForProfileAsync(
                workspacePath,
                profile => profile.Id == evidence.ProfileId &&
                           ProfileMatches(
                               profile,
                               EditedProfileName,
                               EditedProfileHost,
                               ConnectionProtocol.Telnet,
                               port: 2202,
                               username: "bob",
                               arguments: "-no-antispoof",
                               startupScript: "UPDATED",
                               autoReconnect: false,
                               includeInBatch: true),
                LaunchTimeout,
                "edited");
            evidence.EditedProfile =
                ProfileCrudProfileEvidence.From(edited);
            evidence.StableIdentityAcrossEdit =
                created.Id == edited.Id;
            if (!evidence.StableIdentityAcrossEdit)
            {
                throw new InvalidOperationException(
                    "Editing a saved profile replaced its stable identity.");
            }

            _ = await WaitForAutomationElementAsync(
                mainWindow,
                EditedProfileName,
                ControlType.TreeItem,
                LaunchTimeout);
            if (FindAutomationElement(
                    mainWindow,
                    CreatedProfileName,
                    ControlType.TreeItem) is not null)
            {
                throw new InvalidOperationException(
                    "The original profile name remained after editing.");
            }

            evidence.CreateEditApplicationExitCode =
                await CloseProfileCrudApplicationAsync(
                    app,
                    mainWindow,
                    appIdentities,
                    "create/edit");
        }

        var restart = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(restart.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.DeleteApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.DeleteMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            RequireProfileCrudIsolation(
                desktop,
                harnessDesktop,
                mainWindow,
                "restart/delete");
            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromMilliseconds(500));

            var restoredItem = await WaitForAutomationElementAsync(
                mainWindow,
                EditedProfileName,
                ControlType.TreeItem,
                LaunchTimeout);
            SelectAutomationElement(restoredItem);
            var edit = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "EditTreeItemButton",
                ControlType.Button,
                LaunchTimeout);
            InvokeAutomationElement(edit);
            var restoredDialog = await WaitForOwnedDialogAsync(
                desktop,
                app.Id,
                mainWindow,
                "Edit server",
                LaunchTimeout);
            await RequireProfileEditorValuesAsync(
                restoredDialog,
                EditedProfileName,
                EditedProfileHost,
                ConnectionProtocol.Telnet,
                port: 2202,
                username: "bob",
                arguments: "-no-antispoof",
                startupScript: "UPDATED",
                autoReconnect: false,
                includeInBatch: true,
                LaunchTimeout);
            evidence.RestoredEditorValues = true;

            var cancel = await WaitForAutomationElementByIdAsync(
                restoredDialog,
                "ProfileCancelButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.CancelButtonName = cancel.Current.Name;
            InvokeAutomationElement(cancel);
            await WaitForConditionAsync(
                () => !NativeMethods.IsWindow(restoredDialog),
                LaunchTimeout,
                "The restored profile editor did not close after Cancel.");

            var delete = await WaitForAutomationElementByIdAsync(
                mainWindow,
                "DeleteTreeItemButton",
                ControlType.Button,
                LaunchTimeout);
            evidence.DeleteButtonName = delete.Current.Name;
            evidence.DeleteButtonHelpText =
                delete.Current.HelpText;
            InvokeAutomationElement(delete);
            evidence.DeletePrompt = await ChooseMessageBoxAsync(
                desktop,
                app,
                mainWindow,
                "Delete",
                "MessageBoxYesButton",
                [$"Delete server '{EditedProfileName}'?"],
                LaunchTimeout);
            evidence.CredentialPrompt = await ChooseMessageBoxAsync(
                desktop,
                app,
                mainWindow,
                "Delete stored credentials",
                "MessageBoxNoButton",
                ["Also forget any Windows Credential Manager entries",
                 "1 deleted server"],
                LaunchTimeout);

            await RequireEmptyProfileCrudWorkspaceAsync(
                workspacePath,
                "after delete");
            await WaitForConditionAsync(
                () => FindAutomationElement(
                    mainWindow,
                    EditedProfileName,
                    ControlType.TreeItem) is null,
                LaunchTimeout,
                "The deleted profile remained in the server tree.");
            evidence.DeletedFromLiveTree = true;
            evidence.DeleteApplicationExitCode =
                await CloseProfileCrudApplicationAsync(
                    app,
                    mainWindow,
                    appIdentities,
                    "restart/delete");
        }

        var final = NativeMethods.StartOnDesktop(
            appPath,
            appDirectory,
            desktopName);
        using (var app = Process.GetProcessById(final.ProcessId))
        {
            appIdentities[app.Id] = ProcessIdentity.Capture(app);
            evidence.FinalApplicationProcessId = app.Id;
            var mainWindow = await WaitForMainWindowAsync(
                desktop,
                app,
                LaunchTimeout);
            evidence.FinalMainWindowHandle =
                NativeMethods.FormatHandle(mainWindow);
            RequireProfileCrudIsolation(
                desktop,
                harnessDesktop,
                mainWindow,
                "final empty restart");
            await WaitForStableNoHostedTerminalsAsync(
                app,
                mainWindow,
                TimeSpan.FromSeconds(1));
            await RequireEmptyProfileCrudWorkspaceAsync(
                workspacePath,
                "after final restart");
            if (FindAutomationElement(
                    mainWindow,
                    EditedProfileName,
                    ControlType.TreeItem) is not null)
            {
                throw new InvalidOperationException(
                    "The deleted profile returned after restart.");
            }

            evidence.DeletionPersistedAcrossRestart = true;
            evidence.FinalApplicationExitCode =
                await CloseProfileCrudApplicationAsync(
                    app,
                    mainWindow,
                    appIdentities,
                    "final empty restart");
        }

        return evidence;
    }

    private static async Task PopulateProfileEditorAsync(
        IntPtr dialog,
        int applicationProcessId,
        string name,
        string host,
        ConnectionProtocol protocol,
        int port,
        string username,
        string arguments,
        string startupScript,
        bool autoReconnect,
        bool includeInBatch,
        TimeSpan timeout)
    {
        await RevealProfileFieldAsync(dialog, "ProfileNameTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfileNameTextBox",
            name,
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfileHostTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfileHostTextBox",
            host,
            timeout);
        await SelectProfileComboItemAsync(
            dialog,
            applicationProcessId,
            "ProfileProtocolComboBox",
            protocol.ToString(),
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfilePortTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfilePortTextBox",
            port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfileUsernameTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfileUsernameTextBox",
            username,
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfileArgumentsTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfileArgumentsTextBox",
            arguments,
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfileStartupScriptTextBox", timeout);
        await SetAutomationValueByIdAsync(
            dialog,
            "ProfileStartupScriptTextBox",
            startupScript,
            timeout);
        await RevealProfileFieldAsync(dialog, "ProfileStartupScriptDelayTextBox", timeout);
        await SetAutomationValueByIdAsync(dialog, "ProfileStartupScriptDelayTextBox", "0.25", timeout);
        await SetProfileToggleAsync(
            dialog,
            "ProfileAutoReconnectCheckBox",
            autoReconnect,
            timeout);
        await SetProfileToggleAsync(
            dialog,
            "ProfileIncludeInBatchCheckBox",
            includeInBatch,
            timeout);
    }

    private static async Task RequireProfileEditorValuesAsync(
        IntPtr dialog,
        string name,
        string host,
        ConnectionProtocol protocol,
        int port,
        string username,
        string arguments,
        string startupScript,
        bool autoReconnect,
        bool includeInBatch,
        TimeSpan timeout)
    {
        var values = new Dictionary<string, string>
        {
            ["ProfileNameTextBox"] = name,
            ["ProfileHostTextBox"] = host,
            ["ProfilePortTextBox"] =
                port.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
            ["ProfileUsernameTextBox"] = username,
            ["ProfileArgumentsTextBox"] = arguments,
            ["ProfileStartupScriptTextBox"] = startupScript,
        };
        foreach (var (automationId, expected) in values)
        {
            await RevealProfileFieldAsync(dialog, automationId, timeout);
            var observed = await ReadAutomationValueByIdAsync(
                dialog,
                automationId,
                timeout);
            if (!string.Equals(
                    observed,
                    expected,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The restored profile field '{automationId}' was " +
                    $"'{observed}' instead of '{expected}'.");
            }
        }

        var selectedProtocol = await ReadProfileComboSelectionAsync(
            dialog,
            "ProfileProtocolComboBox",
            timeout);
        if (!selectedProtocol.SequenceEqual(
                [protocol.ToString()],
                StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The profile editor did not restore the selected protocol.");
        }

        await RequireProfileToggleAsync(
            dialog,
            "ProfileAutoReconnectCheckBox",
            autoReconnect,
            timeout);
        await RequireProfileToggleAsync(
            dialog,
            "ProfileIncludeInBatchCheckBox",
            includeInBatch,
            timeout);
    }

    /// <summary>
    /// Server properties are grouped into sections; select the section that
    /// hosts a field before reading or changing it.
    /// </summary>
    private static async Task RevealProfileFieldAsync(
        IntPtr dialog,
        string fieldAutomationId,
        TimeSpan timeout)
    {
        var sectionAutomationId = fieldAutomationId switch
        {
            "ProfileNameTextBox" or "ProfileFolderComboBox" or
                "ProfileHostTextBox" or "ProfileProtocolComboBox" or
                "ProfilePortTextBox" or "ProfileUsernameTextBox" =>
                "ProfileConnectionSection",
            "ProfileAutoLoginCheckBox" or "ProfileAutoLoginDelayTextBox" =>
                "ProfileAuthenticationSection",
            "ProfileStartupScriptTextBox" or
                "ProfileStartupScriptDelayTextBox" =>
                "ProfileAutomationSection",
            "ProfileBackendComboBox" or "ProfilePuttySessionTextBox" or
                "ProfileArgumentsTextBox" or
                "ProfileCommandPreviewTextBox" or
                "ProfileAutoReconnectCheckBox" or
                "ProfileIncludeInBatchCheckBox" =>
                "ProfileAdvancedSection",
            _ => null,
        };
        if (sectionAutomationId is null)
        {
            return;
        }

        var section = await WaitForAutomationElementByIdAsync(
            dialog,
            sectionAutomationId,
            ControlType.ListItem,
            timeout);
        SelectAutomationElement(section);
    }

    private static async Task<string[]> ReadProfileEditorFieldNamesAsync(
        IntPtr dialog,
        TimeSpan timeout)
    {
        var fields = new (string Id, ControlType Type)[]
        {
            ("ProfileNameTextBox", ControlType.Edit),
            ("ProfileFolderComboBox", ControlType.ComboBox),
            ("ProfilePuttySessionTextBox", ControlType.ComboBox),
            ("ProfileStartupScriptDelayTextBox", ControlType.Edit),
            ("ProfileBackendComboBox", ControlType.ComboBox),
            ("ProfileHostTextBox", ControlType.Edit),
            ("ProfileProtocolComboBox", ControlType.ComboBox),
            ("ProfilePortTextBox", ControlType.Edit),
            ("ProfileUsernameTextBox", ControlType.Edit),
            ("ProfileArgumentsTextBox", ControlType.Edit),
            ("ProfileCommandPreviewTextBox", ControlType.Edit),
            ("ProfileStartupScriptTextBox", ControlType.Edit),
            ("ProfileAutoLoginCheckBox", ControlType.CheckBox),
            ("ProfileAutoLoginDelayTextBox", ControlType.Edit),
            ("ProfileAutoReconnectCheckBox", ControlType.CheckBox),
            ("ProfileIncludeInBatchCheckBox", ControlType.CheckBox),
        };
        var names = new List<string>(fields.Length);
        foreach (var (automationId, controlType) in fields)
        {
            await RevealProfileFieldAsync(dialog, automationId, timeout);
            var field = await WaitForAutomationElementByIdAsync(
                dialog,
                automationId,
                controlType,
                timeout);
            if (string.IsNullOrWhiteSpace(field.Current.Name))
            {
                throw new InvalidOperationException(
                    $"The profile field '{automationId}' has no accessible " +
                    "name.");
            }

            names.Add(field.Current.Name);
        }

        return names.ToArray();
    }

    private static async Task SelectProfileComboItemAsync(
        IntPtr dialog,
        int applicationProcessId,
        string comboAutomationId,
        string itemName,
        TimeSpan timeout)
    {
        await RevealProfileFieldAsync(dialog, comboAutomationId, timeout);
        var combo = await WaitForAutomationElementByIdAsync(
            dialog,
            comboAutomationId,
            ControlType.ComboBox,
            timeout);
        if (!combo.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var expandObject) ||
            expandObject is not ExpandCollapsePattern expand)
        {
            throw new InvalidOperationException(
                $"The profile selector '{comboAutomationId}' does not " +
                "expose ExpandCollapse.");
        }

        if (expand.Current.ExpandCollapseState !=
            ExpandCollapseState.Expanded)
        {
            expand.Expand();
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var condition = new AndCondition(
                    new PropertyCondition(
                        AutomationElement.NameProperty,
                        itemName),
                    new PropertyCondition(
                        AutomationElement.ControlTypeProperty,
                        ControlType.ListItem),
                    new PropertyCondition(
                        AutomationElement.ProcessIdProperty,
                        applicationProcessId));
                var item = combo.FindFirst(
                               TreeScope.Descendants,
                               condition) ??
                           AutomationElement.RootElement.FindFirst(
                               TreeScope.Descendants,
                               condition);
                if (item is not null)
                {
                    SelectAutomationElement(item);
                    combo = await WaitForAutomationElementByIdAsync(
                        dialog,
                        comboAutomationId,
                        ControlType.ComboBox,
                        timeout);
                    var selected =
                        ReadSelectedAutomationItemNames(combo);
                    if (selected.SequenceEqual(
                            [itemName],
                            StringComparer.Ordinal))
                    {
                        if (combo.TryGetCurrentPattern(
                                ExpandCollapsePattern.Pattern,
                                out expandObject) &&
                            expandObject is ExpandCollapsePattern
                                currentExpand &&
                            currentExpand.Current.ExpandCollapseState ==
                                ExpandCollapseState.Expanded)
                        {
                            currentExpand.Collapse();
                        }

                        return;
                    }
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the WPF ComboBox popup rebuilds its peers.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The profile selector '{comboAutomationId}' did not select " +
            $"'{itemName}'.");
    }

    private static async Task<string[]> RequireCanonicalProtocolLabelsAsync(
        IntPtr root,
        int applicationProcessId,
        string comboAutomationId,
        TimeSpan timeout)
    {
        string[] expected = ["SSH", "Telnet", "Rlogin", "Raw", "Serial"];
        var combo = await WaitForAutomationElementByIdAsync(
            root,
            comboAutomationId,
            ControlType.ComboBox,
            timeout);
        if (!combo.TryGetCurrentPattern(
                ExpandCollapsePattern.Pattern,
                out var expandObject) ||
            expandObject is not ExpandCollapsePattern expand)
        {
            throw new InvalidOperationException(
                $"The protocol selector '{comboAutomationId}' does not " +
                "expose ExpandCollapse.");
        }

        if (expand.Current.ExpandCollapseState !=
            ExpandCollapseState.Expanded)
        {
            expand.Expand();
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var names = expected
                    .Where(name => FindProtocolItem(
                        combo,
                        applicationProcessId,
                        name) is not null)
                    .ToArray();
                var legacy = FindProtocolItem(
                    combo,
                    applicationProcessId,
                    "Ssh");
                if (names.SequenceEqual(expected, StringComparer.Ordinal) &&
                    legacy is null)
                {
                    combo = await WaitForAutomationElementByIdAsync(
                        root,
                        comboAutomationId,
                        ControlType.ComboBox,
                        timeout);
                    if (combo.TryGetCurrentPattern(
                            ExpandCollapsePattern.Pattern,
                            out expandObject) &&
                        expandObject is ExpandCollapsePattern currentExpand &&
                        currentExpand.Current.ExpandCollapseState ==
                            ExpandCollapseState.Expanded)
                    {
                        currentExpand.Collapse();
                    }

                    return names;
                }
            }
            catch (ElementNotAvailableException)
            {
                // Retry while the WPF ComboBox popup creates its peers.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The protocol selector '{comboAutomationId}' did not expose " +
            "the canonical SSH/Telnet/Rlogin/Raw/Serial labels.");
    }

    private static AutomationElement? FindProtocolItem(
        AutomationElement combo,
        int applicationProcessId,
        string name)
    {
        var condition = new AndCondition(
            new PropertyCondition(
                AutomationElement.NameProperty,
                name),
            new PropertyCondition(
                AutomationElement.ControlTypeProperty,
                ControlType.ListItem),
            new PropertyCondition(
                AutomationElement.ProcessIdProperty,
                applicationProcessId));
        return combo.FindFirst(TreeScope.Descendants, condition) ??
            AutomationElement.RootElement.FindFirst(
                TreeScope.Descendants,
                condition);
    }

    private static async Task<string[]> ReadProfileComboSelectionAsync(
        IntPtr dialog,
        string automationId,
        TimeSpan timeout)
    {
        await RevealProfileFieldAsync(dialog, automationId, timeout);
        var combo = await WaitForAutomationElementByIdAsync(
            dialog,
            automationId,
            ControlType.ComboBox,
            timeout);
        return ReadSelectedAutomationItemNames(combo);
    }

    private static async Task SetProfileToggleAsync(
        IntPtr dialog,
        string automationId,
        bool enabled,
        TimeSpan timeout)
    {
        await RevealProfileFieldAsync(dialog, automationId, timeout);
        var checkbox = await WaitForAutomationElementByIdAsync(
            dialog,
            automationId,
            ControlType.CheckBox,
            timeout);
        if (!checkbox.TryGetCurrentPattern(
                TogglePattern.Pattern,
                out var toggleObject) ||
            toggleObject is not TogglePattern toggle)
        {
            throw new InvalidOperationException(
                $"The profile checkbox '{automationId}' does not expose " +
                "Toggle.");
        }

        var expected = enabled ? ToggleState.On : ToggleState.Off;
        if (toggle.Current.ToggleState != expected)
        {
            toggle.Toggle();
        }

        await RequireProfileToggleAsync(
            dialog,
            automationId,
            enabled,
            timeout);
    }

    private static async Task RequireProfileToggleAsync(
        IntPtr dialog,
        string automationId,
        bool enabled,
        TimeSpan timeout)
    {
        await RevealProfileFieldAsync(dialog, automationId, timeout);
        var expected = enabled ? ToggleState.On : ToggleState.Off;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var checkbox = await WaitForAutomationElementByIdAsync(
                dialog,
                automationId,
                ControlType.CheckBox,
                PollInterval);
            if (checkbox.TryGetCurrentPattern(
                    TogglePattern.Pattern,
                    out var toggleObject) &&
                toggleObject is TogglePattern toggle &&
                toggle.Current.ToggleState == expected)
            {
                return;
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The profile checkbox '{automationId}' did not reach " +
            $"'{expected}'.");
    }

    private static async Task<ConnectionProfile> WaitForProfileAsync(
        string workspacePath,
        Func<ConnectionProfile, bool> condition,
        TimeSpan timeout,
        string stage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(
                        workspacePath)
                    .LoadAsync();
                if (document.Profiles.Count == 1 &&
                    condition(document.Profiles[0]))
                {
                    return document.Profiles[0].Copy();
                }
            }
            catch (IOException)
            {
                // Retry while the workspace is atomically replaced.
            }
            catch (JsonException)
            {
                // Retry a transient read while persistence settles.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The {stage} profile did not reach its expected persisted " +
            "state.");
    }

    private static bool ProfileMatches(
        ConnectionProfile profile,
        string name,
        string host,
        ConnectionProtocol protocol,
        int port,
        string username,
        string arguments,
        string startupScript,
        bool autoReconnect,
        bool includeInBatch) =>
        profile.Name == name &&
        profile.TerminalBackendId == "putty" &&
        profile.FolderId is null &&
        profile.PuttySessionName.Length == 0 &&
        profile.Host == host &&
        profile.Protocol == protocol &&
        profile.Port == port &&
        profile.Username == username &&
        profile.ExtraArguments == arguments &&
        profile.StartupScript == startupScript &&
        profile.StartupScriptDelaySeconds == 0.25 &&
        !profile.AutoLoginEnabled &&
        profile.AutoLoginDelaySeconds ==
            ConnectionProfile.DefaultAutoLoginDelaySeconds &&
        profile.AutoReconnect == autoReconnect &&
        profile.IncludeInBatch == includeInBatch;

    private static async Task RequireEmptyProfileCrudWorkspaceAsync(
        string workspacePath,
        string stage)
    {
        var deadline = DateTime.UtcNow + LaunchTimeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var document = await new JsonWorkspaceStore(
                        workspacePath)
                    .LoadAsync();
                if (document.Profiles.Count == 0 &&
                    document.Folders.Count == 0 &&
                    document.OpenProfileIds.Count == 0 &&
                    document.OpenSessions.Count == 0 &&
                    document.ActiveSessionId is null &&
                    document.DockLayout is null)
                {
                    return;
                }
            }
            catch (IOException)
            {
                // Retry while the workspace is atomically replaced.
            }
            catch (JsonException)
            {
                // Retry a transient read while persistence settles.
            }

            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"The profile CRUD workspace was not empty {stage}.");
    }

    private static void RequireProfileCrudIsolation(
        IntPtr desktop,
        IntPtr harnessDesktop,
        IntPtr mainWindow,
        string stage)
    {
        var isolated =
            NativeMethods.EnumerateDesktopWindows(desktop)
                .Contains(mainWindow);
        var visibleOnHarness =
            NativeMethods.EnumerateDesktopWindows(harnessDesktop)
                .Contains(mainWindow);
        if (!isolated || visibleOnHarness)
        {
            throw new InvalidOperationException(
                $"The {stage} profile CRUD application escaped its " +
                "isolated desktop.");
        }
    }

    private static async Task<int> CloseProfileCrudApplicationAsync(
        Process app,
        IntPtr mainWindow,
        IDictionary<int, ProcessIdentity> appIdentities,
        string stage)
    {
        if (!NativeMethods.PostMessage(
                mainWindow,
                NativeMethods.WmClose,
                IntPtr.Zero,
                IntPtr.Zero))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"Could not close the {stage} profile CRUD application.");
        }

        if (!await WaitForExitAsync(
                app,
                TimeSpan.FromSeconds(30)) ||
            app.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The {stage} profile CRUD application did not close " +
                "normally.");
        }

        await WaitForConditionAsync(
            () => !NativeMethods.IsWindow(mainWindow),
            LaunchTimeout,
            $"The {stage} profile CRUD HWND survived application exit.");
        appIdentities.Remove(app.Id);
        return app.ExitCode;
    }

    private static async Task WriteProfileCrudWorkspaceAsync(
        string appDirectory,
        string puttyPath)
    {
        var document = new WorkspaceDocument
        {
            Settings = new WorkspaceSettings
            {
                PuttyPath = puttyPath,
                Theme = "Dark",
                RestoreOpenSessions = true,
                ConfirmBeforeClosingSessions = false,
                CloseTabsOnNormalExit = false,
                CloseTabsOnUnexpectedExit = false,
                FollowTerminalWindowTitle = false,
                TerminalLayout = TerminalLayoutMode.Single,
                WindowWidth = 1240,
                WindowHeight = 780,
                ShowServerTree = true,
            },
            Profiles = [],
            Folders = [],
            OpenProfileIds = [],
            OpenSessions = [],
            ActiveSessionId = null,
            DockLayout = null,
            ShellPreferences = new ShellPreferences
            {
                ShowStartPage = true,
                ShowToolbar = true,
                ShowMainMenu = true,
                ShowSessionNavigator = true,
                ShowSidebar = true,
                ShowTabCloseButtons = true,
                ConfirmQuitWithOpenSessions = false,
            },
        };
        await new JsonWorkspaceStore(
                Path.Combine(appDirectory, "nmtputty.json"))
            .SaveAsync(document);
    }
}

internal sealed class ProfileCrudEvidence
{
    public bool UsedIsolatedDesktop { get; set; }

    public int CreateEditApplicationProcessId { get; set; }

    public string CreateEditMainWindowHandle { get; set; } = string.Empty;

    public string AddButtonName { get; set; } = string.Empty;

    public string AddButtonHelpText { get; set; } = string.Empty;

    public string AddDialogHandle { get; set; } = string.Empty;

    public string[] AccessibleFieldNames { get; set; } = [];

    public string[] QuickConnectProtocolLabels { get; set; } = [];

    public string[] ProfileEditorProtocolLabels { get; set; } = [];

    public string[] AddBackendSelection { get; set; } = [];

    public string SaveButtonName { get; set; } = string.Empty;

    public string SaveButtonHelpText { get; set; } = string.Empty;

    public Guid ProfileId { get; set; }

    public ProfileCrudProfileEvidence CreatedProfile { get; set; } = new();

    public string CreatedTreeItemHelpText { get; set; } = string.Empty;

    public string EditButtonName { get; set; } = string.Empty;

    public string EditButtonHelpText { get; set; } = string.Empty;

    public string EditDialogHandle { get; set; } = string.Empty;

    public ProfileCrudProfileEvidence EditedProfile { get; set; } = new();

    public bool StableIdentityAcrossEdit { get; set; }

    public int CreateEditApplicationExitCode { get; set; }

    public int DeleteApplicationProcessId { get; set; }

    public string DeleteMainWindowHandle { get; set; } = string.Empty;

    public bool RestoredEditorValues { get; set; }

    public string CancelButtonName { get; set; } = string.Empty;

    public string DeleteButtonName { get; set; } = string.Empty;

    public string DeleteButtonHelpText { get; set; } = string.Empty;

    public MessageBoxChoiceEvidence DeletePrompt { get; set; } = new();

    public MessageBoxChoiceEvidence CredentialPrompt { get; set; } = new();

    public bool DeletedFromLiveTree { get; set; }

    public int DeleteApplicationExitCode { get; set; }

    public int FinalApplicationProcessId { get; set; }

    public string FinalMainWindowHandle { get; set; } = string.Empty;

    public bool DeletionPersistedAcrossRestart { get; set; }

    public int FinalApplicationExitCode { get; set; }
}

internal sealed class ProfileCrudProfileEvidence
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string TerminalBackendId { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;

    public string Protocol { get; set; } = string.Empty;

    public int? Port { get; set; }

    public string Username { get; set; } = string.Empty;

    public string ExtraArguments { get; set; } = string.Empty;

    public string StartupScript { get; set; } = string.Empty;

    public bool AutoReconnect { get; set; }

    public bool IncludeInBatch { get; set; }

    public static ProfileCrudProfileEvidence From(
        ConnectionProfile profile) =>
        new()
        {
            Id = profile.Id,
            Name = profile.Name,
            TerminalBackendId =
                profile.TerminalBackendId ?? string.Empty,
            Host = profile.Host,
            Protocol = profile.Protocol.ToString(),
            Port = profile.Port,
            Username = profile.Username,
            ExtraArguments = profile.ExtraArguments,
            StartupScript = profile.StartupScript,
            AutoReconnect = profile.AutoReconnect,
            IncludeInBatch = profile.IncludeInBatch,
        };
}
