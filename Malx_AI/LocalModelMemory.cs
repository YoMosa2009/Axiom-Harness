namespace Malx_AI
{
    /// <summary>How much of a model may stay in normal memory when the graphics card is used.</summary>
    public enum LocalMemoryChoice
    {
        /// <summary>Everything on the card when it fits; otherwise what fits, expert weights going to normal memory first.</summary>
        Automatic,

        /// <summary>Leaves more of the card free: fewer layers there, or the expert weights in normal memory.</summary>
        KeepPart,

        /// <summary>The whole model on the card, or all of it on the processor.</summary>
        NoSplit
    }

    /// <summary>How long a context is asked for when a model is loaded. Memory may still give less.</summary>
    public enum LocalContextChoice
    {
        Automatic,

        /// <summary>Up to what the model was made for, when free memory allows.</summary>
        Longest
    }

    /// <summary>The two saved choices about local models' memory, shared by both apps.</summary>
    public static class LocalModelMemory
    {
        public const string MemorySetting = "local_model_memory";
        public const string ContextSetting = "local_model_context";

        /// <summary>
        /// The weights of a mixture of experts, as llama.cpp names them ("blk.0.ffn_up_exps.weight"). The same pattern
        /// as llama.cpp's own --cpu-moe (LLM_FFN_EXPS_REGEX).
        /// </summary>
        public const string ExpertTensorPattern = @"\.ffn_(up|down|gate|gate_up)_(ch|)exps";

        public static LocalMemoryChoice Memory { get; set; }
        public static LocalContextChoice Context { get; set; }

        public static LocalMemoryChoice ParseMemory(string? saved) => saved switch
        {
            "keep-part" => LocalMemoryChoice.KeepPart,
            "no-split" => LocalMemoryChoice.NoSplit,
            _ => LocalMemoryChoice.Automatic
        };

        public static string Save(LocalMemoryChoice choice) => choice switch
        {
            LocalMemoryChoice.KeepPart => "keep-part",
            LocalMemoryChoice.NoSplit => "no-split",
            _ => "auto"
        };

        public static LocalContextChoice ParseContext(string? saved) =>
            saved == "longest" ? LocalContextChoice.Longest : LocalContextChoice.Automatic;

        public static string Save(LocalContextChoice choice) => choice == LocalContextChoice.Longest ? "longest" : "auto";

        /// <summary>What the settings pages say below the two choices.</summary>
        public const string MemoryNote =
            "Used with GPU Accelerated. Automatic keeps a model whole on the graphics card when it fits; otherwise part of it " +
            "stays in normal memory, which is slower. These are estimates, and where the fit is unclear Yardcat takes the " +
            "safer choice. On a Mac with Apple silicon the memory is shared, so there is nothing to move.";

        public const string ContextNote =
            "Longest asks for as much as the model was made for, and gets it only when free memory allows. A long context " +
            "uses more memory and reads long chats more slowly.";
    }
}
