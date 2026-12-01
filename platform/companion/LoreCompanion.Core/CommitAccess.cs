using System.Diagnostics;
using System.Text.Json;

namespace LoreCompanion;

/// <summary>What the saved sign-in may do in a working copy's repository.</summary>
public enum AccessState
{
    /// <summary>Signed in, and the account may commit.</summary>
    Write,
    /// <summary>Signed in, but the account may only read the repository.</summary>
    ReadOnly,
    /// <summary>No saved sign-in for the server, or it can no longer be renewed.</summary>
    SignIn,
    /// <summary>The check didn't finish (server unreachable, timeout): the commit decides.</summary>
    Unknown,
}

/// <param name="User">The account's user name, when known.</param>
/// <param name="Expired">For <see cref="AccessState.SignIn"/>: a sign-in was saved but has run out.</param>
/// <param name="Detail">For <see cref="AccessState.Unknown"/>: why the check didn't finish.</param>
public sealed record AccessCheck(AccessState State, string User = "", bool Expired = false, string Detail = "");

/// <summary>
/// Asks Lore what the selected account may do in a repository before the Commit window lets it
/// commit. The repository token the control plane issues names the account's permissions
/// (<c>lore_access</c>); <c>lore auth info --with-claims</c> exchanges for it and prints them, so
/// no server change is needed. The server still checks every commit: this only spares the user a
/// commit that would be refused at the end.
/// </summary>
public static class CommitAccess
{
    // Not authenticated / no token: Lore's NotAuthenticated and MissingToken codes, and
    // MissingIdentity, which a working copy cloned anonymously gets.
    private static readonly int[] SignInCodes = [16, 17, 110];

    public static async Task<AccessCheck> Check(string repositoryRoot, string identity, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(DeviceSignIn.LoreExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = repositoryRoot,
        };
        start.ArgumentList.Add("--json");
        if (!string.IsNullOrEmpty(identity))
        {
            start.ArgumentList.Add("--identity");
            start.ArgumentList.Add(identity);
        }
        foreach (var argument in new[] { "auth", "info", "--with-claims" }) start.ArgumentList.Add(argument);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        Process? process = null;
        try
        {
            process = Process.Start(start) ?? throw new IOException("Could not start Lore.");
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var lines = new List<string>();
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line) lines.Add(line);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            return Parse(lines);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new AccessCheck(AccessState.Unknown, Detail: "the server didn't answer in time");
        }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
        {
            return new AccessCheck(AccessState.Unknown, Detail: exception.Message);
        }
        finally
        {
            if (process is { HasExited: false }) process.Kill();
            process?.Dispose();
        }
    }

    /// <summary>Reads the JSON events of <c>lore --json auth info --with-claims</c>.</summary>
    internal static AccessCheck Parse(IEnumerable<string> lines)
    {
        var user = "";
        var sessionValid = true;
        var hadToken = false;
        string[]? permissions = null;
        var code = -1;
        var message = "";
        foreach (var line in lines)
        {
            JsonDocument json;
            try { json = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }
            using (json)
            {
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) continue;
                switch (root.TryGetProperty("tagName", out var tag) ? tag.GetString() : "")
                {
                    case "authUserToken":
                        hadToken = true;
                        user = Text(data, "preferredUsername") is { Length: > 0 } preferred ? preferred : Text(data, "name");
                        sessionValid = !data.TryGetProperty("sessionValid", out var valid) || valid.ValueKind != JsonValueKind.False;
                        break;
                    case "authIdentity":
                        permissions = Permissions(Text(data, "claims"), Text(data, "resource"));
                        break;
                    case "complete":
                        if (data.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                        {
                            code = error.TryGetProperty("errorCode", out var number) && number.TryGetInt32(out var value) ? value : -1;
                            message = Text(error, "message");
                        }
                        break;
                }
            }
        }

        if (code == 0 && permissions is not null)
        {
            return permissions.Contains("write", StringComparer.OrdinalIgnoreCase) || permissions.Contains("owner", StringComparer.OrdinalIgnoreCase)
                ? new AccessCheck(AccessState.Write, user)
                : new AccessCheck(AccessState.ReadOnly, user);
        }
        if (SignInCodes.Contains(code) || message.Contains("not authenticated", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no commit identity", StringComparison.OrdinalIgnoreCase) || hadToken && !sessionValid)
        {
            return new AccessCheck(AccessState.SignIn, user, Expired: hadToken);
        }
        return new AccessCheck(AccessState.Unknown, user, Detail: message.Length > 0 ? message : "Lore gave no answer");
    }

    // The permissions the token grants on its repository: lore_access lists them per resource, and
    // the token is issued for one repository, so the entry for that resource (or the only one).
    private static string[]? Permissions(string claims, string resource)
    {
        if (claims.Length == 0) return null;
        try
        {
            using var json = JsonDocument.Parse(claims);
            if (!json.RootElement.TryGetProperty("lore_access", out var access) || access.ValueKind != JsonValueKind.Array) return [];
            var entries = access.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object).ToArray();
            var entry = entries.FirstOrDefault(item => Text(item, "resource_id").EndsWith(resource, StringComparison.OrdinalIgnoreCase) && resource.Length > 0);
            if (entry.ValueKind != JsonValueKind.Object) entry = entries.Length == 1 ? entries[0] : default;
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("permission", out var granted) || granted.ValueKind != JsonValueKind.Array) return [];
            return granted.EnumerateArray().Select(item => item.GetString() ?? "").ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
