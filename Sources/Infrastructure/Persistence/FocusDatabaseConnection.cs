using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Infrastructure.Persistence;

internal static class FocusDatabaseConnection
{
    public static string Resolve(IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("FocusDb");
        if (!string.IsNullOrWhiteSpace(connection))
            return connection;

        var value = configuration["DATABASE_URL"];
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Configure ConnectionStrings:FocusDb or the managed DATABASE_URL.");

        // Render supplies an internal URI. Never include that URI or its credentials in an error.
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !uri.IsWellFormedOriginalString() || uri.Scheme != "postgresql" ||
            uri.HostNameType != UriHostNameType.Dns || !uri.Host.StartsWith("dpg-", StringComparison.Ordinal) ||
            uri.Host.Contains('.') || uri.Port == 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Segments.Length != 2 || uri.AbsolutePath.EndsWith('/'))
            throw InvalidUri();

        var separator = uri.UserInfo.IndexOf(':');
        if (separator <= 0 || separator == uri.UserInfo.Length - 1)
            throw InvalidUri();

        var user = Decode(uri.UserInfo[..separator]);
        var password = Decode(uri.UserInfo[(separator + 1)..]);
        var database = Decode(uri.AbsolutePath[1..]);
        if (database.Contains('/'))
            throw InvalidUri();

        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port == -1 ? 5432 : uri.Port,
            Database = database,
            Username = user,
            Password = password,
            SslMode = SslMode.Require,
            Timeout = 5
        }.ConnectionString;
    }

    private static string Decode(string value)
    {
        var decoded = Uri.UnescapeDataString(value);
        if (string.IsNullOrWhiteSpace(decoded) || decoded.Any(char.IsControl))
            throw InvalidUri();
        return decoded;
    }

    private static InvalidOperationException InvalidUri() =>
        new("DATABASE_URL must be an internal Render Postgres connection URL.");
}
