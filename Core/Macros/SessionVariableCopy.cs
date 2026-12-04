using System.Text.Json;

namespace EventGhostDotNet.Core.Macros;

public static class SessionVariableCopy
{
    public static void Copy(
        IDictionary<string, JsonElement> variables, string source, string destination, object? previousResult)
    {
        if (source is null)
            throw new InvalidOperationException("La source de la copie est invalide.");
        if (string.IsNullOrWhiteSpace(destination))
            throw new InvalidOperationException("Le nom de la variable de destination est obligatoire.");

        JsonElement value;
        if (source.Length == 0)
        {
            try
            {
                value = JsonSerializer.SerializeToElement(previousResult);
            }
            catch (NotSupportedException exception)
            {
                throw new InvalidOperationException("Le résultat précédent ne peut pas être enregistré en JSON.", exception);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(source))
                throw new InvalidOperationException("Le nom de la variable source est obligatoire.");
            if (!variables.TryGetValue(source, out value))
                throw new InvalidOperationException($"La variable source « {source} » n'existe pas.");
        }

        variables[destination] = value.Clone();
    }
}
