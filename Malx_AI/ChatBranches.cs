using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Malx_AI
{
    /// <summary>
    /// The branches of one chat, shared by every Axiom app. The open branch's messages are the chat's own; the others wait
    /// here. Kept in branches_N.json beside the chat.
    /// </summary>
    internal sealed class ChatBranches
    {
        public const string ContextSummaryRole = "context-summary";

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public Guid ActiveId { get; set; }
        public List<ChatBranch> Items { get; set; } = new();

        public ChatBranch? Active => Items.FirstOrDefault(branch => branch.Id == ActiveId);

        private static string FileFor(string folder, int chatId) => Path.Combine(folder, $"branches_{chatId}.json");

        public static ChatBranches Load(string folder, int chatId)
        {
            ChatBranches? saved = File.Exists(FileFor(folder, chatId)) ? JsonPersistenceRecovery.Load<ChatBranches>(FileFor(folder, chatId)).Value : null;
            return saved?.Active != null ? saved : new ChatBranches();
        }

        /// <summary>
        /// Copies the chat's messages into the branch they belong to and writes the file. A chat that never branched has none.
        /// </summary>
        public void Save(string folder, ChatSession chat)
        {
            if (Active == null)
                return;
            chat.BranchId = Keep(chat);
            Write(folder, chat.Id);
        }

        public void Write(string folder, int chatId) => AtomicFileWriter.WriteAllText(FileFor(folder, chatId), JsonSerializer.Serialize(this, Json));

        public static void Delete(string folder, int chatId)
        {
            File.Delete(FileFor(folder, chatId));
            File.Delete(FileFor(folder, chatId) + ".bak");
        }

        /// <summary>Adds a branch holding the chat's first <paramref name="count"/> messages and opens it.</summary>
        public ChatBranch Fork(ChatSession chat, int count, int forkIndex, string label)
        {
            if (Items.Count == 0)
                AddMain(chat);
            Keep(chat);
            var branch = new ChatBranch
            {
                Name = string.IsNullOrWhiteSpace(label) ? $"Branch {Items.Count}" : label,
                ForkMessageIndex = Math.Max(0, forkIndex),
                Messages = States(chat.Messages.Take(count)),
            };
            Items.Add(branch);
            ActiveId = branch.Id;
            chat.BranchId = branch.Id;
            return branch;
        }

        /// <summary>The first branch: the chat as it stands.</summary>
        public ChatBranch AddMain(ChatSession chat)
        {
            var main = new ChatBranch { Messages = States(chat.Messages) };
            Items.Add(main);
            ActiveId = main.Id;
            chat.BranchId = main.Id;
            return main;
        }

        /// <summary>
        /// Keeps the chat's messages in the branch being left and opens another. Returns the messages of that one, or null
        /// when it is already open or is not a branch of this chat.
        /// </summary>
        public List<ChatMessage>? Switch(ChatSession chat, Guid id)
        {
            if (id == ActiveId || Items.FirstOrDefault(branch => branch.Id == id) is not { } target)
                return null;
            Keep(chat);
            ActiveId = id;
            chat.BranchId = id;
            return Open(target);
        }

        public static List<ChatMessage> Open(ChatBranch branch)
        {
            List<ChatMessage> messages = branch.Messages.Select(ChatBranchStates.ToMessage).ToList();
            // Only pinning protects a reply here, and a branch does not store the pin itself.
            foreach (ChatMessage message in messages)
                message.IsPinned = message.Role == "assistant" && message.IsCompactionProtected;
            return messages;
        }

        /// <summary>True when the messages a slow job meant to replace are still at the same places.</summary>
        public static bool SameAt(IReadOnlyList<ChatMessage> now, IReadOnlyList<ChatMessage> then, IEnumerable<int> places) =>
            places.All(i => i >= 0 && i < now.Count && i < then.Count && now[i].Id == then[i].Id);

        // The chat says itself which branch its messages are: a save that began before a switch may come through after it.
        private Guid? Keep(ChatSession chat)
        {
            ChatBranch? own = Items.FirstOrDefault(branch => branch.Id == chat.BranchId) ?? Active;
            if (own != null)
                own.Messages = States(chat.Messages);
            return own?.Id;
        }

        private static List<ChatMessageState> States(IEnumerable<ChatMessage> messages) =>
            messages.Where(message => message.Role is "user" or "assistant" or ContextSummaryRole).Select(ChatBranchStates.FromMessage).ToList();
    }
}
