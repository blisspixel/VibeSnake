namespace VibeSnake.AgentHost;

public static class AgentHostDataPaths
{
    public const string UserDataRootEnvironmentVariable = "VIBESNAKE_AGENT_USER_DATA_ROOT";

    public static string ResolveUserDataRoot()
    {
        var processDirectory = string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? null
            : Path.GetDirectoryName(Path.GetFullPath(Environment.ProcessPath));
        return ResolveUserDataRoot(
            Environment.GetEnvironmentVariable(UserDataRootEnvironmentVariable),
            processDirectory);
    }

    internal static string ResolveUserDataRoot(string? overrideRoot, string? processDirectory)
    {
        if (string.IsNullOrWhiteSpace(overrideRoot))
        {
            return ResolveGodotUserDataRoot();
        }

        if (!Path.IsPathFullyQualified(overrideRoot))
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must be a fully qualified directory.");
        }

        if (IsUncOrDevicePath(overrideRoot))
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must be a local directory.");
        }

        var resolved = Path.GetFullPath(overrideRoot);
        if (!Directory.Exists(resolved))
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must be an existing directory.");
        }

        var rootPath = Path.GetPathRoot(resolved);
        if (string.Equals(
            resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            rootPath?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must not be a filesystem root.");
        }

        var info = new DirectoryInfo(resolved);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must not be a symbolic link or junction.");
        }

        if (!string.IsNullOrWhiteSpace(processDirectory)
            && IsSameOrContainedPath(resolved, processDirectory))
        {
            throw new InvalidOperationException(
                "VIBESNAKE_AGENT_USER_DATA_ROOT must not be the host package directory.");
        }

        return resolved;
    }

    internal static bool IsSameOrContainedPath(string candidate, string container)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var resolvedContainer = ResolveFinalDirectoryPath(container);
        var resolvedCandidate = ResolveFinalDirectoryPath(candidate);
        var containerPrefix = resolvedContainer.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidatePrefix = resolvedCandidate.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return candidatePrefix.Equals(containerPrefix, comparison)
            || candidatePrefix.StartsWith(containerPrefix, comparison);
    }

    private static bool IsUncOrDevicePath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal)
        || path.StartsWith("//", StringComparison.Ordinal);

    private static string ResolveFinalDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            if (Directory.Exists(full))
            {
                var target = Directory.ResolveLinkTarget(full, returnFinalTarget: true);
                if (target is not null)
                {
                    return Path.GetFullPath(target.FullName);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return full;
    }

    public static string ResolveGodotUserDataRoot()
    {
        var platform = OperatingSystem.IsWindows()
            ? AgentHostPlatform.Windows
            : OperatingSystem.IsMacOS()
                ? AgentHostPlatform.MacOS
                : AgentHostPlatform.Linux;
        var applicationData = Environment.GetFolderPath(platform == AgentHostPlatform.Windows
            ? Environment.SpecialFolder.ApplicationData
            : Environment.SpecialFolder.LocalApplicationData);
        return ResolveGodotUserDataRoot(applicationData, platform);
    }

    internal static string ResolveGodotUserDataRoot(
        string applicationData,
        AgentHostPlatform platform)
    {
        if (string.IsNullOrWhiteSpace(applicationData)
            || !Path.IsPathFullyQualified(applicationData))
        {
            throw new InvalidOperationException(
                "The platform application-data directory is unavailable.");
        }

        if (!Enum.IsDefined(platform))
        {
            throw new ArgumentOutOfRangeException(nameof(platform));
        }

        var platformRoot = platform == AgentHostPlatform.Linux
            ? Path.Combine(applicationData, "godot", "app_userdata")
            : Path.Combine(applicationData, "Godot", "app_userdata");
        return Path.GetFullPath(Path.Combine(platformRoot, "Vibe Snake"));
    }
}

internal enum AgentHostPlatform : byte
{
    Windows = 0,
    MacOS = 1,
    Linux = 2,
}
