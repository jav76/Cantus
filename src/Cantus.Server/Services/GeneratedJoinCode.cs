using System.Security.Cryptography;
using Cantus.Infrastructure.Sessions;

namespace Cantus.Server.Services;

/// <summary>
/// The join code the server makes for itself when the operator sets none. It is kept in the data
/// folder, so a restart or a new container on the same volume keeps the same code.
/// </summary>
public sealed class GeneratedJoinCode
{
    public const string FILE_NAME = "join-code";
    public const int LENGTH = 12;

    // No 0/O, 1/I or L, because people copy the code from a log by hand.
    private const string ALPHABET = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    private readonly Lazy<string> _value;

    /// <param name="directory">Where to keep the code, or null to keep it in memory only.</param>
    public GeneratedJoinCode(string? directory)
    {
        FilePath = directory is null ? null : Path.Combine(directory, FILE_NAME);
        _value = new(LoadOrCreate);
    }

    public string? FilePath { get; }

    /// <summary>Reads the saved code, or creates and saves one the first time.</summary>
    public string Value => _value.Value;

    /// <summary>False when the operator set the code, or none is needed, so nothing was generated.</summary>
    public bool IsUsedBy(LocalSessionOptions options) =>
        _value.IsValueCreated && string.Equals(options.JoinCode, _value.Value, StringComparison.Ordinal);

    private string LoadOrCreate()
    {
        if (FilePath is null)
        {
            return Generate();
        }

        try
        {
            string saved = File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : string.Empty;
            if (saved.Length >= LocalSessionOptions.MIN_JOIN_CODE_LENGTH)
            {
                return saved;
            }

            string code = Generate();
            Save(FilePath, code);
            return code;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Could not read or save the join code in {FilePath}. "
                + "Make the folder writable, or set LocalSessions__JoinCode.",
                ex);
        }
    }

    private static string Generate() => RandomNumberGenerator.GetString(ALPHABET, LENGTH);

    private static void Save(string path, string code)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileStreamOptions options = new() { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using StreamWriter writer = new(path, options);
        writer.WriteLine(code);
    }
}
