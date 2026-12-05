using System.Collections.Concurrent;
using System.Text;
using Pulse.Core.Home;

namespace Pulse.Core.Tests.Home;

public class MqttPacketTests
{
    [Theory]
    [InlineData(0, new byte[] { 0x00 })]
    [InlineData(127, new byte[] { 0x7F })]
    [InlineData(128, new byte[] { 0x80, 0x01 })]
    [InlineData(16_383, new byte[] { 0xFF, 0x7F })]
    [InlineData(16_384, new byte[] { 0x80, 0x80, 0x01 })]
    [InlineData(268_435_455, new byte[] { 0xFF, 0xFF, 0xFF, 0x7F })]
    public void Remaining_length_is_a_base_128_number(int length, byte[] expected) =>
        Assert.Equal(expected, MqttPacket.EncodeLength(length));

    [Fact]
    public void Connect_carries_the_login_and_the_will()
    {
        var will = MqttMessage.Of("pc/availability", "offline", retain: true);
        var packet = MqttPacket.Connect("pulse-1", "user", "pw", 30, will);

        Assert.Equal(0x10, packet[0]);
        Assert.Equal(packet.Length - 2, packet[1]); // short enough for a one-byte length
        // "MQTT", level 4, flags: user + password + will retain + will + clean session, keep alive 30
        Assert.Equal(new byte[] { 0, 4, (byte)'M', (byte)'Q', (byte)'T', (byte)'T', 4, 0xE6, 0, 30 }, packet[2..12]);
        string rest = Encoding.UTF8.GetString(packet[12..]);
        Assert.Contains("pulse-1", rest);
        Assert.Contains("pc/availability", rest);
        Assert.EndsWith("offline\0\u0004user\0\u0002pw", rest);
    }

    [Fact]
    public void Connect_without_a_login_sets_no_login_flags()
    {
        var packet = MqttPacket.Connect("c", null, "ignored without a user", 60);
        Assert.Equal(0x02, packet[9]); // clean session only
    }

    [Fact]
    public async Task A_publish_reads_back_as_it_was_written()
    {
        var bytes = MqttPacket.Publish("homeassistant/sensor/pc/cpu/state", "42"u8, retain: true);
        var frame = await MqttPacket.ReadAsync(new MemoryStream(bytes), CancellationToken.None);
        var message = MqttPacket.ParsePublish(frame, out int qos, out ushort id);

        Assert.Equal(0x31, bytes[0]);
        Assert.Equal((0, (ushort)0), (qos, id));
        Assert.Equal("homeassistant/sensor/pc/cpu/state", message.Topic);
        Assert.Equal("42", message.Text);
        Assert.True(message.Retain);
    }

    [Fact]
    public async Task A_qos_1_publish_has_a_packet_id_and_utf8_text()
    {
        var bytes = MqttPacket.Publish("értesítés/ű", Encoding.UTF8.GetBytes("Ütött az óra"), retain: false, qos: 1, packetId: 513);
        var message = MqttPacket.ParsePublish(await MqttPacket.ReadAsync(new MemoryStream(bytes), default), out int qos, out ushort id);
        Assert.Equal((1, (ushort)513), (qos, id));
        Assert.Equal("értesítés/ű", message.Topic);
        Assert.Equal("Ütött az óra", message.Text);
        Assert.Equal(new byte[] { 0x40, 0x02, 0x02, 0x01 }, MqttPacket.PubAck(513));
    }

    [Fact]
    public void Subscribe_lists_the_filters_with_qos_0()
    {
        var packet = MqttPacket.Subscribe(7, ["a/+", "b/#"]);
        Assert.Equal(new byte[] { 0x82, 14, 0, 7, 0, 3, (byte)'a', (byte)'/', (byte)'+', 0, 0, 3, (byte)'b', (byte)'/', (byte)'#', 0 }, packet);
    }

    [Fact]
    public void Wildcards_are_not_topic_names()
    {
        Assert.Throws<ArgumentException>(() => MqttPacket.Publish("a/+/b", [], false));
        Assert.Throws<ArgumentException>(() => MqttPacket.Publish("", [], false));
    }

