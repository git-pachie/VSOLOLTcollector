using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using VSOL.SNMP.Core;
using VSOL.SNMP.Core.Conversion;
using VSOL.SNMP.Core.Mapping;
using VSOL.SNMP.Core.Notifications;
using VSOL.SNMP.Core.Polling;
using VSOL.SNMP.Infrastructure.Email;

namespace VSOL.SNMP.Tests;

public class NotificationComposerTests
{
    private static readonly DateTime At = new(2025, 6, 1, 10, 5, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Plus8 = TimeZoneInfo.CreateCustomTimeZone("Test+8", TimeSpan.FromHours(8), "Test+8", "Test+8");

    private static PendingNotification OnuEvent(long id, string type, bool raised, string? name = "G_area_customer") =>
        new(id, raised ? "Raised" : "Cleared", type, "Warning", $"{type} message", At, 0, 1, 5, "VSOL1234ABCD", name, "Online", -28.4m, 2.1m);

    [Fact]
    public void Subject_summarises_olt_and_onu_events()
    {
        var items = new[]
        {
            new PendingNotification(1, "Raised", "OltUnreachable", "Critical", "OLT did not answer SNMP.", At, 0),
            OnuEvent(2, "LowRxPower", true), OnuEvent(3, "OnuOffline", true), OnuEvent(4, "HighRxPower", false)
        };
        var mail = NotificationComposer.Compose("[VSOL OLT]", "olt-1", "192.0.2.10", items, Plus8);
        Assert.Equal("[VSOL OLT] olt-1: OLT unreachable, 2 new ONU alerts, 1 cleared", mail.Subject);
    }

    [Fact]
    public void Body_shows_onu_identity_current_reading_and_local_time()
    {
        var mail = NotificationComposer.Compose("[VSOL OLT]", "olt-1", "192.0.2.10", [OnuEvent(1, "LowRxPower", true)], Plus8);
        Assert.Contains("ONU 1/5  VSOL1234ABCD  G_area_customer", mail.TextBody);
        Assert.Contains("2025-06-01 18:05", mail.TextBody);
        Assert.Contains("UTC+08:00", mail.TextBody);
        Assert.Contains("Now: Online, Rx -28.40 dBm, Tx 2.10 dBm", mail.TextBody);
        Assert.Contains(">NEW<", mail.HtmlBody);
    }

    [Fact]
    public void Device_text_is_html_encoded_and_subject_has_no_line_breaks()
    {
        var mail = NotificationComposer.Compose("[VSOL OLT]", "olt\r\nBcc: x@example.com", "192.0.2.10",
            [OnuEvent(1, "OnuOffline", true, name: "<script>alert(1)</script>")], Plus8);
        Assert.DoesNotContain("<script>", mail.HtmlBody);
        Assert.Contains("&lt;script&gt;", mail.HtmlBody);
        Assert.DoesNotContain('\r', mail.Subject);
        Assert.DoesNotContain('\n', mail.Subject);
    }

    [Fact]
    public void Olt_recovery_is_reported()
    {
        var items = new[] { new PendingNotification(1, "Cleared", "OltUnreachable", "Critical", "OLT answers SNMP again.", At, 0) };
        Assert.Equal("OLT reachable again", NotificationComposer.Summary(items));
    }
}

public class NotificationOptionsTests
{
    [Fact]
    public void Requires_valid_recipients_and_known_types()
    {
        var errors = new NotificationOptions { Enabled = true, AlertTypes = ["LowRxPower", "Bogus"] }.Validate();
        Assert.Contains(errors, e => e.Contains("Recipients needs"));
        Assert.Contains(errors, e => e.Contains("\"Bogus\""));

        Assert.Contains(new NotificationOptions { Recipients = ["not-an-address"] }.Validate(), e => e.Contains("invalid address"));
        Assert.Empty(new NotificationOptions { Recipients = ["noc@example.com"] }.Validate());
    }

    [Fact]
    public void Empty_alert_types_means_all()
    {
        Assert.Equal(NotificationOptions.AllAlertTypes, new NotificationOptions().EffectiveAlertTypes);
        Assert.Equal(["OnuOffline"], new NotificationOptions { AlertTypes = ["OnuOffline"] }.EffectiveAlertTypes);
    }

