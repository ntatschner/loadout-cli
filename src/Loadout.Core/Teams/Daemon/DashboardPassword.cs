using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Loadout.Models;
using Loadout.Models.Results;

namespace Loadout.Core.Teams.Daemon;

/// <summary>Where a password sign-in was tried: on this machine, or at the link address.</summary>
public enum PasswordPlace
{
    /// <summary>A browser on this machine, at localhost or 127.0.0.1.</summary>
    Local,

    /// <summary>The link address, where a phone reaches the dashboard.</summary>
    Link,
}

/// <summary>How one password attempt went.</summary>
public enum PasswordVerdict
{
    /// <summary>The password was right.</summary>
    Accepted,

    /// <summary>The password was wrong, and the place is not locked yet.</summary>
    Wrong,

    /// <summary>Too soon after the last wrong one. Not counted, and the password was not checked.</summary>
    Waiting,

    /// <summary>Too many wrong ones. Only 'loadout dashboard password unlock' opens it again.</summary>
    Locked,

    /// <summary>No password has been set.</summary>
    NotSet,
}

/// <summary>How one password attempt went, and what the person trying should be told.</summary>
/// <param name="Verdict">How it went.</param>
/// <param name="Failures">Wrong attempts in a row at that place, this one included.</param>
/// <param name="Wait">How long before the next attempt is checked.</param>
public sealed record PasswordAttempt(PasswordVerdict Verdict, int Failures = 0, TimeSpan Wait = default);

/// <summary>Wrong attempts and lockout at one place.</summary>
/// <param name="Failures">Wrong attempts in a row.</param>
/// <param name="Locked">Whether the place is locked.</param>
/// <param name="LastFailure">When the last wrong attempt came, if any.</param>
/// <param name="Wait">How long before the next attempt is checked, from now.</param>
public sealed record PasswordPlaceStanding(int Failures, bool Locked, DateTimeOffset? LastFailure, TimeSpan Wait);

/// <summary>What 'loadout dashboard password status' reports.</summary>
/// <param name="Set">Whether a password is set.</param>
/// <param name="SetAt">When it was set.</param>
/// <param name="LongEnoughForLink">Whether it is long enough to be accepted at the link address.</param>
/// <param name="Local">Attempts on this machine.</param>
/// <param name="Link">Attempts at the link address.</param>
public sealed record PasswordStanding(
    bool Set,
    DateTimeOffset? SetAt,
    bool LongEnoughForLink,
    PasswordPlaceStanding Local,
    PasswordPlaceStanding Link);

/// <summary>
/// A PIN or password, set from the command line, that signs a browser in to
/// the dashboard without a link from the terminal.
/// </summary>
/// <remarks>
/// <para>
/// Only a salted PBKDF2-SHA256 hash is kept, at OWASP's recommended iteration
/// count, in the same directory as the sign-in key. That directory is already
/// limited to its owner. Checking a password takes a noticeable fraction of a
/// second on purpose, and attempts are checked one at a time.
/// </para>
/// <para>
/// Wrong attempts are counted separately for this machine and for the link
/// address, and written down, so restarting the daemon does not reset them.
/// After the third wrong one in a row, each next attempt has to wait twice as
/// long as the last, up to five minutes. The tenth locks that place until
/// somebody at the command line unlocks it. Anybody who can reach the port
/// can lock it, which is a nuisance and not a way in.
/// </para>
/// <para>
/// Both files are read on every use, so a password set or a place unlocked
/// from a terminal reaches a daemon that is already running.
/// </para>
/// </remarks>
public sealed class DashboardPassword
{
    /// <summary>The shortest secret that may be set at all.</summary>
    public const int MinimumLength = 6;

    /// <summary>The shortest secret the link address accepts.</summary>
    public const int LinkMinimumLength = 10;

    /// <summary>Wrong attempts in a row that lock a place.</summary>
    public const int LockAfter = 10;

    /// <summary>OWASP's recommended PBKDF2-SHA256 iteration count.</summary>
    public const int Iterations = 600_000;

