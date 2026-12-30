using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Malx_AI.Remote;

/// <summary>The files of the phone page. They are part of the program; nothing else can be asked for.</summary>
internal static class RemotePage
{
    private static readonly Dictionary<string, (string Name, string Type)> Files = new(StringComparer.Ordinal)
    {
        ["/"] = ("index.html", "text/html; charset=utf-8"),
        ["/page.css"] = ("page.css", "text/css; charset=utf-8"),
        ["/page.js"] = ("page.js", "text/javascript; charset=utf-8"),
        ["/talk.js"] = ("talk.js", "text/javascript; charset=utf-8"),
        ["/text.js"] = ("text.js", "text/javascript; charset=utf-8"),
        ["/icon.svg"] = ("icon.svg", "image/svg+xml"),
        ["/geist.woff2"] = ("geist.woff2", "font/woff2"),
        ["/geist-bold.woff2"] = ("geist-bold.woff2", "font/woff2"),
        ["/lib/aes.js"] = ("lib.aes.js", "text/javascript; charset=utf-8"),
        ["/lib/_polyval.js"] = ("lib._polyval.js", "text/javascript; charset=utf-8"),
        ["/lib/utils.js"] = ("lib.utils.js", "text/javascript; charset=utf-8"),
    };

    internal static IEnumerable<string> Paths => Files.Keys;

    public static RemoteAnswer? File(string path)
    {
        if (!Files.TryGetValue(path, out var file))
            return null;
        using Stream stream = typeof(RemotePage).Assembly.GetManifestResourceStream("RemotePage." + file.Name)
            ?? throw new InvalidOperationException("The phone page is missing from this build: " + file.Name);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return new RemoteAnswer(200, file.Type, copy.ToArray());
    }
}