    [Fact]
    public void Smtp_validation_never_echoes_password_and_rejects_port_465()
    {
        var errors = new SmtpEmailOptions { Host = "smtp.example.com", Port = 465, FromEmail = "olt@example.com", Username = "user", Password = "" }.Validate();
        Assert.Contains(errors, e => e.Contains("465"));
        Assert.Contains(errors, e => e.Contains("Password is required"));

        var ok = new SmtpEmailOptions { Host = "smtp.example.com", FromEmail = "olt@example.com", Username = "user", Password = "S3cret!" };
        Assert.Empty(ok.Validate());
        Assert.Contains(new SmtpEmailOptions().Validate(), e => e.Contains("Host is required"));
    }
}

public class NotificationDispatcherTests
{
    private static readonly DateTimeOffset Now = new(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static PendingNotification Item(long id, string type = "LowRxPower", double ageHours = 0.1) =>
        new(id, "Raised", type, "Warning", "m", Now.UtcDateTime.AddHours(-ageHours), 0, 1, 1);

    private static (NotificationDispatcher Dispatcher, FakeOutbox Outbox, FakeSender Sender) Create(
        IEnumerable<PendingNotification> pending, NotificationOptions? options = null, bool failSend = false)
    {
        var outbox = new FakeOutbox(pending);
        var sender = new FakeSender(failSend);
        var dispatcher = new NotificationDispatcher(new FakeSnmpRepository(), outbox, sender,
            options ?? new NotificationOptions { Enabled = true, Recipients = ["noc@example.com"] },
            "olt-1", "192.0.2.10", new FixedTime(Now), TimeZoneInfo.Utc, NullLogger<NotificationDispatcher>.Instance);
        return (dispatcher, outbox, sender);
    }

    [Fact]
    public async Task Sends_one_email_for_all_pending_and_marks_them_sent()
    {
        var (dispatcher, outbox, sender) = Create([Item(1), Item(2, "OnuOffline")]);
        Assert.Equal(2, await dispatcher.RunOnceAsync(CancellationToken.None));
        Assert.Single(sender.Sent);
        Assert.Equal(["noc@example.com"], sender.Sent[0].Recipients);
        Assert.Equal([1L, 2L], outbox.Updates.Single(u => u.Outcome == NotificationOutcome.Sent).Ids);
        Assert.Equal(Now.UtcDateTime.AddMinutes(-5), outbox.LastRetryBefore);
    }

    [Fact]
    public async Task Nothing_pending_sends_nothing()
    {
        var (dispatcher, outbox, sender) = Create([]);
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None));
        Assert.Empty(sender.Sent);
        Assert.Empty(outbox.Updates);
    }

