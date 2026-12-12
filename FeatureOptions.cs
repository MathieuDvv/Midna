using System;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;

namespace Midna;

internal static class GamingModeOptions
{
    internal const string DefaultCloseApps = "Slack, Spotify, Teams, ms-teams";

    internal static bool IsDiscord(string name)
    {
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.ToLowerInvariant() is "discord" or "discordcanary" or "discordptb" or "discorddevelopment";
    }

    internal static string WithoutDiscord(string value) => string.Join(", ", value
        .Split([',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(name => !IsDiscord(name)));
}

internal static class GamingBoostOptions
{
    /// <summary>Sync clients are safe to slow down while a game runs; people add chat or browsers themselves.</summary>
    internal const string DefaultLowerApps = "OneDrive, Dropbox, GoogleDriveFS";
}

internal sealed record OverlayShortcutChoice(string Name, uint Modifiers, uint Key)
{
    internal const string Default = "Ctrl+Alt+F";
    internal static readonly OverlayShortcutChoice[] Choices =
    [
        new(Default, 0x0003, 0x46), new("Win+Alt+F", 0x0009, 0x46), new("Alt+F12", 0x0001, 0x7B),
        new("Ctrl+Shift+F12", 0x0006, 0x7B), new("None", 0, 0)
    ];
    internal static OverlayShortcutChoice Resolve(string? name) => Choices.FirstOrDefault(choice =>
        choice.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];

    /// <summary>Overlay corners, in the order PerformanceOverlayCorner stores them.</summary>
    internal static readonly string[] Corners = ["Top left", "Top right", "Bottom left", "Bottom right"];
}

internal sealed record SearchShortcutChoice(string Name, uint Modifiers)
{
    internal const string Default = "Win+Space";
    internal static readonly SearchShortcutChoice[] Choices =
    [
        new(Default, 0), new("Ctrl+Space", 0x0002), new("Ctrl+Alt+Space", 0x0003),
        new("Ctrl+Shift+Space", 0x0006), new("Alt+Shift+Space", 0x0005), new("None", 0)
    ];
    internal static SearchShortcutChoice Resolve(string? name) => Choices.FirstOrDefault(choice =>
        choice.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];
}

internal sealed record RupeeModel(string Id, string Name, string Description)
{
    internal const string Default = "qwen3.5:4b";
    internal static readonly RupeeModel[] Choices =
    [
        new(Default, "Qwen3.5 4B", "Balanced · about 3.3 GB"),
        new("qwen3.5:2b", "Qwen3.5 2B", "Lighter inference · about 2.7 GB"),
        new("qwen2.5:3b", "Qwen2.5 3B", "Smallest download · about 1.9 GB"),
        new("qwen3.5:9b", "Qwen3.5 9B", "More capable · about 6.6 GB")
    ];
    internal const string BonsaiFile = "prism-ml/Ternary-Bonsai-2.5-27B-GGUF/Ternary-Bonsai-2.5-27B-Q2_0.gguf";
    internal const string InklingFile = "ggml-org/Inkling-2-Mini-GGUF/Inkling-2-Mini-IQ4_NL.gguf";
    internal static readonly RupeeModel[] HuggingFaceChoices =
    [
        new("hf:" + BonsaiFile, "Ternary Bonsai 2.5 27B", "Hugging Face · Q2_0 · 7.7 GB"),
        new("hf:" + InklingFile, "Inkling 2 Mini", "Hugging Face · IQ4_NL · 17.6 GB")
    ];
    internal bool IsGguf => Id.StartsWith("hf:", StringComparison.OrdinalIgnoreCase);
    internal static RupeeModel Resolve(string? id) => Find(id) ?? Choices[0];
    internal static RupeeModel? Find(string? id)
    {
        if (id is null) return null;
        var known = Choices.Concat(HuggingFaceChoices).FirstOrDefault(choice => choice.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return known ?? (id.StartsWith("hf:", StringComparison.OrdinalIgnoreCase) && IsGgufPath(id[3..])
            ? new(id, Path.GetFileNameWithoutExtension(id[3..]), "Hugging Face · GGUF") : null);
    }

    internal static RupeeModel? FromHuggingFace(string input)
    {
        if (HuggingFaceParts(input) is not { } pieces) return null;
        if (pieces.Length < 5 || pieces[2] is not ("blob" or "resolve") || pieces[3] != "main") return null;
        return Find("hf:" + string.Join("/", pieces.Take(2).Concat(pieces.Skip(4))));
    }

    internal static string? HuggingFaceRepository(string input) =>
        HuggingFaceParts(input) is [var owner, var repository] && SafePart(owner) && SafePart(repository)
        ? owner + "/" + repository : null;

    private static string[]? HuggingFaceParts(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            !url.IdnHost.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) || !url.IsDefaultPort || url.UserInfo.Length != 0) return null;
        var pieces = url.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        return pieces.Any(part => part.Contains('/') || part.Contains('\\')) ? null : pieces;
    }

    private static bool IsGgufPath(string path)
    {
        var components = path.Split('/');
        return components.Length >= 3 && components.Length <= 8 && path.Length <= 240 &&
            path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !components[^1].StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(components[^1], @"-\d{5}-of-\d{5}\.gguf$", RegexOptions.IgnoreCase) &&
            components.All(SafePart);
    }

    private static bool SafePart(string part) => Regex.IsMatch(part, @"^[A-Za-z0-9_][A-Za-z0-9._-]*$") && !part.EndsWith('.');
}
