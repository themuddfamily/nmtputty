using NmTputty.Core.Terminal;

namespace NmTputty.Core.Tests;

internal static class TerminalBackendCapabilitiesScenarios
{
    public static void Run()
    {
        DescriptorNormalizesIdentityAndRequiresEveryCapability();
        DescriptorRejectsUnsafeOrUnknownCapabilitySets();
        ActionPolicyUsesOneCapabilityMapping();
        CatalogUsesAnExplicitDefaultAndCaseInsensitiveIdentity();
        SelectionPolicyDefaultsOnlyMissingLegacyValues();
        ProfileBackendSelectionRoundTripsThroughJson();
        CatalogRejectsAmbiguousRegistration();
    }

    private static void DescriptorNormalizesIdentityAndRequiresEveryCapability()
    {
        var descriptor = new TerminalBackendDescriptor(
            "  PuTTY.Embedded  ",
            "  PuTTY Embedded  ",
            TerminalBackendCapability.Launch
            | TerminalBackendCapability.Resize
            | TerminalBackendCapability.SendText
            | TerminalBackendCapability.SendSpecialKey,
            "  PuTTY  ");

        AssertEqual("putty.embedded", descriptor.Id, "normalized backend identifier");
        AssertEqual("PuTTY Embedded", descriptor.DisplayName, "normalized display name");
        AssertEqual("PuTTY", descriptor.WindowClassName, "normalized native window class");
        AssertTrue(
            descriptor.Supports(
                TerminalBackendCapability.SendText
                | TerminalBackendCapability.SendSpecialKey),
            "combined capability query");
        AssertFalse(
            descriptor.Supports(
                TerminalBackendCapability.SendText
                | TerminalBackendCapability.Attach),
            "partially supported capability query");
        AssertFalse(
            descriptor.Supports(TerminalBackendCapability.None),
            "empty capability query");
    }

    private static void DescriptorRejectsUnsafeOrUnknownCapabilitySets()
    {
        AssertThrows<ArgumentException>(
            () => new TerminalBackendDescriptor(
                "unsafe-attach",
                "Unsafe attach",
                TerminalBackendCapability.Attach),
            "attach without detach");

        AssertThrows<ArgumentException>(
            () => new TerminalBackendDescriptor(
                "orphan-special-key",
                "Orphan special key",
                TerminalBackendCapability.SendSpecialKey),
            "special key without text delivery");

        AssertThrows<ArgumentOutOfRangeException>(
            () => new TerminalBackendDescriptor(
                "future-bit",
                "Future bit",
                (TerminalBackendCapability)(1 << 20)),
            "unknown capability bit");

        AssertThrows<ArgumentException>(
            () => new TerminalBackendDescriptor(
                "../not-an-id",
                "Invalid ID",
                TerminalBackendCapability.Launch),
            "invalid identifier");

        AssertThrows<ArgumentOutOfRangeException>(
            () => new TerminalBackendDescriptor(
                new string('a', TerminalBackendDescriptor.MaximumIdentifierInputLength + 1),
                "Oversized ID",
                TerminalBackendCapability.Launch),
            "oversized identifier input");

        AssertThrows<ArgumentException>(
            () => new TerminalBackendDescriptor(
                "blank-window-class",
                "Blank window class",
                TerminalBackendCapability.Launch,
                "   "),
            "blank native window class");

        AssertThrows<ArgumentException>(
            () => new TerminalBackendDescriptor(
                "multiline-window-class",
                "Multiline window class",
                TerminalBackendCapability.Launch,
                "PuTTY\nOther"),
            "multiline native window class");

        AssertThrows<ArgumentOutOfRangeException>(
            () => new TerminalBackendDescriptor(
                "oversized-window-class",
                "Oversized window class",
                TerminalBackendCapability.Launch,
                new string(
                    'w',
                    TerminalBackendDescriptor
                        .MaximumWindowClassNameInputLength + 1)),
            "oversized native window class");
    }

