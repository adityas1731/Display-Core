using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace DisplayCore.Remote;

// Only immutable build assets are cached. No request, device, pairing or profile data enters this cache.
internal static class RemoteWebAssets
{
    internal sealed record Asset(byte[] Bytes, string ContentType);
    private static readonly string Css = Text("app.css"), Startup = Text("startup.js");
    internal static string ContentSecurityPolicy { get; } =
        $"default-src 'self'; script-src 'self' '{Hash(Startup)}'; style-src 'self' '{Hash(Css)}'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    private static readonly IReadOnlyDictionary<string, Asset> Assets = Create();

    internal static Asset Get(string path) => Assets[path is "/" or "/pair" ? "index.html" : path[1..]];
    private static string Text(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DisplayCore.Remote.Web." + name)
            ?? throw new InvalidOperationException("Missing Remote Control build asset.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        // HTML parsers normalize line endings before CSP hashes are checked.
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }
    private static string Hash(string value) => "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static IReadOnlyDictionary<string, Asset> Create()
    {
        var html = Text("index.html").Replace("<link rel=\"stylesheet\" href=\"/app.css\">", "<style>" + Css + "</style>", StringComparison.Ordinal)
            .Replace("<script src=\"/startup.js\"></script>", "<script>" + Startup + "</script>", StringComparison.Ordinal);
        return new Dictionary<string, Asset>(StringComparer.Ordinal)
        {
            ["index.html"] = new(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8"),
            ["app.css"] = new(Encoding.UTF8.GetBytes(Css), "text/css; charset=utf-8"),
            ["app.js"] = new(Encoding.UTF8.GetBytes(Text("app.js")), "text/javascript; charset=utf-8"),
            ["touch-echo.js"] = new(Encoding.UTF8.GetBytes(Text("touch-echo.js")), "text/javascript; charset=utf-8")
        };
    }
}
