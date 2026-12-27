using System.Text.RegularExpressions;

namespace SImulator.ViewModel.Services;

/// <summary>Applies explicit scoring instructions before accepting a listed answer at face value.</summary>
internal static class HostlessPackRules
{
    private static readonly Regex Pair = new(@"\s+[-–—/]\s+");
    private static readonly Regex ListSeparator = new(@"\s*(?:[,;]|\s+и\s+)\s*", RegexOptions.IgnoreCase);
    private static readonly Regex Half = new(@"(?:0[.,]5|50\s*%|1\s*/\s*2|половин\w*)", RegexOptions.IgnoreCase);
    private static readonly Regex Bonus = new(@"[хx×]\s*2\b", RegexOptions.IgnoreCase);
    private static readonly Regex ArtistOnly = new(
        @"^\s*(?:назвать|назовите)\s+(?:группу(?:/дуэт)?|исполнителя|дуэт)(?:\s+оригинала)?[.?!\s]*$", RegexOptions.IgnoreCase);

    internal static decimal? Grade(string question, string notes, string answer, string[] keys, bool matched)
    {
        if (keys.Length == 0)
        {
            return null;
        }

        var instructions = (question + "\n" + notes).ToLowerInvariant();
        var key = keys[0];
        var parts = Pair.Split(key);
        if (matched && HostlessTextAnswerChecker.IsExact(answer, [key]) && !Bonus.IsMatch(instructions))
        {
            return 1m;
        }

        if (!matched && Regex.IsMatch(question, @"\b(?:мульт\w*|фильм\w*|игр[ау]|сериал\w*)\b", RegexOptions.IgnoreCase) &&
            keys.Any(reference => reference.Contains(": ") && Matches(answer, reference.Split(": ", 2)[0])))
        {
            return -1m;
        }

        if (parts.Length == 2 && Half.IsMatch(instructions))
        {
            var grade = GradePair(instructions, answer, parts, matched);
            if (grade.HasValue)
            {
                return grade;
            }
        }

        if (Bonus.IsMatch(instructions))
        {
            if (parts.Length == 2 && instructions.Contains("за первую") && instructions.Contains("вторую"))
            {
                if (Matches(answer, parts[0]) || Matches(answer, key))
                {
                    return 2m;
                }

                if (matched || Matches(answer, parts[1]))
                {
                    return 0.5m;
                }
            }

            var bonusPart = parts.Length == 2 ? parts[1] : "";
            var bonusLabel = Regex.Match(key, @"\([^()]+?\s+[-–—]\s+(?<name>[^()]+)\)");
            if (bonusLabel.Success)
            {
                bonusPart = bonusLabel.Groups["name"].Value;
            }

            if (bonusPart.Length > 0 && (instructions.Contains("за имя персонажа") || instructions.Contains("стримера")) &&
                (Matches(answer, bonusPart) || Matches(answer, key)))
            {
                return 2m;
            }
        }

        if (Half.IsMatch(instructions) && instructions.Contains("за одно значение") && matched)
        {
            return Regex.IsMatch(answer, @"\s+и\s+|[,;/]", RegexOptions.IgnoreCase) ? 1m : 0.5m;
        }

        if (parts.Length == 2 && ArtistOnly.IsMatch(question))
        {
            if (Matches(answer, parts[0]))
            {
                return 1m;
            }

            if (!matched && Matches(answer, parts[1]))
            {
                return -1m;
            }
        }

        if (parts.Length == 2 && key.Contains('/') && !instructions.Contains("оба") && !instructions.Contains("обе") &&
            !instructions.Contains("две") && !instructions.Contains("два") && !instructions.Contains("обоих") &&
            parts.Any(part => Matches(answer, part)))
        {
            return 1m;
        }

        if (Regex.IsMatch(question, @"^\s*правда\s+ли\b", RegexOptions.IgnoreCase))
        {
            var value = HostlessTextAnswerChecker.Normalize(answer);
            var expected = HostlessTextAnswerChecker.Normalize(key);
            if (expected is "правда" or "ложь" && value is "да" or "нет")
            {
                return (expected == "правда") == (value == "да") ? 1m : -1m;
            }
        }

        if (Regex.IsMatch(question, @"(?:\b(?:дв[ае]|три|четыре|пять|оба|обе|обоих)\b|\([2-5]\))", RegexOptions.IgnoreCase))
        {
            var expected = ListSeparator.Split(key);
            var actual = ListSeparator.Split(answer);
            if (expected.Length > 1 && actual.All(item => expected.Any(part => Matches(item, part))))
            {
                return expected.All(part => actual.Any(item => Matches(item, part))) ? 1m : -1m;
            }
        }

        return null;
    }

    private static decimal? GradePair(string instructions, string answer, string[] parts, bool matched)
    {
        var first = parts[0];
        var second = parts[1].Trim('『', '』');
        if (instructions.Contains("за каждое") || instructions.Contains("за каждую") || instructions.Contains("за каждый"))
        {
            if (Matches(answer, first + " / " + second) || Matches(answer, first + " и " + second) ||
                Matches(answer, second + " и " + first))
            {
                return 1m;
            }

            return matched || Matches(answer, first) || Matches(answer, second) ? 0.5m : null;
        }

        if (instructions.Contains("за название") && instructions.Contains("персонаж"))
        {
            var title = parts[1].Contains('『') ? first : second;
            var character = parts[1].Contains('『') ? second : first;
            if (Matches(answer, character))
            {
                return 1m;
            }

            if (Matches(answer, title) || title.Split(" / ").Any(part => Matches(answer, part)) ||
                HostlessTrackAnswerChecker.IsSameName(answer, title))
            {
                return 0.5m;
            }

            if (instructions.Contains("за имя каждого"))
            {
                var characters = ListSeparator.Split(character);
                if (characters.Any(name => Matches(answer, name)))
                {
                    return 0.5m;
                }
            }
        }

        return null;
    }

    private static bool Matches(string answer, string reference)
    {
        var name = Regex.Replace(reference.Trim('『', '』'), @"\s+\(\d{4}\)$", "");
        return HostlessTextAnswerChecker.IsRight(answer, [name], []) == true;
    }
}
