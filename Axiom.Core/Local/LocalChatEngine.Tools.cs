using Axiom.Core.Chat;
using Malx_AI;
using Malx_AI.Mcp;

namespace Axiom.Core.Local;

/// <summary>Tools of connected apps and of the user's own servers, for a model on this computer.</summary>
public sealed partial class LocalChatEngine
{
    private string? _toldNoTools;

    /// <summary>Holds the connected apps, the user's servers and the way to ask before a tool runs.</summary>
    internal CloudChatEngine? ToolSource { get; set; }

    /// <summary>What the loaded model can do with tools.</summary>
    internal LocalToolSupport ToolSupport => LocalToolSupport.For(LocalModelCapabilityProfile.FromModel(ModelPath),
        _model?.Metadata.TryGetValue("tokenizer.chat_template", out string? template) == true ? template : null, ModelName);

    /// <summary>The tools a turn or an agent run is told about. A model that cannot call them is said once.</summary>
    internal LocalToolSet? ChooseTools(IReadOnlyList<ConnectorToolCatalog.Tool> tools, string request)
    {
        if (tools.Count == 0)
            return null;
        LocalToolSupport support = ToolSupport;
        if (!support.Can && _toldNoTools != ModelPath)
        {
            _toldNoTools = ModelPath;
            Warning?.Invoke(support.Why);
        }
        return LocalToolSet.Choose(support, tools, request);
    }

    private async Task<LocalToolTurn?> ToolTurnAsync(string userText, CancellationToken token)
    {
        if (ToolSource is not { } source)
            return null;
        if (source.OwnServers is { } own)
            await own.RefreshAsync(token);
        if (ChooseTools(LocalMcpTools.Catalog(source.Connectors, source.OwnServers), userText) is not { } set)
            return null;
        return new LocalToolTurn(set, ToolSupport, async (name, arguments, cancel) =>
        {
            try
            {
                return await LocalMcpTools.RunAsync(name, arguments, userText, source.Connectors, source.OwnServers, source.ConfirmWrite, ShowActivity, cancel)
                    ?? $"ERROR: the tool {name} is not available now.";
            }
            finally
            {
                ShowActivity(null);
            }
        }, Math.Clamp(ContextTokens / 2, 1000, 12_000));
    }
}
