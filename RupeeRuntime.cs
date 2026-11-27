using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal enum RupeeSetup { None, Runtime, Model }

internal sealed class RupeeException(string message, RupeeSetup setup = RupeeSetup.None) : Exception(message)
{
    internal RupeeSetup Setup { get; } = setup;
}

internal sealed partial class RupeeRuntime
{
    private readonly string rootDirectory;
    internal RupeeRuntime(string directory) => rootDirectory = directory;
    internal bool IsPortable => File.Exists(Path.Combine(rootDirectory, "Rupee", "Ollama", "ollama.exe"));

    internal bool HasPortableModel(string id)
    {
        if (RupeeModel.Find(id) is { IsGguf: true } gguf) return File.Exists(GgufPath(gguf));
        var parts = RupeeModel.Resolve(id).Id.Split(':', 2);
        return File.Exists(Path.Combine(rootDirectory, "Rupee", "Models", "manifests", "registry.ollama.ai", "library", parts[0], parts[1]));
    }

    internal async Task<bool> HasModel(string id, CancellationToken token)
    {
        if (RupeeModel.Find(id) is { IsGguf: true } gguf) return File.Exists(GgufPath(gguf));
        if (IsPortable) return HasPortableModel(id);
        using var runtime = await Open(token);
        try
        {
            using var result = await runtime.Client.GetAsync("api/tags", token);
            await CheckResponse(result, id, token);
            using var json = JsonDocument.Parse(await result.Content.ReadAsStreamAsync(token));
            if (!json.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return false;
            foreach (var entry in models.EnumerateArray())
                if (ReadString(entry, "name") == id || ReadString(entry, "model") == id) return true;
            return false;
        }
        catch (HttpRequestException error) { token.ThrowIfCancellationRequested(); throw ConnectionError(error); }
        catch (JsonException) { throw new RupeeException("Ollama returned an unreadable model list."); }
    }

    private FileStream? AcquireDownload()
    {
        if (!IsPortable) return null;
        try
        {
            return new FileStream(Path.Combine(rootDirectory, "Rupee", "model-download.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new RupeeException("Another Rupee model download is already in progress.", RupeeSetup.Model);
        }
    }

    internal async Task DownloadModel(string model, Action<string> update, CancellationToken token)
    {
        if (RupeeModel.Find(model) is { IsGguf: true } gguf)
        {
            await InstallGguf(gguf, update, token);
            return;
        }
        using var download = AcquireDownload();
        using var runtime = await Open(token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/pull") { Content = JsonContent.Create(new { model, stream = true }) };
            using var response = await runtime.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            await CheckResponse(response, model, token);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token));
            string? stage = null;
            while (await reader.ReadLineAsync(token) is { } line)
            {
                using var frame = JsonDocument.Parse(line);
                var root = frame.RootElement;
                if (root.TryGetProperty("error", out _)) break;
                if (ReadString(root, "status") == "success") return;
                string next = "Downloading the local model…";
                if (root.TryGetProperty("total", out var total) && total.TryGetInt64(out long size) && size >= 100_000_000 &&
                    root.TryGetProperty("completed", out var done) && done.TryGetInt64(out long bytes))
                    next = $"Downloading the local model · {bytes * 100 / size}%";
                if (stage == next) continue;
                stage = next;
                update(next);
            }
            throw new RupeeException("Ollama couldn’t finish the model download. Check the connection and try again.", RupeeSetup.Model);
        }
        catch (HttpRequestException error)
        {
            token.ThrowIfCancellationRequested();
            throw ConnectionError(error);
        }
        catch (JsonException) { throw new RupeeException("Ollama returned an unreadable download status.", RupeeSetup.Model); }
    }

    internal async Task RemoveModel(string id, CancellationToken token)
    {
        if (RupeeModel.Find(id) is { IsGguf: true } gguf)
        {
            File.Delete(GgufPath(gguf));
            return;
        }
        using var download = AcquireDownload();
        using var runtime = await Open(token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, "api/delete") { Content = JsonContent.Create(new { model = id }) };
            using var response = await runtime.Client.SendAsync(request, token);
            await CheckResponse(response, id, token);
        }
        catch (HttpRequestException error) { token.ThrowIfCancellationRequested(); throw ConnectionError(error); }
    }

