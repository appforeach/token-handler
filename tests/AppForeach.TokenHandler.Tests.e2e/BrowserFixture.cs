using System.Collections.Concurrent;
using System.Diagnostics;
using AppForeach.TokenHandler.Tests.e2e.Sessions;
using System.Net;
using Microsoft.Playwright;
using DotNet.Testcontainers.Containers;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AppForeach.TokenHandler.Tests.e2e;

[CollectionDefinition("E2E")]
public sealed class BrowserCollection : ICollectionFixture<BrowserFixture>;

public sealed class BrowserFixture : IAsyncLifetime
{
    private readonly ComposeContainer _stack = ComposeStack.Create();
    internal string ProjectName => _stack.ProjectName;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    internal Uri BaseUrl { get; } = ReadUrl("E2E_BASE_URL", "https://localhost:3000/");
    internal Uri Authority { get; } = ReadUrl("E2E_AUTHORITY", "http://localhost:8080/realms/poc/");
    internal int TimeoutMs { get; } = ReadSeconds("E2E_TIMEOUT_SECONDS", 15) * 1000;

    public async Task InitializeAsync()
    {
        try
        {
            using var startup = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await _stack.StartAsync(startup.Token);
            await WaitForServicesAsync();
            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new()
            {
                Headless = Environment.GetEnvironmentVariable("E2E_HEADED") != "1",
                Timeout = TimeoutMs
            });
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (_browser is not null)
                await _browser.CloseAsync();
        }
        finally
        {
            _playwright?.Dispose();
            await _stack.DisposeAsync();
        }
    }

    internal async Task RunAsync(string name, ITestOutputHelper output, Func<BrowserScenario, Task> test)
    {
        var context = await _browser!.NewContextAsync(new()
        {
            BaseURL = BaseUrl.AbsoluteUri,
            IgnoreHTTPSErrors = true
        });
        context.SetDefaultTimeout(TimeoutMs);
        context.SetDefaultNavigationTimeout(TimeoutMs);
        Exception? failure = null;
        BrowserScenario? scenario = null;
        try
        {
            await context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true, Sources = true });
            scenario = new BrowserScenario(context, await context.NewPageAsync(), this);
            await scenario.Page.GotoAsync(BaseUrl.AbsoluteUri);
            await test(scenario);
        }
        catch (Exception exception)
        {
            failure = exception;
            if (scenario is not null)
                await scenario.SaveFailureAsync(name, exception, output);
            throw;
        }
        finally
        {
            try
            {
                if (scenario is not null)
                    await scenario.DisposeAsync();
            }
            catch (Exception exception)
            {
                if (failure is null)
                {
                    failure = exception;
                    throw;
                }
                output.WriteLine($"Session cleanup failed: {exception.Message}");
            }
            finally
            {
                try
                {
                    await context.CloseAsync();
                }
                catch (Exception exception) when (failure is not null)
                {
                    output.WriteLine($"Browser cleanup failed: {exception.Message}");
                }
            }
        }
    }

    internal async Task WaitForServicesAsync()
    {
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(ReadSeconds("E2E_READY_TIMEOUT_SECONDS", 60)));
        var probes = new[]
        {
            (Name: "frontend", Url: BaseUrl, Expected: HttpStatusCode.OK),
            (Name: "BFF gateway", Url: new Uri(BaseUrl, "gateway/TokenHandler/userinfo"), Expected: HttpStatusCode.Unauthorized),
            (Name: "Keycloak discovery", Url: new Uri(Authority, ".well-known/openid-configuration"), Expected: HttpStatusCode.OK),
            (Name: "protected API", Url: ReadUrl("E2E_API_URL", "http://localhost:5149/weatherforecast"), Expected: HttpStatusCode.Unauthorized),
            (Name: "protected Internal API", Url: new Uri("http://localhost:7200/InternalData"), Expected: HttpStatusCode.Unauthorized)
        };
        var pending = probes.ToDictionary(probe => probe.Name, _ => "not checked");
        try
        {
            while (true)
            {
                foreach (var probe in probes)
                {
                    try
                    {
                        using var response = await client.GetAsync(probe.Url, deadline.Token);
                        if (response.StatusCode == probe.Expected)
                            pending.Remove(probe.Name);
                        else
                            pending[probe.Name] = $"{probe.Url}: HTTP {(int)response.StatusCode}, expected {(int)probe.Expected}";
                    }
                    catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
                    {
                        pending[probe.Name] = $"{probe.Url}: {exception.Message}";
                    }
                }
                if (pending.Count == 0)
                    return;
                await Task.Delay(250, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new System.TimeoutException("E2E services did not become ready: " +
                string.Join("; ", pending.Select(item => $"{item.Key}: {item.Value}")) +
                ". Start docker-compose.yml with --build --wait; inspect the Compose logs.");
        }
    }

    internal static Uri ReadUrl(string name, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(name) ?? fallback;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{name} must be an absolute HTTP(S) URL.");
        return uri;
    }

    internal static int ReadSeconds(string name, int fallback)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value is null)
            return fallback;
        if (!int.TryParse(value, out var seconds) || seconds is < 1 or > 600)
            throw new InvalidOperationException($"{name} must be between 1 and 600 seconds.");
        return seconds;
    }
}