    /// <summary>The longest wait between attempts.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    private const int SaltLength = 16;
    private const int HashLength = 32;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly string _secretFile;
    private readonly string _attemptsFile;
    private readonly TimeProvider _clock;
    private readonly int _iterations;
    private readonly Action<string>? _restrict;
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Keeps the password and its attempts in the directory given.</summary>
    /// <param name="directory">The dashboard's directory in local state.</param>
    /// <param name="restrict">Limits a newly written file to its owner.</param>
    /// <param name="clock">The time, for tests.</param>
    /// <param name="iterations">The hash's cost, lower only in tests.</param>
    public DashboardPassword(string directory, Action<string>? restrict = null, TimeProvider? clock = null, int iterations = Iterations)
    {
        _secretFile = Path.Combine(directory, "password.json");
        _attemptsFile = Path.Combine(directory, "password-attempts.json");
        _restrict = restrict;
        _clock = clock ?? TimeProvider.System;
        _iterations = iterations;
    }

    /// <summary>The password for this machine, beside the sign-in key.</summary>
    /// <param name="paths">Where this machine keeps its state.</param>
    public static DashboardPassword ForMachine(Loadout.Platform.Abstractions.IPlatformPaths paths) =>
        new(Path.Combine(paths.Paths.State, "dashboard"));

