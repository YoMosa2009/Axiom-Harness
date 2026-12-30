using Malx_AI.Agent;
using Malx_AI.Mcp;

namespace Malx_AI
{
    /// <summary>Tools of the user's own servers for the agent with a model on this computer.</summary>
    public partial class WorkplaceView
    {
        private LocalToolSet? ChooseLocalAgentTools(OwnMcpServers own, string goal)
        {
            var tools = LocalMcpTools.Catalog(null, own);
            if (tools.Count == 0)
                return null;
            string path = GetEffectiveRoleConfig(CouncilRole.Builder).ModelPath ?? string.Empty;
            var support = LocalToolSupport.For(LocalModelCapabilityProfile.FromModel(path), GgufMetadataReader.TryRead(path)?.ChatTemplate, path);
            if (!support.Can)
                LogActivity(support.Why);
            return LocalToolSet.Choose(support, tools, goal);
        }
    }
}