    [Fact]
    public async Task Oversized_or_malformed_packets_are_refused()
    {
        var huge = new byte[] { 0x30 }.Concat(MqttPacket.EncodeLength(MqttPacket.MaxPacketSize + 1)).ToArray();
        await Assert.ThrowsAsync<MqttException>(() => MqttPacket.ReadAsync(new MemoryStream(huge), default));
        var fiveBytes = new byte[] { 0x30, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 };
        await Assert.ThrowsAsync<MqttException>(() => MqttPacket.ReadAsync(new MemoryStream(fiveBytes), default));
        await Assert.ThrowsAsync<EndOfStreamException>(() => MqttPacket.ReadAsync(new MemoryStream([0x30, 0x05, 0x00]), default));
    }

    [Fact]
    public void Connack_codes()
    {
        Assert.Equal(0, MqttPacket.ConnAckCode(new MqttFrame(MqttPacketType.ConnAck, 0, [0, 0])));
        Assert.Equal(5, MqttPacket.ConnAckCode(new MqttFrame(MqttPacketType.ConnAck, 0, [0, 5])));
        Assert.True(new MqttException("x", 4).BadCredentials);
        Assert.False(new MqttException("x", 3).BadCredentials);
    }

    [Theory]
    [InlineData("a/b", "a/b", true)]
    [InlineData("a/+", "a/b", true)]
    [InlineData("a/+", "a/b/c", false)]
    [InlineData("a/#", "a", true)]
    [InlineData("a/#", "a/b/c", true)]
    [InlineData("homeassistant/+/PC-1/+/config", "homeassistant/button/PC-1/PC-1_sleep/config", true)]
    [InlineData("homeassistant/+/PC-1/+/config", "homeassistant/button/PC-2/PC-2_sleep/config", false)]
    [InlineData("a/b", "a/b/c", false)]
    public void Topic_filters(string filter, string topic, bool matches) => Assert.Equal(matches, MqttTopic.Matches(filter, topic));
}

public class MqttClientTests
{
    private static MqttOptions Options(FakeBroker broker, string id = "pulse-test", string? password = null, ushort keepAlive = 30, MqttMessage? will = null) => new()
    {
        Host = "127.0.0.1",
        Port = broker.Port,
        ClientId = id,
        Username = password is null ? null : "user",
        Password = password,
        KeepAliveSeconds = keepAlive,
        Will = will,
    };

    [Fact]
    public async Task Connects_subscribes_and_gets_retained_and_live_messages()
    {
        await using var broker = new FakeBroker { Password = "pw" };
        broker.Retain("ha/status", "online");
        await using var client = await MqttClient.ConnectAsync(Options(broker, password: "pw"), default);
        var got = new ConcurrentQueue<MqttMessage>();
        client.MessageReceived += got.Enqueue;

        await client.SubscribeAsync(["ha/status", "notify/#"]);
        await Wait.Until(() => got.Count == 1, "the retained message");
        Assert.Equal(("ha/status", "online", true), (got.First().Topic, got.First().Text, got.First().Retain));

        await client.PublishAsync(MqttMessage.Of("notify/pc", "hello", retain: false));
        await Wait.Until(() => got.Count == 2, "the message coming back through the subscription");
        Assert.Equal("hello", got.Last().Text);

        var login = Assert.Single(broker.Connects);
        Assert.Equal(("pulse-test", "user", "pw"), (login.ClientId, login.Username, login.Password));
    }

    [Fact]
    public async Task A_wrong_password_is_reported_as_such()
    {
        await using var broker = new FakeBroker { Password = "right" };
        var ex = await Assert.ThrowsAsync<MqttException>(() => MqttClient.ConnectAsync(Options(broker, password: "wrong"), default));
        Assert.True(ex.BadCredentials);
    }

    [Fact]
    public async Task Nothing_listening_is_a_socket_error()
    {
        int port;
        await using (var broker = new FakeBroker()) port = broker.Port;
        await Assert.ThrowsAnyAsync<System.Net.Sockets.SocketException>(() =>
            MqttClient.ConnectAsync(new MqttOptions { Host = "127.0.0.1", Port = port, ClientId = "x" }, default));
    }

