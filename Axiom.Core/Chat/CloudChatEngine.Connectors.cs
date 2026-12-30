using System.Text.Json;
using Malx_AI;
using Malx_AI.Mcp;

namespace Axiom.Core.Chat;

/// <summary>Connector tools in a cloud turn, with the rules of the Windows app's tool loop.</summary>
public sealed partial class CloudChatEngine
{
    internal McpConnectorService? Connectors { get; set; }

    /// <summary>The MCP servers the user added.</summary>
    internal OwnMcpServers? OwnServers { get; set; }

    /// <summary>Asks before a connector changes something. Without a yes, the change does not happen.</summary>
    public Func<string, Task<bool>>? ConfirmWrite { get; set; }

    private void AddConnectorTools(Turn turn)
    {
        // Sorted, so the same connectors always give the same request (prompt cache).
        List<McpToolDefinition> tools = (Connectors?.GetActiveTools(mentionedHandles: null) ?? [])
            .OrderBy(tool => tool.ConnectorId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(tool => tool.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        List<ConnectorToolCatalog.Tool> catalog = tools
            .Select(tool => new ConnectorToolCatalog.Tool(tool.Name, tool.Description, tool.ParametersSchema.ToJsonString(),
                Connectors!.TryResolveTool(tool.Name, out McpConnectorInfo? info) && info != null ? info.DisplayName : tool.ConnectorId))
            .ToList();
        List<OpenRouterToolDefinition> direct = tools.Select(tool => new OpenRouterToolDefinition(tool.Name, tool.Description, tool.ParametersSchema)).ToList();
        foreach (OpenRouterToolDefinition own in OwnServers?.Definitions ?? [])
        {
            catalog.Add(new ConnectorToolCatalog.Tool(own.Name, own.Description, own.ParametersSchema.ToJsonString(), OwnServers!.Find(own.Name)?.ServerName ?? own.Name));
            direct.Add(own);
        }
        if (catalog.Count == 0)
            return;
        if (ConnectorToolCatalog.ShouldDefer(catalog, service.GetApproximateContextWindowTokens(ModelId)))
        {
            turn.DeferredConnectorTools = catalog;
            turn.Tools.Add(McpConnectorTexts.SearchToolDefinition);
            turn.Tools.Add(McpConnectorTexts.CallToolDefinition);
        }
        else
        {
            turn.Tools.AddRange(direct);
        }
    }

    private bool IsReadOnlyConnectorTool(string name) =>
        Connectors?.TryResolveTool(name, out _) == true && !NormalChatToolHarness.IsMutatingConnectorTool(name);

    private string? BuildConnectorInstruction(string userMessage)
    {
        string? connected = Connectors?.BuildSystemInstruction(
            McpMentionHelper.GetCompleteMentionHandles(userMessage, Connectors.GetKnownHandles()), cloudModeActive: true);
        string text = string.Join("\n\n", new[] { connected, OwnServers?.Instruction }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return text.Length == 0 ? null : text;
    }

    /// <summary>connector_tool_search and connector_call. A call becomes an ordinary tool call, with the same checks.</summary>
    private async Task<string?> ExecuteDeferredToolAsync(Turn turn, string name, JsonElement root, OpenRouterToolCall call,
        IReadOnlyList<OpenRouterMessage> conversation, CancellationToken token)
    {
        if (turn.DeferredConnectorTools is not { } catalog)
            return null;
        if (string.Equals(name, ConnectorToolCatalog.SearchToolName, StringComparison.OrdinalIgnoreCase))
        {
            return NormalChatToolHarness.TryReadStringArgument(root, "query", out string query)
                ? ConnectorToolCatalog.FormatSearchResult(ConnectorToolCatalog.Search(catalog, query), query)
                : NormalChatToolHarness.MissingArgumentError(name, "query");
        }
        if (!string.Equals(name, ConnectorToolCatalog.CallToolName, StringComparison.OrdinalIgnoreCase))
            return null;

        if (!NormalChatToolHarness.TryReadStringArgument(root, "name", out string target))
            return NormalChatToolHarness.MissingArgumentError(name, "name");
        target = target.Trim();
        if (!catalog.Any(tool => string.Equals(tool.Name, target, StringComparison.OrdinalIgnoreCase)))
            return $"ERROR: there is no tool named '{target}' among the connector tools. Call {ConnectorToolCatalog.SearchToolName} first and use a name it returns.";

        string arguments = !root.TryGetProperty("arguments", out JsonElement args) ? "{}"
            : args.ValueKind switch
            {
                JsonValueKind.Object => args.GetRawText(),
                JsonValueKind.String => args.GetString() ?? "{}",
                _ => "{}"
            };
        return await ExecuteToolAsync(turn, new OpenRouterToolCall(call.Id, target, arguments), conversation, token).ConfigureAwait(false);
    }

    /// <summary>Null when <paramref name="name"/> is not a tool of a connected connector or of the user's own server.</summary>
    private Task<string?> ExecuteConnectorToolAsync(Turn turn, string name, string argumentsJson, CancellationToken token) =>
        LocalMcpTools.RunAsync(name, argumentsJson, turn.UserMessage, Connectors, OwnServers, ConfirmWrite, ShowActivity, token);
}
