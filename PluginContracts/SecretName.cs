namespace EventGhostDotNet.PluginContracts;

public static class SecretName
{
    public static bool IsValid(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(character => char.IsLetterOrDigit(character) || character == '_');
}
