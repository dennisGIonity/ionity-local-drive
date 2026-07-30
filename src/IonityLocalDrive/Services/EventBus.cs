using System.Collections.Concurrent;
using System.Text.Json;

namespace IonityLocalDrive.Services;

/// <summary>In-process pub/sub used to push live updates to every connected browser via SSE.</summary>
public sealed class EventBus
{
    private readonly ConcurrentDictionary<Guid, Channel> _subscribers = new();

    private sealed class Channel
    {
        public readonly System.Threading.Channels.Channel<string> Ch =
            System.Threading.Channels.Channel.CreateBounded<string>(new System.Threading.Channels.BoundedChannelOptions(256)
            { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });
    }

    public (Guid id, System.Threading.Channels.ChannelReader<string> reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var ch = new Channel();
        _subscribers[id] = ch;
        return (id, ch.Ch.Reader);
    }

    public void Unsubscribe(Guid id) => _subscribers.TryRemove(id, out _);

    public void Publish(string type, object payload)
    {
        var msg = JsonSerializer.Serialize(new { type, payload, at = DateTimeOffset.UtcNow });
        foreach (var sub in _subscribers.Values)
            sub.Ch.Writer.TryWrite(msg);
    }
}
