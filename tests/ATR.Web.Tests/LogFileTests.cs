using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ATR.Web.Tests;

/// <summary>The log file, as a program that follows it reads it: every line of it is one event as a JSON object, an
/// exception's included, and holds what the journal may hold. The service writes it where <c>LogFile:Directory</c> names
/// a directory, and nowhere else.</summary>
[TestFixture]
public sealed class LogFileTests
{
    private string _directory = null!;

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("atr-web-log-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    private Task<TestHost> StartAsync(params (string Key, string Value)[] settings) =>
        TestHost.StartAsync("Production", Probe.Map, builder =>
        {
            builder.Configuration["LogFile:Directory"] = _directory;
            foreach (var (key, value) in settings)
            {
                builder.Configuration[key] = value;
            }
        });

    private List<string> Files() =>
        [.. Directory.GetFiles(_directory).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Test]
    public async Task EveryLineIsOneEventAsAJsonObject()
    {
        await using (var host = await StartAsync().ConfigureAwait(false))
        {
            foreach (var path in new[] { "/api/overview", "/api/probe/throw", "/api/" + TestCredentials.ApiKey, "/api/probe/unavailable" })
            {
                using var response = await host.Client.GetAsync(new Uri(path, UriKind.Relative)).ConfigureAwait(false);
            }
        }

        var text = await File.ReadAllTextAsync(Path.Combine(_directory, Files().Single())).ConfigureAwait(false);
        var events = text.TrimEnd('\n').Split('\n').Select(line => JsonDocument.Parse(line).RootElement).ToList();
        var requests = events.Where(entry => entry.TryGetProperty("ElapsedMs", out _)).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Files().Single(), Does.Match(@"\Aatr-web-eye-[0-9]{8}\.log\z"));
            Assert.That(events.Select(entry => entry.ValueKind), Is.All.EqualTo(JsonValueKind.Object));
            Assert.That(events.Select(entry => entry.TryGetProperty("@t", out _) && entry.TryGetProperty("@mt", out _)), Is.All.True);
            Assert.That(requests, Has.Count.EqualTo(4));
            Assert.That(events.Select(entry => entry.GetProperty("MachineName").GetString()), Is.All.EqualTo(Environment.MachineName));
            Assert.That(events.Select(entry => entry.GetProperty("Application").GetString()), Is.All.EqualTo("ATR.Web.Eye"));
            Assert.That(events.Select(entry => entry.GetProperty("ApplicationVersion").GetString()),
                Is.All.EqualTo(typeof(ATR.Web.Eye.Program).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion));
            Assert.That(events.Select(entry => entry.GetProperty("DotNetVersion").GetString()),
                Is.All.EqualTo(Environment.Version.ToString()));
            Assert.That(requests[0].GetProperty("@mt").GetString(),
                Is.EqualTo("{Method} {Route} returned {StatusCode} in {ElapsedMs} ms to {ClientAddress}"));
            Assert.That(requests[0].GetProperty("Route").GetString(), Is.EqualTo("/api/overview"));
            Assert.That(requests[0].TryGetProperty("@l", out _), Is.False, "Information is left out of the format");
            Assert.That(requests[1].GetProperty("@l").GetString(), Is.EqualTo("Error"));
            Assert.That(requests[1].GetProperty("@x").GetString(), Does.Contain("InvalidOperationException").And.Contain("\n"));
            Assert.That(requests[1].GetProperty("@x").GetString(), Does.Not.Contain(Probe.LeakedPath), "a message of the code's own");
            Assert.That(requests[3].GetProperty("@x").GetString(),
                Does.Contain("System.IO.DirectoryNotFoundException (0x80070003): " + Probe.LeakedPath), "the message of a file's error");
            Assert.That(requests[2].GetProperty("StatusCode").GetInt32(), Is.EqualTo(404));
            Assert.That(text, Does.Not.Contain(TestCredentials.ApiKey[13..]).And.Not.Contain("RequestPath"));
        }
    }

    /// <summary>A file continues in another once it has reached the size, so it passes the size by one event at
    /// the most.</summary>
    [Test]
    public async Task TheFilesAreBoundedInSizeAndNumber()
    {
        await using (var host = await StartAsync(("LogFile:MaxFileMiB", "1"), ("LogFile:RetainedFiles", "2")).ConfigureAwait(false))
        {
            var logger = host.Server.Services.GetRequiredService<ILoggerFactory>().CreateLogger("filler");
            var filler = new string('x', 30_000);
            for (var line = 0; line < 130; line++)
            {
#pragma warning disable CA1848, CA1873 // a test's own line
                logger.LogInformation("{Line} {Filler}", line, filler);
#pragma warning restore CA1848, CA1873
            }
        }

        const int longestEvent = 32 * 1024;
        var lengths = Files().Select(name => new FileInfo(Path.Combine(_directory, name)).Length).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Files(), Has.Count.EqualTo(2));
            Assert.That(Files(), Is.All.Match(@"\Aatr-web-eye-[0-9]{8}_[0-9]{3}\.log\z"));
            Assert.That(lengths, Is.All.LessThan((1024 * 1024) + longestEvent), string.Join(", ",
                lengths.Select(length => length.ToString(CultureInfo.InvariantCulture))));
        }
    }

    [Test]
    public async Task WithoutADirectoryThereIsNoFile()
    {
        await using var host = await StartAsync(("LogFile:Directory", "")).ConfigureAwait(false);
        using var response = await host.Client.GetAsync(new Uri("/up", UriKind.Relative)).ConfigureAwait(false);
        Assert.That(Files(), Is.Empty);
    }

    /// <summary>The service does not start with a directory it cannot write to by its name: the sink would create
    /// a missing one, and take a relative one from the working directory.</summary>
    [TestCase("LogFile:Directory", "logs", "LogFile:Directory must be an absolute path.")]
    [TestCase("LogFile:Directory", "/nonexistent/atr-web", "LogFile:Directory names a directory that does not exist")]
    [TestCase("LogFile:RetainedFiles", "0", "RetainedFiles")]
    [TestCase("LogFile:MaxFileMiB", "0", "MaxFileMiB")]
    [TestCase("LogFile:MaxFileMiB", "1025", "MaxFileMiB")]
    public void ASettingItCannotUseStopsTheStart(string key, string value, string message)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(async () =>
            {
                await using var host = await StartAsync((key, value)).ConfigureAwait(false);
            }, Throws.InstanceOf<OptionsValidationException>().With.Message.Contains(message));
            Assert.That(Files(), Is.Empty);
        }
    }

    /// <summary>A file the service cannot open does not stop it, and does not stay unsaid: standard error, which the
    /// journal reads, has an Error that names the file.</summary>
    [Test]
    [NonParallelizable]
    public async Task AFileThatCannotBeWrittenIsReportedOnStandardError()
    {
        // A directory in the file's place, which no account can open for writing. The day can change meanwhile.
        foreach (var day in new[] { TimeProvider.System.GetLocalNow(), TimeProvider.System.GetLocalNow().AddDays(1) })
        {
            Directory.CreateDirectory(Path.Combine(_directory, $"atr-web-eye-{day:yyyyMMdd}.log"));
        }

        var standardError = Console.Error;
        using var written = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetError(TextWriter.Synchronized(written));
        try
        {
            await using var host = await StartAsync().ConfigureAwait(false);
            using var response = await host.Client.GetAsync(new Uri("/up", UriKind.Relative)).ConfigureAwait(false);
            Assert.That(response.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
        }
        finally
        {
            Console.SetError(standardError);
        }

        using var line = JsonDocument.Parse(written.ToString().Split('\n')[0]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(line.RootElement.GetProperty("@l").GetString(), Is.EqualTo("Error"));
            Assert.That(line.RootElement.GetProperty("Failure").GetString(), Does.Contain(_directory));
        }
    }
}
