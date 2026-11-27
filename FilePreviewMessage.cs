namespace Midna;

internal sealed record FilePreviewMessage(long Id, string Command, int Left = 0, int Top = 0, int Width = 0, int Height = 0,
    string Title = "", string Details = "", string Hint = "", string Kind = "", string? Text = null, byte[]? Image = null,
    string? Video = null, long AnchorWindow = 0, int Radius = 0, int Opacity = 100, LauncherEntry[]? Entries = null, long SourceWindow = 0,
    string[]? Paths = null)
{
    internal const int HeaderHeight = 44;
}

internal sealed record LauncherEntry(string Name, string Detail, string Target, string Kind, string Format = "");
