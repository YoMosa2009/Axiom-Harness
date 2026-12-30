using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI.Mcp
{
    /// <summary>
    /// The tools of connected apps and of the user's own servers, listed and run the same way for cloud models and
    /// models on this computer, so both have the same approval rules.
    /// </summary>
    internal static class LocalMcpTools
    {
        public static List<ConnectorToolCatalog.Tool> Catalog(McpConnectorService? connectors, OwnMcpServers? own)
        {
            var tools = new List<ConnectorToolCatalog.Tool>();
            foreach (McpToolDefinition tool in connectors?.GetActiveTools(mentionedHandles: null) ?? [])
                if (!string.Equals(tool.Name, TokenTool, StringComparison.OrdinalIgnoreCase))
                    tools.Add(new ConnectorToolCatalog.Tool(tool.Name, tool.Description, tool.ParametersSchema.ToJsonString(),
                        connectors!.TryResolveTool(tool.Name, out McpConnectorInfo? info) && info != null ? info.DisplayName : tool.ConnectorId));
            foreach (var definition in own?.Definitions ?? [])
                tools.Add(new ConnectorToolCatalog.Tool(definition.Name, definition.Description, definition.ParametersSchema.ToJsonString(),
                    own!.Find(definition.Name)?.ServerName ?? definition.Name));
            return tools;
        }

        // Its result would put the GitHub token into the chat's saved evidence and send it to the model.
        private const string TokenTool = "github_get_authenticated_clone_url";

        /// <summary>Null when <paramref name="name"/> is not a tool of a connected connector or of the user's own server.</summary>
        public static async Task<string?> RunAsync(string name, string argumentsJson, string userMessage, McpConnectorService? connectors,
            OwnMcpServers? own, Func<string, Task<bool>>? confirm, Action<string>? activity, CancellationToken token)
        {
            if (own?.Find(name) is { } tool)
            {
                activity?.Invoke($"Using {tool.ServerName}");
                return await own.InvokeAsync(tool.Name, argumentsJson, confirm, token).ConfigureAwait(false);
            }
            if (connectors == null || !connectors.TryResolveTool(name, out McpConnectorInfo? connector) || connector == null)
                return null;

            if (string.Equals(name, TokenTool, StringComparison.OrdinalIgnoreCase))
                return "This build does not give the GitHub token to the model. Ask the user to clone the repository themselves.";

            string arguments = NormalChatToolHarness.EnforcePrivateByDefault(name, argumentsJson, userMessage);
            if (NormalChatToolHarness.IsMutatingConnectorTool(name)
                && !(confirm != null && await confirm(McpConnectorTexts.WriteQuestion(connector.DisplayName,
                    NormalChatToolHarness.DescribeToolCallForConfirmation(name, arguments))).ConfigureAwait(false)))
            {
                await BackendLogService.LogEventAsync("MainWindow.ConnectorWriteDeclined", name).ConfigureAwait(false);
                return NormalChatToolHarness.DeclinedToolResult;
            }

            token.ThrowIfCancellationRequested();
            activity?.Invoke(McpConnectorTexts.Activity(name, connector.DisplayName));
            return (await connectors.ExecuteToolAsync(name, arguments, token).ConfigureAwait(false)).Result;
        }
    }
}
