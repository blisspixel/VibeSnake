using System.Text;
using System.Text.Json;

namespace VibeSnake.Persistence;

internal static class ProfileDocumentWriter
{
    public const int MaximumProfileDocumentBytes = 2_097_152;
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static void Write(
        string path,
        string payload,
        int currentSchemaVersion,
        IPreferencesWriteOperations? operations = null,
        Action<string>? extraReplaceCheck = null)
    {
        operations ??= PhysicalPreferencesWriteOperations.Instance;
        var directory = Path.GetDirectoryName(path)!;
        operations.CreateDirectory(directory);
        RejectReparsePoint(directory);
        RejectReparsePoint(path);

        using var fileLock = AcquireLockIfPhysical(path, operations);
        EnsureReplaceable(path, currentSchemaVersion, extraReplaceCheck);
        var stage = path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            operations.WriteAllText(stage, payload, new UTF8Encoding(false));
            EnsureReplaceable(path, currentSchemaVersion, extraReplaceCheck);
            operations.Move(stage, path, overwrite: true);
        }
        finally
        {
            try
            {
                operations.Delete(stage);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Cleanup must preserve the original failure and other writers' stages.
            }
        }
    }

    internal static byte[] ReadBoundedBytes(string path, int maximumBytes = MaximumProfileDocumentBytes)
    {
        RejectReparsePoint(path);
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);
        if (stream.CanSeek && stream.Length > maximumBytes)
        {
            throw new InvalidDataException($"Document exceeds the {maximumBytes}-byte safety limit.");
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[Math.Min(16_384, maximumBytes + 1)];
        var total = 0;
        while (true)
        {
            var remaining = maximumBytes - total + 1;
            var read = stream.Read(chunk, 0, Math.Min(chunk.Length, remaining));
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maximumBytes)
            {
                throw new InvalidDataException($"Document exceeds the {maximumBytes}-byte safety limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    internal static string ReadBoundedUtf8(string path, int maximumBytes = MaximumProfileDocumentBytes)
    {
        var data = ReadBoundedBytes(path, maximumBytes);
        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("Document is not valid UTF-8.", exception);
        }
    }

    internal static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Refusing to access a symbolic link or junction.");
            }
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    internal static FileStream? AcquireLockIfPhysical(
        string path,
        IPreferencesWriteOperations operations)
    {
        if (!ReferenceEquals(operations, PhysicalPreferencesWriteOperations.Instance))
        {
            return null;
        }

        var lockPath = path + ".lock";
        RejectReparsePoint(lockPath);
        return new FileStream(
            lockPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);
    }

    private static void EnsureReplaceable(
        string path,
        int currentSchemaVersion,
        Action<string>? extraReplaceCheck)
    {
        if (!File.Exists(path))
        {
            return;
        }

        string existingPayload;
        JsonDocument existing;
        try
        {
            existingPayload = ReadBoundedUtf8(path);
            existing = JsonDocument.Parse(existingPayload);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            // Explicit recovery can replace malformed JSON.
            return;
        }

        using (existing)
        {
            if (existing.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            int? declared = null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in existing.RootElement.EnumerateObject())
            {
                if (property.Name is not ("schemaVersion" or "schema_version"))
                {
                    continue;
                }

                if (!names.Add(property.Name)
                    || property.Value.ValueKind != JsonValueKind.Number
                    || !property.Value.TryGetInt32(out var version)
                    || version < 1
                    || version > currentSchemaVersion
                    || (declared is not null && declared != version))
                {
                    throw new InvalidOperationException(
                        "Existing profile data has unsupported or ambiguous schema metadata and was preserved. "
                            + "Changes are available for this session only.");
                }

                declared = version;
            }
        }

        extraReplaceCheck?.Invoke(existingPayload);
    }
}
