using System.Text.Json;
using System.Net;
using RunnerImageManifestResolver;

namespace RunnerControlPlane.Tests;

public sealed class RunnerImageResolverCliTests
{
    private static readonly string Fixtures = Path.Combine(
        AppContext.BaseDirectory,
        "Fixtures",
        "RunnerImageResolver");

    [Fact]
    public async Task ResolvesApprovedPoliciesToAPinnedBuildRequestAndDigest()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await ResolverCommand.RunAsync(
            [
                "--manifest", Path.Combine(Fixtures, "manifest.json"),
                "--metadata-dir", Path.Combine(Fixtures, "metadata")
            ],
            output,
            error);
        Assert.Equal(0, exitCode);
        Assert.Empty(error.ToString());
        using var resolved = JsonDocument.Parse(output.ToString());
        var request = resolved.RootElement.GetProperty("request");
        Assert.Equal("24.04", request.GetProperty("ubuntuRelease").GetString());
        Assert.Equal(
            ["10.0.101"],
            request.GetProperty("dotNetSdks").EnumerateArray().Select(value => value.GetString()));
        var packages = request.GetProperty("packages");
        Assert.Equal(6, packages.EnumerateObject().Count());
        Assert.Equal("8.5.0-2ubuntu10.7", packages.GetProperty("curl").GetString());
        Assert.Equal("1:2.34.1-1ubuntu1.10", packages.GetProperty("git").GetString());
        Assert.Equal("1.6-2ubuntu0.1", packages.GetProperty("jq").GetString());
        Assert.Equal("1.34-1ubuntu1", packages.GetProperty("tar").GetString());
        Assert.Equal("6.0-26ubuntu0.1", packages.GetProperty("unzip").GetString());
        Assert.Equal("1.21.2-1ubuntu1", packages.GetProperty("wget").GetString());
        Assert.Equal("2.331.0", request.GetProperty("runnerVersion").GetString());
        Assert.Equal(
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            request.GetProperty("runnerSha256").GetString());
        Assert.Equal(
            "16e5aa0d1067130d900b5438d5b6676f1459c2bc117c084f40aa19c06ee799a5",
            resolved.RootElement.GetProperty("manifestDigest").GetString());
        Assert.Equal(15, resolved.RootElement.GetProperty("validation").GetProperty("healthWindowMinutes").GetInt32());
        Assert.Equal(2, resolved.RootElement.GetProperty("retention").GetProperty("previousValidated").GetInt32());
    }

    [Fact]
    public async Task RepeatedResolutionProducesTheSameRequestAndDigest()
    {
        var first = await ResolveAsync();
        var second = await ResolveAsync();

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task PackageWithUnknownApprovedRepositoryFailsClearly()
    {
        var contents = (await File.ReadAllTextAsync(Path.Combine(Fixtures, "manifest.json"))).Replace(
            "\"curl\": \"ubuntu-noble-main\"",
            "\"curl\": \"unapproved-repository\"",
            StringComparison.Ordinal);
        var temporaryManifest = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(temporaryManifest, contents);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await ResolverCommand.RunAsync(
                ["--manifest", temporaryManifest, "--metadata-dir", Path.Combine(Fixtures, "metadata")],
                output,
                error);

            Assert.Equal(1, exitCode);
            Assert.Contains("unapproved-repository", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(temporaryManifest);
        }
    }

    [Fact]
    public async Task MissingDotNetChannelFailsClearly()
    {
        var metadataDirectory = CopyMetadata();
        await File.WriteAllTextAsync(
            Path.Combine(metadataDirectory, "dotnet.json"),
            """{"channels":{}}""");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await ResolverCommand.RunAsync(
                [
                    "--manifest", Path.Combine(Fixtures, "manifest.json"),
                    "--metadata-dir", metadataDirectory
                ],
                output,
                error);

            Assert.Equal(1, exitCode);
            Assert.Contains("Unable to resolve a pinned .NET SDK for channel '10.0'", error.ToString());
        }
        finally
        {
            Directory.Delete(metadataDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingPackageVersionInApprovedRepositoryFailsClearly()
    {
        var metadataDirectory = CopyMetadata();
        await File.WriteAllTextAsync(
            Path.Combine(metadataDirectory, "packages.json"),
            """{"packages":{"curl":[]}}""");
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await ResolverCommand.RunAsync(
                [
                    "--manifest", Path.Combine(Fixtures, "manifest.json"),
                    "--metadata-dir", metadataDirectory
                ],
                output,
                error);

            Assert.Equal(1, exitCode);
            Assert.Contains(
                "Unable to resolve package 'curl' from approved repository 'ubuntu-noble-main'",
                error.ToString());
        }
        finally
        {
            Directory.Delete(metadataDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task MetadataRequestFallsBackToCdnWhenBlobEndpointReturnsForbidden()
    {
        var requestedUrls = new List<string>();
        using var client = new HttpClient(new StubHttpMessageHandler(requestedUrls));

        var content = await ManifestResolver.GetStringAsync(
            client,
            "https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/releases-index.json",
            CancellationToken.None,
            "https://dotnetcli.azureedge.net/dotnet/release-metadata/releases-index.json");

        Assert.Equal("{\"source\":\"cdn\"}", content);
        Assert.Equal(
            [
                "https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/releases-index.json",
                "https://dotnetcli.azureedge.net/dotnet/release-metadata/releases-index.json"
            ],
            requestedUrls);
    }

    [Fact]
    public async Task AptMirrorListSourceResolvesOnlyWhenEveryMirrorIsApproved()
    {
        var mirrorListPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
        var unapprovedMirrorListPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(
            mirrorListPath,
            """
            http://azure.archive.ubuntu.com/ubuntu/ priority:1
            https://archive.ubuntu.com/ubuntu/ priority:2
            https://security.ubuntu.com/ubuntu/ priority:3
            http://us-west-2.ec2.archive.ubuntu.com/ubuntu/ priority:4
            """);
        using var repository = JsonDocument.Parse(
            """
            {
              "uris": [
                "http://azure.archive.ubuntu.com/ubuntu",
                "https://archive.ubuntu.com/ubuntu",
                "https://security.ubuntu.com/ubuntu"
              ],
              "uriPatterns": ["http://*.ec2.archive.ubuntu.com/ubuntu"],
              "suites": ["resolute", "resolute-updates", "resolute-security"],
              "components": ["main", "universe"]
            }
            """);
        var policy = $"""
            curl:
              Installed: 8.18.0-1ubuntu2.8
              Candidate: 8.18.0-1ubuntu2.8
              Version table:
             *** 8.18.0-1ubuntu2.8 500
                    500 mirror+file:{mirrorListPath} resolute/main amd64 Packages
            """;

        try
        {
            var versions = ManifestResolver.ParseAptVersions(
                policy,
                repository.RootElement,
                "resolute",
                mirrorListPath);

            Assert.Equal(["8.18.0-1ubuntu2.8"], versions);

            await File.WriteAllTextAsync(
                unapprovedMirrorListPath,
                """
                http://azure.archive.ubuntu.com/ubuntu/ priority:1
                http://us-west-2.ec2.archive.ubuntu.com.attacker/ubuntu/ priority:2
                """);

            Assert.Throws<InvalidDataException>(() =>
                ManifestResolver.ParseAptVersions(
                    policy.Replace(mirrorListPath, unapprovedMirrorListPath, StringComparison.Ordinal),
                    repository.RootElement,
                    "resolute",
                    unapprovedMirrorListPath));
        }
        finally
        {
            File.Delete(mirrorListPath);
            File.Delete(unapprovedMirrorListPath);
        }
    }

    private static async Task<string> ResolveAsync()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await ResolverCommand.RunAsync(
            [
                "--manifest", Path.Combine(Fixtures, "manifest.json"),
                "--metadata-dir", Path.Combine(Fixtures, "metadata")
            ],
            output,
            error);
        Assert.Equal(0, exitCode);
        return output.ToString();
    }

    private static string CopyMetadata()
    {
        var target = Directory.CreateTempSubdirectory("runner-image-resolver-").FullName;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Fixtures, "metadata")))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        return target;
    }

    private sealed class StubHttpMessageHandler(List<string> requestedUrls) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            requestedUrls.Add(request.RequestUri!.ToString());
            var response = requestedUrls.Count == 1
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"source\":\"cdn\"}")
                };
            return Task.FromResult(response);
        }
    }
}
