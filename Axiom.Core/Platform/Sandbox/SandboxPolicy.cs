using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Malx_AI;
using Malx_AI.Agent;

namespace Axiom.Core.Platform.Sandbox;

/// <summary>What a command in a folder scope may touch. Everything not listed here or by the system rules is refused.</summary>
/// <param name="Write">The project (first), the run's temporary folder and the sandbox's own cache.</param>
/// <param name="Read">Tool folders in the home folder, and what the user attached.</param>
internal sealed record SandboxPolicy(IReadOnlyList<string> Write, IReadOnlyList<string> Read, string Home, string Data)
{
    /// <summary>What the user opened for this one command with their yes.</summary>
    public IReadOnlyList<string> Extra { get; init; } = [];

    /// <summary>The user said yes to a command whose target cannot be told: it reaches what they reach, except <see cref="Closed"/>.</summary>
    public bool Open { get; init; }

    /// <summary>Keys, saved sign-ins and browser data that exist here. No yes opens them.</summary>
    public IReadOnlyList<string> Closed { get; init; } = [];

    // These take the folder itself away, or put one there.
    private static readonly Regex Replaces = new(@"\b(?:rm|mv|rmdir|unlink|install|rsync|rename|trash|shutil)\b", RegexOptions.Compiled);

    /// <summary>The policy for a command that leaves the project and that the user said yes to: the places it named, no others.</summary>
    public SandboxPolicy With(OutsideCommand approved)
    {
        var extra = new List<string>();
        bool open = false;
        foreach (ScopeFinding finding in approved.Findings)
        {
            if (finding.Reach == ScopeReach.Closed)
                throw new InvalidOperationException("The command did not run: it leads to a place no command may go.");
            string? place = finding.Reach == ScopeReach.Outside && finding.Path?.StartsWith('/') == true ? AgentScope.RealPath(finding.Path) : null;
            // Many programs write a new file beside the old one, so for a file its folder is opened.
            if (place != null && (!Directory.Exists(place) || Replaces.IsMatch(approved.Command)))
                place = Path.GetDirectoryName(place);
            while (place != null && !Directory.Exists(place))
                place = Path.GetDirectoryName(place);
            if (place is null or "/")
                open = true;
            else if (!extra.Contains(place))
                extra.Add(place);
        }
        List<string> closed = [.. ClosedPlaces.PosixHome.Select(p => Path.Combine(Home, p)).Where(Path.Exists).SelectMany(p => new[] { p, AgentScope.RealPath(p) }).Distinct()];
        return this with
        {
            Extra = open ? [] : extra,
            Open = open,
            Closed = closed,
            // Listed for reading, they would stay read-only inside a folder that is open now.
            Read = [.. Read.Where(r => !extra.Any(e => AgentScope.Within(e, r)) || closed.Append(Data).Any(c => AgentScope.Within(c, r)))]
        };
    }

    // Read only, never written: each holds programs, packages or settings that later run outside the sandbox.
    // Left out on purpose: saved sign-ins (.git-credentials, .config/git/credentials, .config/gh, .netrc, .npmrc,
    // .docker/config.json, .cargo/credentials, NuGet.Config, settings.xml, gradle.properties, .dotnet/corefx
    // certificates) and ~/.cache and ~/Library/Caches (browser data).
    private static readonly string[] ToolFolders =
    [
        ".gitconfig", ".config/git/config", ".config/git/ignore", ".config/git/attributes", ".nuget/packages", ".npm/_cacache", ".cargo/bin", ".cargo/registry", ".cargo/git", ".rustup",
        ".dotnet/dotnet", ".dotnet/host", ".dotnet/shared", ".dotnet/sdk", ".dotnet/sdk-manifests", ".dotnet/packs",
        ".dotnet/templates", ".dotnet/metadata", ".dotnet/tools", "go/bin", "go/pkg/mod", ".gradle/caches", ".gradle/wrapper",
        ".m2/repository", ".local/bin", ".local/lib", ".nvm/versions", ".pyenv/shims", ".pyenv/versions", ".volta", ".bun/bin", ".deno/bin",
    ];

    private static readonly string[] Secrets = [".ssh", ".gnupg", ".aws"];

    public static SandboxPolicy Create(AgentScope scope, string home, string data, string temp)
    {
        if (string.IsNullOrWhiteSpace(scope.RootPath) || !Directory.Exists(scope.RootPath))
            throw new InvalidOperationException("The command did not run: the project folder does not exist.");
        string literal = Path.GetFullPath(scope.RootPath).TrimEnd('/');
        string root = AgentScope.RealPath(scope.RootPath);
        home = AgentScope.RealPath(home);
        data = AgentScope.RealPath(data);
        RefuseBroadRoot(root, home, data);

        // Package and build caches of our own, one set per project: nothing a command writes there is used outside.
        string cache = Path.Combine(home, OperatingSystem.IsMacOS() ? "Library/Caches" : ".cache", "axiom-sandbox",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16]);
        Directory.CreateDirectory(cache);

        List<string> write = [root, AgentScope.RealPath(temp), AgentScope.RealPath(cache)];
        if (scope.Temp is { } own)
            write.Add(AgentScope.RealPath(own));
        if (literal.Length > 0 && literal != root)
            write.Add(literal);

        var read = new List<string>();
        foreach (string folder in ToolFolders)
            Add(Path.Combine(home, folder), Secrets.Select(s => Path.Combine(home, s)).Append(data));
        // The user chose these, so they may lie anywhere, but never open the whole home or data folder.
        foreach (string given in scope.ReadableAttachments.Concat(scope.ReadableInternal))
            if (!string.IsNullOrWhiteSpace(given) && !AgentScope.Within(literal, Path.GetFullPath(given)))
                Add(Path.GetFullPath(given), []);
        return new(write, read, home, data);

        void Add(string path, IEnumerable<string> closed)
        {
            if (!Path.Exists(path))
                return;
            string real = AgentScope.RealPath(path);
            if (AgentScope.Within(real, home) || AgentScope.Within(real, data)
                || closed.Any(c => AgentScope.Within(c, real) || AgentScope.Within(real, c)))
                return;
            read.Add(path);
            if (real != path)
                read.Add(real);
        }
    }

    private static void RefuseBroadRoot(string root, string home, string data)
    {
        bool tooBroad = AgentScope.Within(root, home) || AgentScope.Within(root, data) || AgentScope.Within(data, root);
        if (!tooBroad && AgentScope.Within(home, root))
        {
            // Hidden folders in the home folder hold keys, browser profiles and things that start by themselves.
            string first = root[(home.Length + 1)..].Split('/')[0];
            tooBroad = first.StartsWith('.') || OperatingSystem.IsMacOS() && first.Equals("Library", StringComparison.OrdinalIgnoreCase);
        }
        if (tooBroad)
            throw new InvalidOperationException($"The command did not run: '{root}' is too broad or too private to be a project folder "
                + "(the home folder, a hidden folder in it, or Yardcat's own data). Choose a narrower folder.");
    }
}
