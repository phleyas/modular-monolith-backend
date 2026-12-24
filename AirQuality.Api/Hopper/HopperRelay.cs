using System.Net.WebSockets;
using System.Text;

namespace AirQuality.Api.Hopper;

// Pairs Gem Hopper players two to a level: a newcomer joins any level with a free place, else hosts its own,
// and when the host leaves the guest takes over. A player who drops keeps their place for five minutes, so the
// same two clients find each other again. Player messages pass through untouched as text; the relay's own
// notices go as binary, so a player can't fake them.
public sealed class HopperRelay(TimeProvider clock)
{
    public static readonly TimeSpan Hold = TimeSpan.FromMinutes(5);
    private const int MaxMessage = 64 * 1024;
    private static readonly byte[] Host = Encoding.UTF8.GetBytes("""{"_tag":"role","host":true}""");
    private static readonly byte[] Guest = Encoding.UTF8.GetBytes("""{"_tag":"role","host":false}""");
    private static readonly byte[] Left = Encoding.UTF8.GetBytes("""{"_tag":"peer","here":false}""");

    private readonly Lock _lock = new();
    private readonly List<Room> _rooms = [];

    private sealed class Room
    {
        public Peer? Host;
        public Peer? Guest;
        public readonly HashSet<Guid> Held = [];
        public DateTimeOffset HeldUntil;
    }

    private sealed class Peer(Guid id, WebSocket socket)
    {
        public readonly Guid Id = id;
        public readonly WebSocket Socket = socket;
        private readonly SemaphoreSlim _sending = new(1, 1);

        public async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken ct)
        {
            await _sending.WaitAsync(ct);
            try
            {
                if (socket.State == WebSocketState.Open) await socket.SendAsync(data, type, true, ct);
            }
            catch (WebSocketException)
            {
                // its own receive loop sees the broken socket and leaves the room
            }
            finally
            {
                _sending.Release();
            }
        }
    }

    public async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest || !Guid.TryParse(context.Request.Query["id"], out var id))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var ct = context.RequestAborted;
        var me = new Peer(id, socket);
        var (room, hosting) = Enter(me);
        try
        {
            await me.SendAsync(hosting ? Host : Guest, WebSocketMessageType.Binary, ct);
            await RelayAsync(socket, room, me, ct);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // the player closed the tab or lost the connection
        }
        finally
        {
            var (stays, promoted) = Leave(room, me);
            if (stays is not null)
                await stays.SendAsync(promoted ? Host : Left, WebSocketMessageType.Binary, CancellationToken.None);
        }
    }

    private async Task RelayAsync(WebSocket socket, Room room, Peer me, CancellationToken ct)
    {
        var buffer = new byte[MaxMessage];
        while (true)
        {
            var length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, null, ct);
                    return;
                }
                result = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
                length += result.Count;
            } while (!result.EndOfMessage);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
                return;
            }
            if (result.MessageType == WebSocketMessageType.Text && Other(room, me) is { } other)
                await other.SendAsync(buffer.AsMemory(0, length), WebSocketMessageType.Text, ct);
        }
    }

    // the place this client already has (a reload races its old socket), else the room holding a place for it,
    // else any level with a free place, else a level of its own
    private (Room room, bool hosting) Enter(Peer me)
    {
        lock (_lock)
        {
            foreach (var mine in _rooms)
            {
                var old = mine.Host?.Id == me.Id ? mine.Host : mine.Guest?.Id == me.Id ? mine.Guest : null;
                if (old is null) continue;
                if (mine.Host == old) mine.Host = me;
                else mine.Guest = me;
                old.Socket.Abort();
                return (mine, mine.Host == me);
            }
            var now = clock.GetUtcNow();
            _rooms.RemoveAll(room => room.Host is null && room.HeldUntil <= now);
            foreach (var expired in _rooms.Where(room => room.HeldUntil <= now)) expired.Held.Clear();
            var room = _rooms.FirstOrDefault(room => room.Held.Contains(me.Id))
                ?? _rooms.FirstOrDefault(room => room.Guest is null && room.Held.Count == 0 && room.Host?.Id != me.Id);
            if (room is null) _rooms.Add(room = new Room());
            room.Held.Remove(me.Id);
            if (room.Host is null) room.Host = me;
            else room.Guest = me;
            if (room.Guest is not null) room.Held.Clear();
            return (room, room.Host == me);
        }
    }

    private Peer? Other(Room room, Peer me)
    {
        lock (_lock) return room.Host == me ? room.Guest : room.Host;
    }

    private (Peer? stays, bool promoted) Leave(Room room, Peer me)
    {
        lock (_lock)
        {
            if (room.Host != me && room.Guest != me) return (null, false);
            var promoted = room.Host == me;
            var stays = promoted ? room.Guest : room.Host;
            room.Host = stays;
            room.Guest = null;
            room.Held.Add(me.Id);
            room.HeldUntil = clock.GetUtcNow() + Hold;
            return (stays, promoted && stays is not null);
        }
    }
}
