using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using CloudSave.Core.Services;
using Xunit;

namespace CloudSave.Core.Tests;

public sealed class UpdateInstallTests : IDisposable
{
    private const string Suffix = "-x86_64.AppImage";
    private const string Base = "https://github.com/MusbelDeveloper/CloudSave/releases/";
    private static readonly byte[] Content = Enumerable.Range(0, 300_000).Select(i => (byte)i).ToArray();
    private static readonly string Sha = Convert.ToHexString(SHA256.HashData(Content)).ToLowerInvariant();

    private readonly string _dir = Directory.CreateTempSubdirectory("cloudsave-update").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Fake(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private static UpdateService Service(byte[] body) => new(new HttpClient(new Fake(body)));

    private static Task<AvailableUpdate?> Check(string? digest, string? url = null, string? name = null)
    {
        name ??= "CloudSave-99.0.0" + Suffix;
        return Service(JsonSerializer.SerializeToUtf8Bytes(new
        {
            tag_name = "v99.0.0", html_url = Base + "tag/v99.0.0", draft = false, prerelease = false,
            assets = new[] { new { name, size = Content.Length, digest, browser_download_url = url ?? Base + "download/v99.0.0/" + name } },
        })).CheckAsync(Suffix);
    }

    [Fact]
    public async Task FindsThePackageForThisSystem()
    {
        var update = await Check("sha256:" + Sha);
        Assert.Equal(Sha, update!.Package!.Sha256);
        Assert.Equal(Content.Length, update.Package.Size);
    }

    [Fact]
    public async Task WithoutATrustworthyPackageItOnlyNotifies()
    {
        foreach (var update in new[]
                 {
                     await Check(null),                                                       // sin suma
                     await Check("sha256:1234"),                                              // suma incompleta
                     await Check("sha256:" + Sha, "https://example.com/CloudSave.AppImage"),  // otro sitio
                     await Check("sha256:" + Sha, name: "CloudSave-99.0.0-Setup.exe"),        // otro sistema
                 })
        {
            Assert.Equal("99.0.0", update!.Version);
            Assert.Null(update.Package);
        }
    }

    private UpdatePackage Package(string sha, long? size = null) =>
        new("x", new Uri(Base + "download/v99.0.0/x"), size ?? Content.Length, sha);

    [Fact]
    public async Task DownloadsAndChecksTheFile()
    {
        var file = Path.Combine(_dir, "nuevo");
        await Service(Content).DownloadAsync(Package(Sha), file);
        Assert.Equal(Content, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task RejectsAndDeletesAFileThatDoesNotMatch()
    {
        var file = Path.Combine(_dir, "nuevo");
        foreach (var bad in new[] { Package(new string('0', 64)), Package(Sha, Content.Length - 1), Package(Sha, Content.Length + 1) })
        {
            await Assert.ThrowsAsync<CloudSaveException>(() => Service(Content).DownloadAsync(bad, file));
            Assert.Empty(Directory.GetFiles(_dir));
        }
    }

    [Fact]
    public async Task CancellingLeavesNothingBehind()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(Content).DownloadAsync(Package(Sha), Path.Combine(_dir, "nuevo"), null, cancel.Token));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void OnlyItsOwnAppImageIsReplaced()
    {
        var image = Path.Combine(_dir, "App.AppImage");
        File.WriteAllText(image, "x");
        var mount = Path.Combine(_dir, "mount");
        Assert.Equal(image, UpdateInstaller.FindAppImage(image, mount, Path.Combine(mount, "usr", "lib")));
        // Variables heredadas de otro programa: CloudSave no está dentro de su montaje
        Assert.Null(UpdateInstaller.FindAppImage(image, mount, Path.Combine(_dir, "otro")));
        Assert.Null(UpdateInstaller.FindAppImage(image, mount, Path.Combine(_dir, "mount2", "usr")));
        Assert.Null(UpdateInstaller.FindAppImage(null, null, _dir));
    }

    [Fact]
    public void ReplacingKeepsTheNameAndMakesItExecutable()
    {
        var image = Path.Combine(_dir, "App.AppImage");
        var next = Path.Combine(_dir, "nuevo");
        File.WriteAllText(image, "vieja");
        File.WriteAllText(next, "nueva");
        UpdateInstaller.ReplaceAppImage(next, image);
        Assert.Equal("nueva", File.ReadAllText(image));
        Assert.False(File.Exists(next));
        if (!OperatingSystem.IsWindows())
            Assert.True(File.GetUnixFileMode(image).HasFlag(UnixFileMode.UserExecute));
    }
}
