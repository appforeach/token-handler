using System.Diagnostics;
using System.IO.Enumeration;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit.Abstractions;

namespace AppForeach.TokenHandler.Tests.e2e;

internal static class ComposeStack
{
    public static ComposeContainer Create()
    {
        var root = FindComposeDirectory();
        return new ComposeBuilder("docker:cli")
            .WithComposeFile(Path.Combine(root, "docker-compose.yml"))
            .WithCopyFilesInContainer(GetBuildFiles(root))
            .WithProjectNamePrefix("token-handler-e2e")
            .WithComposeUpOption("--build", "--wait", "--wait-timeout", "180")
            .Build();
    }

    private static string[] GetBuildFiles(string root)
    {
        // Testcontainers copies files before Docker can apply .dockerignore.
        string[] directories = ["src", "samples", ".keycloak/realms"];
        var files = new List<string> { ".dockerignore", "Directory.Build.props", "Directory.Packages.props" };
        foreach (var directory in directories)
        {
            var sources = new FileSystemEnumerable<string>(
                Path.Combine(root, directory),
                (ref FileSystemEntry entry) => Path.GetRelativePath(root, entry.ToFullPath()),
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    entry.FileName is not ("bin" or "obj" or "node_modules" or "build")
            };
            files.AddRange(sources);
        }
        return files.ToArray();
    }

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
        startInfo.ArgumentList.Add("--project-name");
        startInfo.ArgumentList.Add(browser.ProjectName);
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

        throw new InvalidOperationException("E2E tests must run from a repository checkout containing docker-compose.yml.");
    }
}
