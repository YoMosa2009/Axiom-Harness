using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Malx_AI.Mcp;

namespace Malx_AI
{
    /// <summary>Tools of connected apps and of the user's own servers, for a chat with a model on this computer.</summary>
    public partial class MainWindow
    {
        private string? _toldNoLocalTools;

        private async Task<LocalToolTurn?> PrepareLocalToolTurnAsync(string userMsg, CancellationToken token)
        {
            if (ShouldRouteNormalChatToCanvas(userMsg))
                return null;
            if (_ownServers != null)
                await _ownServers.RefreshAsync(token);
            var tools = LocalMcpTools.Catalog(_mcpConnectorService, _ownServers);
            if (tools.Count == 0)
                return null;
            string? template = _model?.Metadata.TryGetValue("tokenizer.chat_template", out string? found) == true ? found : null;
            LocalToolSupport support = LocalToolSupport.For(LocalModelCapabilityProfile.FromModel(_activeModelParams?.ModelPath ?? _modelName), template, _modelName);
            if (!support.Can && _toldNoLocalTools != _modelName)
            {
                _toldNoLocalTools = _modelName;
                AppendSystemMessage(support.Why);
            }
            if (LocalToolSet.Choose(support, tools, userMsg) is not { } set)
                return null;
            return new LocalToolTurn(set, support, async (name, arguments, cancel) =>
            {
                try
                {
                    return await LocalMcpTools.RunAsync(name, arguments, userMsg, _mcpConnectorService, _ownServers, ConfirmLocalToolAsync,
                        label => Dispatcher.Invoke(() => StartToolActivityIndicator(label)), cancel) ?? $"ERROR: the tool {name} is not available now.";
                }
                finally
                {
                    Dispatcher.Invoke(StopToolActivityIndicator);
                }
            }, Math.Clamp(GetLoadedLocalContextSize() / 2, 1000, 12_000));
        }

        // A connector's question already ends by asking.
        private Task<bool> ConfirmLocalToolAsync(string question) => question.EndsWith("Allow it?", StringComparison.Ordinal)
            ? Dispatcher.InvokeAsync(() => AxiomDialog.Show(this, question, "Allow this action?",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes).Task
            : ConfirmOwnToolAsync(question);
    }
}
