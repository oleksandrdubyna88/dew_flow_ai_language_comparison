using System.Globalization;

namespace App;

/// <summary>The three environment variables the service reads once at start (R14, R17).</summary>
static class Settings
{
    public static int Port { get; } = ReadInt("PORT", 1, 65535);

    public static string JwtSecret { get; } = ReadText("JWT_SECRET");

    public static long TokenTtlSeconds { get; } = ReadInt("TOKEN_TTL_SECONDS", 1, 86_400);

    static string ReadText(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidOperationException($"environment variable {name} is not set");
        }
        return value;
    }

    static int ReadInt(string name, int min, int max)
    {
        var text = ReadText(name);
        var ok = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value);
        if (!ok || value < min || value > max)
        {
            throw new InvalidOperationException($"environment variable {name} is out of range");
        }
        return value;
    }
}