internal sealed class BrowserScenario : IAsyncDisposable
{
    private readonly BrowserFixture _fixture;
    private readonly ConcurrentQueue<string> _events = new();

    internal BrowserScenario(IBrowserContext context, IPage page, BrowserFixture fixture)
    {
        Context = context;
        Page = page;
        _fixture = fixture;
        page.Console += (_, message) => _events.Enqueue($"console {message.Type}: {message.Text}");
        page.PageError += (_, error) => _events.Enqueue($"page error: {error}");
        page.RequestFailed += (_, request) => _events.Enqueue($"request failed: {request.Method} {request.Url}: {request.Failure}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
                _events.Enqueue($"HTTP {response.Status}: {response.Request.Method} {response.Url}");
        };
    }

    internal IBrowserContext Context { get; }
    internal IPage Page { get; }
    internal string FrontendUrl => _fixture.BaseUrl.AbsoluteUri;
    internal RedisSessionReader Sessions { get; } = new();
    private string? _sessionId;

    internal async Task<string> LoginAsync()
    {
        var existingSessions = await Sessions.ReadSessionIdsAsync();
        await Page.Locator("#login-button").ClickAsync();
        await Page.WaitForURLAsync(url =>
        {
            var uri = new Uri(url);
            return uri.GetLeftPart(UriPartial.Authority) == _fixture.Authority.GetLeftPart(UriPartial.Authority)
                && uri.AbsolutePath.StartsWith(_fixture.Authority.AbsolutePath, StringComparison.Ordinal);
        });
        await Page.Locator("#username").FillAsync("test@example.com");
        await Page.Locator("#password").FillAsync("test123");
        var returned = Page.WaitForURLAsync(FrontendUrl);
        await Page.Locator("#kc-login").ClickAsync();
        await returned;
        await Page.Locator("#login-button").WaitForAsync();
        _sessionId = await Sessions.IdentifyNewSessionAsync(existingSessions);
        return _sessionId;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_sessionId is not null)
                await Sessions.RemoveSessionAsync(_sessionId);
        }
        finally
        {
            await Sessions.DisposeAsync();
        }
    }

    internal Task<IResponse> ClickForResponseAsync(string selector, string path) =>
        Page.RunAndWaitForResponseAsync(() => Page.Locator(selector).ClickAsync(), response =>
            response.Url == new Uri(_fixture.BaseUrl, path).AbsoluteUri && response.Request.Method == "GET");

    internal async Task<string> WaitForResultAsync(string selector, Func<string, bool> predicate)
    {
        var timer = Stopwatch.StartNew();
        string value;
        do
        {
            value = (await Page.Locator(selector).InnerTextAsync()).Trim();
            if (predicate(value))
                return value;
            await Task.Delay(50);
        } while (timer.ElapsedMilliseconds < _fixture.TimeoutMs);
        throw new System.TimeoutException($"Result {selector} did not match within {_fixture.TimeoutMs}ms. Actual: {value}");
    }

    internal async Task SaveFailureAsync(string name, Exception failure, ITestOutputHelper output)
    {
        var root = Environment.GetEnvironmentVariable("E2E_ARTIFACTS_DIR")
            ?? Path.Combine(AppContext.BaseDirectory, "TestResults", "e2e");
        var directory = Path.Combine(root, $"{name}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            output.WriteLine($"Browser diagnostics: {directory}");
            await File.WriteAllTextAsync(Path.Combine(directory, "failure.txt"), $"URL: {Page.Url}\n{failure}");
            await File.WriteAllLinesAsync(Path.Combine(directory, "browser.log"), _events);
            await CaptureAsync("trace", () => Context.Tracing.StopAsync(new() { Path = Path.Combine(directory, "trace.zip") }));
            await CaptureAsync("screenshot", () => Page.ScreenshotAsync(new()
            {
                Path = Path.Combine(directory, "page.png"), FullPage = true, Timeout = 3000
            }));
        }
        catch (Exception exception)
        {
            output.WriteLine($"Could not save diagnostics: {exception.Message}");
        }

        async Task CaptureAsync(string label, Func<Task> capture)
        {
            try { await capture(); }
            catch (Exception exception) { output.WriteLine($"Could not save {label}: {exception.Message}"); }
        }
    }
}
