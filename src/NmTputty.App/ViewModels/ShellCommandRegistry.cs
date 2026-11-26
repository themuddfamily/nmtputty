using NmTputty.Core.Commands;
using NmTputty.Core.Models;

namespace NmTputty.App.ViewModels;

/// <summary>
/// The one place shell commands are defined. The command palette, configured
/// toolbar actions, hotkeys, menus and buttons all resolve commands here by
/// stable ID, so every surface runs the same action with the same
/// availability and explanation.
/// </summary>
public sealed class ShellCommandRegistry
{
    private readonly Dictionary<string, ShellCommand> _commands =
        new(StringComparer.Ordinal);
    private readonly List<ShellCommand> _ordered = [];
    private readonly Func<HotkeyAction, string> _hotkeyLabel;

    public ShellCommandRegistry(Func<HotkeyAction, string> hotkeyLabel)
    {
        _hotkeyLabel = hotkeyLabel ??
            throw new ArgumentNullException(nameof(hotkeyLabel));
    }

    /// <summary>Resolves a command by stable ID; used by XAML bindings.</summary>
    public ShellCommand this[string id] => _commands.TryGetValue(id, out var command)
        ? command
        : throw new KeyNotFoundException($"Shell command '{id}' is not registered.");

    /// <summary>Every registered command in registration order.</summary>
    public IReadOnlyList<ShellCommand> All => _ordered;

    /// <summary>Commands shown in the palette and offered as toolbar actions.</summary>
    public IReadOnlyList<ShellCommand> Listed =>
        _ordered.Where(command => command.IsListed).ToArray();

    public ShellCommand Register(ShellCommandDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!ToolbarCommandPreferences.IsStableIdentifier(definition.Id))
        {
            throw new ArgumentException(
                $"'{definition.Id}' is not a stable command identifier.",
                nameof(definition));
        }

        var command = new ShellCommand(definition, _hotkeyLabel);
        if (!_commands.TryAdd(definition.Id, command))
        {
            throw new InvalidOperationException(
                $"Shell command '{definition.Id}' is already registered.");
        }

        _ordered.Add(command);
        return command;
    }

    public bool TryGet(string id, out ShellCommand command)
    {
        if (_commands.TryGetValue(id, out var found))
        {
            command = found;
            return true;
        }

        command = null!;
        return false;
    }

    /// <summary>Snapshots of the listed commands, in registration order.</summary>
    public IReadOnlyList<ShellCommandDescriptor> DescribeListed() =>
        Listed.Select(command => command.Describe()).ToArray();

    /// <summary>Runs a command regardless of availability (menus and hotkeys).</summary>
    public void Invoke(string id) => this[id].Invoke();

    /// <summary>Re-queries availability on every surface bound to a command.</summary>
    public void RefreshAvailability()
    {
        foreach (var command in _ordered)
        {
            command.RaiseCanExecuteChanged();
        }
    }
}