    private static void CatalogUsesAnExplicitDefaultAndCaseInsensitiveIdentity()
    {
        var putty = new TerminalBackendDescriptor(
            "putty",
            "PuTTY",
            TerminalBackendCapability.Launch
            | TerminalBackendCapability.Attach
            | TerminalBackendCapability.Detach
            | TerminalBackendCapability.Resize);
        var test = new TerminalBackendDescriptor(
            "test",
            "Test terminal",
            TerminalBackendCapability.Launch);
        var catalog = new TerminalBackendCatalog([putty, test], "PUTTY");

        AssertSame(putty, catalog.Default, "explicit default");
        AssertSame(putty, catalog.GetRequired(null), "missing profile backend uses default");
        AssertSame(test, catalog.GetRequired(" TEST "), "case-insensitive lookup");
        AssertEqual(2, catalog.All.Count, "catalog count");
        AssertSame(putty, catalog.All[0], "first registration");
        AssertSame(test, catalog.All[1], "second registration");
        AssertThrows<KeyNotFoundException>(
            () => catalog.GetRequired("missing"),
            "missing backend");
    }

    private static void ActionPolicyUsesOneCapabilityMapping()
    {
        var descriptor = new TerminalBackendDescriptor(
            "automation",
            "Automation",
            TerminalBackendCapability.Launch
            | TerminalBackendCapability.SendText
            | TerminalBackendCapability.SendSpecialKey);

        var specialKey = TerminalBackendActionPolicy.Evaluate(
            descriptor,
            TerminalBackendAction.SendSpecialKey);
        AssertTrue(specialKey.IsAvailable, "special-key action availability");
        AssertEqual(
            TerminalBackendCapability.SendText | TerminalBackendCapability.SendSpecialKey,
            specialKey.RequiredCapabilities,
            "special-key action requirements");

        var attach = TerminalBackendActionPolicy.Evaluate(
            descriptor,
            TerminalBackendAction.Attach);
        AssertFalse(attach.IsAvailable, "attach action availability");
        AssertEqual(
            TerminalBackendCapability.Attach | TerminalBackendCapability.Detach,
            attach.RequiredCapabilities,
            "attach action requirements");

        var nativeSettingsDescriptor = new TerminalBackendDescriptor(
            "native-settings",
            "Native settings",
            TerminalBackendCapability.NativeSettings);
        var nativeSettings = TerminalBackendActionPolicy.Evaluate(
            nativeSettingsDescriptor,
            TerminalBackendAction.ChangeNativeSettings);
        AssertTrue(
            nativeSettings.IsAvailable,
            "native-settings action availability");
        AssertEqual(
            TerminalBackendCapability.NativeSettings,
            nativeSettings.RequiredCapabilities,
            "native-settings action requirements");

        AssertThrows<ArgumentOutOfRangeException>(
            () => TerminalBackendActionPolicy.Evaluate(
                descriptor,
                (TerminalBackendAction)int.MaxValue),
            "unknown backend action");
    }

    private static void CatalogRejectsAmbiguousRegistration()
    {
        var first = new TerminalBackendDescriptor(
            "putty",
            "PuTTY",
            TerminalBackendCapability.Launch);
        var duplicate = new TerminalBackendDescriptor(
            "PUTTY",
            "Another PuTTY",
            TerminalBackendCapability.Launch);

        AssertThrows<ArgumentException>(
            () => new TerminalBackendCatalog([first, duplicate], "putty"),
            "duplicate backend");
        AssertThrows<ArgumentException>(
            () => new TerminalBackendCatalog([first], "missing"),
            "unregistered default");
        AssertThrows<ArgumentException>(
            () => new TerminalBackendCatalog([], "putty"),
            "empty catalog");

        var excessive = new List<TerminalBackendDescriptor>();
        for (var index = 0; index <= TerminalBackendCatalog.MaximumBackends; index++)
        {
            excessive.Add(
                new TerminalBackendDescriptor(
                    $"backend-{index}",
                    $"Backend {index}",
                    TerminalBackendCapability.Launch));
        }

        AssertThrows<ArgumentOutOfRangeException>(
            () => new TerminalBackendCatalog(excessive, "backend-0"),
            "oversized catalog");
    }

