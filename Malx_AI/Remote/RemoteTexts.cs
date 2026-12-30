using System;
using Net.Codecrete.QrCodeGenerator;

namespace Malx_AI.Remote;

/// <summary>What the Remote Control window says and draws, the same on Windows, Mac and Linux.</summary>
internal static class RemoteTexts
{
    public const string Title = "Remote Control";
    public const string Tip = "Follow and steer the Workplace from your phone";
    public const string Scan = "Scan this code with your phone's camera. Your phone must be in the same network as this computer.";
    public const string Trust = "Only while this is on, phones you let in can read this Workplace, write to it and approve commands. Messages are encrypted. Use it only in a network you trust.";
    public const string NoNetwork = "This computer is in no private network right now. Connect it to the network your phone uses, then try again.";
    public const string AnotherPhone = "Show a new code", TurnOff = "Turn off", Remove = "Remove", Network = "Network";

    // Windows asks by itself when a program listens for the first time. The person decides; the app changes no rules.
    public static string? Firewall => OperatingSystem.IsWindows() ? "If the phone finds nothing: Windows may be blocking it. Allow Yardcat for private networks when Windows asks." : null;

    public static string CodeLine(RemoteControl remote, DateTimeOffset now)
    {
        if (remote.CodeGivenUp)
            return "This code was stopped because wrong codes were tried. Make a new one if that was you.";
        if (remote.Link == null)
            return remote.Phones.Count > 0 ? "Connected. A code lets in one phone; make a new one for another." : "This code ran out. Make a new one.";
        int minutes = Math.Max(1, (int)Math.Ceiling((remote.CodeUntil - now).TotalMinutes));
        return $"For one phone. Works for {minutes} more minute{(minutes == 1 ? "" : "s")}.";
    }

    public static string PhoneLine(RemoteControl remote, RemotePhone phone) => phone.Name + (remote.IsHere(phone) ? ", connected" : ", away");

    /// <summary>The dark squares as one shape for a drawing of <paramref name="size"/> by the same, with the empty edge a camera needs.</summary>
    public static (string Shape, int Size) Code(string link)
    {
        QrCode code = QrCode.EncodeText(link, QrCode.Ecc.Medium);
        return (code.ToGraphicsPath(4), code.Size + 8);
    }
}