    /// <summary>How long a place waits after this many wrong attempts in a row.</summary>
    /// <param name="failures">Wrong attempts in a row.</param>
    public static TimeSpan Delay(int failures) =>
        failures < 3
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, failures - 2), LongestWait.TotalSeconds));

    /// <summary>Why a secret cannot be set, or null when it can.</summary>
    /// <param name="secret">The secret as given.</param>
    public static string? Problem(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return "An empty password was given.";
        }

        return Length(secret) < MinimumLength
            ? $"A dashboard password has to be at least {MinimumLength} characters or digits long."
            : null;
    }

    /// <summary>Whether a secret is long enough for the link address.</summary>
    /// <param name="secret">The secret as given.</param>
    public static bool LongEnoughForLink(string secret) => Length(secret) >= LinkMinimumLength;

    /// <summary>Whether a password is set.</summary>
    public bool IsSet => Read() is not null;

    /// <summary>Sets the password, replacing any before it, and clears both places' attempts.</summary>
    /// <param name="secret">The new secret.</param>
    public OperationResult Set(string secret)
    {
        if (Problem(secret) is { } problem)
        {
            return OperationResult.Fail(problem, ExitCode.InvalidArguments);
        }

        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var stored = new StoredSecret
        {
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(Derive(secret, salt, _iterations)),
            Iterations = _iterations,
            LinkReady = LongEnoughForLink(secret),
            SetAt = _clock.GetUtcNow(),
        };

        _one.Wait();

        try
        {
            Write(_secretFile, JsonSerializer.Serialize(stored, Json));
            Write(_attemptsFile, JsonSerializer.Serialize(new StoredAttempts(), Json));
        }
        finally
        {
            _one.Release();
        }

        return OperationResult.Ok();
    }

    /// <summary>Forgets the password. True when there was one.</summary>
    public bool Clear()
    {
        _one.Wait();

        try
        {
            var had = File.Exists(_secretFile);

            File.Delete(_secretFile);
            File.Delete(_attemptsFile);

            return had;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Clears the wrong attempts and any lockout at one place, or at both.</summary>
    /// <param name="place">The place, or null for both.</param>
    public void Unlock(PasswordPlace? place = null)
    {
        _one.Wait();

        try
        {
            var attempts = ReadAttempts();

            if (place is null or PasswordPlace.Local)
            {
                attempts.Local = new StoredPlace();
            }

            if (place is null or PasswordPlace.Link)
            {
                attempts.Link = new StoredPlace();
            }

            Write(_attemptsFile, JsonSerializer.Serialize(attempts, Json));
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Whether the password is set, how long it is, and how each place stands.</summary>
    public PasswordStanding Standing()
    {
        var stored = Read();
        var attempts = ReadAttempts();
        var now = _clock.GetUtcNow();

        return new PasswordStanding(
            stored is not null,
            stored?.SetAt,
            stored?.LinkReady == true,
            Of(attempts.Local, now),
            Of(attempts.Link, now));
    }

    /// <summary>Tries a password at a place, counting it if it is wrong.</summary>
    /// <param name="given">The password as typed.</param>
    /// <param name="place">Where it was typed.</param>
    /// <param name="ct">Stops waiting for an earlier attempt to finish.</param>
    public async Task<PasswordAttempt> TryAsync(string? given, PasswordPlace place, CancellationToken ct)
    {
        // One at a time, so two attempts sent together cannot both be
        // checked against a count that has not yet taken the first.
        await _one.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            if (Read() is not { } stored)
            {
                return new PasswordAttempt(PasswordVerdict.NotSet);
            }

            var attempts = ReadAttempts();
            var here = place == PasswordPlace.Local ? attempts.Local : attempts.Link;
            var now = _clock.GetUtcNow();

            if (here.Locked)
            {
                return new PasswordAttempt(PasswordVerdict.Locked, here.Failures);
            }

            if (Of(here, now).Wait is { } wait && wait > TimeSpan.Zero)
            {
                return new PasswordAttempt(PasswordVerdict.Waiting, here.Failures, wait);
            }

            if (Matches(given ?? string.Empty, stored))
            {
                if (here.Failures > 0)
                {
                    Keep(attempts, place, new StoredPlace());
                }

                return new PasswordAttempt(PasswordVerdict.Accepted);
            }

            var failures = here.Failures + 1;
            var locked = failures >= LockAfter;

            Keep(attempts, place, new StoredPlace { Failures = failures, LastFailure = now, Locked = locked });

            return new PasswordAttempt(
                locked ? PasswordVerdict.Locked : PasswordVerdict.Wrong,
                failures,
                locked ? TimeSpan.Zero : Delay(failures));
        }
        finally
        {
            _one.Release();
        }
    }

    private static int Length(string secret) => new StringInfo(secret).LengthInTextElements;

    private static byte[] Derive(string secret, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, iterations, HashAlgorithmName.SHA256, HashLength);

    private static bool Matches(string given, StoredSecret stored)
    {
        try
        {
            var salt = Convert.FromBase64String(stored.Salt);
            var expected = Convert.FromBase64String(stored.Hash);

            return expected.Length == HashLength
                && stored.Iterations > 0
                && CryptographicOperations.FixedTimeEquals(Derive(given, salt, stored.Iterations), expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private PasswordPlaceStanding Of(StoredPlace place, DateTimeOffset now)
    {
        var wait = place.Locked || place.LastFailure is not { } last
            ? TimeSpan.Zero
            : last + Delay(place.Failures) - now;

        return new PasswordPlaceStanding(place.Failures, place.Locked, place.LastFailure, wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
    }

    private void Keep(StoredAttempts attempts, PasswordPlace place, StoredPlace now)
    {
        if (place == PasswordPlace.Local)
        {
            attempts.Local = now;
        }
        else
        {
            attempts.Link = now;
        }

        Write(_attemptsFile, JsonSerializer.Serialize(attempts, Json));
    }

    private StoredSecret? Read()
    {
        try
        {
            return File.Exists(_secretFile)
                ? JsonSerializer.Deserialize<StoredSecret>(File.ReadAllText(_secretFile), Json) is { Hash.Length: > 0, Salt.Length: > 0 } stored
                    ? stored
                    : null
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file lets nobody in, which is the safe direction.
            return null;
        }
    }

    private StoredAttempts ReadAttempts()
    {
        try
        {
            return File.Exists(_attemptsFile)
                ? JsonSerializer.Deserialize<StoredAttempts>(File.ReadAllText(_attemptsFile), Json) ?? new StoredAttempts()
                : new StoredAttempts();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A count that cannot be read is treated as a lockout at both
            // places rather than as a fresh start, which guessing could use.
            return new StoredAttempts
            {
                Local = new StoredPlace { Failures = LockAfter, Locked = true },
                Link = new StoredPlace { Failures = LockAfter, Locked = true },
            };
        }
    }

    private void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        var temporary = file + ".new";
        File.WriteAllText(temporary, text);
        _restrict?.Invoke(temporary);
        File.Move(temporary, file, overwrite: true);
    }

    private sealed class StoredSecret
    {
        public string Salt { get; set; } = string.Empty;

        public string Hash { get; set; } = string.Empty;

        public int Iterations { get; set; }

        public bool LinkReady { get; set; }

        public DateTimeOffset SetAt { get; set; }
    }

    private sealed class StoredAttempts
    {
        public StoredPlace Local { get; set; } = new();

        public StoredPlace Link { get; set; } = new();
    }

    private sealed class StoredPlace
    {
        public int Failures { get; set; }

        public DateTimeOffset? LastFailure { get; set; }

        public bool Locked { get; set; }
    }
}
