using FluentCleaner.Services;

namespace FluentCleaner.Wpf.Tests.TestDoubles;

// Hand-rolled IDialogService mock. Avoids pulling in Moq/NSubstitute for
// what amounts to two ifs; the test reads ReturnValue + Record() to assert.
public sealed class StubDialogService : IDialogService
{
    public bool ReturnValue { get; set; } = true;

    // Each call appends so tests can assert "Confirm was invoked with X"
    // without a heavy mocking framework.
    public List<(string Title, string Message, DialogSeverity Severity)> Calls { get; } = new();

    public Task<bool> ConfirmAsync(string title, string message, DialogSeverity severity)
    {
        Calls.Add((title, message, severity));
        return Task.FromResult(ReturnValue);
    }
}
