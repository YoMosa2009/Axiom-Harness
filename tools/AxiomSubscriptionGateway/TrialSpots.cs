using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace AxiomSubscriptionGateway;

internal enum SpotStatus
{
    Ok,
    Off,
    InvalidEmail,
    InvalidCode,
    Full,
    Closed,
    AlreadyHadTrial,
    Busy
}

/// <summary>What the claim page may show. No amounts: the page describes the credit in tokens.</summary>
internal sealed record SpotBoard(int Total, int Taken, bool Open, DateTimeOffset ClosesAt);

internal sealed record SpotCodeResult(SpotStatus Status, string? Code = null);

internal sealed record SpotResult(SpotStatus Status, int Number = 0);

/// <summary>
/// Free trial spots. When AXIOM_TRIAL_SPOTS is set the trial is no longer open to every account:
/// the first few mailboxes to confirm a mailed code get a spot, and only they can start it.
/// </summary>
internal sealed partial class FreeTrialStore
{
    internal const int MaxSpotEmailsPerDay = 200;
    private const int MaxSpotEmailsPerMailboxPerDay = 5;
    private const int MaxSpotCodeTries = 5;
    private const long SpotCodeSeconds = 15 * 60;
    private const long SpotCodeCooldownSeconds = 60;

    private const string SpotSchema = """
        CREATE TABLE IF NOT EXISTS trial_spot (
            email_key TEXT PRIMARY KEY,
            number INTEGER NOT NULL UNIQUE,
            reserved_at INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS trial_spot_code (
            email_key TEXT PRIMARY KEY,
            code_hash TEXT NOT NULL,
            expires_at INTEGER NOT NULL,
            tries INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS trial_spot_mail (
            email_key TEXT NOT NULL,
            sent_at INTEGER NOT NULL
        );
        """;

    private bool SpotsOn => _options.Enabled && _options.Spots > 0;

    private DateTimeOffset ClosesAt => _options.SpotsCloseAt ?? DateTimeOffset.MaxValue;

    public SpotBoard Spots()
    {
        using var connection = Open();
        int taken = (int)Scalar(connection, null, "SELECT COUNT(*) FROM trial_spot WHERE number > $v", 0L);
        return new SpotBoard(_options.Spots, taken,
            SpotsOn && taken < _options.Spots && _clock.GetUtcNow() < ClosesAt, ClosesAt);
    }

    /// <summary>A code to mail to this address. Ok with no code means one was just sent.</summary>
    public SpotCodeResult IssueSpotCode(string? email)
    {
        if (!SpotsOn)
            return new SpotCodeResult(SpotStatus.Off);
        if (CanonicalEmail(email) is not { } canonical)
            return new SpotCodeResult(SpotStatus.InvalidEmail);
        if (_clock.GetUtcNow() >= ClosesAt)
            return new SpotCodeResult(SpotStatus.Closed);

        string emailKey = Key("email", canonical);
        long now = _clock.GetUtcNow().ToUnixTimeSeconds();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM trial_spot_mail WHERE sent_at <= $a", now - 86_400);
        if (SpotNumber(connection, transaction, emailKey) == 0
            && Scalar(connection, transaction, "SELECT COUNT(*) FROM trial_spot WHERE number > $v", 0L) >= _options.Spots)
            return new SpotCodeResult(SpotStatus.Full);
        if (Scalar(connection, transaction, "SELECT COALESCE(MAX(sent_at), 0) FROM trial_spot_mail WHERE email_key = $v", emailKey)
            > now - SpotCodeCooldownSeconds)
            return new SpotCodeResult(SpotStatus.Ok);
        if (Scalar(connection, transaction, "SELECT COUNT(*) FROM trial_spot_mail WHERE email_key = $v", emailKey)
                >= MaxSpotEmailsPerMailboxPerDay
            || Scalar(connection, transaction, "SELECT COUNT(*) FROM trial_spot_mail WHERE sent_at > $v", 0L)
                >= MaxSpotEmailsPerDay)
            return new SpotCodeResult(SpotStatus.Busy);

        string code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        Execute(connection, transaction, """
            INSERT INTO trial_spot_code (email_key, code_hash, expires_at, tries) VALUES ($a, $b, $c, 0)
            ON CONFLICT(email_key) DO UPDATE SET code_hash = $b, expires_at = $c, tries = 0
            """, emailKey, Key("spot-code", emailKey + code), now + SpotCodeSeconds);
        Execute(connection, transaction, "INSERT INTO trial_spot_mail (email_key, sent_at) VALUES ($a, $b)", emailKey, now);
        transaction.Commit();
        return new SpotCodeResult(SpotStatus.Ok, code);
    }

