using System.Globalization;
using System.Text;
using BrmBrm.Models;

namespace BrmBrm.Common;

/// <summary>
/// Stops offensive language in text that other users read (App Store guideline 1.2). The words are in
/// ContentFilter.txt, English and Croatian together, and both are always checked. It runs in the app itself,
/// so nobody's messages are sent to an outside service. Reports and blocks cover what a word list can't catch.
/// </summary>
public static class ContentFilter
{
    private static readonly WordList Words = WordList.Load();

    /// <summary>
    /// Throws a 400 the app shows to the writer. Call it before saving anything. The text is deliberately
    /// not in the message, and never logged.
    /// </summary>
    public static void EnsureAllowed(string? text)
    {
        if (!IsAllowed(text))
            throw ApiException.BadRequest(
                "This contains language that isn't allowed on BrmBrm. Change it and try again.", "objectionable_content");
    }

    /// <summary>
    /// For edits: text that was already saved passes, so a word added to the list later doesn't stop someone
    /// from changing the other fields.
    /// </summary>
    public static void EnsureAllowed(string? text, string? savedText)
    {
        if (text?.Trim() != savedText)
            EnsureAllowed(text);
    }

    /// <summary>
    /// Real first names and surnames that look like blocked words. They pass in a person's name, nowhere else.
    /// Add one here when someone can't sign up with their own name.
    /// </summary>
    private static readonly HashSet<string> RealNames =
        ["dick", "dicks", "cock", "cocks", "fuk", "jeb", "jebali", "jebavy", "shittu", "peder", "balija"];

    /// <summary>For a person's name. Pass the saved user for edits: an unchanged name passes.</summary>
    public static void EnsureNameAllowed(string firstName, string lastName, User? saved = null)
    {
        if (firstName.Trim() == saved?.FirstName && lastName.Trim() == saved?.LastName)
            return;
        EnsureAllowed(string.Join(' ', SplitWords($"{firstName} {lastName}").Where(word => !RealNames.Contains(word))));
    }

    public static bool IsAllowed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var words = SplitWords(text);
        for (var i = 0; i < words.Count; i++)
        {
            if (Words.IsBlockedAt(words, i))
                return false;
        }
        return SpelledOutWords(words).All(word => !Words.IsBlockedAt([word], 0));
    }

    /// <summary>Lower-case words without accents, with number swaps undone: "Sh1t, čovječe!" → "shit", "covjece".</summary>
    private static List<string> SplitWords(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var rune in text.Normalize(NormalizationForm.FormKD).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            // Accents (split off by FormKD), invisible characters, and apostrophes: "I'll" is one word, "ill".
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format || rune.Value is '\'' or '’')
                continue;
            if (Rune.IsLetterOrDigit(rune) || rune.Value is '@' or '$')
                word.Append(Rune.ToLowerInvariant(rune));
            else
                EndWord();
        }
        EndWord();
        return words;

        void EndWord()
        {
            var raw = word.ToString();
            word.Clear();
            // Plain numbers and prices stay as they are.
            if (raw.Any(char.IsLetter))
                words.Add(string.Concat(raw.Select(PlainLetter)));
            else if (raw.Length > 0)
                words.Add(raw);
        }
    }

    private static char PlainLetter(char c) => c switch
    {
        '0' => 'o',
        '1' => 'i',
        '3' => 'e',
        '4' or '@' => 'a',
        '5' or '$' => 's',
        '7' => 't',
        'đ' => 'd', // not an accent as far as Unicode is concerned
        _ => c,
    };

    /// <summary>"f u c k" and "f.u.c.k": three or more single letters in a row, read as one word.</summary>
    private static IEnumerable<string> SpelledOutWords(List<string> words)
    {
        var letters = new StringBuilder();
        foreach (var word in words.Append(""))
        {
            if (word.Length == 1)
            {
                letters.Append(word);
                continue;
            }
            if (letters.Length >= 3)
                yield return letters.ToString();
            letters.Clear();
        }
    }

    /// <summary>One word of a line in the list.</summary>
    private readonly record struct Pattern(string Letters, bool IsBeginning)
    {
        public static Pattern Parse(string word) => new(word.TrimEnd('*'), word.EndsWith('*'));

        /// <summary>
        /// Letters may be repeated more often than in the list, never less: "fuuuck" is "fuck", but "as" isn't "ass".
        /// </summary>
        public bool Matches(string word)
        {
            int inWord = 0, inPattern = 0;
            while (inPattern < Letters.Length)
            {
                var needed = CountRepeats(Letters, inPattern);
                var found = inWord < word.Length && word[inWord] == Letters[inPattern] ? CountRepeats(word, inWord) : 0;
                if (found < needed)
                    return false;
                inPattern += needed;
                inWord += found;
            }
            return IsBeginning || inWord == word.Length;
        }

        private static int CountRepeats(string text, int start)
        {
            var end = start + 1;
            while (end < text.Length && text[end] == text[start])
                end++;
            return end - start;
        }
    }

    private class WordList
    {
        private readonly List<Pattern> _allowed = [];
        /// <summary>Each entry is one word, or several that have to follow each other.</summary>
        private readonly List<Pattern[]> _blocked = [];

        public static WordList Load()
        {
            using var stream = typeof(ContentFilter).Assembly.GetManifestResourceStream("BrmBrm.Common.ContentFilter.txt")
                               ?? throw new InvalidOperationException("ContentFilter.txt isn't embedded in the app.");
            using var reader = new StreamReader(stream);
            var list = new WordList();
            while (reader.ReadLine() is { } line)
            {
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                if (line.StartsWith('!'))
                    list._allowed.Add(Pattern.Parse(line[1..]));
                else
                    list._blocked.Add(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Pattern.Parse).ToArray());
            }
            return list;
        }

        /// <summary>Whether a blocked word (or the first word of a blocked phrase) is at this position.</summary>
        public bool IsBlockedAt(List<string> words, int index)
        {
            foreach (var entry in _blocked)
            {
                if (index + entry.Length > words.Count)
                    continue;
                var matches = true;
                for (var i = 0; matches && i < entry.Length; i++)
                    matches = entry[i].Matches(words[index + i]);
                if (matches && !(entry.Length == 1 && _allowed.Any(a => a.Matches(words[index]))))
                    return true;
            }
            return false;
        }
    }
}
