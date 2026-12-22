using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Generators;

namespace ProdKeeper.Core;

public sealed class EncryptedProfile(string path) : IDisposable
{
    private byte[]? key;
    private JsonObject? bundle;
    private int failures;
    private DateTimeOffset blockedUntil;
    internal long Revision { get; private set; }
    public bool Exists => File.Exists(path);
    public bool IsUnlocked => key is not null;

    public void Create(string password)
    {
        if (Exists)
            throw new InvalidOperationException("A profile already exists.");
        if (password.Length < 8)
            throw new ArgumentException("Use at least eight characters for the master password.");

        var parameters = new JsonObject
        {
            ["N"] = 65536, ["r"] = 8, ["p"] = 1,
            ["salt"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
        };
        var derived = Derive(password, parameters);
        try
        {
            var profile = new JsonObject
            {
                ["kind"] = "prodkeeper-backup", ["v"] = 2,
                ["security"] = new JsonObject
                {
                    ["v"] = 2, ["kdf"] = parameters,
                    ["check"] = Seal(derived, new JsonObject { ["ok"] = true })
                },
                ["data"] = Seal(derived, new JsonObject { ["version"] = 2, ["projects"] = new JsonArray() }),
                ["vault"] = Seal(derived, new JsonObject { ["entries"] = new JsonArray() })
            };
            Write(profile, replace: false);
            SetUnlocked(profile, derived);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(derived);
            throw;
        }
    }

    public enum UnlockResult { Success, CheckFailed, DamagedData, RateLimited }

    public UnlockResult Unlock(string password)
    {
        if (DateTimeOffset.UtcNow < blockedUntil)
            return UnlockResult.RateLimited;

        var profile = RequireObject(JsonNode.Parse(File.ReadAllText(path)), "profile");
        var verified = false;
        try
        {
            SetUnlocked(profile, Validate(profile, password, out verified));
        }
        catch (AuthenticationTagMismatchException)
        {
            failures++;
            if (failures >= 5)
                blockedUntil = DateTimeOffset.UtcNow.AddSeconds(Math.Min(30 * (failures - 4), 600));
            return verified ? UnlockResult.DamagedData : UnlockResult.CheckFailed;
        }

        failures = 0;
        return UnlockResult.Success;
    }

    public void Import(Stream input, string password)
    {
        if (Exists)
            throw new InvalidOperationException("Import requires a new MAUI profile.");
        var profile = RequireObject(JsonNode.Parse(input), "backup");
        var derived = Validate(profile, password);
        try
        {
            Write(profile, replace: false);
            SetUnlocked(profile, derived);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(derived);
            throw;
        }
    }

    public static bool HasPreviousProfile(string directory) =>
        File.Exists(Path.Combine(directory, "security.json"));

    public void ImportPrevious(string directory, string password, bool preserveCurrent = false)
    {
        if (Exists && (!preserveCurrent || !IsUnlocked))
            throw new InvalidOperationException("Unlock the current profile before importing a previous one.");

        JsonObject Read(string filename) =>
            RequireObject(JsonNode.Parse(File.ReadAllText(Path.Combine(directory, filename))), filename);

        var profile = new JsonObject
        {
            ["kind"] = "prodkeeper-backup",
            ["v"] = 2,
            ["security"] = Read("security.json"),
            ["vault"] = Read("vault.enc"),
            ["data"] = File.Exists(Path.Combine(directory, "data.enc")) ? Read("data.enc") : null
        };

        byte[] derived;
        try { derived = Validate(profile, password); }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidOperationException("The previous password is incorrect or the previous profile is damaged.");
        }

        try
        {
            var replace = preserveCurrent && Exists;
            if (replace)
            {
                var backup = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                    $"profile-before-import-{Guid.NewGuid():N}.pkbak");
                File.Copy(path, backup, overwrite: false);
            }
            Write(profile, replace);
            SetUnlocked(profile, derived);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(derived);
            throw;
        }
    }

    public void Export(string destination)
    {
        if (!IsUnlocked)
            throw new InvalidOperationException("Unlock the profile first.");
        File.Copy(path, destination, overwrite: false);
    }

    public void ChangePassword(string currentPassword, string newPassword)
    {
        if (!IsUnlocked)
            throw new InvalidOperationException("Unlock the profile first.");
        if (newPassword.Length < 8)
            throw new ArgumentException("Use at least eight characters for the master password.");

        var current = Validate(bundle!, currentPassword);
        CryptographicOperations.ZeroMemory(current);
        var projects = ReadProjects();
        var vault = ReadVault();
        var updated = bundle!.DeepClone().AsObject();
        var security = updated["security"]!.AsObject();
        var parameters = security["kdf"]!.AsObject();
        parameters["salt"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var derived = Derive(newPassword, parameters);
        try
        {
            security["check"] = Seal(derived, new JsonObject { ["ok"] = true });
            updated["data"] = Seal(derived, projects);
            updated["vault"] = Seal(derived, vault);
            Write(updated, replace: true);
            SetUnlocked(updated, derived);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(derived);
            throw;
        }
    }

    public JsonObject ReadProjects() => Read("data", new JsonObject { ["version"] = 2, ["projects"] = new JsonArray() });

    internal async Task<JsonObject> ReadProjectsAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var currentKey = key ?? throw new InvalidOperationException("Unlock the profile first.");
        if (bundle!["data"] is not JsonObject envelope)
            return ReadProjects();

        // Saves replace the bundle. Capture the current envelope and cipher before leaving the UI thread.
        using var cipher = new AesGcm(currentKey, 16);
        return await Task.Run(() => Open(cipher, envelope), cancellation).ConfigureAwait(false);
    }
    public JsonObject ReadVault() => Read("vault", new JsonObject { ["entries"] = new JsonArray() });
    public void SaveProjects(JsonObject data) => Save("data", data);
    public void SaveVault(JsonObject vault) => Save("vault", vault);

    public void Dispose()
    {
        if (key is not null)
            CryptographicOperations.ZeroMemory(key);
        key = null;
        bundle = null;
        Revision++;
    }

    private void SetUnlocked(JsonObject profile, byte[] derived)
    {
        Dispose();
        key = derived;
        bundle = profile;
    }

    private JsonObject Read(string field, JsonObject fallback)
    {
        var currentKey = key ?? throw new InvalidOperationException("Unlock the profile first.");
        return bundle![field] is JsonObject envelope ? Open(currentKey, envelope) : fallback;
    }

    private void Save(string field, JsonObject data)
    {
        var currentKey = key ?? throw new InvalidOperationException("Unlock the profile first.");
        var updated = bundle!.DeepClone().AsObject();
        updated[field] = Seal(currentKey, data);
        Write(updated, replace: true);
        bundle = updated;
        Revision++;
    }

    private void Write(JsonObject profile, bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(profile.ToJsonString()));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static byte[] Validate(JsonObject profile, string password) => Validate(profile, password, out _);

    private static byte[] Validate(JsonObject profile, string password, out bool verified)
    {
        verified = false;
        if ((string?)profile["kind"] != "prodkeeper-backup" || (int?)profile["v"] != 2)
            throw new InvalidDataException("Choose a ProdKeeper version 2 encrypted backup.");
        var security = RequireObject(profile["security"], "security metadata");
        var derived = Derive(password, RequireObject(security["kdf"], "scrypt parameters"));
        try
        {
            if ((bool?)Open(derived, RequireObject(security["check"], "password check"))["ok"] != true)
                throw new InvalidDataException("Invalid password check.");
            verified = true;
            _ = Open(derived, RequireObject(profile["vault"], "vault"));
            if (profile["data"] is { } data)
                _ = Open(derived, RequireObject(data, "project data"));
            return derived;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(derived);
            throw;
        }
    }

    private static byte[] Derive(string password, JsonObject parameters)
    {
        if ((int?)parameters["N"] != 65536 || (int?)parameters["r"] != 8 || (int?)parameters["p"] != 1)
            throw new InvalidDataException("Unsupported scrypt parameters.");
        var salt = Decode(parameters, "salt");
        if (salt.Length != 16)
            throw new InvalidDataException("Invalid profile salt.");
        var bytes = Encoding.UTF8.GetBytes(password);
        try { return SCrypt.Generate(bytes, salt, 65536, 8, 1, 32); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static JsonObject Seal(byte[] key, JsonObject value)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(value.ToJsonString());
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using var cipher = new AesGcm(key, tag.Length);
        try { cipher.Encrypt(nonce, plaintext, ciphertext, tag); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        return new JsonObject
        {
            ["v"] = 2, ["iv"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag), ["ct"] = Convert.ToBase64String(ciphertext)
        };
    }

    private static JsonObject Open(byte[] key, JsonObject value)
    {
        using var cipher = new AesGcm(key, 16);
        return Open(cipher, value);
    }

    private static JsonObject Open(AesGcm cipher, JsonObject value)
    {
        if ((int?)value["v"] != 2)
            throw new InvalidDataException("Unsupported encrypted entry version.");
        var ciphertext = Decode(value, "ct");
        var plaintext = new byte[ciphertext.Length];
        try
        {
            cipher.Decrypt(Decode(value, "iv"), ciphertext, Decode(value, "tag"), plaintext);
            return RequireObject(JsonNode.Parse(plaintext), "encrypted contents");
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static JsonObject RequireObject(JsonNode? value, string name) =>
        value as JsonObject ?? throw new InvalidDataException($"Missing or invalid {name}.");

    private static byte[] Decode(JsonObject value, string field) =>
        Convert.FromBase64String((string?)value[field] ?? throw new InvalidDataException($"Missing {field}."));
}
