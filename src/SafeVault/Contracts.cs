using System.Net.Mail;

namespace SafeVault;

public sealed record Registration(string? Username, string? Email, string? Password);
public sealed record Login(string? Username, string? Password);
public sealed record RefreshRequest(string? RefreshToken);
public sealed record NewRecord(string? Reference, long? AmountCents, string? Memo);
public sealed record RecordDetails(long AmountCents, string Memo);
public sealed record RecordView(Guid Id, string Reference, long AmountCents, string Memo);
public sealed record SessionTokens(string AccessToken, string RefreshToken, int ExpiresIn);

public static class Fields
{
    public static bool Username(string? value) =>
        value is { Length: >= 3 and <= 100 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    public static bool Email(string? value) =>
        value is { Length: >= 3 and <= 100 } &&
        !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>') &&
        MailAddress.TryCreate(value, out var address) && address.Address == value;

    public static bool Password(string? value) => value is { Length: >= 15 and <= 128 };

    public static bool Text(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl);
}
