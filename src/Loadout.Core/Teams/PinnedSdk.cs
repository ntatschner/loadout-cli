using System.Text.Json;
using Loadout.Platform.Abstractions;

namespace Loadout.Core.Teams;

/// <summary>The .NET SDK versions this machine has installed.</summary>
public interface IInstalledSdks
{
    /// <summary>
    /// Every installed SDK version, or null where they are cannot be
    /// told - no <c>dotnet</c> found, or no <c>sdk</c> directory beside it.
    /// </summary>
    IReadOnlyList<string>? Versions();
}

/// <summary>
/// The SDKs beside the <c>dotnet</c> on this machine's path, read from its
/// <c>sdk</c> directory rather than by running it.
/// </summary>
/// <remarks>
/// Running <c>dotnet --list-sdks</c> inside a repository that pins a missing
/// SDK fails with the very error this exists to report first, so the
/// directory is read instead. It is the same list.
/// </remarks>
public sealed class InstalledSdks(IExecutableResolver resolver) : IInstalledSdks
{
    /// <inheritdoc />
    public IReadOnlyList<string>? Versions()
    {
        var dotnet = resolver.Resolve("dotnet");

        if (dotnet is null)
        {
            return null;
        }

        try
        {
            // On Linux and macOS the dotnet on the path is usually a link to
            // the one beside the sdk directory.
            var real = new FileInfo(dotnet).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? dotnet;
            var sdk = Path.Combine(Path.GetDirectoryName(real) ?? string.Empty, "sdk");

            return Directory.Exists(sdk)
                ? [.. Directory.GetDirectories(sdk).Select(Path.GetFileName).OfType<string>()
                    .Where(name => PinnedSdk.Parse(name) is not null)]
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Whether the SDK a repository pins in <c>global.json</c> is installed.
/// </summary>
/// <remarks>
/// <para>
/// Checked before a team run starts. The pinned SDK went missing from the
/// development machine four times, and each time a run's nodes found out by
/// failing to build. They then restored with whatever SDK there was, which
/// rewrote every lock file. They were refused <c>git restore</c> on those
/// files, and the run ended blocked with nothing committed.
/// </para>
/// <para>
/// Read as the SDK reads <c>rollForward</c>: none means the latest patch in
/// the same feature band, <c>disable</c> means exactly this one. A policy this
/// does not know, or a file it cannot read, is no refusal. The SDK will
/// refuse those itself, in its own words.
/// </para>
/// </remarks>
public static class PinnedSdk
{
    /// <summary>
    /// Why a run in this repository cannot build, or null where it can or this
    /// cannot tell.
    /// </summary>
    /// <param name="repository">The repository's root.</param>
    /// <param name="installed">The SDK versions installed.</param>
    public static string? Refusal(string repository, IReadOnlyList<string> installed)
    {
        ArgumentNullException.ThrowIfNull(installed);

        if (Pinned(repository) is not var (version, rollForward) || Parse(version) is not { } wanted)
        {
            return null;
        }

        var have = installed.Select(one => (Name: one, Version: Parse(one))).ToList();
        var enough = (rollForward ?? "latestPatch").ToLowerInvariant() switch
        {
            "disable" => have.Any(one => string.Equals(one.Name, version, StringComparison.OrdinalIgnoreCase)),
            "patch" or "latestpatch" => have.Any(one => one.Version is { } v
                && v.Major == wanted.Major && v.Minor == wanted.Minor
                && v.Patch / 100 == wanted.Patch / 100 && v.Patch >= wanted.Patch),
            "feature" or "latestfeature" => have.Any(one => one.Version is { } v
                && v.Major == wanted.Major && v.Minor == wanted.Minor && v.Patch >= wanted.Patch),
            "minor" or "latestminor" => have.Any(one => one.Version is { } v
                && v.Major == wanted.Major && (v.Minor, v.Patch).CompareTo((wanted.Minor, wanted.Patch)) >= 0),
            "major" or "latestmajor" => have.Any(one => one.Version is { } v
                && (v.Major, v.Minor, v.Patch).CompareTo((wanted.Major, wanted.Minor, wanted.Patch)) >= 0),
            _ => true,
        };

        if (enough)
        {
            return null;
        }

        var listed = installed.Count == 0 ? "none" : string.Join(", ", installed.OrderBy(one => one, StringComparer.Ordinal));

        return $"This repository pins .NET SDK {version} in global.json"
            + (rollForward is null ? string.Empty : $" (rollForward: {rollForward})")
            + $", and this machine does not have it. Installed: {listed}. Every node would fail to build, "
            + "so the run was not started. Install that SDK, or change global.json.";
    }

    /// <summary>The version and roll-forward policy a repository pins, or null where it pins none.</summary>
    internal static (string Version, string? RollForward)? Pinned(string repository)
    {
        var path = Path.Combine(repository, "global.json");

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("sdk", out var sdk)
                || sdk.ValueKind != JsonValueKind.Object
                || !sdk.TryGetProperty("version", out var version)
                || version.GetString() is not { Length: > 0 } pinned)
            {
                return null;
            }

            var roll = sdk.TryGetProperty("rollForward", out var policy) && policy.ValueKind == JsonValueKind.String
                ? policy.GetString()
                : null;

            return (pinned, roll);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A version's numbers, without any prerelease label, or null where it is not one.</summary>
    internal static (int Major, int Minor, int Patch)? Parse(string text)
    {
        var numbers = text.Split('-', 2)[0].Split('.');

        return numbers.Length == 3
            && int.TryParse(numbers[0], out var major)
            && int.TryParse(numbers[1], out var minor)
            && int.TryParse(numbers[2], out var patch)
                ? (major, minor, patch)
                : null;
    }
}
