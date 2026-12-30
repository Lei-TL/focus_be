using System.Security.Cryptography;
using System.Text.Json;
using Application.SessionModule.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace WebApis.Endpoints.SessionModule.List;

internal sealed class SessionHistoryCursor
{
    private readonly IDataProtector protector;

    public SessionHistoryCursor(IDataProtectionProvider provider, Guid ownerId, SessionHistoryFilter filter)
    {
        // Bind even the page size to the cursor without putting identifiers in the protection purpose.
        var scope = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { ownerId, filter }));
        protector = provider.CreateProtector("Focus.SessionHistory.v1", Convert.ToHexString(scope));
    }

    public string Write(SessionHistoryPosition position) =>
        WebEncoders.Base64UrlEncode(protector.Protect(JsonSerializer.SerializeToUtf8Bytes(position)));

    public bool TryRead(string? cursor, out SessionHistoryPosition? position)
    {
        position = null;
        if (cursor is null) return true;
        if (cursor.Length is 0 or > 1024) return false;
        try
        {
            var bytes = WebEncoders.Base64UrlDecode(cursor);
            if (WebEncoders.Base64UrlEncode(bytes) != cursor) return false;
            position = JsonSerializer.Deserialize<SessionHistoryPosition>(protector.Unprotect(bytes));
            return position is not null && position.SessionId != Guid.Empty;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
        {
            return false;
        }
    }
}