    [Fact]
    public async Task Old_events_expire_and_unselected_types_are_skipped()
    {
        var options = new NotificationOptions { Enabled = true, Recipients = ["noc@example.com"], AlertTypes = ["LowRxPower", "OltUnreachable"] };
        var (dispatcher, outbox, sender) = Create([Item(1, ageHours: 30), Item(2, "OnuOffline"), Item(3)], options);

        Assert.Equal(1, await dispatcher.RunOnceAsync(CancellationToken.None));
        Assert.Equal([1L], outbox.Updates.Single(u => u.Outcome == NotificationOutcome.Expired).Ids);
        Assert.Equal([2L], outbox.Updates.Single(u => u.Outcome == NotificationOutcome.Skipped).Ids);
        Assert.Equal([3L], outbox.Updates.Single(u => u.Outcome == NotificationOutcome.Sent).Ids);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task Smtp_failure_keeps_rows_pending_for_retry()
    {
        var (dispatcher, outbox, _) = Create([Item(1)], failSend: true);
        Assert.Equal(0, await dispatcher.RunOnceAsync(CancellationToken.None));
        var update = outbox.Updates.Single();
        Assert.Equal(NotificationOutcome.Retry, update.Outcome);
        Assert.Contains("SmtpException", update.Error);
    }

    private sealed class FakeOutbox(IEnumerable<PendingNotification> pending) : INotificationRepository
    {
        public List<(List<long> Ids, NotificationOutcome Outcome, string? Error)> Updates { get; } = [];
        public DateTime? LastRetryBefore { get; private set; }

        public Task<IReadOnlyList<PendingNotification>> GetPendingAsync(int oltId, DateTime retryBeforeUtc, int maxRows, CancellationToken cancellationToken)
        {
            LastRetryBefore = retryBeforeUtc;
            return Task.FromResult<IReadOnlyList<PendingNotification>>(pending.Take(maxRows).ToList());
        }

        public Task UpdateAsync(int oltId, IReadOnlyCollection<long> ids, NotificationOutcome outcome, DateTime attemptAtUtc, string? error, CancellationToken cancellationToken)
        {
            Updates.Add((ids.ToList(), outcome, error));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSender(bool fail) : IEmailSender
    {
        public List<(EmailMessage Message, IReadOnlyList<string> Recipients)> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, IReadOnlyList<string> recipients, CancellationToken cancellationToken)
        {
            if (fail) throw new System.Net.Mail.SmtpException("Mailbox unavailable");
            Sent.Add((message, recipients));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSnmpRepository : ISnmpRepository
    {
        public Task<int> EnsureOltAsync(string instanceName, string managementIp, CancellationToken cancellationToken) => Task.FromResult(7);
        public Task SyncOidMappingsAsync(int oltId, IReadOnlyList<OidMapping> mappings, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SaveOltPollAsync(int oltId, DateTime polledAtUtc, bool reachable, IReadOnlyDictionary<string, ConvertedValue> values, string? error, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SavePonPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SaveOnuPollAsync(int oltId, DateTime polledAtUtc, IReadOnlyList<RowData> rows, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task MarkStaleAsync(int oltId, MappingScope scope, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LogPollAsync(PollLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<int> CleanupHistoryBatchAsync(int retentionDays, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>Sends through the real SmtpClient to a minimal SMTP server on loopback (no TLS, no login).</summary>
public class SmtpEmailSenderTests
{
    [Fact]
    public async Task Delivers_subject_recipients_and_both_bodies()
    {
        using var server = new FakeSmtpServer();
        var options = new SmtpEmailOptions { Host = "127.0.0.1", Port = server.Port, EnableSsl = false, FromEmail = "olt@example.com", FromName = "SanShare", TimeoutSeconds = 10 };
        var message = new EmailMessage("[VSOL OLT] olt-1: 1 new ONU alert", "plain body", "<p>html body</p>");

        await new SmtpEmailSender(options).SendAsync(message, ["noc@example.com", "ops@example.com"], CancellationToken.None);
        var received = await server.Received.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("MAIL FROM:<olt@example.com>", received.Commands);
        Assert.Contains("RCPT TO:<noc@example.com>", received.Commands);
        Assert.Contains("RCPT TO:<ops@example.com>", received.Commands);
        var data = DecodeEncodedWords(received.Data);
        Assert.Contains("[VSOL OLT] olt-1: 1 new ONU alert", data);
        Assert.Contains("text/html", data);
        Assert.Contains("SanShare", data);
    }

    /// <summary>Headers may be RFC 2047 encoded (=?utf-8?B?...?=), and long ones folded over several lines.</summary>
    private static string DecodeEncodedWords(string data)
    {
        var unfolded = System.Text.RegularExpressions.Regex.Replace(data, @"\?=\r?\n[ \t]+=\?", "?==?");
        return System.Text.RegularExpressions.Regex.Replace(unfolded, @"=\?utf-8\?(?<e>[BbQq])\?(?<t>[^?]*)\?=", m =>
        {
            var text = m.Groups["t"].Value;
            if (m.Groups["e"].Value is "B" or "b") return Encoding.UTF8.GetString(Convert.FromBase64String(text));
            var bytes = new List<byte>();
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '_') bytes.Add((byte)' ');
                else if (text[i] == '=' && i + 2 < text.Length) { bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16)); i += 2; }
                else bytes.Add((byte)text[i]);
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private sealed record ReceivedMail(List<string> Commands, string Data);

    private sealed class FakeSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TaskCompletionSource<ReceivedMail> _received = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeSmtpServer()
        {
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public Task<ReceivedMail> Received => _received.Task;

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync();
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                var commands = new List<string>();
                var data = new StringBuilder();
                await writer.WriteLineAsync("220 localhost test");
                while (await reader.ReadLineAsync() is { } line)
                {
                    commands.Add(line);
                    var verb = line.Split(' ')[0].ToUpperInvariant();
                    if (verb is "EHLO" or "HELO") await writer.WriteLineAsync("250 localhost");
                    else if (verb == "DATA")
                    {
                        await writer.WriteLineAsync("354 end with .");
                        while (await reader.ReadLineAsync() is { } body && body != ".") data.AppendLine(body);
                        await writer.WriteLineAsync("250 queued");
                    }
                    else if (verb == "QUIT") { await writer.WriteLineAsync("221 bye"); break; }
                    else await writer.WriteLineAsync("250 OK");
                }
                _received.TrySetResult(new ReceivedMail(commands, data.ToString()));
            }
            catch (Exception ex) { _received.TrySetException(ex); }
        }

        public void Dispose() => _listener.Stop();
    }
}
