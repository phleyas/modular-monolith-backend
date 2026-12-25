using System.Net.WebSockets;
using System.Text;
using AirQuality.Api.Hopper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace AirQuality.Api.Tests;

public sealed class HopperRelayTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private WebApplication _app = null!;
    private Uri _url = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        var relay = new HopperRelay(_clock);
        _app.UseWebSockets();
        _app.Map("/hopper/ws", relay.AcceptAsync);
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _url = new Uri(address.Replace("http", "ws") + "/hopper/ws");
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<ClientWebSocket> ConnectAsync(Guid id)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"{_url}?id={id}"), CancellationToken.None);
        return socket;
    }

    private static async Task<(WebSocketMessageType type, string text)> ReceiveAsync(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        var result = await socket.ReceiveAsync(buffer, timeout.Token);
        return (result.MessageType, Encoding.UTF8.GetString(buffer, 0, result.Count));
    }

    private static Task SendAsync(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task CloseAsync(WebSocket socket) =>
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

    private const string Host = """{"_tag":"role","host":true}""";
    private const string Guest = """{"_tag":"role","host":false}""";
    private const string Left = """{"_tag":"peer","here":false}""";

    [Fact]
    public async Task PairsTwoPlayersAndRelaysTextBothWays()
    {
        var host = await ConnectAsync(Guid.NewGuid());
        Assert.Equal((WebSocketMessageType.Binary, Host), await ReceiveAsync(host));
        var guest = await ConnectAsync(Guid.NewGuid());
        Assert.Equal((WebSocketMessageType.Binary, Guest), await ReceiveAsync(guest));

        await SendAsync(guest, "hi");
        Assert.Equal((WebSocketMessageType.Text, "hi"), await ReceiveAsync(host));
        await SendAsync(host, "yo");
        Assert.Equal((WebSocketMessageType.Text, "yo"), await ReceiveAsync(guest));
    }

    [Fact]
    public async Task GuestBecomesHostWhenTheHostLeaves()
    {
        var host = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(host);
        var guest = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(guest);

        await CloseAsync(host);
        Assert.Equal((WebSocketMessageType.Binary, Host), await ReceiveAsync(guest));
    }

    [Fact]
    public async Task HoldsTheLeaversPlaceForFiveMinutes()
    {
        var hostId = Guid.NewGuid();
        var host = await ConnectAsync(hostId);
        await ReceiveAsync(host);
        var guest = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(guest);
        // someone else waits alone on another level
        var waiting = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(waiting);
        await CloseAsync(host);
        await ReceiveAsync(guest);

        // a stranger can't take the held place while someone else waits alone
        var stranger = await ConnectAsync(Guid.NewGuid());
        Assert.Equal(Guest, (await ReceiveAsync(stranger)).text);
        await SendAsync(stranger, "paired");
        Assert.Equal("paired", (await ReceiveAsync(waiting)).text);

        _clock.Now += HopperRelay.Hold - TimeSpan.FromSeconds(1);
        var back = await ConnectAsync(hostId);
        Assert.Equal(Guest, (await ReceiveAsync(back)).text);
        await SendAsync(back, "again");
        Assert.Equal("again", (await ReceiveAsync(guest)).text);
    }

    [Fact]
    public async Task ANewcomerTakesAHeldPlaceWhenNoOneElseWaits()
    {
        var host = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(host);
        var guest = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(guest);
        await CloseAsync(guest);
        await ReceiveAsync(host);

        // e.g. the other player closed the tab and opened a new one
        var newcomer = await ConnectAsync(Guid.NewGuid());
        Assert.Equal(Guest, (await ReceiveAsync(newcomer)).text);
        await SendAsync(newcomer, "hi");
        Assert.Equal("hi", (await ReceiveAsync(host)).text);
    }

    [Fact]
    public async Task FreesTheHeldPlaceAfterFiveMinutes()
    {
        var host = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(host);
        var guest = await ConnectAsync(Guid.NewGuid());
        await ReceiveAsync(guest);
        await CloseAsync(guest);
        Assert.Equal(Left, (await ReceiveAsync(host)).text);

        _clock.Now += HopperRelay.Hold;
        var stranger = await ConnectAsync(Guid.NewGuid());
        Assert.Equal(Guest, (await ReceiveAsync(stranger)).text);
    }

    [Fact]
    public async Task RejectsAConnectionWithoutAClientId()
    {
        var socket = new ClientWebSocket();
        await Assert.ThrowsAnyAsync<WebSocketException>(() => socket.ConnectAsync(_url, CancellationToken.None));
    }
}
