using System;
using System.Security.Cryptography;

namespace Malx_AI.Remote;

/// <summary>
/// Encrypts and checks the messages between this computer and a phone (AES-256-GCM). The page is served over plain http,
/// so nothing else protects them. A sealed message is nonce (12 bytes), text, tag (16 bytes); <c>context</c> says what it
/// is for, so that it opens nowhere else.
/// </summary>
internal static class RemoteSeal
{
    public const int KeyLength = 32, NonceLength = 12, TagLength = 16;

    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeyLength);

    public static byte[] Seal(byte[] key, byte[] context, ReadOnlySpan<byte> text)
    {
        var message = new byte[NonceLength + text.Length + TagLength];
        Span<byte> nonce = message.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(key, TagLength);
        cipher.Encrypt(nonce, text, message.AsSpan(NonceLength, text.Length), message.AsSpan(NonceLength + text.Length), context);
        return message;
    }

    /// <summary>The text, or null when the message was changed, is for something else, or was made with another key.</summary>
    public static byte[]? Open(byte[] key, byte[] context, ReadOnlySpan<byte> message)
    {
        if (message.Length < NonceLength + TagLength)
            return null;
        var text = new byte[message.Length - NonceLength - TagLength];
        try
        {
            using var cipher = new AesGcm(key, TagLength);
            cipher.Decrypt(message[..NonceLength], message.Slice(NonceLength, text.Length), message[^TagLength..], text, context);
            return text;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static string ToText(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Numbers of messages that were already used. A message counts once, in any order within the last 64.</summary>
internal sealed class RemoteReplayWindow
{
    private ulong _highest, _seen;

    public bool TryUse(ulong number)
    {
        if (number == 0)
            return false;
        if (number > _highest)
        {
            ulong step = number - _highest;
            _seen = (step >= 64 ? 0 : _seen << (int)step) | 1;
            _highest = number;
            return true;
        }
        ulong back = _highest - number;
        if (back >= 64 || (_seen & (1UL << (int)back)) != 0)
            return false;
        _seen |= 1UL << (int)back;
        return true;
    }
}