    private static void SelectionPolicyDefaultsOnlyMissingLegacyValues()
    {
        var putty = new TerminalBackendDescriptor(
            "putty",
            "PuTTY",
            TerminalBackendCapability.Launch);
        var unavailableForLaunch = new TerminalBackendDescriptor(
            "attach-only",
            "Attach only",
            TerminalBackendCapability.Attach | TerminalBackendCapability.Detach);
        var catalog = new TerminalBackendCatalog(
            [putty, unavailableForLaunch],
            "putty");

        var legacy = TerminalBackendSelectionPolicy.Select(catalog, null);
        AssertEqual(
            TerminalBackendSelectionStatus.Defaulted,
            legacy.Status,
            "legacy default selection status");
        AssertSame(putty, legacy.Backend!, "legacy default backend");
        AssertTrue(legacy.CanLaunch, "legacy default launch availability");

        var selected = TerminalBackendSelectionPolicy.Select(catalog, " PUTTY ");
        AssertEqual(
            TerminalBackendSelectionStatus.Selected,
            selected.Status,
            "explicit selection status");
        AssertSame(putty, selected.Backend!, "explicit backend");

        var missing = TerminalBackendSelectionPolicy.Select(catalog, "removed-plugin");
        AssertEqual(
            TerminalBackendSelectionStatus.Unavailable,
            missing.Status,
            "unknown selection status");
        AssertTrue(missing.Backend is null, "unknown backend remains unresolved");
        AssertFalse(missing.CanLaunch, "unknown backend launch availability");

        var oversized = TerminalBackendSelectionPolicy.Select(
            catalog,
            new string('a', TerminalBackendDescriptor.MaximumIdentifierInputLength + 1));
        AssertEqual(
            TerminalBackendSelectionStatus.Unavailable,
            oversized.Status,
            "oversized selection status");

        var attachOnly = TerminalBackendSelectionPolicy.Select(catalog, "attach-only");
        AssertFalse(attachOnly.CanLaunch, "selected backend without launch capability");
    }

    private static void ProfileBackendSelectionRoundTripsThroughJson()
    {
        var profile = Activator.CreateInstance<NmTputty.Core.Models.ConnectionProfile>()
            ?? throw new InvalidOperationException("ConnectionProfile could not be created.");
        profile.TerminalBackendId = "kitty";
        AssertEqual(
            "kitty",
            profile.Copy().TerminalBackendId,
            "profile copy preserves backend");

        var options = new System.Text.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(profile, options);
        var restored = System.Text.Json.JsonSerializer.Deserialize<
            NmTputty.Core.Models.ConnectionProfile>(json, options)
            ?? throw new InvalidOperationException("ConnectionProfile could not be restored.");

        AssertEqual("kitty", restored.TerminalBackendId, "profile backend JSON round trip");

        var kitty = new TerminalBackendDescriptor(
            "kitty",
            "KiTTY",
            TerminalBackendCapability.Launch);
        var selection = restored.ResolveTerminalBackend(
            new TerminalBackendCatalog([kitty], "kitty"));
        AssertEqual(
            TerminalBackendSelectionStatus.Selected,
            selection.Status,
            "restored profile backend selection");
        AssertSame(kitty, selection.Backend!, "restored profile backend");

        var settings = new NmTputty.Core.Models.WorkspaceSettings
        {
            TerminalBackendPaths = new Dictionary<string, string>
            {
                ["putty"] = @"C:\Tools\putty.exe",
                ["kitty"] = @"C:\Tools\kitty.exe",
            },
        };
        var settingsJson = System.Text.Json.JsonSerializer.Serialize(settings, options);
        var restoredSettings = System.Text.Json.JsonSerializer.Deserialize<
            NmTputty.Core.Models.WorkspaceSettings>(settingsJson, options)
            ?? throw new InvalidOperationException("WorkspaceSettings could not be restored.");
        AssertEqual(
            @"C:\Tools\putty.exe",
            restoredSettings.TerminalBackendPaths["putty"],
            "PuTTY backend path JSON round trip");
        AssertEqual(
            @"C:\Tools\kitty.exe",
            restoredSettings.TerminalBackendPaths["kitty"],
            "KiTTY backend path JSON round trip");
    }

    private static void AssertTrue(bool value, string scenario)
    {
        if (!value)
        {
            throw new InvalidOperationException($"Expected true for {scenario}.");
        }
    }

    private static void AssertFalse(bool value, string scenario)
    {
        if (value)
        {
            throw new InvalidOperationException($"Expected false for {scenario}.");
        }
    }

    private static void AssertEqual<T>(T expected, T actual, string scenario)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException(
                $"Expected '{expected}' but found '{actual}' for {scenario}.");
        }
    }

    private static void AssertSame(object expected, object actual, string scenario)
    {
        if (!ReferenceEquals(expected, actual))
        {
            throw new InvalidOperationException($"Expected identical instance for {scenario}.");
        }
    }

    private static void AssertThrows<TException>(Action action, string scenario)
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
            $"Expected {typeof(TException).Name} for {scenario}.");
    }
}