    internal static RupeeException ConnectionError(HttpRequestException error)
    {
        Trace.WriteLine(error);
        return new("Rupee needs Ollama running on this PC. Install or start Ollama, then retry.", RupeeSetup.Runtime);
    }

    internal async Task<LocalRuntime> Open(CancellationToken token, RupeeModel? model = null)
    {
        string runtimeFolder = Path.Combine(rootDirectory, "Rupee");
        bool gguf = model?.IsGguf == true;
        string executable = gguf ? LlamaExecutable(runtimeFolder) : Path.Combine(runtimeFolder, "Ollama", "ollama.exe");
        if (gguf && !File.Exists(GgufPath(model!))) throw new RupeeException("Download this GGUF in Rupee settings before using it.", RupeeSetup.Model);
        if (!File.Exists(executable))
        {
            if (gguf) throw new RupeeException("Finish installing this Hugging Face model in Rupee settings to set up llama.cpp.", RupeeSetup.Model);
            return new(11434, null, token);
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable),
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (gguf)
        {
            foreach (var arg in new[] { "-m", GgufPath(model!), "--host", "127.0.0.1", "--port", port.ToString(),
                "--alias", "local", "--jinja", "-c", "6144", "-np", "1", "-ngl", "auto" }) start.ArgumentList.Add(arg);
        }
        else start.ArgumentList.Add("serve");
        start.Environment["OLLAMA_HOST"] = "127.0.0.1:" + port;
        start.Environment["OLLAMA_MODELS"] = Path.Combine(runtimeFolder, "Models");
        start.Environment["OLLAMA_NO_CLOUD"] = "true";
        start.Environment["OLLAMA_NUM_PARALLEL"] = "1";
        start.Environment["OLLAMA_MAX_LOADED_MODELS"] = "1";
        Process? server;
        try { server = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception error)
        {
            Trace.WriteLine(error);
            throw new RupeeException("Midna couldn’t start the portable model runtime.");
        }
        if (server is null) throw new RupeeException("Midna couldn’t start the portable model runtime.");
        var runtime = new LocalRuntime(port, server, token);
        string? problem = null;
        if (gguf) server.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data is { } line && (line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("failed", StringComparison.OrdinalIgnoreCase)))
                problem = line.Length > 220 ? line[..220] : line;
        };
        try
        {
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromSeconds(gguf ? 120 : 15));
            while (!server.HasExited)
            {
                try
                {
                    using var ready = await runtime.Client.GetAsync(gguf ? "health" : "api/version", startup.Token);
                    if (ready.IsSuccessStatusCode && !server.HasExited) return runtime;
                }
                catch (HttpRequestException) { }
                await Task.Delay(250, startup.Token);
            }
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch
        {
            runtime.Dispose();
            throw;
        }
        runtime.Dispose();
        throw new RupeeException(gguf ? "llama.cpp couldn’t load this GGUF." + (problem is null ? "" : "\n" + problem)
            : "The portable Ollama runtime didn’t start.");
    }

    internal sealed class LocalRuntime : IDisposable
    {
        private readonly Process? server;
        private readonly CancellationTokenRegistration cancellation;
        internal bool IsOwned => server is not null;
        internal HttpClient Client { get; }

        internal LocalRuntime(int port, Process? server, CancellationToken token)
        {
            this.server = server;
            Client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                BaseAddress = new($"http://127.0.0.1:{port}/"),
                Timeout = Timeout.InfiniteTimeSpan
            };
            if (server is not null) cancellation = token.Register(Stop);
        }

        private void Stop()
        {
            try { if (server is { HasExited: false }) server.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            { Trace.WriteLine(error); }
        }

        public void Dispose()
        {
            cancellation.Dispose();
            Stop();
            server?.Dispose();
            Client.Dispose();
        }
    }

    internal static async Task CheckResponse(HttpResponseMessage response, string model, CancellationToken token)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            string details = await response.Content.ReadAsStringAsync(token);
            if (details.Contains(model, StringComparison.OrdinalIgnoreCase))
                throw new RupeeException("Download the local model to start running errands.", RupeeSetup.Model);
        }
        throw new RupeeException($"Ollama couldn’t complete the request (HTTP {(int)response.StatusCode}).");
    }

    internal static string ReadString(JsonElement node, string? property) =>
        property is not null && node.ValueKind == JsonValueKind.Object && node.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

}
