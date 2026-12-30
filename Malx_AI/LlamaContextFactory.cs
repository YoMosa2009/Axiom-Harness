using System;
using LLama;
using LLama.Abstractions;

namespace Malx_AI
{
    /// <summary>
    /// The one place a context is created. LLamaSharp 0.26.0 overwrote n_seq_max and a rebuild of its context creation
    /// lived here; since 1.1.2 it keeps <see cref="IContextParams.SeqMax"/>, so this only passes the request on.
    /// </summary>
    public static class LlamaContextFactory
    {
        public static LLamaContext CreateContext(LLamaWeights weights, IContextParams contextParams)
        {
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            if (contextParams == null) throw new ArgumentNullException(nameof(contextParams));
            return weights.CreateContext(contextParams);
        }
    }
}
