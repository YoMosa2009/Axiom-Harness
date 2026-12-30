using System;
using System.Text;

namespace Malx_AI.Agent;

/// <summary>What the approval card says about a step, the same on every system.</summary>
internal static class AgentApprovalText
{
    public static string Detail(AgentToolCall call)
    {
        if (IsCommand(call))
        {
            // Characters that would hide or reorder a part of the command are written out.
            string command = OutsideCommand.Visible(call.Arg("command")), cwd = OutsideCommand.Visible(call.Arg("cwd"));
            return string.IsNullOrWhiteSpace(cwd) ? command : $"{command}\n(in {cwd})";
        }
        if (string.Equals(call.Tool, AgentToolNames.BrowserControl, StringComparison.OrdinalIgnoreCase) || IsOwnTool(call))
            return call.Arg("preview", call.DescribeShort());

        var builder = new StringBuilder();
        builder.AppendLine(call.Arg("path"));
        if (string.Equals(call.Tool, AgentToolNames.EditFile, StringComparison.OrdinalIgnoreCase))
        {
            builder.AppendLine();
            builder.AppendLine("- " + Clip(call.Arg("old_string"), 200));
            builder.Append("+ " + Clip(call.Arg("new_string"), 200));
        }
        else
        {
            builder.Append(Clip(call.Arg("content"), 400));
        }

        return builder.ToString();
    }

    private static bool IsOwnTool(AgentToolCall call) => call.Tool.StartsWith(Mcp.OwnMcpServers.Prefix, StringComparison.OrdinalIgnoreCase);

    public static string Title(AgentToolCall call) =>
        IsOwnTool(call) ? $"Allow this tool of your server? ({call.Tool})"
        : !IsCommand(call) ? $"Allow this change? ({call.Tool})"
        : (call.Outside == null ? "Run this command" : "Run this command outside the project, this one time")
            + (string.Equals(call.Tool, AgentToolNames.StartBackgroundTask, StringComparison.OrdinalIgnoreCase) || call.Arg("background").Trim().ToLowerInvariant() is "true" or "1" or "yes" ? " in the background?" : "?");

    private static bool IsCommand(AgentToolCall call) =>
        string.Equals(call.Tool, AgentToolNames.RunCommand, StringComparison.OrdinalIgnoreCase)
        || string.Equals(call.Tool, AgentToolNames.StartBackgroundTask, StringComparison.OrdinalIgnoreCase);

    /// <summary>What the card says besides the command: why it asks. Null when the title says it all.</summary>
    public static string? Reason(AgentToolCall call, string reason) => call.Outside == null && !call.Unlocked ? null : reason;

    /// <summary>A command that leaves the project gets a yes for this one time only, one without the lock for its folder.</summary>
    public static bool CanAlwaysAllow(AgentToolCall call) =>
        call.Outside == null && !call.Unlocked && string.Equals(call.Tool, AgentToolNames.RunCommand, StringComparison.OrdinalIgnoreCase);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
