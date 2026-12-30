using System;
using System.Text.RegularExpressions;
using LLama;
using LLama.Common;

namespace Malx_AI
{
    /// <summary>Loads a model file, and says so in plain words when the engine does not know that kind of model yet.</summary>
    internal static class ModelFile
    {
        internal static LLamaWeights Load(ModelParams parameters)
        {
            try
            {
                return LLamaWeights.LoadFromFile(parameters);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException
                && Unknown(NativeLlamaLogCapture.ReadTail(), GgufMetadataReader.TryRead(parameters.ModelPath)?.Architecture) is { } kind)
            {
                // Without the engine's own exception inside: the apps show the innermost message.
                throw new NotSupportedException($"This model is of a kind that Yardcat's engine does not know yet (\"{kind}\"). A later version of Yardcat may run it; until then, choose another model.");
            }
        }

        /// <summary>The kind of model the engine has just turned down as unknown, or null when it failed for another reason.</summary>
        internal static string? Unknown(string engineLog, string? architecture)
        {
            // The log can still hold the failure of an earlier file, so the kind has to be this file's.
            MatchCollection found = Regex.Matches(engineLog, "unknown model architecture: '([A-Za-z0-9_.-]{1,40})'");
            return found.Count > 0 && found[^1].Groups[1].Value is { } kind && (string.IsNullOrEmpty(architecture) || architecture == kind) ? kind : null;
        }
    }
}
