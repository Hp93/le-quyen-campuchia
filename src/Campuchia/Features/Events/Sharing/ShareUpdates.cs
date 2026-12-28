using System.Threading.Channels;

namespace Campuchia;

public sealed class ShareUpdates
{
    private readonly Dictionary<long, HashSet<Channel<bool>>> listeners = [];


    public void Notify(long eventId)
    {
        lock (listeners)
            if (listeners.TryGetValue(eventId, out var group))
                foreach (var channel in group)
                    channel.Writer.TryWrite(true);
    }

    public async Task Stream(HttpContext context, Events events, string code)
    {
        var id = events.SharedId(code);

        if (id is null)
        {
            await Results.NotFound().ExecuteAsync(context);

            return;
        }

        var signal = Channel.CreateBounded<bool>(1);

        lock (listeners)
        {
            if (!listeners.TryGetValue(id.Value, out var group))
                listeners.Add(id.Value, group = []);

            group.Add(signal);
        }

        try
        {
            if (events.SharedId(code) != id)
            {
                await Results.NotFound().ExecuteAsync(context);

                return;
            }

            context.Response.ContentType = "text/event-stream";

            context.Response.Headers["X-Accel-Buffering"] = "no";

            var cancellation = context.RequestAborted;

            signal.Writer.TryWrite(true);

            await foreach (var _ in signal.Reader.ReadAllAsync(cancellation))
            {
                var stillShared = events.SharedId(code) == id;

                await context.Response.WriteAsync("data: refresh\n\n", cancellation);

                await context.Response.Body.FlushAsync(cancellation);

                if (!stillShared)
                    break;
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser closed the stream.
        }
        finally
        {
            lock (listeners)
            {
                var group = listeners[id.Value];

                group.Remove(signal);

                if (group.Count == 0)
                    listeners.Remove(id.Value);
            }
        }
    }
}
