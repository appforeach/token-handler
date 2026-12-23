using System.Diagnostics;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e;

internal static class ComposeStack
{
    public static async Task RestartYarpAsync(BrowserFixture browser, ITestOutputHelper output)
    {
        var startInfo = new ProcessStartInfo("docker")
        {
            WorkingDirectory = FindComposeDirectory(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("compose");
        startInfo.ArgumentList.Add("restart");
        startInfo.ArgumentList.Add("yarp");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start Docker Compose to restart YARP.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(BrowserFixture.ReadSeconds("E2E_READY_TIMEOUT_SECONDS", 60)));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw new System.TimeoutException("Docker Compose did not finish restarting YARP within the configured readiness timeout.");
        }

        output.WriteLine(await stdout);
        output.WriteLine(await stderr);
        process.ExitCode.ShouldBe(0, "Docker Compose must successfully restart YARP.");
        await browser.WaitForServicesAsync();
    }

    private static string FindComposeDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "docker-compose.yml")))
                return directory.FullName;
        }

        throw new InvalidOperationException("The E2E restart scenario must run from a repository checkout containing docker-compose.yml.");
    }
}
