using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class Program
{
    private const string GameFolderName = "Zombie Apocalypse Together";
    private const string GameExecutable = "Zombie Apocalypse Together.exe";
    // Mods every player needs. The host-only ZATMenu (mod menu) is NOT part of this pack.
    private static readonly string[] ModFiles = { "ZATMenuClient.dll", "ZATTrees.dll", "ZATShelf.dll", "ZATCarryBody.dll" };
    // GitHub repo (owner/name) that publishes releases containing ZATMenuClient.dll. Empty = no online update check.
    private const string UpdateRepo = "MovinBags420/ZATMenu";
    private const string BepInExMarker = @"BepInEx\core\BepInEx.Unity.IL2CPP.dll";

    private static int Main(string[] args)
    {
        int code;
        try { code = Run(args); }
        catch (Exception e)
        {
            Console.WriteLine("Install failed: " + e.Message);
            code = 99;
        }
        Console.WriteLine();
        Console.WriteLine("Press Enter to close.");
        try { Console.ReadLine(); } catch { }
        return code;
    }

    private static int Run(string[] args)
    {
        Console.Title = "ZAT Menu Client Installer";
        Console.WriteLine("ZAT Menu Client Installer");
        Console.WriteLine("Finding Zombie Apocalypse Together...");

        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (args.Length > 0 && IsGameFolder(args[0]))
            candidates.Add(Path.GetFullPath(args[0]));

        foreach (var library in FindSteamLibraries())
            AddGameCandidate(candidates, library);

        if (candidates.Count == 0)
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady ||
                    (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable))
                    continue;

                Console.WriteLine("Searching " + drive.RootDirectory.FullName);
                SearchDrive(drive.RootDirectory.FullName, candidates);
            }
        }

        if (candidates.Count == 0)
        {
            Console.WriteLine("Game folder not found. Install the game, then run this installer again.");
            return 1;
        }

        var gamePath = SelectGameFolder(candidates);
        if (gamePath == null) return 1;

        if (Process.GetProcessesByName("Zombie Apocalypse Together").Length > 0)
        {
            Console.WriteLine("The game is running. Close it, then run this installer again.");
            return 4;
        }

        var uninstall = args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase);
        if (!uninstall && !args.Any(a => a.StartsWith("--")) && !Console.IsInputRedirected)
        {
            Console.WriteLine();
            Console.WriteLine("1 = Install / update    2 = Uninstall    (Enter = 1)");
            Console.Write("> ");
            if ((Console.ReadLine() ?? "").Trim() == "2") uninstall = true;
        }
        if (uninstall) return Uninstall(gamePath);

        var installedBepInEx = false;
        // A first launch that was closed early (or had no internet) leaves half-built BepInEx files and the game then
        // fails with "Could not load UnityEngine.CoreModule". Clear them so the next launch rebuilds them.
        try
        {
            var bepDir = Path.Combine(gamePath, "BepInEx");
            var interop = Path.Combine(bepDir, "interop");
            if (Directory.Exists(interop) && !File.Exists(Path.Combine(interop, "UnityEngine.CoreModule.dll")))
            {
                foreach (var d in new[] { "interop", "unity-libs", "cache" })
                {
                    var p = Path.Combine(bepDir, d);
                    if (Directory.Exists(p)) Directory.Delete(p, true);
                }
                Console.WriteLine("Cleared an unfinished BepInEx setup. The first launch will rebuild it (1-3 minutes, needs internet).");
            }
        }
        catch (Exception ex) { Console.WriteLine("Could not clean old BepInEx files: " + ex.Message); }
        if (!File.Exists(Path.Combine(gamePath, BepInExMarker)))
        {
            Console.WriteLine("BepInEx not found. Installing it into:");
            Console.WriteLine(gamePath);
            using var bep = Assembly.GetExecutingAssembly().GetManifestResourceStream("BepInEx.zip");
            if (bep == null)
            {
                Console.WriteLine("The embedded BepInEx package is missing from this installer.");
                return 5;
            }
            using var bepMemory = new MemoryStream();
            bep.CopyTo(bepMemory);
            bepMemory.Position = 0;
            using var archive = new ZipArchive(bepMemory, ZipArchiveMode.Read);
            var root = Path.GetFullPath(gamePath) + Path.DirectorySeparatorChar;
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // folder entry
                var target = Path.GetFullPath(Path.Combine(gamePath, entry.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the game folder
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, true);
            }
            installedBepInEx = true;
            Console.WriteLine("BepInEx installed.");
        }
        else
        {
            Console.WriteLine("BepInEx is already installed.");
        }

        var changed = 0;
        foreach (var file in ModFiles)
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(file);
            if (resource == null)
            {
                Console.WriteLine("Missing from this installer: " + file);
                return 3;
            }

            using var memory = new MemoryStream();
            resource.CopyTo(memory);
            var pluginBytes = memory.ToArray();

            var online = TryDownloadLatest(file);
            if (online != null && !online.SequenceEqual(pluginBytes))
            {
                Console.WriteLine("Using the newest " + file + " from GitHub.");
                pluginBytes = online;
            }

            var pluginDirectory = Path.Combine(gamePath, "BepInEx", "plugins", Path.GetFileNameWithoutExtension(file));
            var pluginPath = Path.Combine(pluginDirectory, file);
            Directory.CreateDirectory(pluginDirectory);

            if (File.Exists(pluginPath) && File.ReadAllBytes(pluginPath).SequenceEqual(pluginBytes))
            {
                Console.WriteLine(file + ": already up to date.");
                continue;
            }

            if (File.Exists(pluginPath))
                File.Copy(pluginPath, pluginPath + ".backup", true);

            var temporaryPath = pluginPath + ".installing";
            File.WriteAllBytes(temporaryPath, pluginBytes);
            File.Move(temporaryPath, pluginPath, true);
            Console.WriteLine(file + ": installed.");
            changed++;
        }

        if (changed == 0 && !installedBepInEx)
        {
            Console.WriteLine("Everything is already up to date.");
            AskLaunch(gamePath);
            return 0;
        }
        PrintFirstLaunchNote(gamePath);
        return 0;
    }

    private static int Uninstall(string gamePath)
    {
        var bepRoot = Path.Combine(gamePath, "BepInEx");
        var pluginsRoot = Path.Combine(bepRoot, "plugins");
        var removed = 0;
        foreach (var file in ModFiles)
        {
            var dir = Path.Combine(pluginsRoot, Path.GetFileNameWithoutExtension(file));
            if (!Directory.Exists(dir)) continue;
            Directory.Delete(dir, true);
            removed++;
        }
        Console.WriteLine(removed > 0 ? "Removed " + removed + " mod(s)." : "No ZAT client mods were installed.");

        if (!Directory.Exists(bepRoot)) return 0;
        if (Directory.Exists(pluginsRoot) && Directory.GetFileSystemEntries(pluginsRoot).Length > 0)
        {
            Console.WriteLine("Other mods are installed in BepInEx\\plugins, so BepInEx was left in place.");
            return 0;
        }

        Console.Write("Also remove BepInEx completely (its config and logs too)? (y/N) ");
        if (!string.Equals((Console.ReadLine() ?? "").Trim(), "y", StringComparison.OrdinalIgnoreCase)) return 0;

        foreach (var dir in new[] { "BepInEx", "dotnet" })
        {
            var path = Path.Combine(gamePath, dir);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        foreach (var file in new[] { "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "changelog.txt" })
        {
            var path = Path.Combine(gamePath, file);
            if (File.Exists(path)) File.Delete(path);
        }
        Console.WriteLine("BepInEx removed. The game is back to vanilla.");
        return 0;
    }

    private static byte[]? TryDownloadLatest(string assetName)
    {
        if (string.IsNullOrEmpty(UpdateRepo)) return null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ZATMenuClientInstaller");
            var json = http.GetStringAsync("https://api.github.com/repos/" + UpdateRepo + "/releases/latest").Result;
            using var doc = JsonDocument.Parse(json);
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != assetName) continue;
                var url = asset.GetProperty("browser_download_url").GetString();
                if (url == null || !url.StartsWith("https://github.com/" + UpdateRepo + "/")) return null;
                var bytes = http.GetByteArrayAsync(url).Result;
                return bytes.Length > 1000 && bytes[0] == 'M' && bytes[1] == 'Z' ? bytes : null;
            }
        }
        catch { }
        return null;
    }

    private static void AskLaunch(string gamePath)
    {
        if (Console.IsInputRedirected) return;
        Console.WriteLine();
        Console.Write("Launch the game now? (Y/n) ");
        var answer = (Console.ReadLine() ?? "").Trim();
        if (answer.Length > 0 && !answer.StartsWith("y", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var appId = FindAppId(gamePath);
            if (appId != null)
                Process.Start(new ProcessStartInfo("steam://rungameid/" + appId) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(Path.Combine(gamePath, GameExecutable)) { WorkingDirectory = gamePath });
            Console.WriteLine("Launching...");
        }
        catch (Exception e)
        {
            Console.WriteLine("Could not launch the game: " + e.Message + " Start it from Steam.");
        }
    }

    private static string? FindAppId(string gamePath)
    {
        try
        {
            var steamApps = Directory.GetParent(Directory.GetParent(gamePath)!.FullName)!.FullName;
            foreach (var manifest in Directory.GetFiles(steamApps, "appmanifest_*.acf"))
            {
                var text = File.ReadAllText(manifest);
                if (Regex.IsMatch(text, "\"installdir\"\\s+\"" + Regex.Escape(GameFolderName) + "\"", RegexOptions.IgnoreCase))
                    return Path.GetFileNameWithoutExtension(manifest).Substring("appmanifest_".Length);
            }
        }
        catch { }
        return null;
    }

    private static void PrintFirstLaunchNote(string gamePath)
    {
        Console.WriteLine();
        Console.WriteLine("Done. Start the game from Steam.");
        Console.WriteLine("The FIRST launch takes 1-3 minutes (BepInEx builds its files) and needs internet.");
        Console.WriteLine("A console window opens and the game may look frozen. That is normal. Do not close it.");
        AskLaunch(gamePath);
    }

    private static IEnumerable<string> FindSteamLibraries()
    {
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddSteamRoot(steamRoots, Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string);
        AddSteamRoot(steamRoots, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        AddSteamRoot(steamRoots, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));
        AddSteamRoot(steamRoots, @"C:\Steam");

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.IsReady && (drive.DriveType == DriveType.Fixed ||
                                  drive.DriveType == DriveType.Removable))
            {
                AddSteamRoot(steamRoots, Path.Combine(drive.RootDirectory.FullName, "Steam"));
            }
        }

        var libraries = new HashSet<string>(steamRoots, StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamRoots)
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;

            try
            {
                foreach (Match match in Regex.Matches(
                    File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    var path = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(path)) libraries.Add(path);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return libraries;
    }

    private static void AddSteamRoot(HashSet<string> roots, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            roots.Add(Path.GetFullPath(path));
    }

    private static void AddGameCandidate(HashSet<string> candidates, string library)
    {
        var candidate = Path.Combine(library, "steamapps", "common", GameFolderName);
        if (IsGameFolder(candidate)) candidates.Add(Path.GetFullPath(candidate));
    }

    private static bool IsGameFolder(string path)
    {
        return File.Exists(Path.Combine(path, GameExecutable));
    }

    private static void SearchDrive(string root, HashSet<string> candidates)
    {
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] directories;
            try
            {
                directories = Directory.GetDirectories(current);
            }
            catch (UnauthorizedAccessException) { continue; }
            catch (IOException) { continue; }

            foreach (var directory in directories)
            {
                var name = Path.GetFileName(directory);
                if (name.Equals(GameFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsGameFolder(directory))
                        candidates.Add(Path.GetFullPath(directory));
                    continue;
                }

                if (ShouldSkipDirectory(name)) continue;
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    pending.Push(directory);
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
    }

    private static bool ShouldSkipDirectory(string name)
    {
        return name.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Recovery", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("PerfLogs", StringComparison.OrdinalIgnoreCase);
    }

    private static string? SelectGameFolder(HashSet<string> candidates)
    {
        var paths = candidates.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 1) return paths[0];

        Console.WriteLine("More than one game folder was found:");
        for (var i = 0; i < paths.Length; i++)
            Console.WriteLine((i + 1) + ". " + paths[i]);

        Console.Write("Choose the folder to install into (1-" + paths.Length + "): ");
        var input = Console.ReadLine();
        return int.TryParse(input, out var selection) &&
               selection >= 1 && selection <= paths.Length
            ? paths[selection - 1]
            : null;
    }
}
