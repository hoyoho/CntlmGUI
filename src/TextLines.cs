namespace CntlmGUI;

internal static class TextLines
{
    public static string[] Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        return text
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
    }

    public static string Join(IEnumerable<string> lines) => string.Join("\r\n", lines);

    public static string JoinComma(string? text) => string.Join(", ", Split(text));

    public static bool TryParseProxy(string? line, out string host, out int port)
    {
        host = "";
        port = 0;
        if (string.IsNullOrWhiteSpace(line)) return false;

        var text = line.Trim();
        var at = text.LastIndexOf('@');
        if (at >= 0) text = text[(at + 1)..];

        var idx = text.LastIndexOf(':');
        if (idx <= 0 || idx == text.Length - 1) return false;

        var rawHost = text[..idx].Trim().Trim('[', ']');
        if (rawHost.Length == 0) return false;

        if (!int.TryParse(text[(idx + 1)..].Trim(), out var parsed) || parsed is < 1 or > 65535)
            return false;

        host = rawHost;
        port = parsed;
        return true;
    }

    public static bool IsValidProxy(string? line) => TryParseProxy(line, out _, out _);
}
