using System.Windows.Threading;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Services;

internal sealed record TerminalAutomationEndpoint(
    TerminalSessionViewModel Session,
    TerminalBackendDescriptor Backend);

internal sealed class TerminalAutomationSink(
    Dispatcher dispatcher,
    Func<Guid, TerminalAutomationEndpoint?> resolveEndpoint)
    : ITerminalAutomationSink
{
    private readonly Dispatcher _dispatcher = dispatcher ??
        throw new ArgumentNullException(nameof(dispatcher));
    private readonly Func<Guid, TerminalAutomationEndpoint?> _resolveEndpoint =
        resolveEndpoint ?? throw new ArgumentNullException(nameof(resolveEndpoint));

    public async ValueTask<TerminalAutomationDeliveryStatus> SendTextAsync(
        TerminalAutomationTarget target,
        ReadOnlyMemory<char> text,
        CancellationToken cancellationToken)
    {
        var endpoint = await ResolveAsync(
                target.SessionId,
                cancellationToken)
            .ConfigureAwait(false);
        return endpoint is null ||
               !TerminalBackendActionPolicy.Evaluate(
                       endpoint.Backend,
                       TerminalBackendAction.SendText)
                   .IsAvailable
            ? TerminalAutomationDeliveryStatus.TargetUnavailable
            : DeliverText(
                endpoint.Session,
                target.OperationGeneration,
                text,
                cancellationToken);
    }

    public async ValueTask<TerminalAutomationDeliveryStatus> SendKeyAsync(
        TerminalAutomationTarget target,
        TerminalAutomationKey key,
        CancellationToken cancellationToken)
    {
        var endpoint = await ResolveAsync(
                target.SessionId,
                cancellationToken)
            .ConfigureAwait(false);
        return endpoint is null ||
               !TerminalBackendActionPolicy.Evaluate(
                       endpoint.Backend,
                       TerminalBackendAction.SendSpecialKey)
                   .IsAvailable
            ? TerminalAutomationDeliveryStatus.TargetUnavailable
            : endpoint.Session.SendAutomationKey(
                target.OperationGeneration,
                key,
                cancellationToken);
    }

    private async ValueTask<TerminalAutomationEndpoint?> ResolveAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_dispatcher.CheckAccess())
        {
            return _resolveEndpoint(sessionId);
        }

        var operation = _dispatcher.InvokeAsync(
            () => _resolveEndpoint(sessionId),
            DispatcherPriority.Send,
            cancellationToken);
        return await operation.Task.ConfigureAwait(false);
    }

    private static TerminalAutomationDeliveryStatus DeliverText(
        TerminalSessionViewModel session,
        long operationGeneration,
        ReadOnlyMemory<char> text,
        CancellationToken cancellationToken)
    {
        return session.SendAutomationText(
            operationGeneration,
            text.Span,
            cancellationToken);
    }

}
