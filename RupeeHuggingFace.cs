using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Midna;

internal sealed partial class RupeeRuntime
{
    private const string LlamaUrl = "https://github.com/ggml-org/llama.cpp/releases/download/b12800/llama-b12800-bin-win-vulkan-x64.zip";
    private const string LlamaHash = "8B1AA9A8D4C025850608A066167CBAB9651D5C38A6DB08133A47EF2A000EDA90";
    private static readonly HttpClient Downloads = new() { Timeout = Timeout.InfiniteTimeSpan };

    private string HuggingFaceFolder => Path.Combine(rootDirectory, "Rupee", "HuggingFace");
    private string GgufPath(RupeeModel model) => Path.Combine(HuggingFaceFolder, model.Id[3..].Replace('/', Path.DirectorySeparatorChar));
    private static string LlamaExecutable(string rupeeDirectory) => Path.Combine(rupeeDirectory, "Llama", "llama-server.exe");
    internal bool HasLlama => File.Exists(LlamaExecutable(Path.Combine(rootDirectory, "Rupee")));

    internal static async Task<RupeeModel[]> BrowseHuggingFace(string repository, CancellationToken token)
    {
        using var response = await Downloads.GetAsync("https://huggingface.co/api/models/" + repository + "?blobs=true", token);
        response.EnsureSuccessStatusCode();
        using var catalog = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        if (!catalog.RootElement.TryGetProperty("siblings", out var files) || files.ValueKind != JsonValueKind.Array) return [];
        var models = new List<RupeeModel>();
        foreach (var file in files.EnumerateArray())
        {
            if (RupeeModel.Find("hf:" + repository + "/" + ReadString(file, "rfilename")) is not { } model) continue;
            if (file.TryGetProperty("size", out var size) && size.TryGetInt64(out long bytes) && bytes > 0)
                model = model with { Description = $"Hugging Face · {bytes / 1e9:0.0} GB" };
            models.Add(model);
        }
        return models.Take(60).ToArray();
    }

    internal IEnumerable<RupeeModel> InstalledGgufs()
    {
        return Directory.Exists(HuggingFaceFolder) ? Directory.EnumerateFiles(HuggingFaceFolder, "*.gguf", new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 7, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Select(path => RupeeModel.Find("hf:" + Path.GetRelativePath(HuggingFaceFolder, path).Replace('\\', '/')))
            .OfType<RupeeModel>() : [];
    }

    private async Task InstallGguf(RupeeModel model, Action<string> update, CancellationToken token)
    {
        string rupeeDirectory = Path.Combine(rootDirectory, "Rupee");
        Directory.CreateDirectory(rupeeDirectory);
        using var operation = new FileStream(Path.Combine(rupeeDirectory, "hf-install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (!HasLlama)
        {
            update("Downloading llama.cpp…");
            string archive = Path.Combine(rupeeDirectory, "llama-runtime.zip");
            try
            {
                await DownloadFile(new Uri(LlamaUrl), archive, LlamaHash, null, token);
                await Task.Run(() => ZipFile.ExtractToDirectory(archive, Path.Combine(rupeeDirectory, "Llama"), overwriteFiles: true), token);
            }
            finally { if (File.Exists(archive)) File.Delete(archive); }
        }
        if (!HasLlama) throw new RupeeException("The llama.cpp package could not be installed.");
        string file = GgufPath(model);
        if (File.Exists(file)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string[] parts = model.Id[3..].Split('/');
        var url = new Uri($"https://huggingface.co/{parts[0]}/{parts[1]}/resolve/main/" +
            string.Join("/", parts.Skip(2).Select(Uri.EscapeDataString)));
        string? sha = null;
        using (var redirects = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
        using (var head = new HttpRequestMessage(HttpMethod.Head, url))
        using (var response = await redirects.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token))
        {
            if (response.Headers.TryGetValues("X-Linked-Etag", out var etags))
                sha = etags.FirstOrDefault()?.Trim('"');
        }
        update("Downloading the GGUF…");
        await DownloadFile(url, file, sha is { Length: 64 } ? sha : null,
            value => update($"Downloading the GGUF · {value}%"), token, gguf: true);
    }

    internal static async Task DownloadFile(Uri url, string destination, string? expectedHash, Action<int>? progress,
        CancellationToken token, bool gguf = false)
    {
        string temporary = destination + ".download";
        try
        {
            using var response = await Downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            long? length = response.Content.Headers.ContentLength;
            using (var stream = await response.Content.ReadAsStreamAsync(token))
            using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                var buffer = new byte[1024 * 1024];
                long count = 0;
                int last = -1;
                if (gguf)
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), token);
                    if (buffer[0] != 'G' || buffer[1] != 'G' || buffer[2] != 'U' || buffer[3] != 'F')
                        throw new RupeeException("The Hugging Face download was not a GGUF model.");
                    await output.WriteAsync(buffer.AsMemory(0, 4), token);
                    count = 4;
                }
                while (await stream.ReadAsync(buffer, token) is > 0 and var read)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    count += read;
                    if (progress is null || length is not > 0) continue;
                    int percent = (int)(100 * count / length.Value);
                    if (percent == last) continue;
                    last = percent;
                    progress(percent);
                }
                if (length.HasValue && length.Value != count) throw new IOException("Incomplete model download.");
            }
            if (expectedHash is not null)
            {
                using var file = File.OpenRead(temporary);
                var hash = await SHA256.HashDataAsync(file, token);
                if (!Convert.ToHexString(hash).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new RupeeException("The download did not match its published checksum.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
