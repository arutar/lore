using System.Diagnostics;

namespace LoreCompanion;

/// <summary>
/// What the companion's windows tell each other about sign-ins. Each operation runs in its own
/// process, so they meet in files under <c>%LOCALAPPDATA%\Lore</c>: a running commit leaves a
/// marker that the Accounts window reads before it changes that server's sign-in, and a change of
/// accounts rewrites <c>client.json</c>, which an open Commit window watches.
/// </summary>
public static class AccountActivity
{
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lore");

    private static string BusyFolder => Path.Combine(Folder, "busy");

    /// <summary>Marks a commit to <paramref name="server"/> as running until the result is disposed.</summary>
    public static IDisposable CommitRunning(string server)
    {
        Directory.CreateDirectory(BusyFolder);
        var marker = Path.Combine(BusyFolder, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        File.WriteAllText(marker, server.ToLowerInvariant());
        return new Marker(marker);
    }

    /// <summary>Whether a commit to <paramref name="server"/> runs in any companion window.</summary>
    public static bool IsCommitRunning(string server) =>
        !string.IsNullOrEmpty(server) && ServersCommitting().Contains(server);

    /// <summary>The servers a commit runs to in some companion window. A marker left by a process
    /// that ended without removing it (a crash) doesn't count, and is deleted.</summary>
    public static IReadOnlySet<string> ServersCommitting()
    {
        var servers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(BusyFolder)) return servers;
        foreach (var marker in Directory.EnumerateFiles(BusyFolder))
        {
            try
            {
                var name = Path.GetFileName(marker);
                var dash = name.IndexOf('-');
                if (dash <= 0 || !int.TryParse(name[..dash], out var pid) || !IsAlive(pid))
                {
                    File.Delete(marker);
                    continue;
                }
                servers.Add(File.ReadAllText(marker).Trim());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A marker being written or removed right now: the next look sees it settled.
            }
        }
        return servers;
    }

    /// <summary>Calls <paramref name="changed"/> after another window signs in, signs out or picks
    /// another account (they all rewrite <c>client.json</c>), until the result is disposed.</summary>
    public static IDisposable WatchAccounts(Action changed)
    {
        Directory.CreateDirectory(Folder);
        var watcher = new FileSystemWatcher(Folder, "client.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        // One save raises several events; the window checks once they settle.
        Timer? settle = null;
        void Raise(object? sender, FileSystemEventArgs args)
        {
            settle?.Dispose();
            settle = new Timer(_ => changed(), null, 400, Timeout.Infinite);
        }
        watcher.Changed += Raise;
        watcher.Created += Raise;
        watcher.Renamed += (sender, args) => Raise(sender, args);
        watcher.EnableRaisingEvents = true;
        return new Watch(watcher, () => settle?.Dispose());
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed class Marker(string path) : IDisposable
    {
        public void Dispose()
        {
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class Watch(FileSystemWatcher watcher, Action stop) : IDisposable
    {
        public void Dispose()
        {
            watcher.Dispose();
            stop();
        }
    }
}