    /// <summary>Forgets a code whose mail could not be sent, so the visitor can ask again at once.</summary>
    public void RevokeSpotCode(string? email)
    {
        if (CanonicalEmail(email) is not { } canonical)
            return;
        string emailKey = Key("email", canonical);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "DELETE FROM trial_spot_code WHERE email_key = $a", emailKey);
        Execute(connection, transaction, "DELETE FROM trial_spot_mail WHERE email_key = $a", emailKey);
        transaction.Commit();
    }

    /// <summary>Takes a spot for the mailbox that proves it received the code.</summary>
    public SpotResult ReserveSpot(string? email, string? code)
    {
        if (!SpotsOn)
            return new SpotResult(SpotStatus.Off);
        if (CanonicalEmail(email) is not { } canonical || code is null)
            return new SpotResult(SpotStatus.InvalidCode);
        if (_clock.GetUtcNow() >= ClosesAt)
            return new SpotResult(SpotStatus.Closed);

        string emailKey = Key("email", canonical);
        long now = _clock.GetUtcNow().ToUnixTimeSeconds();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT code_hash FROM trial_spot_code WHERE email_key = $a AND expires_at > $b AND tries < $c";
            read.Parameters.AddWithValue("$a", emailKey);
            read.Parameters.AddWithValue("$b", now);
            read.Parameters.AddWithValue("$c", MaxSpotCodeTries);
            if (read.ExecuteScalar() is not string expected)
                return new SpotResult(SpotStatus.InvalidCode);
            if (expected != Key("spot-code", emailKey + code.Trim()))
            {
                Execute(connection, transaction, "UPDATE trial_spot_code SET tries = tries + 1 WHERE email_key = $a", emailKey);
                transaction.Commit();
                return new SpotResult(SpotStatus.InvalidCode);
            }
        }

        // The transaction is BEGIN IMMEDIATE, so two visitors cannot both take the last spot.
        Execute(connection, transaction, "DELETE FROM trial_spot_code WHERE email_key = $a", emailKey);
        SpotResult result;
        int number = SpotNumber(connection, transaction, emailKey);
        if (number > 0)
            result = new SpotResult(SpotStatus.Ok, number);
        else if (Scalar(connection, transaction, "SELECT COUNT(*) FROM trial_claim WHERE email_key = $v", emailKey) > 0)
            result = new SpotResult(SpotStatus.AlreadyHadTrial);
        else if (Scalar(connection, transaction, "SELECT COUNT(*) FROM trial_spot WHERE number > $v", 0L) >= _options.Spots)
            result = new SpotResult(SpotStatus.Full);
        else
        {
            number = (int)Scalar(connection, transaction, "SELECT COALESCE(MAX(number), 0) FROM trial_spot WHERE number > $v", 0L) + 1;
            Execute(connection, transaction, "INSERT INTO trial_spot (email_key, number, reserved_at) VALUES ($a, $b, $c)",
                emailKey, number, now);
            result = new SpotResult(SpotStatus.Ok, number);
        }

        transaction.Commit();
        return result;
    }

    private static int SpotNumber(SqliteConnection connection, SqliteTransaction? transaction, string emailKey)
        => (int)Scalar(connection, transaction, "SELECT COALESCE(MAX(number), 0) FROM trial_spot WHERE email_key = $v", emailKey);

    /// <summary>Runs one statement with its values bound to $a, $b and $c in order.</summary>
    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params object[] values)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        for (int i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue("$" + (char)('a' + i), values[i]);
        command.ExecuteNonQuery();
    }
}
