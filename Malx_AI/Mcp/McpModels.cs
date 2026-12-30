using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Malx_AI.Mcp
{
    public enum McpConnectorKind
    {
        Gmail,
        GoogleDrive,
        GitHub,
        Todoist
    }

    public sealed class McpConnectorInfo
    {
        public required string Id { get; init; }
        /// <summary>@mention handle without '@' (e.g. Gmail, GoogleDrive).</summary>
        public required string Handle { get; init; }
        public required string DisplayName { get; init; }
        public required string Description { get; init; }
        public required McpConnectorKind Kind { get; init; }
        public required string LogoGlyph { get; init; }
        public bool IsConnected { get; set; }
        public string? AccountLabel { get; set; }
        public DateTime? ConnectedAtUtc { get; set; }
    }

    public sealed class McpToolDefinition
    {
        public required string Name { get; init; }
        public required string Description { get; init; }
        public required string ConnectorId { get; init; }
        public required JsonObject ParametersSchema { get; init; }
    }

    public sealed class McpTokenBundle
    {
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime ExpiresAtUtc { get; set; }
        public string AccountEmail { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
    }

    public sealed class McpConnectorStateFile
    {
        public string GoogleOAuthClientId { get; set; } = string.Empty;
        public Dictionary<string, McpTokenBundle> Tokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Only in the store of the user's own servers, by server.</summary>
        public Dictionary<string, OwnServerSecrets> OwnServers { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>What the key store holds for one of the user's own servers.</summary>
    public sealed class OwnServerSecrets
    {
        /// <summary>The program or address these belong to, as saved on the settings page.</summary>
        public string Target { get; set; } = string.Empty;
        public Dictionary<string, string> Values { get; set; } = new(StringComparer.Ordinal);
        /// <summary>The tools the user allowed, by the server's name for them: the definition they allowed.</summary>
        public Dictionary<string, string> Approved { get; set; } = new(StringComparer.Ordinal);
        /// <summary>The browser sign-in, when there is one.</summary>
        public OwnSignIn? SignIn { get; set; }
        /// <summary>The issuer a typed client ID was first used with.</summary>
        public string ClientIdIssuer { get; set; } = string.Empty;
    }

    /// <summary>One server's OAuth tokens and what a refresh needs. Only ever in the key store.</summary>
    public sealed class OwnSignIn
    {
        public string Issuer { get; set; } = string.Empty;
        public string Resource { get; set; } = string.Empty;
        public string TokenEndpoint { get; set; } = string.Empty;
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public bool BasicAuth { get; set; }
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime ExpiresAtUtc { get; set; }
        public string Scope { get; set; } = string.Empty;
        /// <summary>The host of the sign-in page that was used.</summary>
        public string Host { get; set; } = string.Empty;

        public OwnSignIn Copy() => (OwnSignIn)MemberwiseClone();
    }

    public sealed class McpToolExecutionResult
    {
        public string Name { get; init; } = string.Empty;
        public string Result { get; init; } = string.Empty;
        public bool Success { get; init; }
    }

    public readonly record struct McpMentionSpan(int Start, int Length, string Handle, bool IsComplete);
}
