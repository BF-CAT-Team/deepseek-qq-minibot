using Bot.Core.Abstractions;
using Bot.Core.Domain;

namespace Bot.App;

/// <summary>连接配置缺失时占位：给出可见错误，不联网，也绝不回落成 Mock 写真实档案。</summary>
public sealed class UnavailableChatAdapter : IChatAdapter
{
    private readonly string _reason;
    private readonly DateTimeOffset _since = DateTimeOffset.Now;

    public UnavailableChatAdapter(string name, string reason)
    {
        Name = name;
        _reason = reason;
    }

    public string Name { get; }

    public AdapterCapabilities Capabilities { get; } = new(false, false);

    public AdapterStatus Status => new()
    {
        Name = Name,
        Online = false,
        State = "error",
        Summary = _reason,
        Since = _since,
        LastError = _reason,
    };

    public event Func<IncomingMessage, Task>? MessageReceived
    {
        add { }
        remove { }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException(_reason));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
