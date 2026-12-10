using System.Text.Json;
using System.Text.Json.Serialization;

namespace DWIS.RealTime.Core.Security;

/// <summary>The settings of the users file (the <c>RealTime:Users</c> section; decision D-67).</summary>
public sealed class UsersOptions
{
    /// <summary>The JSON file of users; the production profile reads it at start-up and again whenever it changes (D-88), the lab profile ignores it.</summary>
    public string File { get; set; } = "/config/users.json";
}

/// <summary>One user of the users file: a name and the hash of the password (<see cref="PasswordHash"/>).</summary>
public sealed record UserEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("hash")] string Hash);

/// <summary>
/// The users the production profile accepts with a user name and a password (decision D-67): a JSON file
/// <c>{ "users": [ { "name": "…", "hash": "pbkdf2-sha256$…" } ] }</c>, read at start-up and reloaded when it changes (D-88). The file is refused with
/// the reason when it is missing, unreadable, or holds an entry without a name or with a hash that cannot be read.
/// </summary>
public sealed class UserFile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }; // the hash is base64: keep its + and / readable

    private readonly Dictionary<string, string> _hashes;

    private UserFile(Dictionary<string, string> hashes)
    {
        _hashes = hashes;
    }

    /// <summary>The user names in the file.</summary>
    public IReadOnlyCollection<string> Names => _hashes.Keys;

    /// <summary>The entries of the file, as read.</summary>
    public IReadOnlyList<UserEntry> Entries => _hashes.Select(h => new UserEntry(h.Key, h.Value)).ToList();

    /// <summary>Reads the file.</summary>
    /// <exception cref="InvalidOperationException">The file is missing, unreadable, or has a bad entry; the message says which.</exception>
    public static UserFile Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("No users file is configured: set RealTime:Users:File (decision D-67).");
        }
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The users file '{path}' does not exist (RealTime:Users:File): the production profile needs at least one user name and password, or client certificates in the trustedUser store.");
        }
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The users file '{path}' could not be read: {e.Message}", e);
        }
        return Parse(text, path);
    }

    /// <summary>Parses the JSON text of a users file; <paramref name="origin"/> names it in the messages.</summary>
    /// <exception cref="InvalidOperationException">The text is not a users file, or an entry is bad.</exception>
    public static UserFile Parse(string text, string origin = "the users file")
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(text, Json);
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"{origin} is not valid JSON: {e.Message}", e);
        }
        if (document?.Users is null)
        {
            throw new InvalidOperationException($"{origin} must hold a \"users\" array.");
        }
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < document.Users.Count; i++)
        {
            var entry = document.Users[i];
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name))
            {
                throw new InvalidOperationException($"{origin}: user {i + 1} has no name.");
            }
            if (!PasswordHash.IsWellFormed(entry.Hash))
            {
                throw new InvalidOperationException($"{origin}: user '{entry.Name}' has no readable hash (make one with the hash-password command: {PasswordHash.Scheme}$iterations$salt$hash).");
            }
            if (!hashes.TryAdd(entry.Name, entry.Hash))
            {
                throw new InvalidOperationException($"{origin}: user '{entry.Name}' is listed twice.");
            }
        }
        return new UserFile(hashes);
    }

    /// <summary>True when the name is in the file and the password matches its hash.</summary>
    public bool Accepts(string? name, string? password) =>
        name is not null && password is not null && _hashes.TryGetValue(name, out var hash) && PasswordHash.Verify(password, hash);

    /// <summary>The JSON text of a file with these users, for the hash-password command and the tests.</summary>
    public static string Write(IEnumerable<UserEntry> users) =>
        JsonSerializer.Serialize(new Document { Users = users.Cast<UserEntry?>().ToList() }, Indented);

    private sealed class Document
    {
        [JsonPropertyName("users")]
        public List<UserEntry?>? Users { get; set; }
    }
}
