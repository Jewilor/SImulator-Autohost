namespace SImulator.ViewModel.Services;

internal static class HostlessAnswerAliases
{
    private static readonly Lazy<string[][]> Titles = new(LoadTitles);

    internal static bool IsAlternateName(string answer, IEnumerable<string> references)
    {
        var value = HostlessTextAnswerChecker.Normalize(answer);
        var keys = references.Select(HostlessTextAnswerChecker.Normalize).ToHashSet(StringComparer.Ordinal);
        foreach (var names in Titles.Value)
        {
            if (!names.Contains(value, StringComparer.Ordinal))
            {
                continue;
            }

            // A pack may misspell a hyphenated title while the player uses its spaced variant.
            return names.Any(keys.Contains) || names.Any(name => name.Contains('-') &&
                keys.Any(key => HostlessTextAnswerChecker.HasOnlyTypos(name.Split(' '), key)));
        }

        return false;
    }

    private static string[][] LoadTitles()
    {
        return ReadNames("SImulator.AnimatedFilmTitles").Concat(ReadNames("SImulator.AnswerAliases")).ToArray();
    }

    private static IEnumerable<string[]> ReadNames(string resource)
    {
        using var stream = typeof(HostlessAnswerAliases).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split('\t').Select(HostlessTextAnswerChecker.Normalize).ToArray())
            .ToArray();
    }
}
