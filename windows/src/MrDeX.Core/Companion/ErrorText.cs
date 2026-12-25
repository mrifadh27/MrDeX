using System.Net.Sockets;
using System.Security.Authentication;
using MrDeX.Core.Adb;
using MrDeX.Core.Protocol;
using MrDeX.Core.Session;

namespace MrDeX.Core.Companion;

/// <summary>Turns exceptions into short sentences a person can act on. Never includes stack traces.</summary>
public static class ErrorText
{
    public static string Describe(Exception e) => e switch
    {
        RpcException r => FromCode(r.Code, r.Message),
        ProtocolException p => FromCode(p.Code, p.Message),
        NotPairedException or CompanionUnavailableException or PairingRevokedException => e.Message,
        CertificateMismatchException => "A different phone answered than the one that was paired. Connect the paired phone, or pair this one again.",
        ConnectionLostException => "The connection to the phone was lost. Check the USB cable or Wi-Fi and try again.",
        TimeoutException => "The phone did not answer in time.",
        FileNotFoundException f => f.FileName is { Length: > 0 } name
            ? $"A file on this computer was not found: {Path.GetFileName(name)}."
            : "A file on this computer was not found.",
        DirectoryNotFoundException => "A folder on this computer was not found.",
        PathTooLongException => "The path is too long for Windows. Choose a shorter destination folder.",
        UnauthorizedAccessException => "Windows denied access to the file or folder. Check its permissions, or close the program that is using it.",
        IOException io when IsDiskFull(io) => "This computer is out of disk space.",
        SocketException => "This computer could not reach the phone.",
        AuthenticationException => "A secure connection with the phone could not be set up.",
        OperationCanceledException => "Cancelled.",
        AdbException a => a.Message,
        IOException io => io.Message,
        _ => e.Message,
    };

    public static string FromCode(string code, string phoneMessage) => code switch
    {
        "not_found" => "That file or folder is no longer on the phone.",
        "permission_denied" => string.IsNullOrWhiteSpace(phoneMessage)
            ? "The phone did not allow this. Check the permissions in the MrDeX app."
            : phoneMessage,
        "no_space" => "The phone is out of storage space.",
        "exists" => "A file or folder with that name already exists.",
        "hash_mismatch" => "The file did not arrive intact (the checksum did not match), so it was discarded. Try again.",
        "too_large" => "That is too large to send in one go.",
        "rate_limited" => "The phone is busy with too many requests or transfers. Try again in a moment.",
        "io_error" => string.IsNullOrWhiteSpace(phoneMessage) ? "The phone could not read or write the file." : $"The phone could not read or write the file: {phoneMessage}",
        "bad_request" => "The phone could not understand the request. Make sure both apps are the same version.",
        "unsupported_op" => "The MrDeX app on the phone does not support that yet. Update it to the same version as this app.",
        "pairing_closed" => "Pairing is not open on the phone. Open the MrDeX app on the phone and tap Pair a computer.",
        "untrusted" => "This computer is no longer paired with the phone. Pair it again.",
        "cancelled" => "Cancelled.",
        _ => string.IsNullOrWhiteSpace(phoneMessage) ? "The phone reported an error." : $"The phone reported an error: {phoneMessage}",
    };

    /// <summary>ERROR_DISK_FULL (112) and ERROR_HANDLE_DISK_FULL (39) in the low word of the HRESULT.</summary>
    public static bool IsDiskFull(IOException e) => (e.HResult & 0xFFFF) is 112 or 39;
}
