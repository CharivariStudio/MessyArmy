using Messy.Core.Fields;

namespace Messy.Core.Defs;

/// <summary>
/// A `name` or `description` as written: `loc:key` is a localization key, anything else is
/// literal text. Core never loads locales, so a key resolves to the fallback; the engine layer
/// resolves keys itself.
/// </summary>
public sealed class AuthoredText : ILocalizedText
{
    private const string KeyPrefix = "loc:";

    private AuthoredText(string value, bool isKey)
    {
        Value = value;
        IsKey = isKey;
    }

    public static AuthoredText Empty { get; } = new("", false);

    /// <summary>The literal text, or the key without its `loc:` prefix.</summary>
    public string Value { get; }

    public bool IsKey { get; }

    public bool IsEmpty => Value.Length == 0;

    public static AuthoredText Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Empty;
        return text.StartsWith(KeyPrefix, StringComparison.Ordinal)
            ? new AuthoredText(text[KeyPrefix.Length..], true)
            : new AuthoredText(text, false);
    }

    public string Resolve(string fallback = "") => IsKey || IsEmpty ? fallback : Value;

    public override string ToString() => IsKey ? KeyPrefix + Value : Value;
}

/// <summary>An `icon` path, relative to the assets root. Core only carries it.</summary>
public sealed class AssetPath : IAssetRef
{
    public AssetPath(string key, AssetKind kind = AssetKind.Sprite)
    {
        Key = key;
        Kind = kind;
    }

    public static AssetPath Empty { get; } = new("");

    public bool IsEmpty => Key.Length == 0;

    public string Key { get; }

    public AssetKind Kind { get; }

    public override string ToString() => Key;
}
