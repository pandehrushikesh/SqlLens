using Microsoft.Extensions.AI;

namespace SqlLens.Core.Tests;

/// <summary>A scripted IChatClient: returns the given replies in order and records every request.</summary>
public sealed class FakeChatClient(params string[] replies) : IChatClient
{
    private readonly Queue<string> _replies = new(replies);

    public List<List<ChatMessage>> Requests { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(messages.ToList());
        if (_replies.Count == 0) throw new InvalidOperationException("FakeChatClient ran out of scripted replies.");
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _replies.Dequeue())));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

public sealed class StaticSchemaProvider(string schema) : Schema.ISchemaProvider
{
    public Task<string> GetSchemaContextAsync(string question, CancellationToken cancellationToken = default) =>
        Task.FromResult(schema);
}
