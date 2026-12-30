using System;
using System.Collections.Generic;
using System.Linq;

namespace Malx_AI
{
    /// <summary>
    /// Each chat's own branches. A branch is only ever read, changed or deleted through the chat it belongs to.
    /// </summary>
    internal sealed class ChatBranchBook
    {
        private readonly string _folder;
        private readonly Dictionary<int, ChatBranches> _chats = new();

        public ChatBranchBook(string folder) => _folder = folder;

        /// <summary>Empty until the chat makes its first branch. No chat (a negative number) has none.</summary>
        public ChatBranches Of(int chatId)
        {
            if (chatId < 0)
                return new ChatBranches();
            if (!_chats.TryGetValue(chatId, out ChatBranches? branches))
                _chats[chatId] = branches = ChatBranches.Load(_folder, chatId);
            return branches;
        }

        /// <summary>
        /// Call when a chat was read from its file. The branches are written before the chat, so when the computer went off
        /// in between, the file still holds the messages of the branch that was being left, and that one is open again.
        /// </summary>
        public void Opened(int chatId, Guid? branchId)
        {
            ChatBranches branches = Of(chatId);
            if (branchId is { } id && branches.Items.Any(branch => branch.Id == id))
                branches.ActiveId = id;
        }

        /// <summary>Call before the chat itself is saved: a new branch's full history must be on disk first.</summary>
        public void Save(ChatSession chat) => Of(chat.Id).Save(_folder, chat);

        public ChatBranch Fork(ChatSession chat, int count, int forkIndex, string label)
        {
            ChatBranches branches = Of(chat.Id);
            ChatBranch branch = branches.Fork(chat, count, forkIndex, label);
            branches.Write(_folder, chat.Id);
            return branch;
        }

        /// <summary>The messages to show, or null when nothing changes. The caller saves the chat with them.</summary>
        public List<ChatMessage>? Switch(ChatSession chat, Guid branchId)
        {
            ChatBranches branches = Of(chat.Id);
            List<ChatMessage>? messages = branches.Switch(chat, branchId);
            if (messages != null)
                branches.Write(_folder, chat.Id);
            return messages;
        }

        /// <summary>Removes the chat's branches and returns their ids, for what else is kept under them.</summary>
        public List<Guid> Delete(int chatId)
        {
            List<Guid> ids = Of(chatId).Items.Select(branch => branch.Id).ToList();
            ChatBranches.Delete(_folder, chatId);
            _chats.Remove(chatId);
            return ids;
        }

        /// <summary>
        /// Gives the branches of the Windows app's old single list to their chats. A branch belongs to a chat only when its
        /// messages are found in that chat and no other. The rest are returned, to be kept as they are and never opened.
        /// A branch is listed, never opened: the chat keeps the messages it has.
        /// </summary>
        public List<ChatBranch> Adopt(IReadOnlyList<ChatBranch> old, IReadOnlyList<ChatSession> chats)
        {
            var unknown = new List<ChatBranch>();
            var owned = new Dictionary<ChatSession, List<ChatBranch>>();
            var places = chats.SelectMany(chat => chat.Messages.Select(message => (message.Id, Chat: chat))).ToLookup(place => place.Id, place => place.Chat);
            foreach (ChatBranch branch in old)
            {
                List<ChatSession> owners = branch.Messages.SelectMany(message => places[message.Id]).Distinct().ToList();
                if (owners.Count != 1)
                {
                    unknown.Add(branch);
                    continue;
                }
                // "Main" was the old app's own copy of what was said. One with nothing beyond the chat adds nothing.
                if (branch.Name == "Main" && branch.Messages.All(state => owners[0].Messages.Any(message => message.Id == state.Id && message.Content == state.Content)))
                    continue;
                if (!owned.TryGetValue(owners[0], out List<ChatBranch>? list))
                    owned[owners[0]] = list = new List<ChatBranch>();
                list.Add(branch);
            }

            foreach ((ChatSession chat, List<ChatBranch> list) in owned)
            {
                ChatBranches branches = Of(chat.Id);
                if (branches.Items.Count == 0)
                    branches.AddMain(chat);
                foreach (ChatBranch branch in list.Where(branch => branches.Items.All(kept => kept.Id != branch.Id)))
                {
                    if (branch.Name == "Main")
                        branch.Name = "Main (earlier)";
                    branches.Items.Add(branch);
                }
                branches.Write(_folder, chat.Id);
            }
            return unknown;
        }
    }
}
