using System.Globalization;
using System.Text;

namespace YFAppCenter;

/// <summary>Tolerante Namenssuche für Bibliothek und Schnellstarter.</summary>
public static class AppSearch
{
    /// <summary>Güte des Treffers (höher ist besser), 0 bei leerer Suche, null ohne Treffer.</summary>
    public static int? Score(string name, string query)
    {
        var wanted = Words(query);
        if (wanted.Length == 0)
        {
            return 0;
        }

        var words = Words(name);
        var joined = string.Join(' ', words);
        var term = string.Join(' ', wanted);
        if (joined.StartsWith(term, StringComparison.Ordinal))
        {
            return 100;
        }

        // „witch 3“ findet „The Witcher 3“: jedes Suchwort beginnt irgendein Wort des Namens.
        if (wanted.All(part => words.Any(word => word.StartsWith(part, StringComparison.Ordinal))))
        {
            return 80;
        }

        // „gta“ findet „Grand Theft Auto V“, „cs2“ findet „Counter-Strike 2“.
        if (term.Length > 1 && string.Concat(words.Select(word => word[0])).Contains(term, StringComparison.Ordinal))
        {
            return 70;
        }

        if (joined.Contains(term, StringComparison.Ordinal))
        {
            return 60;
        }

        return wanted.All(part => words.Any(word => IsTypoOf(part, word))) ? 40 : null;
    }

    private static string[] Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
            }
        }

        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Ein Fehler ab fünf Zeichen, zwei ab acht; verglichen mit dem Wortanfang, damit es schon beim Tippen passt.</summary>
    private static bool IsTypoOf(string part, string word)
    {
        if (word.StartsWith(part, StringComparison.Ordinal))
        {
            return true;
        }

        var allowed = part.Length >= 8 ? 2 : part.Length >= 5 ? 1 : 0;
        return allowed > 0 && word.Length >= part.Length - allowed
            && Distance(part, word[..Math.Min(word.Length, part.Length)]) <= allowed;
    }

    /// <summary>Tippfehler zwischen zwei Wörtern; zwei vertauschte Nachbarbuchstaben zählen als einer.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            for (var j = 0; j <= b.Length; j++)
            {
                if (i == 0 || j == 0)
                {
                    d[i, j] = i + j;
                    continue;
                }

                d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }
}
