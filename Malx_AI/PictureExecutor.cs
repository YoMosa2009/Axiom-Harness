using LLama;
using LLama.Exceptions;
using LLama.Native;

namespace Malx_AI
{
    /// <summary>
    /// The executor for a model with a picture projector. LLamaSharp 1.1.2 counts the zero byte that ends its copy of
    /// the prompt as part of the prompt, so every turn would end in one token the user never wrote and the model would
    /// answer that. This reads the turn without it. A library that no longer adds the token is left as it is.
    /// </summary>
    public sealed class PictureExecutor(LLamaContext context, MtmdWeights projector) : InteractiveExecutor(context, projector)
    {
        protected override async Task PreprocessInputs(string text, InferStateArgs args, CancellationToken cancellationToken)
        {
            await base.PreprocessInputs(text, args, cancellationToken);
            if (MtmdChunks is not { } chunks || chunks.Size == 0)
                return;

            var kept = new List<LLamaToken>();
            int chunkCount = (int)chunks.Size, past = _pastTokensCount, index = 0;
            foreach (SafeMtmdInputChunk chunk in chunks.Enumerate())
            {
                using (chunk)
                {
                    if (++index < chunkCount)
                        continue;
                    if (chunk.Type != SafeMtmdInputChunk.SafeMtmdInputChunkType.Text)
                        return;
                    LLamaToken[] zero = Context.Tokenize("\0", addBos: false, special: false);
                    LLamaToken[] tokens = System.Runtime.InteropServices.MemoryMarshal.Cast<int, LLamaToken>(chunk.GetTextTokensSpan()).ToArray();
                    if (tokens.Length == 0 || zero.Length == 0 || tokens[^1] != zero[^1])
                        return;
                    kept.AddRange(tokens[..^1]);
                }
            }

            for (int i = 0; i < chunkCount - 1; i++)
            {
                int status = ClipModel.NativeHandle.EvaluateChunk(chunks.GetChunkPtr((ulong)i), Context.NativeHandle, ref past,
                    seqId: 0, nBatch: (int)Context.BatchSize, logitsLast: i == chunkCount - 2 && kept.Count == 0);
                if (status != 0)
                    throw new RuntimeError($"Failed to evaluate multimodal chunks. Status: {status}.");
            }
            FinalizeMtmdEvaluation(past, _consumedTokensCount);
            // The last words of the turn are decoded the ordinary way, after the pictures.
            _embeds.AddRange(kept);
        }
    }
}
