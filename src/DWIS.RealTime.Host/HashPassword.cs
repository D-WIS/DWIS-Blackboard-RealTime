using DWIS.RealTime.Core.Security;

namespace DWIS.RealTime.Host;

/// <summary>
/// The <c>hash-password</c> command of the host (decision D-67): <c>dotnet DWIS.RealTime.Host.dll hash-password NAME</c>
/// reads the password from standard input (one line; never from an argument, so that it stays out of shell histories and
/// process lists) and prints the entry to paste into the users file, or with <c>--file PATH</c> adds it to that file.
/// </summary>
public static class HashPassword
{
    /// <summary>Runs the command; the exit code is 0 on success, 2 for a usage error.</summary>
    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string? name = null;
        string? file = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--file" && i + 1 < args.Length)
            {
                file = args[++i];
            }
            else if (name is null && !args[i].StartsWith("--", StringComparison.Ordinal))
            {
                name = args[i];
            }
            else
            {
                return Usage(error);
            }
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            return Usage(error);
        }
        var password = input.ReadLine();
        if (string.IsNullOrEmpty(password))
        {
            error.WriteLine("hash-password: the password is read from standard input and must not be empty.");
            return 2;
        }
        var entry = new UserEntry(name, PasswordHash.Make(password));
        if (file is null)
        {
            output.WriteLine(UserFile.Write([entry]));
            return 0;
        }
        var users = new List<UserEntry>();
        if (File.Exists(file))
        {
            var existing = UserFile.Load(file);
            users.AddRange(existing.Entries.Where(u => u.Name != name));
        }
        users.Add(entry);
        File.WriteAllText(file, UserFile.Write(users) + Environment.NewLine);
        output.WriteLine($"hash-password: user '{name}' written to {file} ({users.Count} users).");
        return 0;
    }

    private static int Usage(TextWriter error)
    {
        error.WriteLine("usage: DWIS.RealTime.Host hash-password NAME [--file users.json]   (the password on standard input)");
        return 2;
    }
}