    [Fact]
    public async Task The_will_is_published_only_when_the_connection_is_lost()
    {
        await using var broker = new FakeBroker();
        await using var watcher = await MqttClient.ConnectAsync(Options(broker, "watcher"), default);
        var got = new ConcurrentQueue<string>();
        watcher.MessageReceived += m => got.Enqueue(m.Text);
        await watcher.SubscribeAsync(["pc/availability"]);

        var will = MqttMessage.Of("pc/availability", "offline", retain: true);
        var polite = await MqttClient.ConnectAsync(Options(broker, "polite", will: will), default);
        await polite.DisconnectAsync();
        Assert.Equal("disconnected", await polite.Completion);

        var lost = await MqttClient.ConnectAsync(Options(broker, "lost", will: will), default);
        await Wait.Until(() => broker.ConnectionCount == 2, "both connected");
        broker.Drop("lost");
        await Wait.Until(() => got.Count == 1, "the will of the lost client");
        Assert.Equal("offline", got.Single());
        Assert.Equal("offline", broker.RetainedText("pc/availability"));
        Assert.NotEqual("disconnected", await lost.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(lost.IsConnected);
    }

    [Fact]
    public async Task Keep_alive_pings_an_idle_connection()
    {
        await using var broker = new FakeBroker();
        await using var client = await MqttClient.ConnectAsync(Options(broker, keepAlive: 2), default);
        await Wait.Until(() => broker.Pings >= 1, "a PINGREQ within the keep-alive time", 4000);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task A_client_that_keeps_publishing_still_pings_and_stays_connected()
    {
        // Publishing every 200 ms never leaves the connection idle, and a QoS 0 publish gets no
        // answer: without a ping the broker would seem silent after 3 s (1.5 x keep-alive).
        await using var broker = new FakeBroker();
        await using var client = await MqttClient.ConnectAsync(Options(broker, keepAlive: 2), default);
        var until = Environment.TickCount64 + 4500;
        while (Environment.TickCount64 < until)
        {
            await client.PublishAsync(MqttMessage.Of("pc/cpu", "42", retain: false));
            await Task.Delay(200);
        }
        Assert.True(broker.Pings >= 1, "no PINGREQ while publishing");
        Assert.True(client.IsConnected, client.Completion.IsCompleted ? client.Completion.Result : "");
    }
}

public class MqttSessionTests
{
    [Fact]
    public async Task Comes_back_after_the_connection_is_lost_and_sets_itself_up_again()
    {
        await using var broker = new FakeBroker();
        int setups = 0;
        await using var session = new MqttSession(
            () => new MqttOptions { Host = "127.0.0.1", Port = broker.Port, ClientId = "s1" },
            async (client, ct) =>
            {
                Interlocked.Increment(ref setups);
                await client.PublishAsync(MqttMessage.Of("pc/availability", "online", true), ct);
            });
        session.Start();
        await Wait.Until(() => session.State == MqttSessionState.Connected, "connected");
        Assert.Equal(1, setups);

        broker.DropAll();
        await Wait.Until(() => setups == 2 && session.State == MqttSessionState.Connected, "reconnected after 2 s", 8000);
        Assert.True(await session.PublishAsync(MqttMessage.Of("x/y", "1", false)));
    }

    [Fact]
    public async Task Stop_says_goodbye_and_waits_while_blocked()
    {
        await using var broker = new FakeBroker();
        string? blocker = "HASS.Agent is running";
        var session = new MqttSession(
            () => new MqttOptions { Host = "127.0.0.1", Port = broker.Port, ClientId = "s2" },
            (_, _) => Task.CompletedTask,
            () => blocker) { WaitingPoll = TimeSpan.FromMilliseconds(100) };
        session.Start();
        await Wait.Until(() => session.State == MqttSessionState.Waiting, "waiting");
        Assert.Equal("HASS.Agent is running", session.Problem);
        Assert.Empty(broker.Connects);

        blocker = null;
        await Wait.Until(() => session.State == MqttSessionState.Connected, "connected once unblocked");
        await session.StopAsync(MqttMessage.Of("pc/availability", "offline", true));
        Assert.Equal(MqttSessionState.Stopped, session.State);
        await Wait.Until(() => broker.RetainedText("pc/availability") == "offline", "the farewell");
        Assert.False(await session.PublishAsync(MqttMessage.Of("x/y", "1", false)));
    }

    [Fact]
    public async Task A_wrong_password_waits_long_and_says_why()
    {
        await using var broker = new FakeBroker { Password = "right" };
        await using var session = new MqttSession(
            () => new MqttOptions { Host = "127.0.0.1", Port = broker.Port, ClientId = "s3", Username = "u", Password = "wrong" },
            (_, _) => Task.CompletedTask);
        session.Start();
        await Wait.Until(() => session.State == MqttSessionState.Retrying, "retrying");
        Assert.True(session.BadCredentials);
        Assert.Contains("user name or password", session.Problem);
        Assert.Single(broker.Connects);
    }
}
